using ScenarioConverter.Models;
using ScenarioConverter.Services;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace ScenarioConverter;

public partial class MainWindow : Window
{
    public ObservableCollection<LogEntry> LogEntries { get; } = new();
    public ObservableCollection<ResourceEntry> ResourceEntries { get; } = new();
    public string[] StatusOptions { get; } = ["unassigned", "planned", "in_progress", "ready", "missing", "orphaned"];
    private JsonObject? _registryDocument;
    private string _registryPath = "";
    private readonly SettingsService _settingsService = new();
    private readonly ConversionService _conversionService = new();
    private AppSettings _settings;
    private readonly string _profileDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScenarioConverter", "Profiles");
    private readonly List<(ConversionProfile Profile, string Path)> _profiles = new();
    private string _lastValidationSummary = "Сводка проверки ещё не сформирована.";

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        _settings = _settingsService.Load();
        SourcePathBox.Text = _settings.LastSourcePath;
        OutputPathBox.Text = _settings.LastOutputDirectory;
        GenerateJsonCheck.IsChecked = _settings.GenerateJson;
        GenerateRegistryCheck.IsChecked = _settings.GenerateRegistry;
        PreserveRegistryCheck.IsChecked = _settings.PreserveRegistryValues;
        StrictModeCheck.IsChecked = _settings.StrictMode;
        OpenOutputCheck.IsChecked = _settings.OpenOutputWhenDone;
        ProfilesFolderText.Text = _profileDirectory;
        LoadProfiles();
        if (!string.IsNullOrWhiteSpace(_settings.LastRegistryPath) && File.Exists(_settings.LastRegistryPath))
            LoadRegistry(_settings.LastRegistryPath);
        if (!string.IsNullOrWhiteSpace(_settings.LastProfilePath))
        {
            var found = _profiles.FindIndex(x => Path.GetFullPath(x.Path).Equals(Path.GetFullPath(_settings.LastProfilePath), StringComparison.OrdinalIgnoreCase));
            if (found >= 0) ProfileCombo.SelectedIndex = found;
        }
        if (ProfileCombo.SelectedIndex < 0 && ProfileCombo.Items.Count > 0) ProfileCombo.SelectedIndex = 0;
        Log("INFO", "Программа запущена.");
        Log("INFO", "Настройки сохраняются в LocalAppData; пути проекта не зашиты в приложение.");
    }

    private void LoadProfiles()
    {
        Directory.CreateDirectory(_profileDirectory);
        string packagedProfiles = Path.Combine(AppContext.BaseDirectory, "Profiles");
        if (Directory.Exists(packagedProfiles))
        {
            foreach (string packaged in Directory.GetFiles(packagedProfiles, "*.json"))
            {
                string destination = Path.Combine(_profileDirectory, Path.GetFileName(packaged));
                if (!File.Exists(destination)) File.Copy(packaged, destination);
            }
        }
        _profiles.Clear();
        foreach (string path in Directory.GetFiles(_profileDirectory, "*.json").OrderBy(x => x))
        {
            try { _profiles.Add((ConversionProfile.Load(path), path)); }
            catch (Exception ex) { Log("WARN", $"Не удалось загрузить профиль {Path.GetFileName(path)}: {ex.Message}"); }
        }
        ProfileCombo.ItemsSource = null;
        ProfileCombo.ItemsSource = _profiles.Select(x => x.Profile).ToList();
        if (_profiles.Count == 0) Log("WARN", "Профили не найдены. Поместите JSON-профиль в папку Profiles.");
    }

    private ConversionProfile? SelectedProfile => ProfileCombo.SelectedIndex >= 0 && ProfileCombo.SelectedIndex < _profiles.Count
        ? _profiles[ProfileCombo.SelectedIndex].Profile : null;

    private void ProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfileCombo.SelectedIndex < 0 || ProfileCombo.SelectedIndex >= _profiles.Count) return;
        var item = _profiles[ProfileCombo.SelectedIndex];
        ProfileDescription.Text = item.Profile.Description;
        ProfilePathLabel.Text = item.Path;
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "Выберите сценарный Markdown", Filter = "Сценарные текстовые файлы (*.md;*.markdown;*.txt)|*.md;*.markdown;*.txt|Все файлы (*.*)|*.*" };
        if (d.ShowDialog() == true) { SourcePathBox.Text = d.FileName; if (string.IsNullOrWhiteSpace(OutputPathBox.Text)) OutputPathBox.Text = Path.GetDirectoryName(d.FileName)!; }
    }
    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        using var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Выберите папку для результатов", UseDescriptionForTitle = true };
        if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) OutputPathBox.Text = d.SelectedPath;
    }
    private void OpenProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedIndex < 0) return;
        OpenPath(_profiles[ProfileCombo.SelectedIndex].Path);
    }
    private void OpenProfiles_Click(object sender, RoutedEventArgs e) => OpenPath(_profileDirectory);
    private void ReloadProfiles_Click(object sender, RoutedEventArgs e) { LoadProfiles(); if (ProfileCombo.Items.Count > 0) ProfileCombo.SelectedIndex = 0; }
    private void CopyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedIndex < 0) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Создать профиль на основе выбранного", InitialDirectory = _profileDirectory, Filter = "JSON (*.json)|*.json", FileName = "MyScenarioProfile.json" };
        if (dlg.ShowDialog() != true) return;
        File.Copy(_profiles[ProfileCombo.SelectedIndex].Path, dlg.FileName, true);
        Log("SUCCESS", $"Создан профиль: {dlg.FileName}");
        LoadProfiles();
    }
    private void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        string p = OutputPathBox.Text.Trim();
        if (Directory.Exists(p)) OpenPath(p); else Log("WARN", "Папка результата пока не существует.");
    }
    private void OpenRegistry_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "Открыть реестр ресурсов", Filter = "JSON (*.json)|*.json|Все файлы (*.*)|*.*" };
        if (d.ShowDialog() == true) LoadRegistry(d.FileName);
    }

    private void LoadRegistry(string path)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject
                ?? throw new InvalidDataException("Корень JSON-реестра должен быть объектом.");
            if (root["resources"] is not JsonArray resources)
                throw new InvalidDataException("В JSON не найден массив resources.");
            _registryDocument = root;
            _registryPath = path;
            ResourceEntries.Clear();
            foreach (var item in resources.OfType<JsonObject>())
                ResourceEntries.Add(new ResourceEntry
                {
                    ResourceId = item["resource_id"]?.ToString() ?? "",
                    Type = item["type"]?.ToString() ?? "",
                    Label = item["label"]?.ToString() ?? "",
                    Path = item["path"]?.ToString() ?? "",
                    Status = item["status"]?.ToString() ?? "unassigned",
                    Notes = item["notes"]?.ToString() ?? ""
                });
            RegistryStatusText.Text = $"Загружен: {path}";
            RegistryCountText.Text = $"Ресурсов: {ResourceEntries.Count}";
            Log("SUCCESS", $"Реестр загружен: {ResourceEntries.Count} активных ресурсов.");
            SaveSettings();
        }
        catch (Exception ex) { Log("ERROR", $"Не удалось открыть реестр: {ex}"); }
    }

    private void SaveRegistry_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_registryDocument is null || string.IsNullOrWhiteSpace(_registryPath))
                throw new InvalidOperationException("Сначала откройте или сгенерируйте реестр.");
            RegistryGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            RegistryGrid.CommitEdit(DataGridEditingUnit.Row, true);
            if (_registryDocument["resources"] is not JsonArray resources)
                throw new InvalidDataException("В реестре отсутствует массив resources.");
            foreach (var entry in ResourceEntries)
            {
                var node = resources.OfType<JsonObject>().FirstOrDefault(x => x["resource_id"]?.ToString() == entry.ResourceId);
                if (node is null) continue;
                node["path"] = entry.Path ?? "";
                node["status"] = entry.Status ?? "unassigned";
                node["notes"] = entry.Notes ?? "";
            }
            string temp = _registryPath + ".tmp";
            File.WriteAllText(temp, _registryDocument.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, _registryPath, true);
            RegistryStatusText.Text = $"Сохранено: {_registryPath}";
            Log("SUCCESS", $"Реестр сохранён: {_registryPath}");
            SaveSettings();
        }
        catch (Exception ex) { Log("ERROR", $"Не удалось сохранить реестр: {ex}"); }
    }

    private void ExportLog_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.SaveFileDialog { Title = "Сохранить журнал", Filter = "Текстовый файл (*.txt)|*.txt", FileName = "ScenarioConverter_Log.txt" };
        if (d.ShowDialog() != true) return;
        File.WriteAllLines(d.FileName, LogEntries.Select(x => $"{x.Time:yyyy-MM-dd HH:mm:ss} [{x.Level}] {x.Message}"), new UTF8Encoding(true));
        Log("SUCCESS", $"Журнал экспортирован: {d.FileName}");
    }

    private static string FormatLogEntry(LogEntry entry) =>
        $"{entry.Time:yyyy-MM-dd HH:mm:ss} [{entry.Level}] {entry.Message}";

    private void CopySelectedLog_Click(object sender, RoutedEventArgs e)
    {
        var selected = LogList.SelectedItems.Cast<LogEntry>().ToList();
        if (selected.Count == 0)
        {
            Log("WARN", "В журнале нет выбранных записей для копирования.");
            return;
        }

        System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, selected.Select(FormatLogEntry)));
        Log("SUCCESS", $"Скопировано записей: {selected.Count}.");
    }

    private void CopyErrorsLog_Click(object sender, RoutedEventArgs e)
    {
        var entries = LogEntries.Where(x => x.Level == "ERROR").ToList();
        if (entries.Count == 0)
        {
            Log("INFO", "В журнале нет ошибок для копирования.");
            return;
        }

        System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, entries.Select(FormatLogEntry)));
        Log("SUCCESS", $"Скопировано ошибок: {entries.Count}.");
    }

    private void CopyAllLog_Click(object sender, RoutedEventArgs e)
    {
        if (LogEntries.Count == 0) return;
        System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, LogEntries.Select(FormatLogEntry)));
        Log("SUCCESS", $"Скопировано записей журнала: {LogEntries.Count}.");
    }

    private void CopySummary_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(_lastValidationSummary);
        Log("SUCCESS", "Сводка проверки скопирована в буфер обмена.");
    }

    private void LogList_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.C &&
            (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == System.Windows.Input.ModifierKeys.Control)
        {
            CopySelectedLog_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e) => LogEntries.Clear();

    private async void Validate_Click(object sender, RoutedEventArgs e) => await RunConversionAsync(validateOnly: true);
    private async void Convert_Click(object sender, RoutedEventArgs e) => await RunConversionAsync(validateOnly: false);


    private async Task RunConversionAsync(bool validateOnly)
    {
        try
        {
            // Все обращения к элементам WPF выполняются здесь,
            // в основном UI-потоке.
            string source = NormalizePath(SourcePathBox.Text);
            string output = NormalizePath(OutputPathBox.Text);

            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                throw new FileNotFoundException("Выберите существующий исходный файл.");

            if (string.IsNullOrWhiteSpace(output))
                throw new InvalidOperationException("Укажите папку результата.");

            var profile = SelectedProfile;

            if (profile is null)
                throw new InvalidOperationException("Выберите профиль разметки.");

            bool generateJson = !validateOnly && GenerateJsonCheck.IsChecked == true;
            bool generateRegistry = !validateOnly && GenerateRegistryCheck.IsChecked == true;
            bool preserveRegistry = PreserveRegistryCheck.IsChecked == true;
            bool strictMode = StrictModeCheck.IsChecked == true;
            bool openOutput = OpenOutputCheck.IsChecked == true;

            if (!validateOnly && !generateJson && !generateRegistry)
                throw new InvalidOperationException(
                    "Выберите хотя бы один результат: JSON или реестр ресурсов.");

            SourcePathBox.Text = source;
            OutputPathBox.Text = output;

            SaveSettings();

            BusyBar.IsIndeterminate = true;

            Log("INFO", validateOnly
                ? "Начата проверка исходника…"
                : "Начата конвертация…");

            // Фоновый поток получает только обычные данные,
            // не обращаясь к WPF-контролам.
            var result = await Task.Run(() =>
                _conversionService.Convert(
                    source,
                    output,
                    profile,
                    generateJson,
                    generateRegistry,
                    preserveRegistry,
                    strictMode
                )
            );

            UpdateStats(result);

            Log("INFO", $"Отчёт проверки: {result.ValidationPath}");

            foreach (var issue in result.Parsed.Issues)
            {
                Log(
                    issue.Severity == "ERROR" ? "ERROR" : "WARN",
                    $"{(issue.Line is null ? "" : $"Строка {issue.Line}: ")}" +
                    $"{issue.Code} — {issue.Message}"
                );
            }

            _lastValidationSummary = BuildValidationSummary(result, source, validateOnly);

            if (result.ErrorCount == 0)
            {
                Log("SUCCESS",
                    $"Проверка завершена. Ошибок: 0; предупреждений: {result.WarningCount}.");

                StatusText.Text =
                    $"Проверка пройдена. SHA-256 исходника: {result.SourceHash}";

                if (!validateOnly)
                {
                    if (result.JsonPath is not null)
                        Log("SUCCESS", $"JSON создан: {result.JsonPath}");

                    if (result.RegistryPath is not null)
                    {
                        Log("SUCCESS",
                            $"Реестр создан/обновлён: {result.RegistryPath}");

                        LoadRegistry(result.RegistryPath);
                    }

                    StatusText.Text = "Конвертация завершена успешно.";

                    if (openOutput)
                        OpenPath(output);
                }
            }
            else
            {
                if (strictMode)
                {
                    Log("ERROR",
                        $"Проверка завершена с ошибками: {result.ErrorCount}. " +
                        "Строгий режим заблокировал создание основных файлов.");

                    StatusText.Text =
                        $"Ошибки: {result.ErrorCount}; основные файлы не созданы. " +
                        "Исправьте исходный Markdown.";
                }
                else
                {
                    Log("WARN",
                        $"Результаты созданы в нестрогом режиме, несмотря на " +
                        $"{result.ErrorCount} ошибок. Использовать их до исправления нельзя.");

                    if (result.JsonPath is not null)
                        Log("WARN", $"JSON создан: {result.JsonPath}");

                    if (result.RegistryPath is not null)
                        Log("WARN", $"Реестр создан/обновлён: {result.RegistryPath}");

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


    private static string BuildValidationSummary(
        ConversionOutcome result,
        string source,
        bool validateOnly)
    {
        var lines = new List<string>
        {
            "SCENARIO CONVERTER — ОТЧЁТ ПРОВЕРКИ",
            $"Дата: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            $"Режим: {(validateOnly ? "проверка" : "конвертация")}",
            $"Исходный файл: {source}",
            $"SHA-256: {result.SourceHash}",
            "",
            $"Узлы: {CountAllNodes(result.Parsed.Nodes)}",
            $"Меню: {result.Parsed.Menus.Count}",
            $"Выборы: {result.Parsed.Menus.Sum(m => CountChoices((JsonArray)m["choices"]!))}",
            $"Кадры: {result.Parsed.Frames.Count}",
            $"Звуки: {result.Parsed.Sounds.Count}",
            $"Игровые переходы: {result.Parsed.Gameplay.Count}",
            $"Ошибки: {result.ErrorCount}",
            $"Предупреждения: {result.WarningCount}",
            $"Отчёт JSON: {result.ValidationPath}"
        };

        if (result.Parsed.Issues.Count > 0)
        {
            lines.Add("");
            lines.Add("ДИАГНОСТИКА:");
            lines.AddRange(result.Parsed.Issues.Select(issue =>
                $"{issue.Severity} | {(issue.Line is null ? "" : $"Строка {issue.Line} | ")}{issue.Code} — {issue.Message}"));
        }
        else
        {
            lines.Add("");
            lines.Add("Ошибок и предупреждений нет.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string NormalizePath(string raw)
    {
        string value = (raw ?? "").Trim().Trim('"');
        value = Environment.ExpandEnvironmentVariables(value);
        return string.IsNullOrWhiteSpace(value) ? "" : Path.GetFullPath(value);
    }

    private void UpdateStats(ConversionOutcome r)
    {
        NodesStat.Text = CountAllNodes(r.Parsed.Nodes).ToString();
        MenusStat.Text = r.Parsed.Menus.Count.ToString();
        ChoicesStat.Text = r.Parsed.Menus.Sum(m => CountChoices((System.Text.Json.Nodes.JsonArray)m["choices"]!)).ToString();
        FramesStat.Text = r.Parsed.Frames.Count.ToString();
        SoundsStat.Text = r.Parsed.Sounds.Count.ToString();
        IssuesStat.Text = $"{r.ErrorCount} / {r.WarningCount}";
    }
    private static int CountAllNodes(System.Text.Json.Nodes.JsonArray items)
    {
        int n = 0;
        foreach (var x in items)
        {
            n++;
            if (x?["type"]?.ToString() == "condition")
            {
                n += CountAllNodes((System.Text.Json.Nodes.JsonArray)x["then"]!);
                n += CountAllNodes((System.Text.Json.Nodes.JsonArray)x["else"]!);
            }
            if (x?["type"]?.ToString() == "menu")
                n += CountAllNodes((System.Text.Json.Nodes.JsonArray)x["choices"]!);
        }
        return n;
    }

    private static int CountChoices(System.Text.Json.Nodes.JsonArray items)
    {
        int n = 0;
        foreach (var x in items)
        {
            if (x?["type"]?.ToString() == "choice") n++;
            if (x?["type"]?.ToString() == "condition")
            {
                n += CountChoices((System.Text.Json.Nodes.JsonArray)x["then"]!);
                n += CountChoices((System.Text.Json.Nodes.JsonArray)x["else"]!);
            }
        }
        return n;
    }

    private void SaveSettings()
    {
        _settings.LastSourcePath = SourcePathBox.Text.Trim();
        _settings.LastOutputDirectory = OutputPathBox.Text.Trim();
        _settings.LastProfilePath = ProfileCombo.SelectedIndex >= 0 ? _profiles[ProfileCombo.SelectedIndex].Path : "";
        _settings.LastRegistryPath = _registryPath;
        _settings.GenerateJson = GenerateJsonCheck.IsChecked == true;
        _settings.GenerateRegistry = GenerateRegistryCheck.IsChecked == true;
        _settings.PreserveRegistryValues = PreserveRegistryCheck.IsChecked == true;
        _settings.StrictMode = StrictModeCheck.IsChecked == true;
        _settings.OpenOutputWhenDone = OpenOutputCheck.IsChecked == true;
        _settingsService.Save(_settings);
    }
    private void Log(string level, string message)
    {
        Dispatcher.Invoke(() => { LogEntries.Add(new LogEntry { Level = level, Message = message }); if (AutoScrollCheck.IsChecked == true && LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]); });
    }
    private static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch { }
    }
    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try { SaveSettings(); } catch { }
    }

    private void Window_DragEnter(object sender, System.Windows.DragEventArgs e) => e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
    private void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            SourcePathBox.Text = files[0];
            if (string.IsNullOrWhiteSpace(OutputPathBox.Text)) OutputPathBox.Text = Path.GetDirectoryName(files[0])!;
            Log("INFO", $"Файл добавлен перетаскиванием: {files[0]}");
        }
    }
}
