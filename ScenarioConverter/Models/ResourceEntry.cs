using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ScenarioConverter.Models;

public sealed class ResourceEntry : INotifyPropertyChanged
{
    private string _path = "";
    private string _pathValidationState = "Unchecked";
    private string _pathValidationMessage = "Путь ещё не проверен.";

    public string ResourceId { get; set; } = "";
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";

    public string Path
    {
        get => _path;
        set
        {
            if (_path == value)
                return;

            _path = value ?? "";

            // После изменения пути предыдущая проверка больше недействительна.
            SetPathValidation(
                "Unchecked",
                "Путь изменён. Требуется повторная проверка.");

            OnPropertyChanged();
        }
    }

    public string Status { get; set; } = "unassigned";
    public string Notes { get; set; } = "";

    public string PathValidationState
    {
        get => _pathValidationState;
        private set
        {
            if (_pathValidationState == value)
                return;

            _pathValidationState = value;
            OnPropertyChanged();
        }
    }

    public string PathValidationMessage
    {
        get => _pathValidationMessage;
        private set
        {
            if (_pathValidationMessage == value)
                return;

            _pathValidationMessage = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetPathValidation(string state, string message)
    {
        PathValidationState = state;
        PathValidationMessage = message;
    }

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}