using ScenarioConverter.Models;
using System.IO;
using System.Text.Json;

namespace ScenarioConverter.Services;

public sealed class SettingsService
{
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScenarioConverter",
        "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
                return new AppSettings();

            return JsonSerializer.Deserialize<AppSettings>(
                File.ReadAllText(_path)) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(
            Path.GetDirectoryName(_path)!);

        File.WriteAllText(
            _path,
            JsonSerializer.Serialize(
                settings,
                new JsonSerializerOptions
                {
                    WriteIndented = true
                }));
    }
}