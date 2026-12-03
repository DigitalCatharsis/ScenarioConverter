using System.Text.Json;
using System.Text.Encodings.Web;
using ScenarioConverter.Models;

namespace ScenarioConverter.Services;

public sealed class SettingsService
{
    private readonly string _path = Path.Combine(AppContext.BaseDirectory, "settings.json");
    public string SettingsPath => _path;

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)) ?? new AppSettings();
        }
        catch { return new AppSettings(); }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        File.Move(temp, _path, true);
    }
}
