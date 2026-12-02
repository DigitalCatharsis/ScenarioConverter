using ScenarioConverter.Models;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ScenarioConverter.Services;

public sealed class SettingsService
{
    private readonly string _path = Path.Combine(
        AppContext.BaseDirectory,
        "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string SettingsPath => _path;

    public AppSettings Load()
    {
        AppSettings settings;

        try
        {
            if (!File.Exists(_path))
                return new AppSettings();

            settings = JsonSerializer.Deserialize<AppSettings>(
                File.ReadAllText(_path, Encoding.UTF8),
                JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }

        string machineName = Environment.MachineName;

        if (settings.Machines.TryGetValue(
            machineName,
            out var machineSettings))
        {
            ApplyMachineSettings(settings, machineSettings);
        }
        else if (settings.Machines.Count > 0)
        {
            // Это новый компьютер.
            // Не подставляем ему пути от другого компьютера.
            settings.LastSourcePath = "";
            settings.LastOutputDirectory = "";
            settings.LastProfilePath = "";
            settings.LastRegistryPath = "";
            settings.ProjectRootPath = "";
        }

        return settings;
    }

    public void Save(AppSettings settings)
    {
        string directory = Path.GetDirectoryName(_path)!;

        Directory.CreateDirectory(directory);

        settings.Machines[Environment.MachineName] = new MachineSettings
        {
            LastSourcePath = settings.LastSourcePath,
            LastOutputDirectory = settings.LastOutputDirectory,
            LastProfilePath = settings.LastProfilePath,
            LastRegistryPath = settings.LastRegistryPath,
            ProjectRootPath = settings.ProjectRootPath
        };

        string temp = _path + ".tmp";

        try
        {
            string json = JsonSerializer.Serialize(
                settings,
                JsonOptions);

            File.WriteAllText(
                temp,
                json,
                new UTF8Encoding(false));

            File.Move(temp, _path, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static void ApplyMachineSettings(
        AppSettings settings,
        MachineSettings machine)
    {
        settings.LastSourcePath = machine.LastSourcePath;
        settings.LastOutputDirectory = machine.LastOutputDirectory;
        settings.LastProfilePath = machine.LastProfilePath;
        settings.LastRegistryPath = machine.LastRegistryPath;
        settings.ProjectRootPath = machine.ProjectRootPath;
    }
}