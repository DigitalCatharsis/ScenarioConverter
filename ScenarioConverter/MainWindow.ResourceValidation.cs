using System.IO;
using System.Windows;
using System.Windows.Controls;
using MediaBrushes = System.Windows.Media.Brushes;

namespace ScenarioConverter;

public partial class MainWindow
{
    private void ValidateRegistryPaths_Click(
        object sender,
        RoutedEventArgs e)
    {
        ValidateRegistryPathsForUi();
    }

    private void ValidateRegistryPathsForUi()
    {
        if (ResourceEntries.Count == 0)
        {
            RegistryValidationText.Text = "Нет ресурсов для проверки.";
            RegistryValidationText.Foreground = MediaBrushes.LightSlateGray;
            return;
        }

        RegistryGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        RegistryGrid.CommitEdit(DataGridEditingUnit.Row, true);

        string rootPath;

        try
        {
            rootPath = NormalizePath(ProjectRootPathBox.Text);
        }
        catch (Exception ex)
        {
            MarkAllPathsInvalid(
                $"Некорректная корневая папка: {ex.Message}");
            return;
        }

        if (string.IsNullOrWhiteSpace(rootPath))
        {
            MarkAllPathsInvalid(
                "Не указана корневая папка проекта.");
            return;
        }

        if (!Directory.Exists(rootPath))
        {
            MarkAllPathsInvalid(
                $"Корневая папка не существует: {rootPath}");
            return;
        }

        int checkedCount = 0;
        int foundCount = 0;
        int missingCount = 0;
        int invalidCount = 0;
        int emptyCount = 0;

        foreach (var entry in ResourceEntries)
        {
            if (string.IsNullOrWhiteSpace(entry.Path))
            {
                entry.SetPathValidation(
                    "Empty",
                    "Путь к файлу не указан.");

                emptyCount++;
                continue;
            }

            checkedCount++;

            try
            {
                string relativePath = NormalizeResourcePath(
                    entry.Path,
                    rootPath);

                string fullPath = Path.GetFullPath(
                    Path.Combine(
                        rootPath,
                        relativePath.Replace(
                            '/',
                            Path.DirectorySeparatorChar)));

                if (File.Exists(fullPath))
                {
                    entry.SetPathValidation(
                        "Found",
                        $"Файл найден: {fullPath}");

                    foundCount++;
                }
                else if (Directory.Exists(fullPath))
                {
                    entry.SetPathValidation(
                        "Invalid",
                        $"Вместо файла указан каталог: {fullPath}");

                    invalidCount++;

                    Log(
                        "WARN",
                        $"Ресурс {entry.ResourceId}: путь указывает на каталог — {fullPath}");
                }
                else
                {
                    entry.SetPathValidation(
                        "Missing",
                        $"Файл не найден: {fullPath}");

                    missingCount++;

                    Log(
                        "WARN",
                        $"Ресурс {entry.ResourceId}: файл не найден — {fullPath}");
                }
            }
            catch (Exception ex)
            {
                entry.SetPathValidation(
                    "Invalid",
                    $"Некорректный путь: {ex.Message}");

                invalidCount++;

                Log(
                    "WARN",
                    $"Ресурс {entry.ResourceId}: некорректный путь — {ex.Message}");
            }
        }

        RegistryValidationText.Text =
            $"Проверено: {checkedCount}  |  " +
            $"Найдено: {foundCount}  |  " +
            $"Отсутствует: {missingCount}  |  " +
            $"Некорректно: {invalidCount}  |  " +
            $"Без пути: {emptyCount}";

        if (missingCount == 0 && invalidCount == 0)
        {
            RegistryValidationText.Foreground = MediaBrushes.LightGreen;

            Log(
                "SUCCESS",
                $"Проверка путей завершена. Найдено файлов: {foundCount}; без пути: {emptyCount}.");
        }
        else
        {
            RegistryValidationText.Foreground = MediaBrushes.Gold;

            Log(
                "WARN",
                $"Проверка путей завершена. Найдено: {foundCount}; отсутствует: {missingCount}; некорректно: {invalidCount}; без пути: {emptyCount}.");
        }
    }

    private void MarkAllPathsInvalid(string message)
    {
        int affectedCount = 0;

        foreach (var entry in ResourceEntries)
        {
            if (string.IsNullOrWhiteSpace(entry.Path))
            {
                entry.SetPathValidation(
                    "Empty",
                    "Путь к файлу не указан.");

                continue;
            }

            entry.SetPathValidation(
                "Invalid",
                message);

            affectedCount++;
        }

        RegistryValidationText.Text = message;
        RegistryValidationText.Foreground = MediaBrushes.OrangeRed;

        Log("WARN", message);
        Log(
            "WARN",
            $"Проверка путей не выполнена. Затронуто ресурсов: {affectedCount}.");
    }
}