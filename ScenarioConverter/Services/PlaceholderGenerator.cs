using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ScenarioConverter.Models;
using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Brushes = System.Windows.Media.Brushes;
using MediaPen = System.Windows.Media.Pen;
using System.Windows.Media.Imaging;

namespace ScenarioConverter.Services;

public sealed record PlaceholderGenerationResult(int Created, int Skipped, int Errors, List<string> Messages);

public sealed class PlaceholderGenerator
{
    public PlaceholderGenerationResult Generate(string projectRoot, IReadOnlyCollection<ResourceEntry> resources)
    {
        int created = 0, skipped = 0, errors = 0;
        var messages = new List<string>();
        string root = Path.GetFullPath(projectRoot);
        foreach (var resource in resources)
        {
            if (resource.IsArchived || resource.Origin == "manual" && resource.Status == "orphaned") { skipped++; continue; }
            try
            {
                bool image = resource.Type.Equals("frame", StringComparison.OrdinalIgnoreCase) ||
                    resource.Type.Equals("portrait", StringComparison.OrdinalIgnoreCase) ||
                    resource.Type.Equals("background", StringComparison.OrdinalIgnoreCase) ||
                    resource.Type.Equals("image", StringComparison.OrdinalIgnoreCase);
                bool audio = new[] { "sound", "music", "ambience", "voice_audio", "audio" }.Contains(resource.Type, StringComparer.OrdinalIgnoreCase);
                if (!image && !audio) { skipped++; continue; }

                string relative = (resource.Path ?? "").Trim();
                if (relative.Length == 0)
                {
                    string folder = image ? (resource.Type.Equals("portrait", StringComparison.OrdinalIgnoreCase) ? "Characters" : "Frames") : "Audio";
                    string extension = image ? ".png" : ".wav";
                    relative = Path.Combine("Placeholders", folder, Sanitize(resource.ResourceId) + extension);
                }
                relative = relative.Replace('/', Path.DirectorySeparatorChar);
                string full = Path.GetFullPath(Path.IsPathRooted(relative) ? relative : Path.Combine(root, relative));
                string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Путь выходит за пределы корня проекта.");
                if (File.Exists(full)) { skipped++; messages.Add($"Пропущено (файл уже существует): {resource.ResourceId}"); continue; }
                if (Directory.Exists(full)) throw new IOException($"Вместо файла существует папка: {full}");
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                string extensionActual = Path.GetExtension(full).ToLowerInvariant();
                if (image)
                {
                    if (extensionActual is not (".png" or ".jpg" or ".jpeg")) throw new NotSupportedException($"Для изображения поддерживаются PNG/JPG, а в пути указано {extensionActual}.");
                    WriteImage(full, resource.ResourceId, resource.Label, extensionActual);
                }
                else
                {
                    if (extensionActual == ".wav") WriteSilentWav(full, 1.0);
                    else if (extensionActual is ".ogg" or ".mp3")
                    {
                        string template = Path.Combine(AppContext.BaseDirectory, "Templates", extensionActual == ".ogg" ? "placeholder_silence.ogg" : "placeholder_silence.mp3");
                        if (!File.Exists(template)) throw new FileNotFoundException($"Не найден шаблон аудиозаглушки: {template}");
                        File.Copy(template, full, false);
                    }
                    else throw new NotSupportedException($"Для аудио поддерживаются WAV, OGG и MP3; расширение {extensionActual} не поддерживается.");
                }
                resource.Path = Path.GetRelativePath(root, full).Replace('\\', '/');
                resource.IsPlaceholder = true;
                resource.PlaceholderSha256 = HashFile(full);
                resource.PathValidationState = "Found";
                resource.PathValidationMessage = "Создана техническая заглушка; замените её настоящим ресурсом перед релизом.";
                if (resource.Status == "unassigned") resource.Status = "planned";
                created++;
                messages.Add($"Создана заглушка: {resource.ResourceId} → {resource.Path}");
            }
            catch (Exception ex)
            {
                errors++;
                messages.Add($"Ошибка {resource.ResourceId}: {ex.Message}");
            }
        }
        return new PlaceholderGenerationResult(created, skipped, errors, messages);
    }

    private static void WriteImage(string path, string id, string label, string extension)
    {
        const int width = 960, height = 540;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(25, 32, 43)), null, new Rect(0, 0, width, height));
            var border = new MediaPen(new SolidColorBrush(Color.FromRgb(190, 145, 75)), 5);
            dc.DrawRectangle(null, border, new Rect(12, 12, width - 24, height - 24));
            var title = new FormattedText("PLACEHOLDER", CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 42, new SolidColorBrush(Color.FromRgb(240, 197, 119)), 1.0);
            var resource = new FormattedText(id, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                new Typeface("Consolas"), 28, Brushes.White, 1.0);
            var description = new FormattedText(label ?? "", CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 18, new SolidColorBrush(Color.FromRgb(175, 186, 203)), 1.0)
            { MaxTextWidth = width - 100, MaxLineCount = 3, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(title, new Point((width - title.Width) / 2, 175));
            dc.DrawText(resource, new Point((width - resource.Width) / 2, 250));
            dc.DrawText(description, new Point(50, 315));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        BitmapEncoder encoder = extension is ".jpg" or ".jpeg" ? new JpegBitmapEncoder { QualityLevel = 88 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }

    private static void WriteSilentWav(string path, double seconds)
    {
        const int sampleRate = 44100, channels = 1, bitsPerSample = 16;
        int dataLength = (int)(sampleRate * seconds * channels * (bitsPerSample / 8));
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bitsPerSample / 8);
        writer.Write((short)(channels * bitsPerSample / 8));
        writer.Write((short)bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
        writer.Write(new byte[dataLength]);
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var chars = (value ?? "resource").Select(c => invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray();
        string result = new string(chars).Trim();
        return result.Length == 0 ? "resource" : result;
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
