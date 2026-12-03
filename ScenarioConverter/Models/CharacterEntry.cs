namespace ScenarioConverter.Models;

public sealed class CharacterEntry
{
    public string CharacterId { get; set; } = "CHAR_NEW";
    public string CanonicalName { get; set; } = "Новый персонаж";
    public string DisplayName { get; set; } = "Новый персонаж";
    // Aliases are stored as a semicolon-separated list for convenient editing in the grid.
    public string Aliases { get; set; } = "";
    public string PortraitPrefix { get; set; } = "PORTRAIT";
    public bool VoiceOnly { get; set; }
    public string Notes { get; set; } = "";

    public IEnumerable<string> GetAliases()
    {
        var all = new List<string> { CanonicalName, DisplayName };
        all.AddRange((Aliases ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return all.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
