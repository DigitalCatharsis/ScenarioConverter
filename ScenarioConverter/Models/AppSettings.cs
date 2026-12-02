namespace ScenarioConverter.Models;

public sealed class AppSettings
{
    public string LastSourcePath { get; set; } = "";
    public string LastOutputDirectory { get; set; } = "";
    public string LastProfilePath { get; set; } = "";
    public string LastRegistryPath { get; set; } = "";

    public string ProjectRootPath { get; set; } = "";

    public bool GenerateJson { get; set; } = true;
    public bool GenerateRegistry { get; set; } = true;
    public bool PreserveRegistryValues { get; set; } = true;
    public bool StrictMode { get; set; } = true;
    public bool OpenOutputWhenDone { get; set; }

    public Dictionary<string, MachineSettings> Machines { get; set; } = new();
}

public sealed class MachineSettings
{
    public string LastSourcePath { get; set; } = "";
    public string LastOutputDirectory { get; set; } = "";
    public string LastProfilePath { get; set; } = "";
    public string LastRegistryPath { get; set; } = "";
    public string ProjectRootPath { get; set; } = "";
}