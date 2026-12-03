using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using ScenarioConverter.Models;

namespace ScenarioConverter.Services;

public sealed class CharacterCatalog
{
    public List<CharacterEntry> Characters { get; set; } = new();

    public CharacterEntry? Resolve(string alias)
    {
        string key = Normalize(alias);
        return Characters.FirstOrDefault(c => c.GetAliases().Any(a => Normalize(a) == key));
    }

    public CharacterEntry? ResolveById(string characterId) =>
        Characters.FirstOrDefault(c => c.CharacterId.Equals(characterId, StringComparison.OrdinalIgnoreCase));

    public List<string> Validate()
    {
        var issues = new List<string>();
        foreach (var character in Characters)
        {
            if (!Regex.IsMatch(character.CharacterId ?? "", @"^CHAR_[A-Za-z0-9_-]+$"))
                issues.Add($"Некорректный Character ID '{character.CharacterId}'. Используйте формат CHAR_NAME.");
            if (string.IsNullOrWhiteSpace(character.CanonicalName)) issues.Add($"У {character.CharacterId} не заполнено внутреннее имя.");
            if (string.IsNullOrWhiteSpace(character.DisplayName)) issues.Add($"У {character.CharacterId} не заполнено имя по умолчанию.");
            if (!Regex.IsMatch(character.PortraitPrefix ?? "", @"^[A-Za-z0-9_]+$")) issues.Add($"У {character.CharacterId} некорректный префикс портрета.");
        }
        foreach (var duplicateId in Characters.GroupBy(x => (x.CharacterId ?? "").Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Key.Length == 0 || g.Count() > 1))
            issues.Add($"Повторяется или пустой Character ID: '{duplicateId.Key}'.");
        var aliases = Characters.SelectMany(c => c.GetAliases().Select(a => (Alias: Normalize(a), c.CharacterId)))
            .Where(x => x.Alias.Length > 0).GroupBy(x => x.Alias, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(x => x.CharacterId).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1);
        foreach (var group in aliases) issues.Add($"Псевдоним '{group.Key}' назначен нескольким персонажам: {string.Join(", ", group.Select(x => x.CharacterId).Distinct())}. Используйте уникальные обозначения или явный ID в строке говорящего.");
        return issues;
    }

    public static string Normalize(string value) => string.Join(" ", (value ?? "").Trim().ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

public sealed class CharacterCatalogService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public string GetPath(string projectRoot) => Path.Combine(projectRoot, "Data", "CharacterCatalog.json");

    public CharacterCatalog LoadOrCreate(string projectRoot, ConversionProfile profile)
    {
        string path = GetPath(projectRoot);
        if (File.Exists(path))
            return JsonSerializer.Deserialize<CharacterCatalog>(File.ReadAllText(path), Options) ?? new CharacterCatalog();

        var catalog = new CharacterCatalog();
        foreach (var pair in profile.SpeakerIds.OrderBy(x => x.Key))
        {
            bool voice = pair.Key.StartsWith("ГОЛОС", StringComparison.OrdinalIgnoreCase) || pair.Key is "ТЕРМИНАЛ" or "ЭКРАН";
            catalog.Characters.Add(new CharacterEntry
            {
                CharacterId = pair.Value,
                CanonicalName = pair.Key,
                DisplayName = pair.Key,
                Aliases = "",
                VoiceOnly = voice,
                PortraitPrefix = "PORTRAIT"
            });
        }
        Save(projectRoot, catalog);
        return catalog;
    }

    public void Save(string projectRoot, CharacterCatalog catalog)
    {
        var issues = catalog.Validate();
        if (issues.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, issues));
        string path = GetPath(projectRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(catalog, Options), new System.Text.UTF8Encoding(false));
        File.Move(temp, path, true);
    }
}
