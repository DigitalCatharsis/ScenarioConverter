using ScenarioConverter.Models;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ScenarioConverter.Services;

public sealed class ParseIssue(
    string severity,
    string code,
    string message,
    int? line = null)
{
    public string Severity { get; } = severity;
    public string Code { get; } = code;
    public string Message { get; } = message;
    public int? Line { get; } = line;
}

public sealed class ParseResult
{
    public JsonArray Nodes { get; } = new();

    public List<JsonObject> Menus { get; } = new();

    public List<JsonObject> Headings { get; } = new();

    public JsonArray Frames { get; } = new();

    public JsonArray Sounds { get; } = new();

    public JsonArray AudioEvents { get; } = new();

    public JsonArray Gameplay { get; } = new();

    public HashSet<string> Speakers { get; } =
        new(StringComparer.Ordinal);

    public HashSet<string> UsedEmotions { get; } =
        new(StringComparer.Ordinal);

    public List<ParseIssue> Issues { get; } = new();

    public int ExplicitEmotionCount { get; set; }
}

internal sealed class CastMemberState
{
    public string Speaker { get; set; } = "";
    public string SpeakerId { get; set; } = "";
    public string? Position { get; set; }
    public bool Visible { get; set; }

    public CastMemberState Clone() => new()
    {
        Speaker = Speaker,
        SpeakerId = SpeakerId,
        Position = Position,
        Visible = Visible
    };
}

internal sealed class CastBranchFrame
{
    public Dictionary<string, CastMemberState> Before { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> AmbiguousBefore { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, CastMemberState>? Then { get; set; }
    public HashSet<string>? AmbiguousThen { get; set; }
    public bool HasElse { get; set; }
}

public sealed class MarkdownScenarioParser
{
    private readonly ConversionProfile _profile;
    private readonly CharacterCatalog _catalog;

    private readonly Regex _attr = new(
        @"([\wА-Яа-яЁё-]+)=""((?:\\.|[^""])*)""",
        RegexOptions.Compiled);

    private readonly Regex _tag;

    private readonly Regex _choice;

    private readonly Regex _speaker = new(
        @"^(?<label>[^:]{1,100}):\s*(?<body>.*)$",
        RegexOptions.Compiled);

    private JsonArray _current = new();

    private JsonObject? _menu;

    private JsonObject? _director;

    private readonly Stack<(JsonObject Node, JsonArray Active)> _conditions = new();
    private readonly Stack<CastBranchFrame> _castBranchFrames = new();
    private Dictionary<string, CastMemberState> _castState = new(StringComparer.Ordinal);
    private HashSet<string> _ambiguousCastSpeakers = new(StringComparer.Ordinal);

    private ParseResult _result = new();

    private string Tag(string semantic) =>
        _profile.Tags.GetValueOrDefault(semantic, semantic);

    public MarkdownScenarioParser(ConversionProfile profile, CharacterCatalog? catalog = null)
    {
        _profile = profile;
        _catalog = catalog ?? new CharacterCatalog();

        if (profile.Tags is null ||
            profile.Tags.Count == 0 ||
            profile.Tags.Any(x => string.IsNullOrWhiteSpace(x.Value)))
        {
            throw new InvalidDataException(
                "Профиль должен содержать непустой словарь Tags.");
        }

        if (profile.Tags.Values
            .Distinct(StringComparer.Ordinal)
            .Count() != profile.Tags.Count)
        {
            throw new InvalidDataException(
                "В профиле Tags два семантических ключа используют один и тот же тег.");
        }

        if (profile.ChoiceTypes is null || profile.ChoiceTypes.Length == 0)
        {
            throw new InvalidDataException(
                "Профиль должен содержать список ChoiceTypes.");
        }

        if (profile.EmotionKeys is null ||
            profile.AttributeMap is null ||
            profile.SpeakerIds is null ||
            profile.PlayerSpeakerLabels is null ||
            profile.SpeakerRules is null)
        {
            throw new InvalidDataException(
                "В профиле отсутствует одно из обязательных полей.");
        }

        _choice = new Regex(
            @"^\s*-\s*\[(?<kind>[^\s\]]+)\s+(?<attrs>[^\]]*)\]\s*(?<label>.*)$",
            RegexOptions.Compiled);

        string tagNames = string.Join(
            "|",
            profile.Tags.Values
                .Distinct()
                .OrderByDescending(x => x.Length)
                .Select(Regex.Escape));

        _tag = new Regex(
            @"\[(?<tag>" + tagNames +
            @")(?::(?<payload>[^\]]*))?\]",
            RegexOptions.Compiled);
    }

    public ParseResult Parse(string markdown)
    {
        var result = new ParseResult();

        _result = result;
        _current = result.Nodes;

        _menu = null;
        _director = null;
        _conditions.Clear();
        _castBranchFrames.Clear();
        _castState = new Dictionary<string, CastMemberState>(StringComparer.Ordinal);
        _ambiguousCastSpeakers = new HashSet<string>(StringComparer.Ordinal);
        _castInitialized = false;

        var lines = markdown
            .TrimStart('\uFEFF')
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n');

        bool contentStarted =
            string.IsNullOrWhiteSpace(_profile.ContentStartHeading);

        bool contentStartFound = contentStarted;

        for (int i = 0; i < lines.Length; i++)
        {
            int lineNo = i + 1;

            string line = lines[i];
            string s = line.Trim();

            if (!contentStarted)
            {
                if (string.Equals(
                    s,
                    _profile.ContentStartHeading.Trim(),
                    StringComparison.Ordinal))
                {
                    contentStarted = true;
                    contentStartFound = true;

                    var startHeading = Regex.Match(
                        line,
                        @"^(#{1,6})\s+(.+?)\s*$");

                    if (startHeading.Success)
                    {
                        var headingNode = new JsonObject
                        {
                            ["type"] = "heading",
                            ["level"] = startHeading.Groups[1].Length,
                            ["text"] = startHeading.Groups[2].Value,
                            ["markdown"] = line,
                            ["source_line"] = lineNo
                        };

                        _result.Headings.Add(headingNode);
                        Add(headingNode);
                    }
                }

                continue;
            }

            if (!string.IsNullOrWhiteSpace(_profile.ContentEndHeading) &&
                string.Equals(
                    s,
                    _profile.ContentEndHeading.Trim(),
                    StringComparison.Ordinal))
            {
                break;
            }

            if (_menu is not null)
            {
                if (s == $"[{Tag("menu_close")}]")
                {
                    _menu = null;
                    SetCurrent();
                    continue;
                }

                if (s.StartsWith($"[{Tag("if_open")}:") && s.EndsWith(']'))
                {
                    OpenCondition(
                        s[(Tag("if_open").Length + 2)..^1].Trim(),
                        lineNo);

                    continue;
                }

                if (s == $"[{Tag("else")}]")
                {
                    SwitchElse(lineNo);
                    continue;
                }

                if (s == $"[{Tag("if_close")}]")
                {
                    CloseCondition(lineNo);
                    continue;
                }

                var choiceMatch = _choice.Match(line);

                if (choiceMatch.Success)
                {
                    var attributes = ParseAttributes(
                        choiceMatch.Groups["attrs"].Value);

                    string idKey =
                        _profile.AttributeMap.GetValueOrDefault("id", "id");

                    string targetKey =
                        _profile.AttributeMap.GetValueOrDefault("target", "цель");

                    var choice = new JsonObject
                    {
                        ["type"] = "choice",
                        ["choice_type"] = choiceMatch.Groups["kind"].Value,
                        ["id"] = Get(attributes, idKey),
                        ["target"] = Get(attributes, targetKey),
                        ["label"] = choiceMatch.Groups["label"].Value.Trim(),
                        ["repeat"] = Get(
                            attributes,
                            _profile.AttributeMap.GetValueOrDefault("repeat", "повтор")),
                        ["strategy"] = Get(
                            attributes,
                            _profile.AttributeMap.GetValueOrDefault("strategy", "стратегия")),
                        ["source_line"] = lineNo
                    };

                    if (!_profile.ChoiceTypes.Contains(
                        choiceMatch.Groups["kind"].Value,
                        StringComparer.Ordinal))
                    {
                        AddIssue(
                            "ERROR",
                            "UNKNOWN_CHOICE_TYPE",
                            $"Тип выбора '{choiceMatch.Groups["kind"].Value}' отсутствует в профиле.",
                            lineNo);
                    }

                    if (choice["id"] is null || choice["target"] is null)
                    {
                        AddIssue(
                            "ERROR",
                            "CHOICE_MISSING_ATTR",
                            "У варианта отсутствует ID или цель.",
                            lineNo);
                    }

                    Add(choice);
                }
                else if (s.Length > 0)
                {
                    AddIssue(
                        "ERROR",
                        "UNEXPECTED_MENU_CONTENT",
                        "Внутри меню ожидался вариант, условие или закрывающий тег.",
                        lineNo);
                }

                continue;
            }

            if (_director is not null)
            {
                if (s == $"[{Tag("director_close")}]")
                {
                    _director = null;
                    SetCurrent();
                }
                else
                {
                    ((JsonArray)_director["content"]!).Add(
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = line,
                            ["source_line"] = lineNo
                        });
                }

                continue;
            }

            if (TryParseCastBlock(lines, ref i, lineNo, s))
            {
                continue;
            }

            if (s == $"[/{Tag("cast")}]")
            {
                AddIssue("ERROR", "CAST_CLOSE_WITHOUT_OPEN", "Закрывающий тег [/КАСТ] без открывающего блока.", lineNo);
                continue;
            }

            if (s.StartsWith($"[{Tag("menu_open")} ") && s.EndsWith(']'))
            {
                var attributes = ParseAttributes(
                    s[(Tag("menu_open").Length + 2)..^1]);

                string idKey =
                    _profile.AttributeMap.GetValueOrDefault("id", "id");

                var menu = new JsonObject
                {
                    ["type"] = "menu",
                    ["id"] = Get(attributes, idKey),
                    ["menu_type"] = Get(
                        attributes,
                        _profile.AttributeMap.GetValueOrDefault("type", "тип")) ?? "выбор",
                    ["parent"] = Get(
                        attributes,
                        _profile.AttributeMap.GetValueOrDefault("parent", "родитель")),
                    ["name"] = Get(
                        attributes,
                        _profile.AttributeMap.GetValueOrDefault("name", "название")),
                    ["choices"] = new JsonArray(),
                    ["source_line"] = lineNo
                };

                if (menu["id"] is null)
                {
                    AddIssue(
                        "ERROR",
                        "MENU_MISSING_ID",
                        "У меню отсутствует ID.",
                        lineNo);
                }

                _result.Menus.Add(menu);
                Add(menu);

                _menu = menu;
                _current = (JsonArray)menu["choices"]!;

                continue;
            }

            if (s == $"[{Tag("director_open")}]")
            {
                _director = new JsonObject
                {
                    ["type"] = "director_note",
                    ["content"] = new JsonArray(),
                    ["source_line"] = lineNo
                };

                Add(_director);
                continue;
            }

            if (s.StartsWith($"[{Tag("if_open")}:") && s.EndsWith(']'))
            {
                OpenCondition(
                    s[(Tag("if_open").Length + 2)..^1].Trim(),
                    lineNo);

                continue;
            }

            if (s == $"[{Tag("else")}]")
            {
                SwitchElse(lineNo);
                continue;
            }

            if (s == $"[{Tag("if_close")}]")
            {
                CloseCondition(lineNo);
                continue;
            }

            var heading = Regex.Match(
                line,
                @"^(#{1,6})\s+(.+?)\s*$");

            if (heading.Success)
            {
                var headingNode = new JsonObject
                {
                    ["type"] = "heading",
                    ["level"] = heading.Groups[1].Length,
                    ["text"] = heading.Groups[2].Value,
                    ["markdown"] = line,
                    ["source_line"] = lineNo
                };

                _result.Headings.Add(headingNode);
                Add(headingNode);

                continue;
            }

            ParseLineWithTags(line, lineNo);
        }

        if (!contentStartFound)
        {
            AddIssue(
                "ERROR",
                "CONTENT_START_NOT_FOUND",
                $"Не найден заголовок начала сценария: {_profile.ContentStartHeading}");
        }

        if (_menu is not null)
        {
            AddIssue(
                "ERROR",
                "UNCLOSED_MENU",
                $"Меню {_menu["id"]} не закрыто.",
                (int?)_menu["source_line"]);
        }

        foreach (var condition in _conditions)
        {
            AddIssue(
                "ERROR",
                "UNCLOSED_IF",
                "Условие [ЕСЛИ] не закрыто.",
                (int?)condition.Node["source_line"]);
        }

        if (_director is not null)
        {
            AddIssue(
                "ERROR",
                "UNCLOSED_DIRECTOR",
                "Блок режиссуры не закрыт.",
                (int?)_director["source_line"]);
        }

        ValidateIds();

        return result;
    }

    private bool TryParseCastBlock(string[] lines, ref int index, int lineNo, string trimmedLine)
    {
        string castTag = Regex.Escape(Tag("cast"));
        var open = Regex.Match(trimmedLine, "^\\[" + castTag + @":\s*(?<action>установить|обновить)\]$", RegexOptions.IgnoreCase);
        if (!open.Success)
            return false;

        string action = open.Groups["action"].Value.Equals("установить", StringComparison.OrdinalIgnoreCase)
            ? "set"
            : "update";
        int openLine = lineNo;
        var rawMembers = new List<(string Text, int Line)>();
        bool closed = false;
        string closeTag = $"[/{Tag("cast")}]";

        for (int i = index + 1; i < lines.Length; i++)
        {
            string candidate = lines[i].Trim();
            if (candidate == closeTag)
            {
                index = i;
                closed = true;
                break;
            }

            if (Regex.IsMatch(candidate, "^\\[" + castTag + @":", RegexOptions.IgnoreCase))
            {
                AddIssue("ERROR", "CAST_NESTED_BLOCK", "Блоки [КАСТ] нельзя вкладывать друг в друга.", i + 1);
                continue;
            }

            if (candidate.Length > 0)
                rawMembers.Add((candidate, i + 1));
        }

        if (!closed)
        {
            AddIssue("ERROR", "CAST_UNCLOSED_BLOCK", "Блок [КАСТ] не закрыт тегом [/КАСТ].", openLine);
            index = lines.Length - 1;
        }

        int errorsBeforeBlock = _result.Issues.Count(x => x.Severity == "ERROR");
        var parsedMembers = new List<JsonObject>();
        var operations = new List<CastOperation>();
        foreach (var raw in rawMembers)
        {
            if (!TryParseCastMember(raw.Text, raw.Line, out var operation))
                continue;
            operations.Add(operation!);
        }

        ApplyCastBlock(action, operations, openLine, parsedMembers, errorsBeforeBlock);

        var node = new JsonObject
        {
            ["type"] = action == "set" ? "cast" : "cast_update",
            ["action"] = action,
            ["members"] = new JsonArray(parsedMembers.Select(x => (JsonNode?)x).ToArray()),
            ["source_line"] = openLine,
            ["source_end_line"] = closed ? index + 1 : null
        };
        Add(node);
        return true;
    }

    private sealed class CastOperation
    {
        public string Speaker { get; init; } = "";
        public string SpeakerId { get; init; } = "";
        public string? Position { get; init; }
        public bool? Visible { get; init; }
        public string? Transition { get; init; }
        public string? Emotion { get; init; }
        public string? PortraitResourceId { get; init; }
        public string PortraitPrefix { get; init; } = "PORTRAIT";
        public int Line { get; init; }
    }

    private bool TryParseCastMember(string line, int lineNo, out CastOperation? operation)
    {
        operation = null;
        if (!line.StartsWith("-", StringComparison.Ordinal))
        {
            AddIssue("ERROR", "CAST_MEMBER_FORMAT", "Строка участника [КАСТ] должна начинаться с '-'.", lineNo);
            return false;
        }

        string body = line[1..].Trim();
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in SplitCastAttributes(body))
        {
            var match = Regex.Match(part.Trim(),
                "^(?<key>[\\wА-Яа-яЁё-]+)\\s*=\\s*(?:\"(?<quoted>(?:\\\\.|[^\"])*)\"|(?<bare>[^;]+))$");
            if (!match.Success)
            {
                AddIssue("ERROR", "CAST_ATTRIBUTE_FORMAT", $"Некорректный атрибут состава: '{part.Trim()}'. Ожидается key=value.", lineNo);
                return false;
            }

            string key = match.Groups["key"].Value.Trim();
            string value = match.Groups["quoted"].Success
                ? match.Groups["quoted"].Value.Replace("\\\"", "\"").Replace("\\\\", "\\")
                : match.Groups["bare"].Value.Trim();

            if (!attributes.TryAdd(key, value))
            {
                AddIssue("ERROR", "CAST_ATTRIBUTE_DUPLICATE", $"Атрибут '{key}' указан дважды.", lineNo);
                return false;
            }
        }

        string? speakerName = attributes.GetValueOrDefault("speaker");
        if (string.IsNullOrWhiteSpace(speakerName))
        {
            AddIssue("ERROR", "CAST_SPEAKER_REQUIRED", "У участника состава отсутствует speaker.", lineNo);
            return false;
        }

        var knownAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "speaker", "position", "visible", "transition", "emotion", "portrait_resource_id"
        };
        foreach (string key in attributes.Keys.Where(k => !knownAttributes.Contains(k)))
            AddIssue("ERROR", "CAST_ATTRIBUTE_UNKNOWN", $"Неизвестный атрибут состава '{key}'.", lineNo);

        if (!TryResolveCastSpeaker(speakerName, lineNo, out string canonicalName, out string speakerId, out bool voiceOnly, out string portraitPrefix))
            return false;

        if (voiceOnly)
        {
            AddIssue("ERROR", "CAST_VOICE_ONLY", $"Персонаж '{speakerName}' обозначен как голосовой и не может иметь портрет в составе.", lineNo);
            return false;
        }

        string? position = attributes.GetValueOrDefault("position");
        if (position is not null && !Regex.IsMatch(position, @"^[A-Za-z][A-Za-z0-9_-]*$"))
        {
            AddIssue("ERROR", "CAST_POSITION_FORMAT", $"Некорректный ключ позиции '{position}'. Используйте латиницу, цифры, '_' или '-'.", lineNo);
            return false;
        }

        bool? visible = null;
        if (attributes.TryGetValue("visible", out string? visibleText))
        {
            if (!bool.TryParse(visibleText, out bool parsedVisible))
            {
                AddIssue("ERROR", "CAST_VISIBLE_INVALID", $"visible должен быть true или false, получено '{visibleText}'.", lineNo);
                return false;
            }
            visible = parsedVisible;
        }

        string? emotion = attributes.GetValueOrDefault("emotion");
        if (emotion is not null && !_profile.EmotionKeys.Contains(emotion, StringComparer.Ordinal))
        {
            AddIssue("ERROR", "CAST_EMOTION_INVALID", $"Эмоция '{emotion}' отсутствует в каноническом словаре профиля.", lineNo);
            return false;
        }

        operation = new CastOperation
        {
            Speaker = canonicalName,
            SpeakerId = speakerId,
            Position = position,
            Visible = visible,
            Transition = attributes.GetValueOrDefault("transition"),
            Emotion = emotion,
            PortraitResourceId = attributes.GetValueOrDefault("portrait_resource_id"),
            PortraitPrefix = portraitPrefix,
            Line = lineNo
        };
        return true;
    }

    private static IEnumerable<string> SplitCastAttributes(string value)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        bool escaped = false;
        foreach (char ch in value)
        {
            if (escaped)
            {
                current.Append(ch);
                escaped = false;
                continue;
            }
            if (ch == '\\' && quoted)
            {
                current.Append(ch);
                escaped = true;
                continue;
            }
            if (ch == '"')
            {
                quoted = !quoted;
                current.Append(ch);
                continue;
            }
            if (ch == ';' && !quoted)
            {
                parts.Add(current.ToString());
                current.Clear();
                continue;
            }
            current.Append(ch);
        }
        parts.Add(current.ToString());
        return parts.Where(x => !string.IsNullOrWhiteSpace(x));
    }

    private bool TryResolveCastSpeaker(string rawName, int line, out string canonicalName, out string speakerId, out bool voiceOnly, out string portraitPrefix)
    {
        canonicalName = rawName.Trim();
        speakerId = "";
        voiceOnly = false;
        portraitPrefix = "PORTRAIT";

        CharacterEntry? character = _catalog.Resolve(rawName);
        if (character is not null)
        {
            canonicalName = character.CanonicalName;
            speakerId = character.CharacterId;
            voiceOnly = character.VoiceOnly;
            portraitPrefix = string.IsNullOrWhiteSpace(character.PortraitPrefix) ? "PORTRAIT" : character.PortraitPrefix;
            return true;
        }

        var pair = _profile.SpeakerIds.FirstOrDefault(x =>
            string.Equals(x.Key, rawName.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
        {
            canonicalName = pair.Key;
            speakerId = pair.Value;
            voiceOnly = canonicalName.StartsWith("ГОЛОС", StringComparison.OrdinalIgnoreCase) ||
                canonicalName.Contains("ГОЛОС", StringComparison.OrdinalIgnoreCase) ||
                canonicalName is "ТЕРМИНАЛ" or "ЭКРАН";
            return true;
        }

        string? playerLabel = _profile.PlayerSpeakerLabels.FirstOrDefault(x =>
            string.Equals(x, rawName.Trim(), StringComparison.OrdinalIgnoreCase));
        if (playerLabel is not null && _profile.SpeakerIds.TryGetValue(playerLabel, out string? playerId))
        {
            canonicalName = playerLabel;
            speakerId = playerId;
            return true;
        }

        AddIssue("ERROR", "CAST_UNKNOWN_SPEAKER", $"Персонаж '{rawName}' не найден в каталоге и SpeakerIds профиля. Добавьте его в каталог/профиль; конвертер не создаёт ID автоматически для состава.", line);
        return false;
    }

    private void ApplyCastBlock(string action, List<CastOperation> operations, int blockLine, List<JsonObject> outputMembers, int errorsBeforeBlock)
    {
        var candidate = action == "set"
            ? new Dictionary<string, CastMemberState>(StringComparer.Ordinal)
            : CloneCastState(_castState);
        var seenInBlock = new HashSet<string>(StringComparer.Ordinal);

        if (action == "update" && !_castInitialized)
        {
            AddIssue("ERROR", "CAST_UPDATE_BEFORE_SET", "[КАСТ: обновить] встречен до первого [КАСТ: установить].", blockLine);
            return;
        }

        foreach (var operation in operations)
        {
            if (!seenInBlock.Add(operation.SpeakerId))
            {
                AddIssue("ERROR", "CAST_MEMBER_DUPLICATE", $"Персонаж '{operation.Speaker}' указан в блоке несколько раз.", operation.Line);
                continue;
            }

            bool exists = candidate.TryGetValue(operation.SpeakerId, out var current);
            bool ambiguous = _ambiguousCastSpeakers.Contains(operation.SpeakerId);

            if (action == "set")
            {
                bool visible = operation.Visible ?? true;
                if (visible && string.IsNullOrWhiteSpace(operation.Position))
                {
                    AddIssue("ERROR", "CAST_POSITION_REQUIRED", $"Для видимого персонажа '{operation.Speaker}' в начальном составе обязательна position.", operation.Line);
                    continue;
                }
                candidate[operation.SpeakerId] = new CastMemberState
                {
                    Speaker = operation.Speaker,
                    SpeakerId = operation.SpeakerId,
                    Position = operation.Position,
                    Visible = visible
                };
            }
            else
            {
                if (!exists && !ambiguous && operation.Visible != true)
                {
                    AddIssue("ERROR", "CAST_UPDATE_UNKNOWN_MEMBER", $"Персонаж '{operation.Speaker}' ещё не добавлен в визуальный состав. Для первого появления укажите visible=true и position.", operation.Line);
                    continue;
                }

                if (!exists && ambiguous && operation.Visible != true)
                {
                    AddIssue("WARN", "CAST_BRANCH_STATE_AMBIGUOUS", $"Состояние '{operation.Speaker}' различается между ветками условия. Для однозначного изменения укажите visible=true и position либо задайте новый [КАСТ: установить].", operation.Line);
                    continue;
                }

                if (!exists && operation.Visible == true && string.IsNullOrWhiteSpace(operation.Position))
                {
                    AddIssue("ERROR", "CAST_POSITION_REQUIRED", $"Для первого появления '{operation.Speaker}' обязательна position.", operation.Line);
                    continue;
                }

                if (exists && operation.Visible == true && !current!.Visible &&
                    string.IsNullOrWhiteSpace(operation.Position) && string.IsNullOrWhiteSpace(current.Position))
                {
                    AddIssue("ERROR", "CAST_POSITION_REQUIRED", $"Для возвращения '{operation.Speaker}' нет сохранённой позиции; укажите position.", operation.Line);
                    continue;
                }

                current ??= new CastMemberState { Speaker = operation.Speaker, SpeakerId = operation.SpeakerId, Visible = false };

                if (operation.Visible == true && current.Visible &&
                    (operation.Position is null || string.Equals(operation.Position, current.Position, StringComparison.Ordinal)))
                    AddIssue("WARN", "CAST_ALREADY_VISIBLE", $"Портрет '{operation.Speaker}' уже видим; повторное visible=true избыточно.", operation.Line);
                if (operation.Visible == false && !current.Visible)
                    AddIssue("WARN", "CAST_ALREADY_HIDDEN", $"Портрет '{operation.Speaker}' уже скрыт; повторное visible=false избыточно.", operation.Line);

                if (operation.Position is not null)
                {
                    if (!current.Visible && operation.Visible != true)
                        AddIssue("WARN", "CAST_MOVE_HIDDEN", $"Позиция скрытого персонажа '{operation.Speaker}' меняется без visible=true; портрет останется скрытым.", operation.Line);
                    current.Position = operation.Position;
                }

                if (operation.Visible.HasValue)
                    current.Visible = operation.Visible.Value;

                current.Speaker = operation.Speaker;
                current.SpeakerId = operation.SpeakerId;
                candidate[operation.SpeakerId] = current;
            }

            var member = new JsonObject
            {
                ["speaker"] = operation.Speaker,
                ["speaker_id"] = operation.SpeakerId
            };
            if (operation.Position is not null) member["position"] = operation.Position;
            if (operation.Visible.HasValue) member["visible"] = operation.Visible.Value;
            else if (action == "set") member["visible"] = true;
            if (operation.Transition is not null) member["transition"] = operation.Transition;
            member["portrait_prefix"] = operation.PortraitPrefix;
            if (operation.Emotion is not null)
            {
                member["emotion"] = operation.Emotion;
                member["portrait_resource_id"] = operation.PortraitResourceId ?? $"{operation.PortraitPrefix}_{operation.SpeakerId}_{operation.Emotion}";
            }
            else if (action == "set")
            {
                member["emotion"] = "neutral";
                member["portrait_resource_id"] = operation.PortraitResourceId ?? $"{operation.PortraitPrefix}_{operation.SpeakerId}_neutral";
            }
            else if (operation.PortraitResourceId is not null)
            {
                member["portrait_resource_id"] = operation.PortraitResourceId;
            }
            member["source_line"] = operation.Line;
            outputMembers.Add(member);
        }

        var collisions = candidate.Values
            .Where(x => x.Visible && !string.IsNullOrWhiteSpace(x.Position))
            .GroupBy(x => x.Position!, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();
        foreach (var collision in collisions)
            AddIssue("ERROR", "CAST_POSITION_COLLISION", $"Позиция '{collision.Key}' одновременно занята несколькими видимыми персонажами: {string.Join(", ", collision.Select(x => x.Speaker))}.", blockLine);

        int errorsAfter = _result.Issues.Count(x => x.Severity == "ERROR");
        if (errorsAfter == errorsBeforeBlock && collisions.Count == 0)
        {
            _castState = candidate;
            if (action == "set")
            {
                _ambiguousCastSpeakers.Clear();
                _castInitialized = true;
            }
            else
            {
                foreach (string resolvedSpeakerId in seenInBlock)
                    _ambiguousCastSpeakers.Remove(resolvedSpeakerId);
            }
        }
    }

    private bool _castInitialized;

    private static Dictionary<string, CastMemberState> CloneCastState(Dictionary<string, CastMemberState> source) =>
        source.ToDictionary(x => x.Key, x => x.Value.Clone(), StringComparer.Ordinal);

    private void MergeCastBranchStates(
        Dictionary<string, CastMemberState> left,
        HashSet<string> leftAmbiguous,
        Dictionary<string, CastMemberState> right,
        HashSet<string> rightAmbiguous,
        int line)
    {
        var merged = new Dictionary<string, CastMemberState>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(leftAmbiguous, StringComparer.Ordinal);
        ambiguous.UnionWith(rightAmbiguous);
        var allIds = left.Keys.Union(right.Keys, StringComparer.Ordinal).ToList();
        foreach (string id in allIds)
        {
            bool inLeft = left.TryGetValue(id, out var l);
            bool inRight = right.TryGetValue(id, out var r);
            if (inLeft && inRight && l!.Visible == r!.Visible &&
                string.Equals(l.Position, r.Position, StringComparison.Ordinal) &&
                string.Equals(l.Speaker, r.Speaker, StringComparison.Ordinal))
            {
                merged[id] = l.Clone();
            }
            else
            {
                ambiguous.Add(id);
                AddIssue("WARN", "CAST_BRANCH_STATE_DIVERGENCE", $"В разных ветках условия визуальное состояние персонажа '{(l?.Speaker ?? r?.Speaker ?? id)}' различается. Последующие команды должны явно задавать видимость и позицию.", line);
            }
        }
        _castState = merged;
        _ambiguousCastSpeakers = ambiguous;
    }

    private void ParseLineWithTags(string line, int lineNo)
    {
        var matches = _tag.Matches(line);

        if (matches.Count == 0)
        {
            ParseText(line, lineNo);
            return;
        }

        if (matches.Cast<Match>().Any(m =>
            (_profile.Tags.FirstOrDefault(
                kv => kv.Value == m.Groups["tag"].Value).Key ?? "") == "emotion"))
        {
            ParseText(line, lineNo);
            return;
        }

        int cursor = 0;

        foreach (Match match in matches)
        {
            string before = line[cursor..match.Index];

            if (!string.IsNullOrWhiteSpace(before))
            {
                ParseText(before, lineNo);
            }

            string rawTag = match.Groups["tag"].Value;
            string payload = match.Groups["payload"].Value.Trim();

            string tag = _profile.Tags
                .FirstOrDefault(kv => kv.Value == rawTag).Key ?? rawTag;

            var attributes = ParseAttributes(payload);

            switch (tag)
            {
                case "flag":
                    {
                        int eq = payload.IndexOf('=');

                        if (eq < 1)
                        {
                            AddIssue(
                                "ERROR",
                                "INVALID_FLAG",
                                $"Некорректный флаг: {payload}",
                                lineNo);
                        }
                        else
                        {
                            Add(new JsonObject
                            {
                                ["type"] = "flag_set",
                                ["name"] = payload[..eq].Trim(),
                                ["value"] = System.Text.Json.JsonSerializer.SerializeToNode(
                                    Scalar(payload[(eq + 1)..].Trim())),
                                ["source_line"] = lineNo
                            });
                        }

                        break;
                    }

                case "frame":
                    {
                        string idKey =
                            _profile.AttributeMap.GetValueOrDefault("id", "id");

                        if (Get(attributes, idKey) != "FR###")
                        {
                            if (Get(attributes, idKey) is null)
                            {
                                AddIssue(
                                    "ERROR",
                                    "FRAME_MISSING_ID",
                                    "У кадровой подсказки отсутствует ID.",
                                    lineNo);
                            }

                            var node = new JsonObject
                            {
                                ["type"] = "frame_cue",
                                ["id"] = Get(attributes, idKey),
                                ["description"] = Get(
                                    attributes,
                                    _profile.AttributeMap.GetValueOrDefault("description", "описание")),
                                ["source_line"] = lineNo
                            };

                            _result.Frames.Add(node.DeepClone());
                            Add(node);
                        }

                        break;
                    }

                case "sound":
                    {
                        string idKey =
                            _profile.AttributeMap.GetValueOrDefault("id", "id");

                        if (Get(attributes, idKey) != "SND###")
                        {
                            if (Get(attributes, idKey) is null)
                            {
                                AddIssue(
                                    "ERROR",
                                    "SOUND_MISSING_ID",
                                    "У звуковой подсказки отсутствует ID.",
                                    lineNo);
                            }

                            var node = new JsonObject
                            {
                                ["type"] = "sound_cue",
                                ["id"] = Get(attributes, idKey),
                                ["description"] = Get(
                                    attributes,
                                    _profile.AttributeMap.GetValueOrDefault("description", "описание")),
                                ["source_line"] = lineNo
                            };

                            string? soundId = node["id"]?.ToString();
                            var existingSound = _result.Sounds.OfType<JsonObject>().FirstOrDefault(x => x["id"]?.ToString() == soundId);
                            if (existingSound is null || existingSound["type"]?.ToString() == "sound_cue") _result.Sounds.Add(node.DeepClone());
                            Add(node);
                        }

                        break;
                    }

                case "audio":
                    {
                        string id = Get(attributes, "id") ?? "";
                        string action = (Get(attributes, "действие") ?? "play").Trim().ToLowerInvariant();
                        string channel = (Get(attributes, "канал") ?? "sfx").Trim().ToLowerInvariant();
                        string[] actions = ["play", "stop", "fade_in", "fade_out", "crossfade", "set_volume", "duck", "wait", "interrupt"];
                        string[] channels = ["music", "ambience", "sfx", "voice"];
                        if (!actions.Contains(action, StringComparer.Ordinal))
                            AddIssue("ERROR", "AUDIO_ACTION_INVALID", $"Неизвестное аудиодействие '{action}'.", lineNo);
                        if (!channels.Contains(channel, StringComparer.Ordinal))
                            AddIssue("ERROR", "AUDIO_CHANNEL_INVALID", $"Неизвестный аудиоканал '{channel}'.", lineNo);
                        if ((action is "play" or "fade_in" or "crossfade") && string.IsNullOrWhiteSpace(id))
                            AddIssue("ERROR", "AUDIO_RESOURCE_MISSING", $"Для действия {action} нужен id аудиоресурса.", lineNo);
                        double volume = 1.0;
                        if (Get(attributes, "громкость") is string volumeText &&
                            (!double.TryParse(volumeText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out volume) || volume < 0 || volume > 1))
                            AddIssue("ERROR", "AUDIO_VOLUME_INVALID", "Громкость должна быть числом от 0 до 1.", lineNo);
                        string? loopText = Get(attributes, "повтор");
                        bool loop = bool.TryParse(loopText, out bool loopValue) && loopValue;
                        if (loopText is not null && !bool.TryParse(loopText, out _))
                            AddIssue("ERROR", "AUDIO_BOOLEAN_INVALID", "Поле повтор должно быть true или false.", lineNo);
                        if (action == "set_volume" && Get(attributes, "громкость") is null)
                            AddIssue("ERROR", "AUDIO_REQUIRED_FIELD", "Для set_volume укажите громкость.", lineNo);
                        if (action == "duck" && (Get(attributes, "приглушение") is null || Get(attributes, "длительность_ms") is null))
                            AddIssue("ERROR", "AUDIO_REQUIRED_FIELD", "Для duck укажите приглушение и длительность_ms.", lineNo);
                        foreach (string boolField in new[] { "ожидать", "прерывать" })
                            if (Get(attributes, boolField) is string boolText && !bool.TryParse(boolText, out _))
                                AddIssue("ERROR", "AUDIO_BOOLEAN_INVALID", $"Поле {boolField} должно быть true или false.", lineNo);
                        string overlap = (Get(attributes, "поведение") ?? (channel == "sfx" ? "stack" : "replace")).ToLowerInvariant();
                        if (!new[] { "stack", "replace", "ignore", "queue" }.Contains(overlap, StringComparer.Ordinal))
                            AddIssue("ERROR", "AUDIO_OVERLAP_INVALID", $"Неизвестная политика наложения '{overlap}'.", lineNo);
                        if (loop && channel is not ("music" or "ambience"))
                            AddIssue("WARN", "AUDIO_LOOP_CHANNEL", "Зацикливание обычно предназначено для music или ambience.", lineNo);

                        var node = new JsonObject
                        {
                            ["type"] = "audio_command",
                            ["action"] = action,
                            ["resource_id"] = string.IsNullOrWhiteSpace(id) ? null : id,
                            ["channel"] = channel,
                            ["loop"] = loop,
                            ["volume"] = volume,
                            ["fade_in_ms"] = JsonValue.Create(ParseNonNegativeInt(Get(attributes, "fade_in_ms"), "fade_in_ms", lineNo)),
                            ["fade_out_ms"] = JsonValue.Create(ParseNonNegativeInt(Get(attributes, "fade_out_ms"), "fade_out_ms", lineNo)),
                            ["priority"] = JsonValue.Create(ParseNonNegativeInt(Get(attributes, "приоритет"), "приоритет", lineNo)),
                            ["overlap"] = overlap,
                            ["wait_until_complete"] = bool.TryParse(Get(attributes, "ожидать"), out bool waitValue) && waitValue,
                            ["interrupt"] = bool.TryParse(Get(attributes, "прерывать"), out bool interruptValue) && interruptValue,
                            ["duck_volume"] = JsonValue.Create(ParseOptionalDouble(Get(attributes, "приглушение"), "приглушение", lineNo)),
                            ["duration_ms"] = JsonValue.Create(ParseNonNegativeInt(Get(attributes, "длительность_ms"), "длительность_ms", lineNo)),
                            ["source_line"] = lineNo
                        };
                        _result.AudioEvents.Add(node.DeepClone());
                        if (!string.IsNullOrWhiteSpace(id))
                        {
                            var existing = _result.Sounds.OfType<JsonObject>().FirstOrDefault(x => x["id"]?.ToString() == id);
                            if (existing is null)
                            {
                                _result.Sounds.Add(new JsonObject
                                {
                                    ["type"] = "audio_resource",
                                    ["id"] = id,
                                    ["description"] = Get(attributes, "описание") ?? id,
                                    ["category"] = channel,
                                    ["source_line"] = lineNo
                                });
                            }
                            else if (string.IsNullOrWhiteSpace(existing["category"]?.ToString()))
                            {
                                existing["category"] = channel;
                            }
                            else if (!string.Equals(existing["category"]!.ToString(), channel, StringComparison.OrdinalIgnoreCase))
                            {
                                AddIssue("ERROR", "AUDIO_RESOURCE_CHANNEL_CONFLICT", $"Ресурс '{id}' используется в разных аудиоканалах.", lineNo);
                            }
                        }
                        Add(node);
                        break;
                    }

                case "gameplay":
                    {
                        string idKey =
                            _profile.AttributeMap.GetValueOrDefault("id", "id");

                        if (Get(attributes, idKey) != "GP###")
                        {
                            if (Get(attributes, idKey) is null)
                            {
                                AddIssue(
                                    "ERROR",
                                    "GAMEPLAY_MISSING_ID",
                                    "У игрового перехода отсутствует ID.",
                                    lineNo);
                            }

                            bool isReturn = payload
                                .Split(';')
                                .Any(part => string.Equals(
                                    part.Trim(),
                                    "возврат_к_новелле",
                                    StringComparison.OrdinalIgnoreCase));

                            var node = new JsonObject
                            {
                                ["type"] = "gameplay",
                                ["source_line"] = lineNo,
                                ["возврат_к_новелле"] = isReturn
                            };

                            foreach (var kv in attributes)
                            {
                                node[kv.Key] = kv.Value;
                            }

                            foreach (string semantic in new[]
                            {
                                "transfer_flags",
                                "accept_flags"
                            })
                            {
                                string key =
                                    _profile.AttributeMap.GetValueOrDefault(semantic, semantic);

                                if (node[key] is JsonValue value &&
                                    value.TryGetValue<string>(out var str))
                                {
                                    node[key] = new JsonArray(
                                        str.Split(',')
                                            .Select(x => (JsonNode?)JsonValue.Create(x.Trim()))
                                            .ToArray());
                                }
                            }

                            _result.Gameplay.Add(node.DeepClone());
                            Add(node);
                        }

                        break;
                    }

                case "transition":
                case "return":
                    {
                        string targetKey =
                            _profile.AttributeMap.GetValueOrDefault("target", "цель");

                        if (Get(attributes, targetKey) != "### Заголовок")
                        {
                            if (Get(attributes, targetKey) is null)
                            {
                                AddIssue(
                                    "ERROR",
                                    "TRANSITION_MISSING_TARGET",
                                    "У перехода/возврата отсутствует цель.",
                                    lineNo);
                            }

                            Add(new JsonObject
                            {
                                ["type"] = tag == "transition" ? "transition" : "return",
                                ["target"] = Get(attributes, targetKey),
                                ["source_line"] = lineNo
                            });
                        }

                        break;
                    }

                case "emotion":
                    {
                        AddIssue(
                            "ERROR",
                            "STANDALONE_EMOTION",
                            "Тег эмоции должен быть прикреплён к реплике.",
                            lineNo);

                        break;
                    }
            }

            cursor = match.Index + match.Length;
        }

        string tail = line[cursor..];

        if (!string.IsNullOrWhiteSpace(tail))
        {
            ParseText(tail, lineNo);
        }
    }

    private void ParseText(string text, int lineNo)
    {
        var emotionMatch = Regex.Match(
            text,
            @"\[" + Regex.Escape(Tag("emotion")) +
            @":\s*(?<key>[a-z_]+)\]");

        string visible = text;
        string emotion = "neutral";

        if (emotionMatch.Success)
        {
            emotion = emotionMatch.Groups["key"].Value;

            visible = text.Remove(
                emotionMatch.Index,
                emotionMatch.Length);

            _result.ExplicitEmotionCount++;
            _result.UsedEmotions.Add(emotion);

            if (!_profile.EmotionKeys.Contains(
                emotion,
                StringComparer.Ordinal))
            {
                AddIssue(
                    "ERROR",
                    "UNKNOWN_EMOTION",
                    $"Эмоция '{emotion}' отсутствует в профиле.",
                    lineNo);
            }
        }

        var speakerMatch = _speaker.Match(visible);

        if (speakerMatch.Success)
        {
            string rawLabel = speakerMatch.Groups["label"].Value.Trim();
            string label = rawLabel;
            string? explicitId = null;
            var explicitMatch = Regex.Match(label, @"\s+\{(?<id>CHAR_[A-Za-z0-9_-]+)\}$");
            if (explicitMatch.Success)
            {
                explicitId = explicitMatch.Groups["id"].Value;
                label = label[..explicitMatch.Index].Trim();
            }

            string baseName = Regex.Replace(label, @"\s*\([^)]*\)\s*$", "").Trim();
            bool player = _profile.SpeakerRules.Contains("player", StringComparer.Ordinal) &&
                _profile.PlayerSpeakerLabels.Contains(baseName, StringComparer.OrdinalIgnoreCase);
            bool uppercase = _profile.SpeakerRules.Contains("uppercase", StringComparer.Ordinal) &&
                baseName.Length > 0 && baseName == baseName.ToUpperInvariant() && baseName.Any(char.IsLetter);

            CharacterEntry? character = explicitId is null ? _catalog.Resolve(baseName) : _catalog.ResolveById(explicitId);
            bool catalogMatch = character is not null;
            if (player || uppercase || catalogMatch || explicitId is not null)
            {
                string speaker = character?.CanonicalName ?? baseName;
                _result.Speakers.Add(speaker);
                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(speaker)))[..10].ToLowerInvariant();
                string speakerId = explicitId ?? character?.CharacterId ?? _profile.SpeakerIds.GetValueOrDefault(
                    speaker, _profile.SpeakerIds.GetValueOrDefault(baseName, $"CHAR_{hash}"));
                bool voice = character?.VoiceOnly == true || speaker.StartsWith("ГОЛОС") ||
                    speaker.Contains("ГОЛОС") || speaker is "ТЕРМИНАЛ" or "ЭКРАН";

                if (!catalogMatch && !player)
                    AddIssue("WARN", "SPEAKER_NOT_IN_CATALOG", $"Говорящий '{baseName}' использует резервный/явный ID, но отсутствует в каталоге персонажей. Добавьте его туда, чтобы закрепить идентичность и настройки портрета.", lineNo);

                Add(new JsonObject
                {
                    ["type"] = "dialogue",
                    ["speaker"] = speaker,
                    ["speaker_id"] = speakerId,
                    ["speaker_label"] = label,
                    ["display_name"] = label,
                    ["emotion"] = emotion,
                    ["portrait_resource_id"] = voice ? null : $"{(string.IsNullOrWhiteSpace(character?.PortraitPrefix) ? "PORTRAIT" : character!.PortraitPrefix)}_{speakerId}_{emotion}",
                    ["text"] = speakerMatch.Groups["body"].Value,
                    ["source_line"] = lineNo
                });
                return;
            }
        }

        if (emotionMatch.Success)
        {
            AddIssue(
                "ERROR",
                "EMOTION_WITHOUT_SPEAKER",
                "Эмоциональный тег указан не в строке распознанного говорящего.",
                lineNo);
        }

        if (!string.IsNullOrWhiteSpace(visible))
        {
            Add(new JsonObject
            {
                ["type"] = "text",
                ["text"] = visible,
                ["source_line"] = lineNo
            });
        }
    }

    private void OpenCondition(string expr, int line)
    {
        var node = new JsonObject
        {
            ["type"] = "condition",
            ["condition"] = ParseCondition(expr, line),
            ["then"] = new JsonArray(),
            ["else"] = new JsonArray(),
            ["source_line"] = line
        };

        Add(node);

        _castBranchFrames.Push(new CastBranchFrame
        {
            Before = CloneCastState(_castState),
            AmbiguousBefore = new HashSet<string>(_ambiguousCastSpeakers, StringComparer.Ordinal)
        });

        _conditions.Push((node, (JsonArray)node["then"]!));

        _current = (JsonArray)node["then"]!;
    }

    private void SwitchElse(int line)
    {
        if (_conditions.Count == 0)
        {
            AddIssue(
                "ERROR",
                "ELSE_WITHOUT_IF",
                "[ИНАЧЕ] без [ЕСЛИ].",
                line);

            return;
        }

        var condition = _conditions.Pop();

        if (_castBranchFrames.Count > 0)
        {
            var castFrame = _castBranchFrames.Peek();
            if (castFrame.HasElse)
            {
                AddIssue("ERROR", "CAST_BRANCH_DUPLICATE_ELSE", "Условие содержит более одной ветки [ИНАЧЕ].", line);
            }
            else
            {
                castFrame.Then = CloneCastState(_castState);
                castFrame.AmbiguousThen = new HashSet<string>(_ambiguousCastSpeakers, StringComparer.Ordinal);
                castFrame.HasElse = true;
                _castState = CloneCastState(castFrame.Before);
                _ambiguousCastSpeakers = new HashSet<string>(castFrame.AmbiguousBefore, StringComparer.Ordinal);
            }
        }

        _conditions.Push((
            condition.Node,
            (JsonArray)condition.Node["else"]!));

        _current = (JsonArray)condition.Node["else"]!;
    }

    private void CloseCondition(int line)
    {
        if (_conditions.Count == 0)
        {
            AddIssue(
                "ERROR",
                "ENDIF_WITHOUT_IF",
                "[/ЕСЛИ] без [ЕСЛИ].",
                line);

            return;
        }

        _conditions.Pop();

        if (_castBranchFrames.Count > 0)
        {
            var castFrame = _castBranchFrames.Pop();
            var thenState = castFrame.HasElse && castFrame.Then is not null
                ? castFrame.Then
                : castFrame.Before;
            var thenAmbiguous = castFrame.HasElse && castFrame.AmbiguousThen is not null
                ? castFrame.AmbiguousThen
                : castFrame.AmbiguousBefore;
            MergeCastBranchStates(thenState, thenAmbiguous, _castState, _ambiguousCastSpeakers, line);
        }

        SetCurrent();
    }

    private JsonObject ParseCondition(string expr, int line)
    {
        var parts = Regex.Split(expr, @"\s+(AND|OR)\s+");

        var clauses = new JsonArray();

        for (int i = 0; i < parts.Length; i += 2)
        {
            var match = Regex.Match(
                parts[i].Trim(),
                @"^(?<flag>[A-Za-zА-Яа-яЁё_][\wА-Яа-яЁё]*)\s*(?<op>==|!=|>=|<=|=|>|<)\s*(?<value>.+)$");

            if (!match.Success)
            {
                AddIssue(
                    "ERROR",
                    "INVALID_CONDITION",
                    $"Не удалось разобрать условие: {parts[i]}",
                    line);

                clauses.Add(new JsonObject
                {
                    ["raw"] = parts[i]
                });
            }
            else
            {
                clauses.Add(new JsonObject
                {
                    ["flag"] = match.Groups["flag"].Value,
                    ["operator"] = match.Groups["op"].Value,
                    ["value"] = System.Text.Json.JsonSerializer.SerializeToNode(
                        Scalar(match.Groups["value"].Value.Trim())),
                    ["join_to_next"] = i + 1 < parts.Length
                        ? parts[i + 1]
                        : null
                });
            }
        }

        return new JsonObject
        {
            ["expression"] = expr,
            ["clauses"] = clauses
        };
    }

    private int? ParseNonNegativeInt(string? raw, string field, int line)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (int.TryParse(raw, out int value) && value >= 0) return value;
        AddIssue("ERROR", "AUDIO_NUMBER_INVALID", $"Поле {field} должно быть целым числом не меньше нуля.", line);
        return null;
    }

    private double? ParseOptionalDouble(string? raw, string field, int line)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value) && value >= 0 && value <= 1) return value;
        AddIssue("ERROR", "AUDIO_NUMBER_INVALID", $"Поле {field} должно быть числом от 0 до 1.", line);
        return null;
    }

    private Dictionary<string, string> ParseAttributes(string raw)
    {
        return _attr.Matches(raw)
            .ToDictionary(
                m => m.Groups[1].Value,
                m => m.Groups[2].Value
                    .Replace("\\\"", "\"")
                    .Replace("\\\\", "\\"),
                StringComparer.Ordinal);
    }

    private static string? Get(
        Dictionary<string, string> attributes,
        string key)
    {
        return attributes.TryGetValue(key, out var value)
            ? value
            : null;
    }

    private static object? Scalar(string value)
    {
        if (bool.TryParse(value, out var boolean))
            return boolean;

        if (long.TryParse(value, out var integer))
            return integer;

        if (double.TryParse(
            value,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var number))
        {
            return number;
        }

        return value;
    }

    private void Add(JsonNode node)
    {
        _current.Add(node);
    }

    private void SetCurrent()
    {
        if (_conditions.Count > 0)
        {
            _current = _conditions.Peek().Active;
        }
        else if (_menu is not null)
        {
            _current = (JsonArray)_menu["choices"]!;
        }
        else
        {
            _current = _result.Nodes;
        }
    }

    private void AddIssue(
        string severity,
        string code,
        string message,
        int? line = null)
    {
        _result.Issues.Add(
            new ParseIssue(severity, code, message, line));
    }

    private void ValidateIds()
    {
        CheckUnique(
            _result.Menus.Select(x => (x["id"]?.ToString(), (int?)x["source_line"])),
            "MENU_ID_DUPLICATE");

        CheckUnique(
            _result.Frames.Select(x => (x?["id"]?.ToString(), (int?)x?["source_line"])),
            "FRAME_ID_DUPLICATE");

        CheckUnique(
            _result.Sounds.Select(x => (x?["id"]?.ToString(), (int?)x?["source_line"])),
            "SOUND_ID_DUPLICATE");

        var gameplayEntries = _result.Gameplay
            .Where(x =>
                !bool.TryParse(
                    x?["возврат_к_новелле"]?.ToString(),
                    out bool isReturn)
                || !isReturn)
            .ToList();

        CheckUnique(
            gameplayEntries.Select(x =>
                (x?["id"]?.ToString(), (int?)x?["source_line"])),
            "GAMEPLAY_ID_DUPLICATE");

        var gameplayReturns = _result.Gameplay
            .Where(x =>
                bool.TryParse(
                    x?["возврат_к_новелле"]?.ToString(),
                    out bool isReturn)
                && isReturn)
            .ToList();

        var entryIds = gameplayEntries
            .Where(x => !string.IsNullOrWhiteSpace(x?["id"]?.ToString()))
            .GroupBy(x => x!["id"]!.ToString()!)
            .ToDictionary(g => g.Key, g => g.ToList());

        var returnIds = gameplayReturns
            .Where(x => !string.IsNullOrWhiteSpace(x?["id"]?.ToString()))
            .GroupBy(x => x!["id"]!.ToString()!)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var entry in gameplayEntries)
        {
            string? id = entry?["id"]?.ToString();
            int? line = (int?)entry?["source_line"];

            if (string.IsNullOrWhiteSpace(id))
                continue;

            int returnCount = returnIds.TryGetValue(id, out var returns)
                ? returns.Count
                : 0;

            if (returnCount == 0)
            {
                AddIssue(
                    "ERROR",
                    "GAMEPLAY_RETURN_MISSING",
                    $"Для игрового перехода {id} отсутствует тег возврата.",
                    line);
            }
            else if (returnCount > 1)
            {
                AddIssue(
                    "ERROR",
                    "GAMEPLAY_RETURN_DUPLICATE",
                    $"Для игрового перехода {id} найдено несколько тегов возврата.",
                    line);
            }
        }

        foreach (var gameplayReturn in gameplayReturns)
        {
            string? id = gameplayReturn?["id"]?.ToString();
            int? line = (int?)gameplayReturn?["source_line"];

            if (string.IsNullOrWhiteSpace(id))
                continue;

            if (!entryIds.ContainsKey(id))
            {
                AddIssue(
                    "ERROR",
                    "GAMEPLAY_ENTRY_MISSING",
                    $"Тег возврата {id} не имеет соответствующего входа.",
                    line);
            }
        }

        var choiceIds = new List<string>();

        foreach (var menu in _result.Menus)
        {
            CollectChoiceIds(
                (JsonArray)menu["choices"]!,
                choiceIds);
        }

        foreach (var group in choiceIds
            .GroupBy(x => x)
            .Where(g => g.Count() > 1))
        {
            AddIssue(
                "ERROR",
                "CHOICE_ID_DUPLICATE",
                $"Повторяется ID варианта: {group.Key}");
        }

        var validTargets = new HashSet<string>(StringComparer.Ordinal);

        foreach (var heading in _result.Headings)
        {
            string text = heading["text"]?.ToString() ?? "";
            int level = (int?)heading["level"] ?? 1;

            validTargets.Add(text);
            validTargets.Add(new string('#', level) + " " + text);
        }

        validTargets.UnionWith(
            _result.Menus.Select(m => m["id"]?.ToString() ?? ""));

        foreach (var menu in _result.Menus)
        {
            string? parent = menu["parent"]?.ToString();

            if (!string.IsNullOrWhiteSpace(parent) &&
                !_result.Menus.Any(x => x["id"]?.ToString() == parent))
            {
                AddIssue(
                    "ERROR",
                    "MISSING_MENU_PARENT",
                    $"Не найден родитель меню: {parent}",
                    (int?)menu["source_line"]);
            }

            ValidateTargets(
                (JsonArray)menu["choices"]!,
                validTargets);
        }

        ValidateTargets(_result.Nodes, validTargets);
    }

    private void ValidateTargets(
        JsonArray nodes,
        HashSet<string> validTargets)
    {
        foreach (var node in nodes)
        {
            if (node?["type"]?.ToString() == "choice")
            {
                string? target = node["target"]?.ToString();

                if (!string.IsNullOrWhiteSpace(target) &&
                    !validTargets.Contains(target))
                {
                    AddIssue(
                        "ERROR",
                        "MISSING_CHOICE_TARGET",
                        $"Цель варианта не найдена: {target}",
                        (int?)node["source_line"]);
                }
            }

            if (node?["type"]?.ToString() is "transition" or "return")
            {
                string? target = node["target"]?.ToString();

                if (!string.IsNullOrWhiteSpace(target) &&
                    target != "родительское_меню" &&
                    !validTargets.Contains(target))
                {
                    AddIssue(
                        "ERROR",
                        "MISSING_TRANSITION_TARGET",
                        $"Цель перехода/возврата не найдена: {target}",
                        (int?)node["source_line"]);
                }
            }

            if (node?["type"]?.ToString() == "condition")
            {
                ValidateTargets(
                    (JsonArray)node["then"]!,
                    validTargets);

                ValidateTargets(
                    (JsonArray)node["else"]!,
                    validTargets);
            }
        }
    }

    private void CheckUnique(
        IEnumerable<(string? Id, int? Line)> entries,
        string code)
    {
        foreach (var group in entries
            .Where(x => !string.IsNullOrWhiteSpace(x.Id))
            .GroupBy(x => x.Id!, StringComparer.Ordinal)
            .Where(g => g.Count() > 1))
        {
            int[] lines = group
                .Where(x => x.Line.HasValue)
                .Select(x => x.Line!.Value)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();

            string lineText = lines.Length > 0
                ? $" Строки: {string.Join(", ", lines)}."
                : "";

            AddIssue(
                "ERROR",
                code,
                $"Повторяется ID: {group.Key}.{lineText}",
                lines.Length > 0 ? lines[0] : null);
        }
    }

    private static void CollectChoiceIds(
        JsonArray array,
        List<string> ids)
    {
        foreach (var node in array)
        {
            if (node?["type"]?.ToString() == "choice" &&
                node["id"] is not null)
            {
                ids.Add(node["id"]!.ToString());
            }

            if (node?["type"]?.ToString() == "condition")
            {
                CollectChoiceIds(
                    (JsonArray)node["then"]!,
                    ids);

                CollectChoiceIds(
                    (JsonArray)node["else"]!,
                    ids);
            }
        }
    }
}


