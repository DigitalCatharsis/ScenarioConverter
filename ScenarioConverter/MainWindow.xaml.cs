using Microsoft.Win32;
using ScenarioConverter.Models;
using ScenarioConverter.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Clipboard = System.Windows.Clipboard;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace ScenarioConverter;

public partial class MainWindow : Window
{
    public ObservableCollection<LogEntry> LogEntries { get; } = new();
    public ObservableCollection<ResourceEntry> ResourceEntries { get; } = new();
    public ObservableCollection<CharacterEntry> CharacterEntries { get; } = new();
    public string[] StatusOptions { get; } = ["unassigned", "planned", "in_progress", "ready", "missing", "orphaned"];
    public ICollectionView FilteredResources => _resourceView ?? CollectionViewSource.GetDefaultView(ResourceEntries);

    private readonly SettingsService _settingsService = new();
    private readonly ConversionService _conversionService = new();
    private readonly CharacterCatalogService _characterCatalogService = new();
    private readonly PlaceholderGenerator _placeholderGenerator = new();
    private readonly string _profileDirectory = Path.Combine(AppContext.BaseDirectory, "Profiles");
    private readonly List<(ConversionProfile Profile, string Path)> _profiles = new();
    private AppSettings _settings;
    private JsonObject? _registryDocument;
    private string _registryPath = "";
    private ICollectionView? _resourceView;
    private CharacterCatalog _characterCatalog = new();
    private string _characterCatalogRoot = "";
    private bool _characterCatalogLoaded;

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
        AutoScrollCheck.IsChecked = _settings.AutoScrollLog;
        ProfilesFolderText.Text = _profileDirectory;
        var statusColumn = RegistryGrid.Columns.OfType<DataGridComboBoxColumn>().FirstOrDefault();
        if (statusColumn is not null) statusColumn.ItemsSource = StatusOptions;
        _resourceView = CollectionViewSource.GetDefaultView(ResourceEntries);
        _resourceView.Filter = ResourceFilter;
        InitializeResourceFilters();
        LoadProfiles();
        if (!string.IsNullOrWhiteSpace(_settings.LastRegistryPath) && File.Exists(_settings.LastRegistryPath))
            LoadRegistry(_settings.LastRegistryPath);
        if (!string.IsNullOrWhiteSpace(_settings.LastProfilePath))
        {
            int index = _profiles.FindIndex(x => PathEquals(x.Path, _settings.LastProfilePath));
            if (index >= 0) ProfileCombo.SelectedIndex = index;
        }
        if (ProfileCombo.SelectedIndex < 0 && ProfileCombo.Items.Count > 0) ProfileCombo.SelectedIndex = 0;
        Log("INFO", "Программа запущена.");
        Log("INFO", $"Настройки: {_settingsService.SettingsPath}");
        Log("INFO", $"Профили: {_profileDirectory}");
        if (!string.IsNullOrWhiteSpace(ProjectRootPathBox.Text) && Directory.Exists(ProjectRootPathBox.Text))
            TryLoadCharacterCatalog(false);
    }

    private static bool PathEquals(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private void InitializeResourceFilters()
    {
        ResourceTypeFilter.ItemsSource = new[] { "Все типы" };
        ResourceTypeFilter.SelectedIndex = 0;
        ResourceStatusFilter.ItemsSource = new[] { "Все статусы" }.Concat(StatusOptions).ToArray();
        ResourceStatusFilter.SelectedIndex = 0;
        ResourceFileFilter.ItemsSource = new[] { "Все файлы", "Найден", "Отсутствует", "Путь не задан", "Заглушка", "Не заглушка" };
        ResourceFileFilter.SelectedIndex = 0;
        ResourceOriginFilter.ItemsSource = new[] { "Все источники", "markdown", "manual" };
        ResourceOriginFilter.SelectedIndex = 0;
        ResourceCharacterFilter.ItemsSource = new[] { "Все персонажи" };
        ResourceCharacterFilter.SelectedIndex = 0;
    }

    private void LoadProfiles()
    {
        Directory.CreateDirectory(_profileDirectory);
        _profiles.Clear();
        foreach (string path in Directory.GetFiles(_profileDirectory, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = document.RootElement;
                bool hasName = root.EnumerateObject().Any(x => x.Name.Equals("Name", StringComparison.OrdinalIgnoreCase));
                var choiceProperty = root.EnumerateObject().FirstOrDefault(x => x.Name.Equals("ChoiceTypes", StringComparison.OrdinalIgnoreCase));
                if (!hasName || choiceProperty.Value.ValueKind != JsonValueKind.Array)
                {
                    Log("WARN", $"Пропущен JSON, который не является профилем: {Path.GetFileName(path)}");
                    continue;
                }
                var profile = ConversionProfile.Load(path);
                if (profile.ChoiceTypes.Length == 0 || profile.EmotionKeys.Length == 0)
                {
                    Log("WARN", $"Профиль {Path.GetFileName(path)} не содержит ChoiceTypes или EmotionKeys.");
                    continue;
                }
                _profiles.Add((profile, path));
            }
            catch (Exception ex) { Log("WARN", $"Не удалось загрузить профиль {Path.GetFileName(path)}: {ex.Message}"); }
        }
        ProfileCombo.ItemsSource = _profiles.Select(x => x.Profile).ToList();
        if (_profiles.Count == 0) Log("ERROR", $"В папке {_profileDirectory} нет корректных JSON-профилей.");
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
        var dialog = new OpenFileDialog { Title = "Выберите сценарный Markdown", Filter = "Сценарные текстовые файлы (*.md;*.markdown;*.txt)|*.md;*.markdown;*.txt|Все файлы (*.*)|*.*" };
        if (dialog.ShowDialog() == true)
        {
            SourcePathBox.Text = dialog.FileName;
            if (string.IsNullOrWhiteSpace(OutputPathBox.Text)) OutputPathBox.Text = Path.GetDirectoryName(dialog.FileName) ?? "";
            if (string.IsNullOrWhiteSpace(ProjectRootPathBox.Text)) ProjectRootPathBox.Text = Path.GetDirectoryName(dialog.FileName) ?? "";
            SaveSettings();
        }
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog { Description = "Выберите папку для результатов", UseDescriptionForTitle = true };
        if (dialog.ShowDialog() == Forms.DialogResult.OK) OutputPathBox.Text = dialog.SelectedPath;
    }

    private void BrowseProjectRoot_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog { Description = "Выберите корневую папку проекта", UseDescriptionForTitle = true };
        if (dialog.ShowDialog() == Forms.DialogResult.OK)
        {
            ProjectRootPathBox.Text = dialog.SelectedPath;
            TryLoadCharacterCatalog(false);
            ValidateRegistryPathsForUi();
            SaveSettings();
        }
    }

    private void OpenProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedIndex >= 0 && ProfileCombo.SelectedIndex < _profiles.Count) OpenPath(_profiles[ProfileCombo.SelectedIndex].Path);
    }

    private void OpenProfiles_Click(object sender, RoutedEventArgs e) => OpenPath(_profileDirectory);
    private void ReloadProfiles_Click(object sender, RoutedEventArgs e) { LoadProfiles(); if (ProfileCombo.Items.Count > 0) ProfileCombo.SelectedIndex = 0; }

    private void CopyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedIndex < 0 || ProfileCombo.SelectedIndex >= _profiles.Count) return;
        var dialog = new SaveFileDialog { Title = "Создать профиль на основе выбранного", InitialDirectory = _profileDirectory, Filter = "JSON (*.json)|*.json", FileName = "MyScenarioProfile.json" };
        if (dialog.ShowDialog() != true) return;
        if (File.Exists(dialog.FileName)) { Log("WARN", "Файл уже существует. Выберите другое имя."); return; }
        File.Copy(_profiles[ProfileCombo.SelectedIndex].Path, dialog.FileName);
        Log("SUCCESS", $"Создан профиль: {dialog.FileName}");
        LoadProfiles();
    }

    private void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        string path = NormalizePath(OutputPathBox.Text);
        if (Directory.Exists(path)) OpenPath(path); else Log("WARN", "Папка результата пока не существует.");
    }

    private void OpenRegistry_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Открыть реестр ресурсов", Filter = "JSON (*.json)|*.json|Все файлы (*.*)|*.*" };
        if (dialog.ShowDialog() == true) LoadRegistry(dialog.FileName);
    }

    private void LoadRegistry(string path)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject
                ?? throw new InvalidDataException("Корень JSON-реестра должен быть объектом.");
            if (root["resources"] is not JsonArray resources) throw new InvalidDataException("В JSON не найден массив resources.");
            _registryDocument = root;
            _registryPath = path;
            ResourceEntries.Clear();
            foreach (var item in resources.OfType<JsonObject>()) ResourceEntries.Add(ReadResource(item, false));
            if (root["orphaned_resources"] is JsonArray archived)
                foreach (var item in archived.OfType<JsonObject>()) ResourceEntries.Add(ReadResource(item, true));
            RefreshResourceFilters();
            string sourceName = root["source_file"]?.ToString() ?? "не указан";
            string sourceHash = root["source_sha256"]?.ToString() ?? "";
            RegistryStatusText.Text = $"Загружен: {path} · источник: {sourceName}{(sourceHash.Length >= 12 ? $" · SHA-256 {sourceHash[..12]}…" : "")}";
            RegistryCountText.Text = $"Активных: {resources.Count}; архивных: {(root["orphaned_resources"] as JsonArray)?.Count ?? 0}";
            Log("SUCCESS", $"Реестр загружен: {resources.Count} активных ресурсов.");
            ValidateRegistryPathsForUi();
            SaveSettings();
        }
        catch (Exception ex) { Log("ERROR", $"Не удалось открыть реестр: {ex}"); }
    }

    private static ResourceEntry ReadResource(JsonObject item, bool archived) => new()
    {
        ResourceId = item["resource_id"]?.ToString() ?? "",
        Type = item["type"]?.ToString() ?? "",
        Label = item["label"]?.ToString() ?? "",
        Path = item["path"]?.ToString() ?? "",
        Status = item["status"]?.ToString() ?? "unassigned",
        Notes = item["notes"]?.ToString() ?? "",
        Origin = item["origin"]?.ToString() ?? "markdown",
        Category = item["category"]?.ToString() ?? "",
        SpeakerId = item["speaker_id"]?.ToString() ?? "",
        Emotion = item["emotion"]?.ToString() ?? "",
        IsPlaceholder = bool.TryParse(item["is_placeholder"]?.ToString(), out bool placeholder) && placeholder,
        PlaceholderSha256 = item["placeholder_sha256"]?.ToString() ?? "",
        IsArchived = archived,
        PathValidationState = string.IsNullOrWhiteSpace(item["path"]?.ToString()) ? "NoPath" : "Unverified",
        PathValidationMessage = archived ? "Архивный ресурс; он больше не используется текущим сценарием." : "Путь ещё не проверен."
    };

    private void SaveRegistry_Click(object sender, RoutedEventArgs e) => SaveRegistryToDisk(true);

    private void SaveRegistryToDisk(bool logSuccess)
    {
        try
        {
            if (_registryDocument is null || string.IsNullOrWhiteSpace(_registryPath)) throw new InvalidOperationException("Сначала откройте или сгенерируйте реестр.");
            RegistryGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            RegistryGrid.CommitEdit(DataGridEditingUnit.Row, true);
            if (_registryDocument["resources"] is not JsonArray resources) throw new InvalidDataException("В реестре отсутствует массив resources.");
            string root = GetProjectRoot();
            foreach (var entry in ResourceEntries.Where(x => !x.IsArchived))
            {
                var node = resources.OfType<JsonObject>().FirstOrDefault(x => x["resource_id"]?.ToString() == entry.ResourceId);
                if (node is null)
                {
                    node = new JsonObject { ["resource_id"] = entry.ResourceId };
                    resources.Add(node);
                }
                node["type"] = entry.Type;
                node["label"] = entry.Label;
                node["path"] = NormalizeResourcePath(entry.Path, root);
                node["status"] = entry.Status;
                node["notes"] = entry.Notes;
                node["origin"] = entry.Origin;
                node["category"] = entry.Category;
                node["is_placeholder"] = entry.IsPlaceholder;
                node["placeholder_sha256"] = entry.PlaceholderSha256;
            }
            WriteJsonAtomic(_registryPath, _registryDocument.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            RegistryStatusText.Text = $"Сохранено: {_registryPath}";
            RegistryCountText.Text = $"Активных: {resources.Count}; архивных: {(_registryDocument["orphaned_resources"] as JsonArray)?.Count ?? 0}";
            if (logSuccess) Log("SUCCESS", $"Реестр сохранён: {_registryPath}");
            SaveSettings();
        }
        catch (Exception ex) { Log("ERROR", $"Не удалось сохранить реестр: {ex.Message}"); }
    }

    private static void WriteJsonAtomic(string path, string content)
    {
        string temp = path + ".tmp";
        try { File.WriteAllText(temp, content, new UTF8Encoding(false)); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private string NormalizeResourcePath(string rawPath, string rootPath)
    {
        string value = (rawPath ?? "").Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
        if (value.Length == 0) return "";
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            if (Path.IsPathRooted(value)) throw new InvalidOperationException("Для абсолютного пути укажите корень проекта.");
            return value.Replace('\\', '/');
        }
        string root = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(root, value));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"Путь ресурса выходит за пределы корня проекта: {rawPath}");
        return Path.GetRelativePath(root, full).Replace('\\', '/');
    }

    private string GetProjectRoot()
    {
        string root = NormalizePath(ProjectRootPathBox.Text);
        if (string.IsNullOrWhiteSpace(root)) return "";
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Корневая папка проекта не найдена: {root}");
        return root;
    }

    private void ValidateRegistryPaths_Click(object sender, RoutedEventArgs e) => ValidateRegistryPathsForUi();

    private void ValidateRegistryPathsForUi()
    {
        if (_registryDocument is null) { RegistryValidationText.Text = "Реестр не загружен."; return; }
        string root;
        try { root = GetProjectRoot(); }
        catch (Exception ex) { RegistryValidationText.Text = ex.Message; Log("ERROR", ex.Message); return; }
        if (string.IsNullOrWhiteSpace(root)) { RegistryValidationText.Text = "Укажите корневую папку проекта для проверки относительных путей."; return; }
        int found = 0, missing = 0, empty = 0, invalid = 0, placeholders = 0, replaced = 0;
        foreach (var entry in ResourceEntries.Where(x => !x.IsArchived))
        {
            if (string.IsNullOrWhiteSpace(entry.Path))
            {
                entry.PathValidationState = "NoPath"; entry.PathValidationMessage = "Путь не назначен."; empty++; continue;
            }
            try
            {
                string relative = NormalizeResourcePath(entry.Path, root);
                string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (File.Exists(full) || Directory.Exists(full))
                {
                    entry.PathValidationState = "Found"; entry.PathValidationMessage = "Файл или папка найдены."; found++;
                    if (entry.IsPlaceholder)
                    {
                        string hash = File.Exists(full) ? HashFile(full) : "";
                        if (hash.Length > 0 && entry.PlaceholderSha256.Length > 0 && !hash.Equals(entry.PlaceholderSha256, StringComparison.OrdinalIgnoreCase))
                        {
                            entry.IsPlaceholder = false; entry.PlaceholderSha256 = ""; replaced++; entry.PathValidationMessage = "Файл заменён; отметка заглушки снята.";
                        }
                        else placeholders++;
                    }
                }
                else { entry.PathValidationState = "Missing"; entry.PathValidationMessage = $"Файл не найден: {relative}"; missing++; }
            }
            catch (Exception ex) { entry.PathValidationState = "Invalid"; entry.PathValidationMessage = ex.Message; invalid++; }
        }
        RegistryValidationText.Text = $"Найдено: {found} · отсутствует: {missing} · без пути: {empty} · некорректно: {invalid} · заглушки: {placeholders} · заменено настоящими: {replaced}";
        Log(invalid + missing > 0 ? "WARN" : "SUCCESS", RegistryValidationText.Text);
        if (replaced > 0) SaveRegistryToDisk(false);
        UpdatePreview();
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private void ResourceFilter_Changed(object sender, RoutedEventArgs e) => _resourceView?.Refresh();
    private bool ResourceFilter(object item)
    {
        if (item is not ResourceEntry resource) return false;
        string search = ResourceSearchBox?.Text?.Trim() ?? "";
        if (search.Length > 0 && !new[] { resource.ResourceId, resource.Label, resource.Path, resource.Notes, resource.Type, resource.Origin, resource.Category, resource.SpeakerId, resource.Emotion }.Any(x => x.Contains(search, StringComparison.OrdinalIgnoreCase))) return false;
        string type = ResourceTypeFilter?.SelectedItem?.ToString() ?? "Все типы";
        if (type != "Все типы" && !string.Equals(type, resource.Type, StringComparison.OrdinalIgnoreCase)) return false;
        string status = ResourceStatusFilter?.SelectedItem?.ToString() ?? "Все статусы";
        if (status != "Все статусы" && !string.Equals(status, resource.Status, StringComparison.OrdinalIgnoreCase)) return false;
        string file = ResourceFileFilter?.SelectedItem?.ToString() ?? "Все файлы";
        if (file == "Найден" && resource.PathValidationState != "Found") return false;
        if (file == "Отсутствует" && resource.PathValidationState != "Missing") return false;
        if (file == "Путь не задан" && resource.PathValidationState != "NoPath") return false;
        if (file == "Заглушка" && !resource.IsPlaceholder) return false;
        if (file == "Не заглушка" && resource.IsPlaceholder) return false;
        string origin = ResourceOriginFilter?.SelectedItem?.ToString() ?? "Все источники";
        if (origin != "Все источники" && !string.Equals(origin, resource.Origin, StringComparison.OrdinalIgnoreCase)) return false;
        string character = ResourceCharacterFilter?.SelectedItem?.ToString() ?? "Все персонажи";
        string characterId = character == "Все персонажи" ? character : character.Split(" — ", 2)[0];
        if (characterId != "Все персонажи" && !string.Equals(characterId, resource.SpeakerId, StringComparison.OrdinalIgnoreCase)) return false;
        if (PlaceholderOnlyCheck?.IsChecked == true && !resource.IsPlaceholder) return false;
        if (AttentionOnlyCheck?.IsChecked == true && resource.PathValidationState is not ("Missing" or "Invalid" or "NoPath")) return false;
        return true;
    }

    private void RefreshResourceFilters()
    {
        string selectedType = ResourceTypeFilter.SelectedItem?.ToString() ?? "Все типы";
        ResourceTypeFilter.ItemsSource = new[] { "Все типы" }.Concat(ResourceEntries.Select(x => x.Type).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x)).ToArray();
        ResourceTypeFilter.SelectedItem = ResourceTypeFilter.Items.Contains(selectedType) ? selectedType : "Все типы";
        string selectedCharacter = ResourceCharacterFilter.SelectedItem?.ToString() ?? "Все персонажи";
        var characterOptions = ResourceEntries.Select(x => x.SpeakerId).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x)
            .Select(id => { var character = CharacterEntries.FirstOrDefault(c => c.CharacterId.Equals(id, StringComparison.OrdinalIgnoreCase)); return character is null ? id : $"{id} — {character.CanonicalName}"; });
        ResourceCharacterFilter.ItemsSource = new[] { "Все персонажи" }.Concat(characterOptions).ToArray();
        ResourceCharacterFilter.SelectedItem = ResourceCharacterFilter.Items.Contains(selectedCharacter) ? selectedCharacter : "Все персонажи";
        _resourceView?.Refresh();
    }

    private ResourceEntry? SelectedResource
    {
        get
        {
            if (RegistryGrid.CurrentCell.Item is ResourceEntry current)
                return current;
            if (RegistryGrid.SelectedCells.Count > 0 && RegistryGrid.SelectedCells[0].Item is ResourceEntry selectedCell)
                return selectedCell;
            return RegistryGrid.SelectedItem as ResourceEntry;
        }
    }

    private void RegistryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();
    private void RegistryGrid_SelectedCellsChanged(object sender, SelectedCellsChangedEventArgs e) => UpdatePreview();
    private void RegistryGrid_CurrentCellChanged(object? sender, EventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        if (ResourcePreviewImage is null || ResourcePreviewTitle is null || ResourcePreviewDetails is null)
            return;

        var resource = SelectedResource;
        ResourcePreviewImage.Source = null;
        if (resource is null)
        {
            ResourcePreviewTitle.Text = "Выберите строку реестра";
            ResourcePreviewDetails.Text = "Изображения будут показываться автоматически при выборе любой ячейки строки.";
            return;
        }

        ResourcePreviewTitle.Text = string.IsNullOrWhiteSpace(resource.Label)
            ? resource.ResourceId
            : $"{resource.ResourceId} — {resource.Label}";

        string root = "";
        try { root = GetProjectRoot(); } catch { }

        string full = "";
        try
        {
            if (!string.IsNullOrWhiteSpace(root) && !string.IsNullOrWhiteSpace(resource.Path))
                full = Path.GetFullPath(Path.Combine(root, resource.Path.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex)
        {
            ResourcePreviewDetails.Text = $"Некорректный путь: {ex.Message}";
            return;
        }

        ResourcePreviewDetails.Text = $"Тип: {resource.Type}\nПуть: {resource.Path}\nСтатус: {resource.Status}\nПроверка: {resource.PathValidationState}\nИсточник: {resource.Origin}\nЗаглушка: {(resource.IsPlaceholder ? "да" : "нет")}";

        if (string.IsNullOrWhiteSpace(full))
        {
            ResourcePreviewDetails.Text += "\n\nДля предпросмотра укажите относительный путь к файлу в реестре.";
            return;
        }
        if (!File.Exists(full))
        {
            ResourcePreviewDetails.Text += "\n\nФайл не найден. Проверьте путь и нажмите «Проверить пути».";
            return;
        }

        string extension = Path.GetExtension(full);
        if (!new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            ResourcePreviewDetails.Text += "\n\nФайл существует, но это не изображение. Для аудио предпросмотр пока не предусмотрен.";
            return;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(full, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            ResourcePreviewImage.Source = bitmap;
        }
        catch (Exception ex)
        {
            ResourcePreviewDetails.Text += $"\n\nНе удалось загрузить изображение: {ex.Message}";
        }
    }

    private void RegistryGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        { CopySelectedCells(); e.Handled = true; }
    }

    private void RegistryGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? current = e.OriginalSource as DependencyObject;
        while (current is not null && current is not DataGridRow && current is not DataGridCell)
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        DataGridCell? cell = current as DataGridCell;
        DataGridRow? row = current as DataGridRow;
        if (cell is null && row is null) return;
        if (cell is not null) row = FindVisualParent<DataGridRow>(cell);
        if (row is null) return;
        RegistryGrid.SelectedItem = row.Item;
        if (cell is not null)
        {
            RegistryGrid.SelectedCells.Clear();
            RegistryGrid.CurrentCell = new DataGridCellInfo(row.Item, cell.Column);
            RegistryGrid.SelectedCells.Add(RegistryGrid.CurrentCell);
        }
    }

    private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
    {
        DependencyObject? parent = VisualTreeHelper.GetParent(child);
        while (parent is not null && parent is not T) parent = VisualTreeHelper.GetParent(parent);
        return parent as T;
    }

    private string GetCellText(DataGridCellInfo cell)
    {
        if (cell.Item is not ResourceEntry entry) return "";
        var column = cell.Column;
        System.Windows.Data.Binding? binding = column switch
        {
            DataGridBoundColumn bound => bound.Binding as System.Windows.Data.Binding,
            DataGridComboBoxColumn combo => combo.SelectedItemBinding as System.Windows.Data.Binding,
            _ => null
        };
        string? path = binding?.Path?.Path;
        if (string.IsNullOrWhiteSpace(path)) return "";
        var property = TypeDescriptor.GetProperties(entry).Find(path, true);
        return property?.GetValue(entry)?.ToString() ?? "";
    }

    private void CopySelectedCells()
    {
        if (RegistryGrid.SelectedCells.Count == 0) return;
        var rows = RegistryGrid.SelectedCells.GroupBy(x => x.Item).OrderBy(g => ResourceEntries.IndexOf((ResourceEntry)g.Key));
        var lines = rows.Select(g => string.Join("\t", g.OrderBy(c => c.Column.DisplayIndex).Select(GetCellText)));
        Clipboard.SetText(string.Join(Environment.NewLine, lines));
        Log("INFO", $"Скопировано ячеек: {RegistryGrid.SelectedCells.Count}.");
    }

    private void CopyCell_Click(object sender, RoutedEventArgs e)
    {
        var cell = RegistryGrid.CurrentCell;
        string value = GetCellText(cell);
        if (value.Length > 0) Clipboard.SetText(value);
    }

    private void CopyRow_Click(object sender, RoutedEventArgs e)
    {
        var entry = SelectedResource; if (entry is null) return;
        var columns = RegistryGrid.Columns.OrderBy(x => x.DisplayIndex).ToList();
        var values = columns.Select(c => GetCellText(new DataGridCellInfo(entry, c)));
        Clipboard.SetText(string.Join("\t", values));
    }

    private void CopyResourceId_Click(object sender, RoutedEventArgs e) { if (SelectedResource is { } r) Clipboard.SetText(r.ResourceId); }
    private void CopyResourcePath_Click(object sender, RoutedEventArgs e) { if (SelectedResource is { } r) Clipboard.SetText(r.Path); }

    private void OpenResource_Click(object sender, RoutedEventArgs e)
    {
        var resource = SelectedResource; if (resource is null) return;
        try
        {
            string root = GetProjectRoot();
            if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Сначала укажите корень проекта.");
            if (string.IsNullOrWhiteSpace(resource.Path)) throw new InvalidOperationException("У выбранного ресурса не назначен путь.");
            string full = Path.GetFullPath(Path.Combine(root, resource.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (File.Exists(full) || Directory.Exists(full)) Process.Start(new ProcessStartInfo { FileName = full, UseShellExecute = true });
            else Log("WARN", $"Файл ресурса не найден: {full}");
        }
        catch (Exception ex) { Log("ERROR", ex.Message); }
    }

    private void RevealResource_Click(object sender, RoutedEventArgs e)
    {
        var resource = SelectedResource; if (resource is null) return;
        try
        {
            string root = GetProjectRoot();
            if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Сначала укажите корень проекта.");
            if (string.IsNullOrWhiteSpace(resource.Path)) throw new InvalidOperationException("У выбранного ресурса не назначен путь.");
            string full = Path.GetFullPath(Path.Combine(root, resource.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (File.Exists(full)) Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"/select,\"{full}\"", UseShellExecute = true });
            else if (Directory.Exists(Path.GetDirectoryName(full))) OpenPath(Path.GetDirectoryName(full)!);
            else Log("WARN", "Файл и его папка пока не существуют.");
        }
        catch (Exception ex) { Log("ERROR", ex.Message); }
    }

    private void AddManualResource_Click(object sender, RoutedEventArgs e)
    {
        if (_registryDocument is null) { Log("WARN", "Сначала откройте или сгенерируйте реестр ресурсов."); return; }
        string? id = Prompt("Добавить ресурс", "Уникальный Resource ID:", "CUSTOM_RESOURCE_001");
        if (string.IsNullOrWhiteSpace(id)) return;
        if (!id.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-')) { Log("ERROR", "Resource ID может содержать только буквы, цифры, _ и -."); return; }
        if (ResourceEntries.Any(x => x.ResourceId.Equals(id, StringComparison.OrdinalIgnoreCase))) { Log("ERROR", $"Ресурс с ID {id} уже существует."); return; }
        string type = Prompt("Тип ресурса", "Тип (например frame, portrait, sound, music):", "frame") ?? "frame";
        string label = Prompt("Описание ресурса", "Краткое описание:", id) ?? id;
        ResourceEntries.Add(new ResourceEntry { ResourceId = id.Trim(), Type = type.Trim(), Label = label.Trim(), Origin = "manual", Status = "planned" });
        RefreshResourceFilters();
        Log("SUCCESS", $"Добавлен ручной ресурс {id}. Сохраните реестр.");
    }

    private void DeleteManualResource_Click(object sender, RoutedEventArgs e)
    {
        var resource = SelectedResource;
        if (resource is null) return;
        if (resource.Origin != "manual") { Log("WARN", "Удалять через эту команду можно только ресурсы с происхождением manual."); return; }
        if (System.Windows.MessageBox.Show($"Удалить ручной ресурс {resource.ResourceId}?", "Удаление ресурса", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (_registryDocument?["resources"] is JsonArray resources)
        {
            var node = resources.OfType<JsonObject>().FirstOrDefault(x => x["resource_id"]?.ToString() == resource.ResourceId);
            if (node is not null) resources.Remove(node);
        }
        ResourceEntries.Remove(resource);
        SaveRegistryToDisk(true);
        RefreshResourceFilters();
        UpdatePreview();
    }

    private static string? Prompt(string title, string label, string initial)
    {
        var window = new Window { Title = title, Width = 480, Height = 165, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, Background = System.Windows.Media.Brushes.White, Owner = Application.Current.MainWindow };
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = label, Foreground = System.Windows.Media.Brushes.Black, Margin = new Thickness(0, 0, 0, 6) });
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 0, 0, 10) }; panel.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "ОК", IsDefault = true, MinWidth = 75 };
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 75 };
        ok.Click += (_, _) => { window.DialogResult = true; };
        buttons.Children.Add(ok); buttons.Children.Add(cancel); panel.Children.Add(buttons); window.Content = panel;
        return window.ShowDialog() == true ? box.Text.Trim() : null;
    }

    private void GeneratePlaceholders_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string root = GetProjectRoot();
            if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Сначала укажите корень проекта.");
            var result = _placeholderGenerator.Generate(root, ResourceEntries.Where(x => !x.IsArchived).ToList());
            foreach (string message in result.Messages) Log(message.StartsWith("Ошибка", StringComparison.OrdinalIgnoreCase) ? "WARN" : "INFO", message);
            Log(result.Errors > 0 ? "WARN" : "SUCCESS", $"Заглушки: создано {result.Created}, пропущено {result.Skipped}, ошибок {result.Errors}.");
            RefreshResourceFilters();
            ValidateRegistryPathsForUi();
            SaveRegistryToDisk(false);
        }
        catch (Exception ex) { Log("ERROR", $"Не удалось создать заглушки: {ex.Message}"); }
    }

    private void OpenPlaceholderFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string root = GetProjectRoot();
            if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Сначала укажите корень проекта.");
            string path = Path.Combine(root, "Placeholders");
            if (Directory.Exists(path)) OpenPath(path); else Log("WARN", "Папка Placeholders ещё не создана.");
        }
        catch (Exception ex) { Log("ERROR", ex.Message); }
    }

    private async void Validate_Click(object sender, RoutedEventArgs e) => await RunConversionAsync(true);
    private async void Convert_Click(object sender, RoutedEventArgs e) => await RunConversionAsync(false);

    private async Task RunConversionAsync(bool validateOnly)
    {
        try
        {
            string source = NormalizePath(SourcePathBox.Text);
            string output = NormalizePath(OutputPathBox.Text);
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) throw new FileNotFoundException("Выберите существующий исходный файл.");
            if (string.IsNullOrWhiteSpace(output)) throw new InvalidOperationException("Укажите папку результата.");
            var profile = SelectedProfile ?? throw new InvalidOperationException("Выберите профиль разметки.");
            if (!validateOnly && GenerateJsonCheck.IsChecked != true && GenerateRegistryCheck.IsChecked != true)
                throw new InvalidOperationException("Выберите хотя бы один результат: JSON или реестр ресурсов.");
            SourcePathBox.Text = source; OutputPathBox.Text = output;
            string root = NormalizePath(ProjectRootPathBox.Text);
            if (string.IsNullOrWhiteSpace(root)) root = Path.GetDirectoryName(source) ?? "";
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Корневая папка проекта не найдена: {root}");
            ProjectRootPathBox.Text = root;
            SaveSettings();
            if (_characterCatalogLoaded && PathEquals(_characterCatalogRoot, root))
            {
                CharactersGrid.CommitEdit(DataGridEditingUnit.Cell, true);
                CharactersGrid.CommitEdit(DataGridEditingUnit.Row, true);
                _characterCatalog = new CharacterCatalog { Characters = CharacterEntries.Select(CloneCharacter).ToList() };
                _characterCatalogService.Save(root, _characterCatalog);
            }
            else
            {
                _characterCatalog = _characterCatalogService.LoadOrCreate(root, profile);
                CharacterEntries.Clear();
                foreach (var character in _characterCatalog.Characters) CharacterEntries.Add(CloneCharacter(character));
                _characterCatalogRoot = root;
                _characterCatalogLoaded = true;
            }
            foreach (string issue in _characterCatalog.Validate()) Log("ERROR", "Каталог персонажей: " + issue);
            if (_characterCatalog.Validate().Count > 0) throw new InvalidDataException("Исправьте ошибки каталога персонажей перед конвертацией.");

            // WPF controls принадлежат UI-потоку. Считываем их до Task.Run;
            // фоновая задача получает только обычные значения и снимок каталога.
            bool generateJson = !validateOnly && GenerateJsonCheck.IsChecked == true;
            bool generateRegistry = !validateOnly && GenerateRegistryCheck.IsChecked == true;
            bool preserveRegistry = PreserveRegistryCheck.IsChecked == true;
            bool strictMode = StrictModeCheck.IsChecked == true;
            bool openOutput = OpenOutputCheck.IsChecked == true;

            BusyBar.IsIndeterminate = true;
            Log("INFO", validateOnly ? "Начата проверка исходника…" : "Начата конвертация…");
            var catalogSnapshot = new CharacterCatalog { Characters = _characterCatalog.Characters.Select(CloneCharacter).ToList() };
            var result = await Task.Run(() => _conversionService.Convert(
                source, output, profile, generateJson, generateRegistry,
                preserveRegistry, strictMode, catalogSnapshot));
            UpdateStats(result);
            Log("INFO", $"Отчёт проверки: {result.ValidationPath}");
            foreach (var issue in result.Parsed.Issues)
                Log(issue.Severity == "ERROR" ? "ERROR" : "WARN", $"{(issue.Line is null ? "" : $"Строка {issue.Line}: ")}{issue.Code} — {issue.Message}");
            if (result.ErrorCount == 0)
            {
                Log("SUCCESS", $"Проверка завершена. Ошибок: 0; предупреждений: {result.WarningCount}.");
                StatusText.Text = $"Проверка пройдена. SHA-256: {result.SourceHash}";
                if (!validateOnly)
                {
                    if (result.JsonPath is not null) Log("SUCCESS", $"JSON создан: {result.JsonPath}");
                    if (result.RegistryPath is not null) { Log("SUCCESS", $"Реестр создан/обновлён: {result.RegistryPath}"); LoadRegistry(result.RegistryPath); }
                    StatusText.Text = "Конвертация завершена успешно.";
                    if (openOutput) OpenPath(output);
                }
            }
            else if (strictMode)
            {
                Log("ERROR", $"Проверка завершена с ошибками: {result.ErrorCount}. Строгий режим заблокировал создание основных файлов.");
                StatusText.Text = $"Ошибки: {result.ErrorCount}; основные файлы не созданы.";
            }
            else
            {
                Log("WARN", $"Создан черновой результат с ошибками: {result.ErrorCount}.");
                if (result.JsonPath is not null) Log("WARN", $"JSON: {result.JsonPath}");
                if (result.RegistryPath is not null) { Log("WARN", $"Реестр: {result.RegistryPath}"); LoadRegistry(result.RegistryPath); }
                StatusText.Text = $"Черновой результат с ошибками: {result.ErrorCount}.";
            }
        }
        catch (Exception ex) { Log("ERROR", ex.ToString()); StatusText.Text = "Операция завершилась ошибкой."; }
        finally { BusyBar.IsIndeterminate = false; }
    }

    private static CharacterEntry CloneCharacter(CharacterEntry c) => new()
    {
        CharacterId = c.CharacterId, CanonicalName = c.CanonicalName, DisplayName = c.DisplayName,
        Aliases = c.Aliases, PortraitPrefix = c.PortraitPrefix, VoiceOnly = c.VoiceOnly, Notes = c.Notes
    };

    private void UpdateStats(ConversionOutcome result)
    {
        NodesStat.Text = CountAllNodes(result.Parsed.Nodes).ToString();
        MenusStat.Text = result.Parsed.Menus.Count.ToString();
        ChoicesStat.Text = result.Parsed.Menus.Sum(m => CountChoices((JsonArray)m["choices"]!)).ToString();
        FramesStat.Text = result.Parsed.Frames.Count.ToString();
        SoundsStat.Text = $"{result.Parsed.Sounds.Count} / {result.Parsed.AudioEvents.Count}";
        IssuesStat.Text = $"{result.ErrorCount} / {result.WarningCount}";
    }

    private static int CountAllNodes(JsonArray nodes)
    {
        int count = 0;
        foreach (var node in nodes)
        {
            count++;
            if (node?["type"]?.ToString() == "condition") count += CountAllNodes((JsonArray)node["then"]!) + CountAllNodes((JsonArray)node["else"]!);
            if (node?["type"]?.ToString() == "menu") count += CountAllNodes((JsonArray)node["choices"]!);
        }
        return count;
    }

    private static int CountChoices(JsonArray nodes)
    {
        int count = 0;
        foreach (var node in nodes)
        {
            if (node?["type"]?.ToString() == "choice") count++;
            if (node?["type"]?.ToString() == "condition") count += CountChoices((JsonArray)node["then"]!) + CountChoices((JsonArray)node["else"]!);
        }
        return count;
    }

    private void LoadCharacterCatalog_Click(object sender, RoutedEventArgs e) => TryLoadCharacterCatalog(true);

    private void TryLoadCharacterCatalog(bool log)
    {
        try
        {
            string root = GetProjectRoot();
            if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Сначала укажите корень проекта.");
            var profile = SelectedProfile ?? throw new InvalidOperationException("Сначала выберите профиль.");
            _characterCatalog = _characterCatalogService.LoadOrCreate(root, profile);
            CharacterEntries.Clear();
            foreach (var entry in _characterCatalog.Characters) CharacterEntries.Add(CloneCharacter(entry));
            _characterCatalogRoot = root;
            _characterCatalogLoaded = true;
            CharacterCatalogStatus.Text = $"{_characterCatalogService.GetPath(root)} · персонажей: {CharacterEntries.Count}";
            RefreshResourceFilters();
            if (log) Log("SUCCESS", $"Каталог персонажей загружен: {CharacterEntries.Count} записей.");
        }
        catch (Exception ex) { CharacterCatalogStatus.Text = ex.Message; if (log) Log("ERROR", ex.Message); }
    }

    private void AddCharacter_Click(object sender, RoutedEventArgs e)
    {
        int number = 1;
        string id;
        do { id = $"CHAR_NEW_{number:000}"; number++; } while (CharacterEntries.Any(x => x.CharacterId.Equals(id, StringComparison.OrdinalIgnoreCase)));
        CharacterEntries.Add(new CharacterEntry { CharacterId = id, CanonicalName = "Новый персонаж", DisplayName = "Новый персонаж", Aliases = "" });
    }

    private void DeleteCharacter_Click(object sender, RoutedEventArgs e)
    {
        if (CharactersGrid.SelectedItem is CharacterEntry selected) CharacterEntries.Remove(selected);
    }

    private void SaveCharacterCatalog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CharactersGrid.CommitEdit(DataGridEditingUnit.Cell, true); CharactersGrid.CommitEdit(DataGridEditingUnit.Row, true);
            string root = GetProjectRoot();
            _characterCatalog = new CharacterCatalog { Characters = CharacterEntries.Select(CloneCharacter).ToList() };
            _characterCatalogService.Save(root, _characterCatalog);
            _characterCatalogRoot = root;
            _characterCatalogLoaded = true;
            CharacterCatalogStatus.Text = $"Сохранено: {_characterCatalogService.GetPath(root)} · {CharacterEntries.Count} персонажей";
            Log("SUCCESS", $"Каталог персонажей сохранён: {CharacterEntries.Count} записей.");
        }
        catch (Exception ex) { Log("ERROR", $"Не удалось сохранить каталог: {ex.Message}"); CharacterCatalogStatus.Text = ex.Message; }
    }

    private void OpenCharacterCatalog_Click(object sender, RoutedEventArgs e)
    {
        try { string root = GetProjectRoot(); string data = Path.Combine(root, "Data"); if (Directory.Exists(data)) OpenPath(data); else Log("WARN", "Папка Data ещё не создана."); }
        catch (Exception ex) { Log("ERROR", ex.Message); }
    }

    private void ExportLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Сохранить журнал", Filter = "Текстовый файл (*.txt)|*.txt", FileName = "ScenarioConverter_Log.txt" };
        if (dialog.ShowDialog() != true) return;
        File.WriteAllLines(dialog.FileName, LogEntries.Select(x => $"{x.Time:yyyy-MM-dd HH:mm:ss} [{x.Level}] {x.Message}"), new UTF8Encoding(true));
        Log("SUCCESS", $"Журнал экспортирован: {dialog.FileName}");
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e) => LogEntries.Clear();
    private void CopyAllLog_Click(object sender, RoutedEventArgs e) => CopyLog(LogEntries);
    private void CopyErrorsLog_Click(object sender, RoutedEventArgs e) => CopyLog(LogEntries.Where(x => x.Level is "ERROR" or "WARN"));
    private void CopySelectedLog_Click(object sender, RoutedEventArgs e) => CopyLog(LogList.SelectedItems.Cast<LogEntry>());
    private void LogList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control) { CopySelectedLog_Click(sender, e); e.Handled = true; }
    }

    private static void CopyLog(IEnumerable<LogEntry> entries)
    {
        string text = string.Join(Environment.NewLine, entries.Select(x => $"{x.Time:yyyy-MM-dd HH:mm:ss} [{x.Level}] {x.Message}"));
        if (text.Length > 0) Clipboard.SetText(text);
    }

    private void CopySummary_Click(object sender, RoutedEventArgs e)
    {
        string summary = $"ScenarioConverter — сводка проверки\nУзлы: {NodesStat.Text}\nМеню: {MenusStat.Text}\nВыборы: {ChoicesStat.Text}\nКадры: {FramesStat.Text}\nАудиоресурсы: {SoundsStat.Text}\nОшибки / предупреждения: {IssuesStat.Text}\nСтатус: {StatusText.Text}";
        Clipboard.SetText(summary);
        Log("INFO", "Сводка скопирована в буфер обмена.");
    }

    private void SaveSettings()
    {
        _settings.LastSourcePath = SourcePathBox.Text.Trim();
        _settings.LastOutputDirectory = OutputPathBox.Text.Trim();
        _settings.ProjectRootPath = ProjectRootPathBox.Text.Trim();
        _settings.LastProfilePath = ProfileCombo.SelectedIndex >= 0 && ProfileCombo.SelectedIndex < _profiles.Count ? _profiles[ProfileCombo.SelectedIndex].Path : "";
        _settings.LastRegistryPath = _registryPath;
        _settings.GenerateJson = GenerateJsonCheck.IsChecked == true;
        _settings.GenerateRegistry = GenerateRegistryCheck.IsChecked == true;
        _settings.PreserveRegistryValues = PreserveRegistryCheck.IsChecked == true;
        _settings.StrictMode = StrictModeCheck.IsChecked == true;
        _settings.OpenOutputWhenDone = OpenOutputCheck.IsChecked == true;
        _settings.AutoScrollLog = AutoScrollCheck.IsChecked == true;
        try { _settingsService.Save(_settings); }
        catch (Exception ex) { Log("WARN", $"Не удалось сохранить settings.json рядом с программой: {ex.Message}"); }
    }

    private void Log(string level, string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(() => Log(level, message)); return; }
        LogEntries.Add(new LogEntry { Level = level, Message = message });
        if (AutoScrollCheck.IsChecked == true && LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
    }

    private static string NormalizePath(string raw)
    {
        string value = (raw ?? "").Trim().Trim('"');
        value = Environment.ExpandEnvironmentVariables(value);
        return string.IsNullOrWhiteSpace(value) ? "" : Path.GetFullPath(value);
    }

    private static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch { }
    }

    private void Window_Closing(object? sender, CancelEventArgs e) { try { SaveSettings(); } catch { } }
    private void Window_DragEnter(object sender, DragEventArgs e) => e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            SourcePathBox.Text = files[0];
            if (string.IsNullOrWhiteSpace(OutputPathBox.Text)) OutputPathBox.Text = Path.GetDirectoryName(files[0]) ?? "";
            if (string.IsNullOrWhiteSpace(ProjectRootPathBox.Text)) ProjectRootPathBox.Text = Path.GetDirectoryName(files[0]) ?? "";
            Log("INFO", $"Файл добавлен перетаскиванием: {files[0]}");
        }
    }

    private void CommonFaq_Click(object sender, RoutedEventArgs e) => ShowFaq("Общая справка", CommonFaqText);

    private void CurrentTabFaq_Click(object sender, RoutedEventArgs e)
    {
        string tab = MainTabs.SelectedItem is TabItem item ? item.Header?.ToString() ?? "" : "";
        string title = tab switch
        {
            "Конвертация" => "FAQ — Конвертация",
            "Реестр ресурсов" => "FAQ — Реестр ресурсов",
            "Персонажи" => "FAQ — Персонажи",
            "Аудио" => "FAQ — Аудио",
            "Журнал" => "FAQ — Журнал",
            "Профили" => "FAQ — Профили",
            _ => "FAQ"
        };
        ShowFaq(title, TabFaqText(tab));
    }

    private static void ShowFaq(string title, string content)
    {
        var window = new Window
        {
            Title = title,
            Width = 900,
            Height = 720,
            MinWidth = 640,
            MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(17, 23, 34)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(231, 234, 240)),
            Owner = Application.Current.MainWindow
        };

        var text = new TextBox
        {
            Text = content,
            IsReadOnly = true,
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 14,
            Padding = new Thickness(18),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 28, 39)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(231, 234, 240)),
            BorderThickness = new Thickness(0)
        };
        window.Content = text;
        window.ShowDialog();
    }

    private static string TabFaqText(string tab) => tab switch
    {
        "Конвертация" => ConversionFaqText,
        "Реестр ресурсов" => RegistryFaqText,
        "Персонажи" => CharactersFaqText,
        "Аудио" => AudioFaqText,
        "Журнал" => JournalFaqText,
        "Профили" => ProfilesFaqText,
        _ => CommonFaqText
    };

    private const string CommonFaqText = """
SCENARIOCONVERTER — ОБЩАЯ СПРАВКА

1. ЧТО ДЕЛАЕТ ПРОГРАММА
ScenarioConverter читает сценарный Markdown по выбранному профилю, проверяет разметку и при конвертации создаёт JSON сценария и/или реестр ресурсов. Программа не запускает игру, не проигрывает аудио и не отображает игровые сцены.

2. КАКИЕ ФАЙЛЫ ГДЕ ХРАНЯТСЯ
Папка приложения:
  ScenarioConverter.exe — приложение.
  Profiles/ — JSON-профили синтаксиса Markdown. Для RESONANCE используется RESONANCE_Markdown.json.
  Templates/ — встроенные файлы-шаблоны, в том числе тишина для аудиозаглушек.
  settings.json — последние пути и параметры интерфейса. Хранится рядом с exe.

Корень проекта (путь задаётся в поле «Корень проекта»):
  Data/CharacterCatalog.json — постоянные ID персонажей, их имена и псевдонимы.
  Placeholders/ — создаваемые программой временные файлы ресурсов.
  Папки Characters/, Frames/, Audio/ и любые другие — фактические ресурсы. Имена папок не обязательны: важен путь, записанный в реестре.

Папка результата (задаётся отдельно):
  ИМЯ_СЦЕНАРИЯ.json — основная структура сценария.
  ИМЯ_СЦЕНАРИЯ_RESOURCE_REGISTRY.json — реестр ресурсов.
  ИМЯ_СЦЕНАРИЯ_VALIDATION.json — отчёт последней проверки.

3. ОБЫЧНЫЙ ПОРЯДОК РАБОТЫ
1) Выберите исходный .md/.markdown/.txt.
2) Укажите папку результата.
3) Укажите корень проекта — папку, относительно которой записываются пути ресурсов и где лежит Data/.
4) Выберите профиль RESONANCE_Markdown.
5) При первом запуске проекта загрузите/создайте каталог персонажей и проверьте его.
6) Нажмите «Проверить». Это создаёт отчёт VALIDATION, но не основной JSON и не реестр.
7) Исправьте ошибки и предупреждения, которые требуют внимания.
8) Нажмите «Конвертировать». Отметьте, какие основные результаты создавать.
9) Вкладка «Реестр ресурсов»: назначьте пути, статусы и заметки, затем сохраните реестр.
10) Проверьте пути. При необходимости создайте заглушки.
11) Сделайте резервную копию сценария, каталога персонажей и реестра.

4. РАЗНИЦА МЕЖДУ ПРОВЕРКОЙ И КОНВЕРТАЦИЕЙ
«Проверить» разбирает Markdown и записывает *_VALIDATION.json. Основные JSON и реестр не пересоздаются.
«Конвертировать» выполняет тот же разбор и, если режим/настройки позволяют, записывает основной JSON и реестр.
Строгий режим: при ошибках основной JSON и реестр не создаются. Отчёт проверки сохраняется.
Нестрогий режим: допускается черновой результат с ошибками. Его нельзя считать готовым для runtime.

5. КАК СВЯЗАНЫ ТРИ ГЛАВНЫХ ДАННЫХ
Профиль определяет язык разметки: теги, типы выборов, эмоции, распознавание говорящих.
CharacterCatalog связывает авторские подписи говорящих с постоянной личностью.
Resource Registry связывает ID изображений/звуков/кадров с физическими файлами на диске.
Эти файлы не заменяют друг друга и не должны смешиваться.

6. ПУТИ И ПЕРЕНОС ПРОЕКТА
Пути ресурсов в реестре должны быть относительными к корню проекта, например Characters/Irena/neutral.png. Не привязывайте реестр к букве диска или папке конкретного пользователя.
Для переноса на другой компьютер скопируйте весь корень проекта, включая Data/, реестр, сценарии и фактические папки ресурсов. Отдельно перенесите папку приложения целиком вместе с Profiles/ и Templates/. settings.json можно перенести, но абсолютные пути в нём могут быть недействительны на другом компьютере — выберите пути заново.

7. ЧТО МОЖНО РЕДАКТИРОВАТЬ
Markdown — основной авторский источник.
CharacterCatalog.json — редактировать через вкладку «Персонажи» или аккуратно вручную при закрытой программе.
*_RESOURCE_REGISTRY.json — редактировать через вкладку реестра; вручную можно менять path/status/notes, но не удалять обязательные поля и не переименовывать resource_id без причины.
Profiles/*.json — менять только понимая схему профиля. Перед экспериментом создайте копию.
Основной JSON и VALIDATION.json — выходные файлы. Не редактируйте их как первичный источник: следующая конвертация перезапишет их.

8. РЕЗЕРВНОЕ КОПИРОВАНИЕ
Минимум: Markdown, Data/CharacterCatalog.json, актуальный *_RESOURCE_REGISTRY.json, папки ресурсов, используемый профиль. После существенных правок делайте отдельную копию папки проекта.
""";

    private const string ConversionFaqText = """
FAQ — КОНВЕРТАЦИЯ

Исходный файл: сценарный Markdown (.md, .markdown или .txt).
Результат: папка, куда записываются JSON-файлы. Это не обязательно корень проекта.
Корень проекта: база относительных путей ресурсов и место хранения Data/CharacterCatalog.json и Placeholders/.
Профиль: определяет синтаксис разметки. Для RESONANCE выбирайте RESONANCE_Markdown.

«Проверить» создаёт только *_VALIDATION.json. «Конвертировать» создаёт выбранные основные результаты. При строгом режиме любая ошибка блокирует основной JSON и реестр, но отчёт проверки сохраняется. Нестрогий режим создаёт черновые результаты с ошибками.

«Сохранять ручные данные реестра» переносит пользовательские path/status/notes и прочие ручные значения при обновлении реестра. Не отключайте эту опцию без понимания последствий.

После успешной конвертации проверьте статистику, журнал, реестр и физическое наличие ресурсов. Наличие JSON само по себе не означает, что все файлы ресурсов существуют.
""";

    private const string RegistryFaqText = """
FAQ — РЕЕСТР РЕСУРСОВ

Реестр — связка между ID, которые встречаются в сценарии, и файлами на диске.
Resource ID — стабильный ID ресурса. Тип и описание поступают из Markdown. Путь задаётся относительно корня проекта.
Статус — производственное состояние: unassigned, planned, in_progress, ready, missing, orphaned.
Происхождение markdown означает, что запись создана из сценария; manual — добавлена вручную.

При конвертации записи из Markdown обновляются. Ручные поля пути, статуса и заметок сохраняются, если включено сохранение ручных данных. Ресурс, исчезнувший из сценария, архивируется в orphaned_resources. Ручные записи не удаляются только потому, что на них нет ссылки в Markdown.

Выделите любую ячейку строки — справа автоматически появится предпросмотр изображения, если путь указывает на существующий PNG/JPG/JPEG/BMP/GIF. Для аудиофайлов изображение не показывается. Наличие файла и корректность пути проверяются кнопкой «Проверить пути».

«Создать заглушки» создаёт только отсутствующие файлы. Заглушка не заменяет существующий файл. После создания заглушек замените их настоящими ресурсами и повторно проверьте пути. Фильтр «Только заглушки» помогает найти временные файлы.

Ctrl+C копирует выделенные ячейки. Контекстное меню позволяет копировать ячейку, строку, ID или путь. После ручных изменений нажмите «Сохранить реестр».
""";

    private const string CharactersFaqText = """
FAQ — КАТАЛОГ ПЕРСОНАЖЕЙ

Файл: <корень проекта>/Data/CharacterCatalog.json.
При первом создании каталог заполняется начальными говорящими из SpeakerIds выбранного профиля. Далее каталог проекта хранится отдельно от профиля и реестра.

Постоянный ID (CharacterId): техническая идентичность, например CHAR_IRENA. Должен быть уникальным и стабильным. Не меняйте его после того, как на него начали ссылаться сценарии/данные.
Внутреннее имя (CanonicalName): основное имя личности для редактора и поиска.
Имя по умолчанию (DisplayName): базовая подпись для интерфейса. Авторская подпись в конкретной реплике сохраняется отдельно.
Псевдонимы (Aliases): другие подписи того же человека, разделённые точкой с запятой. Например: ИРЕНА; СОЛДАТ; ЖЕНЩИНА В ФОРМЕ.
Префикс портрета (PortraitPrefix): основа ID портретных ресурсов этого персонажа. Он должен соответствовать принятой в проекте схеме ID.
Только голос (VoiceOnly): отмечайте, если персонажу не нужен обычный портрет.
Заметки (Notes): редакторские пояснения; парсер не использует их как правила.

Как добавить: нажмите «Добавить персонажа», заполните постоянный ID, имя и псевдонимы, затем сохраните каталог. Изменения в ячейке фиксируются после перехода из неё; перед сохранением программа завершает редактирование таблицы.

Если в сценарии встречается неизвестный говорящий, появится предупреждение SPEAKER_NOT_IN_CATALOG и временный ID. Для стабильного результата добавьте его в каталог и повторите проверку/конвертацию.

Если одно временное обозначение относится к двум разным людям, не добавляйте одинаковый псевдоним обоим. Используйте уникальную подпись или явный ID в Markdown: ЖЕНЩИНА {CHAR_MINERVA}: реплика.
""";

    private const string AudioFaqText = """
FAQ — АУДИО

Вкладка «Аудио» — справочник формата, не аудиоредактор и не микшер. ScenarioConverter не проигрывает и не смешивает дорожки. Он разбирает команды из Markdown и экспортирует их в JSON; исполнение делает игровой runtime.

Пример:
[АУДИО: id="MUSIC_BAR"; действие="play"; канал="music"; повтор="true"; громкость="0.7"; fade_in_ms="1200"; поведение="replace"]
[АУДИО: id="SFX_GLASS_BREAK"; действие="play"; канал="sfx"; поведение="stack"]

Каналы:
music — музыка;
ambience — постоянная среда/фон;
sfx — разовые звуковые эффекты;
voice — голосовые файлы.

Действия: play (запуск), stop (остановка), fade_in (плавный запуск), fade_out (плавное затухание), crossfade (перекрёстный переход), set_volume (установка громкости), duck (временное приглушение фонового канала), wait (ожидание условия завершения), interrupt (прерывание по правилам runtime).

Параметры: громкость и приглушение — от 0 до 1; повтор=true — цикл; fade_in_ms/fade_out_ms — время перехода в миллисекундах; приоритет — число для разрешения конфликтов; поведение — stack/replace/ignore/queue; ожидать и прерывать — булевы параметры; длительность_ms — длительность временного действия.

Команда становится узлом audio_command внутри content и одновременно индексируется в корневом массиве audio_events. Сам файл звука регистрируется отдельно в *_RESOURCE_REGISTRY.json. В реестре ему нужно назначить относительный путь к реальному файлу.

Важно: конвертер проверяет синтаксис и диапазоны параметров, но не гарантирует, что игровой runtime реализует все политики, и не проверяет качество/декодируемость аудиофайла. Контракт runtime описан в Docs/AUDIO_RUNTIME_CONTRACT.md.
""";

    private const string ProfilesFaqText = """
FAQ — ПРОФИЛИ

Профиль — JSON-файл с правилами разбора сценарного Markdown. Он задаёт названия тегов, допустимые типы выборов, эмоции, правила говорящих и другие параметры парсера.

Профиль RESONANCE: Profiles/RESONANCE_Markdown.json рядом с исполняемым файлом. Не путайте профиль с CharacterCatalog.json: профиль описывает язык разметки, каталог — личности персонажей.

«Открыть папку профилей» показывает папку Profiles. «Открыть выбранный профиль» открывает JSON текущего профиля. «Создать копию» создаёт отдельный JSON, чтобы экспериментировать без изменения исходного RESONANCE_Markdown.json. «Обновить список» перечитывает JSON-файлы.

Для другого проекта создайте копию профиля и изменяйте её. Проверьте, что теги, ChoiceTypes и EmotionKeys согласованы с разметкой проекта. После изменения профиля выберите его заново и выполните проверку на тестовом Markdown.

Не переименовывайте произвольно ключи JSON, если не знаете, какой код парсера их использует. Сначала сделайте копию профиля. Если профиль не загружается, проверьте корректность JSON, обязательные массивы ChoiceTypes/EmotionKeys и журнал запуска.
""";

    private const string JournalFaqText = """
FAQ — ЖУРНАЛ

Журнал показывает сообщения запуска, проверки, конвертации, загрузки/сохранения реестра и ошибки.
INFO — обычное действие; SUCCESS — успешное завершение; WARN — предупреждение; ERROR — ошибка; DEBUG — диагностическая запись.

«Копировать всё» копирует журнал целиком. «Копировать ошибки» — только ERROR. «Копировать выбранное» — выделенные строки. «Копировать сводку» — компактный итог проверки. «Экспорт» сохраняет журнал в файл. «Очистить» удаляет записи только из текущего окна, не меняя файлы проекта.

Если обращаетесь за помощью, приложите сводку, относящиеся к ошибке строки журнала и точное имя исходного файла/профиля. Не отправляйте приватные или секретные данные.
""";

}
