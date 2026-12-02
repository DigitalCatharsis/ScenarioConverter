using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using ScenarioConverter.Models;
using ScenarioConverter.Services;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace ScenarioConverter;

public partial class MainWindow : Window
{
    public ObservableCollection<LogEntry> LogEntries { get; } = new();

    public ObservableCollection<ResourceEntry> ResourceEntries { get; } = new();

    public string[] StatusOptions { get; } =
    [
        "unassigned",
        "planned",
        "in_progress",
        "ready",
        "missing",
        "orphaned"
    ];

    private JsonObject? _registryDocument;
    private string _registryPath = "";

    private readonly SettingsService _settingsService = new();
    private readonly ConversionService _conversionService = new();

    private AppSettings _settings;

    private readonly string _profileDirectory = Path.Combine(
        AppContext.BaseDirectory,
        "Profiles");

    private readonly List<(ConversionProfile Profile, string Path)> _profiles = new();

    public MainWindow()
    {
        InitializeComponent();

        DataContext = this;

        _settings = _settingsService.Load();

        SourcePathBox.Text = _settings.LastSourcePath;
        OutputPathBox.Text = _settings.LastOutputDirectory;
        ProjectRootPathBox.Text = _settings.ProjectRootPath;

        GenerateJsonCheck.IsChecked = _settings.GenerateJson;
        GenerateRegistryCheck.IsChecked = _settings.GenerateRegistry;
        PreserveRegistryCheck.IsChecked = _settings.PreserveRegistryValues;
        StrictModeCheck.IsChecked = _settings.StrictMode;
        OpenOutputCheck.IsChecked = _settings.OpenOutputWhenDone;

        ProfilesFolderText.Text = _profileDirectory;

        LoadProfiles();

        if (!string.IsNullOrWhiteSpace(_settings.LastRegistryPath) &&
            File.Exists(_settings.LastRegistryPath))
        {
            LoadRegistry(_settings.LastRegistryPath);
        }

        if (!string.IsNullOrWhiteSpace(_settings.LastProfilePath))
        {
            int found = _profiles.FindIndex(x =>
                Path.GetFullPath(x.Path).Equals(
                    Path.GetFullPath(_settings.LastProfilePath),
                    StringComparison.OrdinalIgnoreCase));

            if (found >= 0)
                ProfileCombo.SelectedIndex = found;
        }

        if (ProfileCombo.SelectedIndex < 0 && ProfileCombo.Items.Count > 0)
            ProfileCombo.SelectedIndex = 0;

        Log("INFO", "Программа запущена.");
        Log("INFO", $"Настройки: {_settingsService.SettingsPath}");
        Log("INFO", $"Профили: {_profileDirectory}");
        Log("INFO", "Пути ресурсов хранятся относительно корневой папки проекта.");
    }

    // ---------------------------------------------------------
    // ПРОФИЛИ
    // ---------------------------------------------------------

    private void LoadProfiles()
    {
        try
        {
            Directory.CreateDirectory(_profileDirectory);

            string packagedProfiles = Path.Combine(
                AppContext.BaseDirectory,
                "Profiles");

            if (Directory.Exists(packagedProfiles))
            {
                foreach (string packaged in Directory.GetFiles(
                    packagedProfiles,
                    "*.json"))
                {
                    string destination = Path.Combine(
                        _profileDirectory,
                        Path.GetFileName(packaged));

                    if (!File.Exists(destination))
                        File.Copy(packaged, destination);
                }
            }

            _profiles.Clear();

            foreach (string path in Directory.GetFiles(
                _profileDirectory,
                "*.json").OrderBy(x => x))
            {
                try
                {
                    _profiles.Add((ConversionProfile.Load(path), path));
                }
                catch (Exception ex)
                {
                    Log(
                        "WARN",
                        $"Не удалось загрузить профиль {Path.GetFileName(path)}: {ex.Message}");
                }
            }

            ProfileCombo.ItemsSource = null;
            ProfileCombo.ItemsSource = _profiles
                .Select(x => x.Profile)
                .ToList();

            if (_profiles.Count == 0)
            {
                Log(
                    "WARN",
                    "Профили не найдены. Поместите JSON-профиль в папку Profiles.");
            }
        }
        catch (Exception ex)
        {
            Log("ERROR", $"Не удалось загрузить профили: {ex.Message}");
        }
    }

    private ConversionProfile? SelectedProfile =>
        ProfileCombo.SelectedIndex >= 0 &&
        ProfileCombo.SelectedIndex < _profiles.Count
            ? _profiles[ProfileCombo.SelectedIndex].Profile
            : null;

    private void ProfileCombo_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (ProfileCombo.SelectedIndex < 0 ||
            ProfileCombo.SelectedIndex >= _profiles.Count)
        {
            return;
        }

        var item = _profiles[ProfileCombo.SelectedIndex];

        ProfileDescription.Text = item.Profile.Description;
        ProfilePathLabel.Text = item.Path;

        SaveSettings();
    }

    private void OpenProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedIndex < 0)
            return;

        OpenPath(_profiles[ProfileCombo.SelectedIndex].Path);
    }

    private void OpenProfiles_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_profileDirectory);
        OpenPath(_profileDirectory);
    }

    private void ReloadProfiles_Click(object sender, RoutedEventArgs e)
    {
        int previousIndex = ProfileCombo.SelectedIndex;

        LoadProfiles();

        if (_profiles.Count > 0)
            ProfileCombo.SelectedIndex = Math.Clamp(previousIndex, 0, _profiles.Count - 1);
    }

    private void CopyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedIndex < 0)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Создать профиль на основе выбранного",
            InitialDirectory = _profileDirectory,
            Filter = "JSON (*.json)|*.json",
            FileName = "MyScenarioProfile.json"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            File.Copy(
                _profiles[ProfileCombo.SelectedIndex].Path,
                dialog.FileName,
                true);

            Log("SUCCESS", $"Создан профиль: {dialog.FileName}");

            LoadProfiles();
        }
        catch (Exception ex)
        {
            Log("ERROR", $"Не удалось скопировать профиль: {ex.Message}");
        }
    }

    // ---------------------------------------------------------
    // ВЫБОР ПУТЕЙ
    // ---------------------------------------------------------

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите сценарный Markdown",
            Filter =
                "Сценарные текстовые файлы (*.md;*.markdown;*.txt)|*.md;*.markdown;*.txt|Все файлы (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            SourcePathBox.Text = dialog.FileName;

            if (string.IsNullOrWhiteSpace(OutputPathBox.Text))
                OutputPathBox.Text = Path.GetDirectoryName(dialog.FileName)!;

            SaveSettings();
        }
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Выберите папку для результатов",
            UseDescriptionForTitle = true
        };

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            OutputPathBox.Text = dialog.SelectedPath;
            SaveSettings();
        }
    }

    private void BrowseProjectRoot_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Выберите корневую папку игрового проекта",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };

        if (!string.IsNullOrWhiteSpace(ProjectRootPathBox.Text) &&
            Directory.Exists(ProjectRootPathBox.Text))
        {
            dialog.SelectedPath = ProjectRootPathBox.Text;
        }

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            ProjectRootPathBox.Text = Path.GetFullPath(dialog.SelectedPath);

            SaveSettings();

            Log(
                "INFO",
                $"Корневая папка проекта: {ProjectRootPathBox.Text}");
            ValidateRegistryPathsForUi();
        }
    }

    // ---------------------------------------------------------
    // РЕЕСТР РЕСУРСОВ
    // ---------------------------------------------------------

    private void OpenRegistry_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Открыть реестр ресурсов",
            Filter = "JSON (*.json)|*.json|Все файлы (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
            LoadRegistry(dialog.FileName);
    }

    private void LoadRegistry(string path)
    {
        try
        {
            var root = JsonNode.Parse(
                File.ReadAllText(path, Encoding.UTF8)) as JsonObject
                ?? throw new InvalidDataException(
                    "Корень JSON-реестра должен быть объектом.");

            if (root["resources"] is not JsonArray resources)
            {
                throw new InvalidDataException(
                    "В JSON не найден массив resources.");
            }

            _registryDocument = root;
            _registryPath = Path.GetFullPath(path);

            ResourceEntries.Clear();

            foreach (var item in resources.OfType<JsonObject>())
            {
                ResourceEntries.Add(new ResourceEntry
                {
                    ResourceId = item["resource_id"]?.ToString() ?? "",
                    Type = item["type"]?.ToString() ?? "",
                    Label = item["label"]?.ToString() ?? "",
                    Path = item["path"]?.ToString() ?? "",
                    Status = item["status"]?.ToString() ?? "unassigned",
                    Notes = item["notes"]?.ToString() ?? ""
                });
            }

            RegistryStatusText.Text = $"Загружен: {_registryPath}";
            RegistryCountText.Text = $"Ресурсов: {ResourceEntries.Count}";

            Log(
                "SUCCESS",
                $"Реестр загружен: {ResourceEntries.Count} активных ресурсов.");

            SaveSettings();

            ValidateRegistryPathsForUi();
        }
        catch (Exception ex)
        {
            Log("ERROR", $"Не удалось открыть реестр: {ex}");
        }
    }

    private void SaveRegistry_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_registryDocument is null ||
                string.IsNullOrWhiteSpace(_registryPath))
            {
                throw new InvalidOperationException(
                    "Сначала откройте или сгенерируйте реестр.");
            }

            RegistryGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            RegistryGrid.CommitEdit(DataGridEditingUnit.Row, true);

            if (_registryDocument["resources"] is not JsonArray resources)
            {
                throw new InvalidDataException(
                    "В реестре отсутствует массив resources.");
            }

            string rootPath = NormalizePath(ProjectRootPathBox.Text);

            if (!string.IsNullOrWhiteSpace(rootPath) &&
                !Directory.Exists(rootPath))
            {
                throw new DirectoryNotFoundException(
                    $"Корневая папка проекта не существует: {rootPath}");
            }

            foreach (var entry in ResourceEntries)
            {
                var node = resources
                    .OfType<JsonObject>()
                    .FirstOrDefault(x =>
                        x["resource_id"]?.ToString() == entry.ResourceId);

                if (node is null)
                    continue;

                string resourcePath = NormalizeResourcePath(
                    entry.Path,
                    rootPath);

                entry.Path = resourcePath;

                node["path"] = resourcePath;
                node["status"] = entry.Status ?? "unassigned";
                node["notes"] = entry.Notes ?? "";
            }

            _registryDocument["path_mode"] = "project_relative";

            string temp = _registryPath + ".tmp";

            try
            {
                File.WriteAllText(
                    temp,
                    _registryDocument.ToJsonString(
                        new System.Text.Json.JsonSerializerOptions
                        {
                            WriteIndented = true,
                            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                        }),
                    new UTF8Encoding(false));

                File.Move(temp, _registryPath, true);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }

            RegistryStatusText.Text = $"Сохранено: {_registryPath}";

            Log("SUCCESS", $"Реестр сохранён: {_registryPath}");

            SaveSettings();

            ValidateRegistryPathsForUi();
        }
        catch (Exception ex)
        {
            Log("ERROR", $"Не удалось сохранить реестр: {ex}");
        }
    }

    // ---------------------------------------------------------
    // ПУТИ РЕСУРСОВ
    // ---------------------------------------------------------

    private static string NormalizeResourcePath(
        string rawPath,
        string rootPath)
    {
        string value = (rawPath ?? "")
            .Trim()
            .Trim('"')
            .Replace('\\', '/');

        if (string.IsNullOrWhiteSpace(value))
            return "";

        if (string.IsNullOrWhiteSpace(rootPath))
        {
            if (Path.IsPathRooted(value))
            {
                throw new InvalidOperationException(
                    $"Указан абсолютный путь '{value}', но корневая папка проекта не задана.");
            }

            return value;
        }

        string fullRoot = Path.GetFullPath(rootPath);

        string fullResourcePath;

        if (Path.IsPathRooted(value))
        {
            fullResourcePath = Path.GetFullPath(value);
        }
        else
        {
            fullResourcePath = Path.GetFullPath(
                Path.Combine(fullRoot, value));
        }

        string relative = Path.GetRelativePath(
            fullRoot,
            fullResourcePath);

        bool outsideRoot =
            Path.IsPathRooted(relative) ||
            relative == ".." ||
            relative.StartsWith(
                ".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal);

        if (outsideRoot)
        {
            throw new InvalidOperationException(
                $"Путь ресурса выходит за пределы корневой папки проекта: {value}");
        }

        return relative.Replace('\\', '/');
    }

    private void ValidateRegistryPaths()
    {
        if (ResourceEntries.Count == 0)
            return;

        string rootPath;

        try
        {
            rootPath = NormalizePath(ProjectRootPathBox.Text);
        }
        catch (Exception ex)
        {
            Log("WARN", $"Некорректная корневая папка: {ex.Message}");
            return;
        }

        if (string.IsNullOrWhiteSpace(rootPath))
        {
            Log(
                "WARN",
                "Корневая папка проекта не указана. Проверка файлов ресурсов пропущена.");

            return;
        }

        if (!Directory.Exists(rootPath))
        {
            Log(
                "WARN",
                $"Корневая папка проекта не найдена: {rootPath}");

            return;
        }

        int checkedCount = 0;
        int missingCount = 0;
        int emptyCount = 0;

        foreach (var entry in ResourceEntries)
        {
            if (string.IsNullOrWhiteSpace(entry.Path))
            {
                emptyCount++;
                continue;
            }

            checkedCount++;

            try
            {
                string relative = NormalizeResourcePath(
                    entry.Path,
                    rootPath);

                string fullPath = Path.GetFullPath(
                    Path.Combine(rootPath, relative));

                if (!File.Exists(fullPath))
                {
                    missingCount++;

                    Log(
                        "WARN",
                        $"Ресурс {entry.ResourceId}: файл не найден — {fullPath}");
                }
            }
            catch (Exception ex)
            {
                missingCount++;

                Log(
                    "WARN",
                    $"Ресурс {entry.ResourceId}: некорректный путь — {ex.Message}");
            }
        }

        if (missingCount == 0)
        {
            Log(
                "SUCCESS",
                $"Проверка путей завершена. Проверено файлов: {checkedCount}; без пути: {emptyCount}.");
        }
        else
        {
            Log(
                "WARN",
                $"Проверка путей завершена. Проверено: {checkedCount}; отсутствует или некорректно: {missingCount}; без пути: {emptyCount}.");
        }
    }

    // ---------------------------------------------------------
    // ЖУРНАЛ
    // ---------------------------------------------------------

    private void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string output = NormalizePath(OutputPathBox.Text);

            if (string.IsNullOrWhiteSpace(output))
            {
                Log("WARN", "Папка результата не указана.");
                return;
            }

            if (!Directory.Exists(output))
            {
                Log("WARN", $"Папка результата не существует: {output}");
                return;
            }

            OpenPath(output);
        }
        catch (Exception ex)
        {
            Log("ERROR", $"Не удалось открыть папку результата: {ex.Message}");
        }
    }

    private void CopySummary_Click(object sender, RoutedEventArgs e)
    {
        string summary =
            "ScenarioConverter — сводка проверки\n" +
            "-----------------------------------\n" +
            $"Узлы: {NodesStat.Text}\n" +
            $"Меню: {MenusStat.Text}\n" +
            $"Выборы: {ChoicesStat.Text}\n" +
            $"Кадры: {FramesStat.Text}\n" +
            $"Звуки: {SoundsStat.Text}\n" +
            $"Ошибки / предупреждения: {IssuesStat.Text}\n\n" +
            $"Статус: {StatusText.Text}";

        System.Windows.Clipboard.SetText(summary);

        Log("SUCCESS", "Сводка проверки скопирована в буфер обмена.");
    }

    private void CopyAllLog_Click(object sender, RoutedEventArgs e)
    {
        CopyLogEntries(LogEntries);
    }

    private void CopyErrorsLog_Click(object sender, RoutedEventArgs e)
    {
        var errors = LogEntries.Where(x => x.Level == "ERROR").ToList();

        if (errors.Count == 0)
        {
            Log("INFO", "В журнале нет ошибок для копирования.");
            return;
        }

        CopyLogEntries(errors);
    }

    private void CopySelectedLog_Click(object sender, RoutedEventArgs e)
    {
        var selected = LogList.SelectedItems
            .OfType<LogEntry>()
            .ToList();

        if (selected.Count == 0)
        {
            Log("INFO", "Сначала выделите записи журнала.");
            return;
        }

        CopyLogEntries(selected);
    }

    private void LogList_PreviewKeyDown(
        object sender,
        System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.C &&
            (System.Windows.Input.Keyboard.Modifiers &
             System.Windows.Input.ModifierKeys.Control) != 0)
        {
            CopySelectedLog_Click(sender, e);
            e.Handled = true;
        }
    }

    private void CopyLogEntries(IEnumerable<LogEntry> entries)
    {
        string text = string.Join(
            Environment.NewLine,
            entries.Select(x =>
                $"{x.Time:yyyy-MM-dd HH:mm:ss} [{x.Level}] {x.Message}"));

        if (string.IsNullOrWhiteSpace(text))
        {
            Log("INFO", "Нет записей для копирования.");
            return;
        }

        System.Windows.Clipboard.SetText(text);

        Log("SUCCESS", "Записи журнала скопированы в буфер обмена.");
    }

    private void ExportLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить журнал",
            Filter = "Текстовый файл (*.txt)|*.txt",
            FileName = "ScenarioConverter_Log.txt"
        };

        if (dialog.ShowDialog() != true)
            return;

        File.WriteAllLines(
            dialog.FileName,
            LogEntries.Select(x =>
                $"{x.Time:yyyy-MM-dd HH:mm:ss} [{x.Level}] {x.Message}"),
            new UTF8Encoding(true));

        Log("SUCCESS", $"Журнал экспортирован: {dialog.FileName}");
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        LogEntries.Clear();
    }

    // ---------------------------------------------------------
    // ПРОВЕРКА И КОНВЕРТАЦИЯ
    // ---------------------------------------------------------

    private async void Validate_Click(object sender, RoutedEventArgs e)
    {
        await RunConversionAsync(validateOnly: true);
    }

    private async void Convert_Click(object sender, RoutedEventArgs e)
    {
        await RunConversionAsync(validateOnly: false);
    }

    private async Task RunConversionAsync(bool validateOnly)
    {
        try
        {
            string source = NormalizePath(SourcePathBox.Text);
            string output = NormalizePath(OutputPathBox.Text);

            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            {
                throw new FileNotFoundException(
                    "Выберите существующий исходный файл.");
            }

            if (string.IsNullOrWhiteSpace(output))
            {
                throw new InvalidOperationException(
                    "Укажите папку результата.");
            }

            var profile = SelectedProfile;

            if (profile is null)
            {
                throw new InvalidOperationException(
                    "Выберите профиль разметки.");
            }

            if (!validateOnly &&
                GenerateJsonCheck.IsChecked != true &&
                GenerateRegistryCheck.IsChecked != true)
            {
                throw new InvalidOperationException(
                    "Выберите хотя бы один результат: JSON или реестр ресурсов.");
            }

            string projectRoot = NormalizePath(ProjectRootPathBox.Text);

            if (!string.IsNullOrWhiteSpace(projectRoot) &&
                !Directory.Exists(projectRoot))
            {
                throw new DirectoryNotFoundException(
                    $"Корневая папка проекта не существует: {projectRoot}");
            }

            SourcePathBox.Text = source;
            OutputPathBox.Text = output;
            ProjectRootPathBox.Text = projectRoot;

            SaveSettings();

            BusyBar.IsIndeterminate = true;

            Log(
                "INFO",
                validateOnly
                    ? "Начата проверка исходника…"
                    : "Начата конвертация…");

            // Считываем значения интерфейса в UI-потоке.
            bool generateJson = !validateOnly &&
                                GenerateJsonCheck.IsChecked == true;

            bool generateRegistry = !validateOnly &&
                                    GenerateRegistryCheck.IsChecked == true;

            bool preserveRegistry = PreserveRegistryCheck.IsChecked == true;
            bool strictMode = StrictModeCheck.IsChecked == true;

            // Конвертация выполняется в фоновом потоке.
            // Здесь больше нет обращений к WPF-контролам.
            var result = await Task.Run(() =>
                _conversionService.Convert(
                    source,
                    output,
                    profile,
                    generateJson,
                    generateRegistry,
                    preserveRegistry,
                    strictMode));

            UpdateStats(result);

            Log("INFO", $"Отчёт проверки: {result.ValidationPath}");

            foreach (var issue in result.Parsed.Issues)
            {
                Log(
                    issue.Severity == "ERROR" ? "ERROR" : "WARN",
                    $"{(issue.Line is null ? "" : $"Строка {issue.Line}: ")}{issue.Code} — {issue.Message}");
            }

            if (result.ErrorCount == 0)
            {
                Log(
                    "SUCCESS",
                    $"Проверка завершена. Ошибок: 0; предупреждений: {result.WarningCount}.");

                StatusText.Text =
                    $"Проверка пройдена. SHA-256 исходника: {result.SourceHash}";

                if (!validateOnly)
                {
                    if (result.JsonPath is not null)
                        Log("SUCCESS", $"JSON создан: {result.JsonPath}");

                    if (result.RegistryPath is not null)
                    {
                        Log(
                            "SUCCESS",
                            $"Реестр создан/обновлён: {result.RegistryPath}");

                        LoadRegistry(result.RegistryPath);
                    }

                    StatusText.Text = "Конвертация завершена успешно.";

                    if (OpenOutputCheck.IsChecked == true)
                        OpenPath(output);
                }
            }
            else
            {
                if (StrictModeCheck.IsChecked == true)
                {
                    Log(
                        "ERROR",
                        $"Проверка завершена с ошибками: {result.ErrorCount}. Строгий режим заблокировал создание основных файлов.");

                    StatusText.Text =
                        $"Ошибки: {result.ErrorCount}; основные файлы не созданы. Исправьте исходный Markdown.";
                }
                else
                {
                    Log(
                        "WARN",
                        $"Результаты созданы в нестрогом режиме, несмотря на {result.ErrorCount} ошибок. Использовать их до исправления нельзя.");

                    if (result.JsonPath is not null)
                        Log("WARN", $"JSON создан: {result.JsonPath}");

                    if (result.RegistryPath is not null)
                    {
                        Log("WARN", $"Реестр создан/обновлён: {result.RegistryPath}");

                        LoadRegistry(result.RegistryPath);
                    }

                    StatusText.Text =
                        $"Создан черновой результат с ошибками: {result.ErrorCount}.";
                }
            }
        }
        catch (Exception ex)
        {
            Log("ERROR", ex.ToString());
            StatusText.Text = "Операция завершилась ошибкой.";
        }
        finally
        {
            BusyBar.IsIndeterminate = false;
        }
    }

    // ---------------------------------------------------------
    // СТАТИСТИКА
    // ---------------------------------------------------------

    private void UpdateStats(ConversionOutcome result)
    {
        NodesStat.Text = CountAllNodes(result.Parsed.Nodes).ToString();
        MenusStat.Text = result.Parsed.Menus.Count.ToString();

        ChoicesStat.Text = result.Parsed.Menus
            .Sum(m => CountChoices(
                (JsonArray)m["choices"]!))
            .ToString();

        FramesStat.Text = result.Parsed.Frames.Count.ToString();
        SoundsStat.Text = result.Parsed.Sounds.Count.ToString();

        IssuesStat.Text =
            $"{result.ErrorCount} / {result.WarningCount}";
    }

    private static int CountAllNodes(JsonArray items)
    {
        int count = 0;

        foreach (var item in items)
        {
            count++;

            if (item?["type"]?.ToString() == "condition")
            {
                count += CountAllNodes((JsonArray)item["then"]!);
                count += CountAllNodes((JsonArray)item["else"]!);
            }

            if (item?["type"]?.ToString() == "menu")
            {
                count += CountAllNodes((JsonArray)item["choices"]!);
            }
        }

        return count;
    }

    private static int CountChoices(JsonArray items)
    {
        int count = 0;

        foreach (var item in items)
        {
            if (item?["type"]?.ToString() == "choice")
                count++;

            if (item?["type"]?.ToString() == "condition")
            {
                count += CountChoices((JsonArray)item["then"]!);
                count += CountChoices((JsonArray)item["else"]!);
            }
        }

        return count;
    }

    // ---------------------------------------------------------
    // НАСТРОЙКИ
    // ---------------------------------------------------------

    private void SaveSettings()
    {
        _settings.LastSourcePath = SourcePathBox.Text.Trim();
        _settings.LastOutputDirectory = OutputPathBox.Text.Trim();

        _settings.ProjectRootPath =
            ProjectRootPathBox.Text.Trim();

        _settings.LastProfilePath =
            ProfileCombo.SelectedIndex >= 0 &&
            ProfileCombo.SelectedIndex < _profiles.Count
                ? _profiles[ProfileCombo.SelectedIndex].Path
                : "";

        _settings.LastRegistryPath = _registryPath;

        _settings.GenerateJson = GenerateJsonCheck.IsChecked == true;
        _settings.GenerateRegistry = GenerateRegistryCheck.IsChecked == true;
        _settings.PreserveRegistryValues = PreserveRegistryCheck.IsChecked == true;
        _settings.StrictMode = StrictModeCheck.IsChecked == true;
        _settings.OpenOutputWhenDone = OpenOutputCheck.IsChecked == true;

        _settingsService.Save(_settings);
    }

    // ---------------------------------------------------------
    // ОБЩИЕ МЕТОДЫ
    // ---------------------------------------------------------

    private static string NormalizePath(string raw)
    {
        string value = (raw ?? "")
            .Trim()
            .Trim('"');

        value = Environment.ExpandEnvironmentVariables(value);

        return string.IsNullOrWhiteSpace(value)
            ? ""
            : Path.GetFullPath(value);
    }

    private void Log(string level, string message)
    {
        Dispatcher.Invoke(() =>
        {
            LogEntries.Add(new LogEntry
            {
                Level = level,
                Message = message
            });

            if (AutoScrollCheck.IsChecked == true &&
                LogList.Items.Count > 0)
            {
                LogList.ScrollIntoView(
                    LogList.Items[LogList.Items.Count - 1]);
            }
        });
    }

    private static void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ошибка открытия не должна завершать приложение.
        }
    }

    private void Window_Closing(
        object? sender,
        System.ComponentModel.CancelEventArgs e)
    {
        try
        {
            SaveSettings();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                            $"Не удалось сохранить настройки:\n{ex.Message}",
                "ScenarioConverter",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void Window_DragEnter(
        object sender,
        System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(
            System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
    }

    private void Window_Drop(
        object sender,
        System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(
            System.Windows.DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            SourcePathBox.Text = files[0];

            if (string.IsNullOrWhiteSpace(OutputPathBox.Text))
            {
                OutputPathBox.Text =
                    Path.GetDirectoryName(files[0])!;
            }

            SaveSettings();

            Log(
                "INFO",
                $"Файл добавлен перетаскиванием: {files[0]}");
        }
    }
}