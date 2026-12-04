using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using ScenarioConverter.Models;

namespace ScenarioConverter.Services;

public sealed class ConversionService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public ConversionOutcome Convert(string sourcePath, string outputDirectory, ConversionProfile profile,
        bool generateJson, bool generateRegistry, bool preserveRegistry, bool strictMode,
        CharacterCatalog? characterCatalog = null)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Исходный Markdown-файл не найден.", sourcePath);
        string extension = Path.GetExtension(sourcePath);
        if (!new[] { ".md", ".markdown", ".txt" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Поддерживаются .md, .markdown и .txt с разметкой выбранного профиля.");

        Directory.CreateDirectory(outputDirectory);
        string markdown = File.ReadAllText(sourcePath, Encoding.UTF8);
        var parsed = new MarkdownScenarioParser(profile, characterCatalog).Parse(markdown);
        var errors = parsed.Issues.Where(x => x.Severity == "ERROR").ToList();
        string stem = Path.GetFileNameWithoutExtension(sourcePath);
        string jsonPath = Path.Combine(outputDirectory, stem + ".json");
        string registryPath = Path.Combine(outputDirectory, stem + "_RESOURCE_REGISTRY.json");
        string validationPath = Path.Combine(outputDirectory, stem + "_VALIDATION.json");
        string sourceHash = Hash(markdown);

        var validationReport = new JsonObject
        {
            ["status"] = errors.Count == 0 ? "passed" : "failed",
            ["source_file"] = Path.GetFileName(sourcePath),
            ["profile_name"] = profile.Name,
            ["profile_version"] = profile.ProfileVersion,
            ["source_sha256"] = sourceHash,
            ["error_count"] = errors.Count,
            ["warning_count"] = parsed.Issues.Count - errors.Count,
            ["issues"] = JsonSerializer.SerializeToNode(parsed.Issues.Select(x => new { severity = x.Severity, code = x.Code, message = x.Message, line = x.Line }))
        };
        WriteAtomic(validationPath, validationReport.ToJsonString(JsonOptions));
        if (strictMode && errors.Count > 0)
            return new ConversionOutcome(parsed, null, null, validationPath, errors.Count, parsed.Issues.Count - errors.Count, sourceHash);

        var document = new JsonObject
        {
            ["schema_version"] = "1.2.0",
            ["converter_version"] = "1.2.0",
            ["source"] = new JsonObject { ["file_name"] = Path.GetFileName(sourcePath), ["sha256"] = sourceHash, ["encoding"] = "UTF-8" },
            ["profile"] = new JsonObject { ["name"] = profile.Name, ["version"] = profile.ProfileVersion },
            ["statistics"] = new JsonObject
            {
                ["nodes"] = CountNodes(parsed.Nodes), ["top_level_nodes"] = parsed.Nodes.Count,
                ["menus"] = parsed.Menus.Count, ["headings"] = parsed.Headings.Count,
                ["frames"] = parsed.Frames.Count, ["sounds"] = parsed.Sounds.Count,
                ["audio_events"] = parsed.AudioEvents.Count, ["gameplay_entries"] = parsed.Gameplay.Count,
                ["speakers"] = parsed.Speakers.Count, ["explicit_emotions"] = parsed.ExplicitEmotionCount,
                ["cast_sets"] = CountNodeType(parsed.Nodes, "cast"),
                ["cast_updates"] = CountNodeType(parsed.Nodes, "cast_update")
            },
            ["audio_events"] = parsed.AudioEvents.DeepClone(),
            ["content"] = parsed.Nodes
        };
        if (generateJson) WriteAtomic(jsonPath, document.ToJsonString(JsonOptions));

        if (generateRegistry)
        {
            var registry = BuildRegistry(parsed, profile, sourcePath, registryPath, preserveRegistry, sourceHash);
            WriteAtomic(registryPath, registry.ToJsonString(JsonOptions));
        }
        return new ConversionOutcome(parsed, generateJson ? jsonPath : null, generateRegistry ? registryPath : null,
            validationPath, errors.Count, parsed.Issues.Count - errors.Count, sourceHash);
    }

    private static JsonObject BuildRegistry(ParseResult parsed, ConversionProfile profile, string sourcePath, string registryPath, bool preserve, string sourceHash)
    {
        JsonObject? old = null;
        if (preserve && File.Exists(registryPath))
        {
            try { old = JsonNode.Parse(File.ReadAllText(registryPath)) as JsonObject; } catch { }
        }

        var resources = new JsonArray();
        var orphaned = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var oldActive = (old?["resources"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        var oldArchived = (old?["orphaned_resources"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        var previousById = oldActive.Concat(oldArchived).Where(x => !string.IsNullOrWhiteSpace(x["resource_id"]?.ToString()))
            .GroupBy(x => x["resource_id"]!.ToString(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        void AddResource(string id, string type, string label, string category = "", string? speakerId = null, string? emotion = null, int? sourceLine = null)
        {
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) return;
            var item = new JsonObject
            {
                ["resource_id"] = id, ["type"] = type, ["label"] = label,
                ["path"] = "", ["status"] = "unassigned", ["notes"] = "",
                ["origin"] = "markdown", ["category"] = category,
                ["is_placeholder"] = false, ["placeholder_sha256"] = ""
            };
            if (speakerId is not null) item["speaker_id"] = speakerId;
            if (emotion is not null) item["emotion"] = emotion;
            if (sourceLine.HasValue) item["source_line"] = sourceLine.Value;

            if (previousById.TryGetValue(id, out var previous))
            {
                foreach (var field in previous)
                {
                    if (field.Key is "resource_id" or "type" or "label" or "speaker_id" or "emotion" or "source_line" or "category") continue;
                    if (field.Key == "status" && previous["status"]?.ToString() == "orphaned")
                        item["status"] = previous["status_before_orphaned"]?.DeepClone() ?? JsonValue.Create("unassigned");
                    else if (field.Key != "status_before_orphaned" && field.Value is not null)
                        item[field.Key] = field.Value.DeepClone();
                }
            }
            resources.Add(item);
        }

        foreach (var frame in parsed.Frames)
            AddResource(frame["id"]?.ToString() ?? "", "frame", frame["description"]?.ToString() ?? "Кадр", sourceLine: (int?)frame["source_line"]);

        foreach (var sound in parsed.Sounds)
        {
            string category = sound["category"]?.ToString() ?? "sfx";
            string type = category switch { "music" => "music", "ambience" => "ambience", "voice" => "voice_audio", _ => "sound" };
            AddResource(sound["id"]?.ToString() ?? "", type, sound["description"]?.ToString() ?? "Аудиоресурс", category, sourceLine: (int?)sound["source_line"]);
        }

        foreach (var node in EnumerateNodes(parsed.Nodes))
        {
            if (node?["type"]?.ToString() == "dialogue" && node["portrait_resource_id"] is JsonValue value && value.TryGetValue<string>(out string? id) && !string.IsNullOrWhiteSpace(id))
                AddResource(id, "portrait", $"{node["speaker_label"]} — {node["emotion"]}", speakerId: node["speaker_id"]?.ToString(), emotion: node["emotion"]?.ToString(), sourceLine: (int?)node["source_line"]);

            if (node?["type"]?.ToString() is "cast" or "cast_update" && node["members"] is JsonArray castMembers)
            {
                foreach (var member in castMembers.OfType<JsonObject>())
                {
                    string speaker = member["speaker"]?.ToString() ?? member["speaker_id"]?.ToString() ?? "Персонаж";
                    string speakerId = member["speaker_id"]?.ToString() ?? "";
                    string prefix = member["portrait_prefix"]?.ToString() ?? "PORTRAIT";
                    string neutralId = $"{prefix}_{speakerId}_neutral";
                    AddResource(neutralId, "portrait", $"{speaker} — neutral (каст)", speakerId: speakerId, emotion: "neutral", sourceLine: (int?)member["source_line"]);

                    string? castPortraitId = member["portrait_resource_id"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(castPortraitId) && !string.Equals(castPortraitId, neutralId, StringComparison.Ordinal))
                        AddResource(castPortraitId, "portrait", $"{speaker} — {member["emotion"]?.ToString() ?? "каст"}", speakerId: speakerId, emotion: member["emotion"]?.ToString(), sourceLine: (int?)member["source_line"]);
                }
            }
        }

        foreach (var gp in parsed.Gameplay)
            AddResource(gp["id"]?.ToString() ?? "", "gameplay_integration", gp["система"]?.ToString() ?? "Игровой режим", sourceLine: (int?)gp["source_line"]);

        // Resources manually created in the registry are not discarded just because Markdown does not reference them yet.
        foreach (var previous in previousById.Values)
        {
            string id = previous["resource_id"]?.ToString() ?? "";
            if (id.Length == 0 || seen.Contains(id)) continue;
            if (previous["origin"]?.ToString() == "manual")
            {
                var manual = (JsonObject)previous.DeepClone();
                manual["status"] = manual["status"]?.ToString() == "orphaned"
                    ? manual["status_before_orphaned"]?.DeepClone() ?? JsonValue.Create("unassigned")
                    : manual["status"]?.DeepClone();
                manual.Remove("status_before_orphaned");
                resources.Add(manual);
                seen.Add(id);
                continue;
            }
            var archived = (JsonObject)previous.DeepClone();
            if (archived["status"]?.ToString() != "orphaned") archived["status_before_orphaned"] = archived["status"]?.DeepClone();
            archived["status"] = "orphaned";
            orphaned.Add(archived);
        }

        return new JsonObject
        {
            ["registry_version"] = "1.2.0",
            ["source_file"] = Path.GetFileName(sourcePath),
            ["source_sha256"] = sourceHash,
            ["generated_at_utc"] = DateTime.UtcNow.ToString("O"),
            ["profile_name"] = profile.Name,
            ["path_mode"] = "project_relative",
            ["resources"] = resources,
            ["orphaned_resources"] = orphaned
        };
    }

    private static int CountNodes(JsonArray nodes)
    {
        int count = 0;
        foreach (var node in nodes)
        {
            count++;
            if (node?["type"]?.ToString() == "condition")
            {
                count += CountNodes((JsonArray)node["then"]!);
                count += CountNodes((JsonArray)node["else"]!);
            }
            if (node?["type"]?.ToString() == "menu") count += CountNodes((JsonArray)node["choices"]!);
        }
        return count;
    }

    private static int CountNodeType(JsonArray nodes, string type)
    {
        int count = 0;
        foreach (var node in nodes)
        {
            if (string.Equals(node?["type"]?.ToString(), type, StringComparison.Ordinal))
                count++;
            if (node?["type"]?.ToString() == "condition")
            {
                count += CountNodeType((JsonArray)node["then"]!, type);
                count += CountNodeType((JsonArray)node["else"]!, type);
            }
            if (node?["type"]?.ToString() == "menu")
                count += CountNodeType((JsonArray)node["choices"]!, type);
        }
        return count;
    }

    private static IEnumerable<JsonNode?> EnumerateNodes(JsonArray nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            if (node?["type"]?.ToString() == "condition")
            {
                foreach (var child in EnumerateNodes((JsonArray)node["then"]!)) yield return child;
                foreach (var child in EnumerateNodes((JsonArray)node["else"]!)) yield return child;
            }
            if (node?["type"]?.ToString() == "menu")
                foreach (var child in EnumerateNodes((JsonArray)node["choices"]!)) yield return child;
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        string temp = path + ".tmp";
        try { File.WriteAllText(temp, content, new UTF8Encoding(false)); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string Hash(string value) => System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}

public sealed record ConversionOutcome(ParseResult Parsed, string? JsonPath, string? RegistryPath, string ValidationPath,
    int ErrorCount, int WarningCount, string SourceHash);
