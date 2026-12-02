namespace ScenarioConverter.Models;

public sealed class ResourceEntry
{
    public string ResourceId { get; set; } = "";
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    public string Path { get; set; } = "";
    public string Status { get; set; } = "unassigned";
    public string Notes { get; set; } = "";
}