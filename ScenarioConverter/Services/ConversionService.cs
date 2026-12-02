using ScenarioConverter.Models;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScenarioConverter.Services;

public sealed class ConversionService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public ConversionOutcome Convert(
        string sourcePath,
        string outputDirectory,
        ConversionProfile profile,
        bool generateJson,
        bool generateRegistry,
        bool preserveRegistry,
        bool strictMode)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException(
                "Исходный Markdown-файл не найден.",
                sourcePath);
        }

        string extension = Path.GetExtension(sourcePath);

        if (!new[] { ".md", ".markdown", ".txt" }
            .Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "Поддерживаются текстовые файлы .md, .markdown и .txt с разметкой выбранного профиля.");
        }

        Directory.CreateDirectory(outputDirectory);

        string markdown = File.ReadAllText(sourcePath, Encoding.UTF8);

        var parsed = new MarkdownScenarioParser(profile).Parse(markdown);

        var errors = parsed.Issues
            .Where(x => x.Severity == "ERROR")
            .ToList();

        string stem = Path.GetFileNameWithoutExtension(sourcePath);

        string jsonPath = Path.Combine(
            outputDirectory,
            stem + ".json");

        string registryPath = Path.Combine(
            outputDirectory,
            stem + "_RESOURCE_REGISTRY.json");

        string validationPath = Path.Combine(
            outputDirectory,
            stem + "_VALIDATION.json");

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
            ["issues"] = JsonSerializer.SerializeToNode(
                parsed.Issues.Select(x => new
                {
                    severity = x.Severity,
                    code = x.Code,
                    message = x.Message,
                    line = x.Line
                }),
                JsonOptions)
        };

        WriteAtomic(
            validationPath,
            validationReport.ToJsonString(JsonOptions));

        if (strictMode && errors.Count > 0)
        {
            return new ConversionOutcome(
                parsed,
                null,
                null,
                validationPath,
                errors.Count,
                parsed.Issues.Count - errors.Count,
                sourceHash);
        }

        var document = new JsonObject
        {
            ["schema_version"] = "1.0.0",
            ["converter_version"] = "1.0.0",

            ["source"] = new JsonObject
            {
                ["file_name"] = Path.GetFileName(sourcePath),
                ["sha256"] = sourceHash,
                ["encoding"] = "UTF-8"
            },

            ["profile"] = new JsonObject
            {
                ["name"] = profile.Name,
                ["version"] = profile.ProfileVersion
            },

            ["statistics"] = new JsonObject
            {
                ["nodes"] = CountNodes(parsed.Nodes),
                ["top_level_nodes"] = parsed.Nodes.Count,
                ["menus"] = parsed.Menus.Count,
                ["headings"] = parsed.Headings.Count,
                ["frames"] = parsed.Frames.Count,
                ["sounds"] = parsed.Sounds.Count,
                ["gameplay_entries"] = parsed.Gameplay.Count,
                ["speakers"] = parsed.Speakers.Count,
                ["explicit_emotions"] = parsed.ExplicitEmotionCount
            },

            ["content"] = parsed.Nodes
        };

        if (generateJson)
        {
            WriteAtomic(
                jsonPath,
                document.ToJsonString(JsonOptions));
        }

        if (generateRegistry)
        {
            var registry = BuildRegistry(
                parsed,
                profile,
                sourcePath,
                registryPath,
                preserveRegistry);

            WriteAtomic(
                registryPath,
                registry.ToJsonString(JsonOptions));
        }

        return new ConversionOutcome(
            parsed,
            generateJson ? jsonPath : null,
            generateRegistry ? registryPath : null,
            validationPath,
            errors.Count,
            parsed.Issues.Count - errors.Count,
            sourceHash);
    }

    private static JsonObject BuildRegistry(
        ParseResult parsed,
        ConversionProfile profile,
        string source,
        string path,
        bool preserve)
    {
        JsonObject? old = null;

        if (preserve && File.Exists(path))
        {
            try
            {
                old = JsonNode.Parse(
                    File.ReadAllText(path, Encoding.UTF8)) as JsonObject;
            }
            catch
            {
                old = null;
            }
        }

        var resources = new JsonArray();
        var orphaned = new JsonArray();

        var seen = new HashSet<string>(StringComparer.Ordinal);

        var previousResources =
            (old?["resources"] as JsonArray)?
                .OfType<JsonObject>()
                .ToList() ?? [];

        var previousOrphans =
            (old?["orphaned_resources"] as JsonArray)?
                .OfType<JsonObject>()
                .ToList() ?? [];

        var previousById = previousResources
            .Concat(previousOrphans)
            .Where(x => x["resource_id"] is not null)
            .GroupBy(
                x => x["resource_id"]!.ToString(),
                StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.First(),
                StringComparer.Ordinal);

        void AddResource(
            string id,
            string type,
            string label,
            string? speaker = null,
            string? emotion = null)
        {
            if (!seen.Add(id))
                return;

            JsonObject item = new()
            {
                ["resource_id"] = id,
                ["type"] = type,
                ["label"] = label,
                ["path"] = "",
                ["status"] = "unassigned",
                ["notes"] = ""
            };

            if (speaker is not null)
                item["speaker_id"] = speaker;

            if (emotion is not null)
                item["emotion"] = emotion;

            if (previousById.TryGetValue(id, out var previous))
            {
                foreach (var field in previous)
                {
                    if (field.Key is
                        "resource_id" or
                        "type" or
                        "label" or
                        "speaker_id" or
                        "emotion")
                    {
                        continue;
                    }

                    if (field.Key == "status" &&
                        previous["status"]?.ToString() == "orphaned")
                    {
                        item["status"] =
                            previous["status_before_orphaned"]?.DeepClone()
                            ?? JsonValue.Create("unassigned");
                    }
                    else if (field.Key != "status_before_orphaned" &&
                             field.Value is not null)
                    {
                        item[field.Key] = field.Value.DeepClone();
                    }
                }
            }

            resources.Add(item);
        }

        foreach (var frame in parsed.Frames)
        {
            AddResource(
                frame["id"]!.ToString(),
                "frame",
                frame["description"]?.ToString() ?? "Кадр");
        }

        foreach (var sound in parsed.Sounds)
        {
            AddResource(
                sound["id"]!.ToString(),
                "sound",
                sound["description"]?.ToString() ?? "Звук");
        }

        foreach (var node in EnumerateNodes(parsed.Nodes))
        {
            if (node?["type"]?.ToString() == "dialogue" &&
                node["portrait_resource_id"] is JsonValue value &&
                value.TryGetValue<string>(out var id))
            {
                AddResource(
                    id,
                    "portrait",
                    $"{node["speaker"]} — {node["emotion"]}",
                    node["speaker_id"]?.ToString(),
                    node["emotion"]?.ToString());
            }
        }

        foreach (var gameplay in parsed.Gameplay)
        {
            string id = gameplay["id"]?.ToString() ?? "";

            if (id.Length > 0)
            {
                AddResource(
                    id,
                    "gameplay_integration",
                    gameplay["система"]?.ToString() ?? "Игровой режим");
            }
        }

        foreach (var previous in previousById.Values)
        {
            string id = previous["resource_id"]!.ToString();

            if (seen.Contains(id))
                continue;

            var archived = (JsonObject)previous.DeepClone();

            if (archived["status"]?.ToString() != "orphaned")
            {
                archived["status_before_orphaned"] =
                    archived["status"]?.DeepClone();
            }

            archived["status"] = "orphaned";

            orphaned.Add(archived);
        }

        return new JsonObject
        {
            ["registry_version"] = "1.0.0",
            ["source_file"] = Path.GetFileName(source),
            ["profile_name"] = profile.Name,

            // Пути ресурсов относительно корневой папки проекта.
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

            if (node?["type"]?.ToString() == "menu")
            {
                count += CountNodes((JsonArray)node["choices"]!);
            }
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
                foreach (var child in EnumerateNodes(
                    (JsonArray)node["then"]!))
                {
                    yield return child;
                }

                foreach (var child in EnumerateNodes(
                    (JsonArray)node["else"]!))
                {
                    yield return child;
                }
            }

            if (node?["type"]?.ToString() == "menu")
            {
                foreach (var child in EnumerateNodes(
                    (JsonArray)node["choices"]!))
                {
                    yield return child;
                }
            }
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        string temp = path + ".tmp";

        try
        {
            File.WriteAllText(
                temp,
                content,
                new UTF8Encoding(false));

            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static string Hash(string value)
    {
        return System.Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();
    }
}

public sealed record ConversionOutcome(
    ParseResult Parsed,
    string? JsonPath,
    string? RegistryPath,
    string ValidationPath,
    int ErrorCount,
    int WarningCount,
    string SourceHash);