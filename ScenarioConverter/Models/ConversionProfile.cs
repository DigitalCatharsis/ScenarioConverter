using System.IO;
using System.Text.Json;

namespace ScenarioConverter.Models;

public sealed class ConversionProfile
{
    public string Name { get; set; } = "Generic Markdown";
    public string Description { get; set; } = "";
    public string ProfileVersion { get; set; } = "1.0";

    public string ContentStartHeading { get; set; } = "";
    public string ContentEndHeading { get; set; } = "";

    public string[] ChoiceTypes { get; set; } = Array.Empty<string>();
    public string[] EmotionKeys { get; set; } = Array.Empty<string>();

    public Dictionary<string, string> Tags { get; set; } = new()
    {
        ["menu_open"] = "МЕНЮ",
        ["menu_close"] = "/МЕНЮ",
        ["if_open"] = "ЕСЛИ",
        ["if_close"] = "/ЕСЛИ",
        ["else"] = "ИНАЧЕ",
        ["flag"] = "ФЛАГ",
        ["emotion"] = "ЭМОЦИЯ",
        ["frame"] = "КАДР",
        ["sound"] = "ЗВУК",
        ["gameplay"] = "ГЕЙМПЛЕЙ",
        ["transition"] = "ПЕРЕХОД",
        ["return"] = "ВОЗВРАТ",
        ["director_open"] = "РЕЖИССУРА ГЛАВЫ",
        ["director_close"] = "/РЕЖИССУРА ГЛАВЫ"
    };

    public Dictionary<string, string> SpeakerIds { get; set; } = new();

    public string[] PlayerSpeakerLabels { get; set; } = new[] { "Вы" };

    public string[] SpeakerRules { get; set; } = new[] { "uppercase", "player" };

    public Dictionary<string, string> AttributeMap { get; set; } = new()
    {
        ["id"] = "id",
        ["target"] = "цель",
        ["type"] = "тип",
        ["parent"] = "родитель",
        ["name"] = "название",
        ["repeat"] = "повтор",
        ["strategy"] = "стратегия",
        ["description"] = "описание",
        ["transfer_flags"] = "передать_флаги",
        ["accept_flags"] = "принять_флаги"
    };

    public static ConversionProfile Load(string path)
    {
        return JsonSerializer.Deserialize<ConversionProfile>(
            File.ReadAllText(path),
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            })
            ?? throw new InvalidDataException(
                "Profile JSON is empty or invalid.");
    }

    public static void SaveDefault(string path, ConversionProfile profile)
    {
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(
                profile,
                new JsonSerializerOptions
                {
                    WriteIndented = true
                }));
    }
}