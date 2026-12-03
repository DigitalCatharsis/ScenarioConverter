using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ScenarioConverter.Models;

public sealed class ResourceEntry : INotifyPropertyChanged
{
    private string _path = "";
    private string _status = "unassigned";
    private string _notes = "";
    private string _pathValidationState = "Unverified";
    private string _pathValidationMessage = "Путь ещё не проверен.";
    private bool _isPlaceholder;

    public string ResourceId { get; set; } = "";
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    public string Path { get => _path; set { if (Set(ref _path, value ?? "")) { IsPlaceholder = false; PlaceholderSha256 = ""; PathValidationState = "Unverified"; PathValidationMessage = "Путь изменён. Выполните проверку."; } } }
    public string Status { get => _status; set => Set(ref _status, value ?? "unassigned"); }
    public string Notes { get => _notes; set => Set(ref _notes, value ?? ""); }
    public string Origin { get; set; } = "markdown";
    public string Category { get; set; } = "";
    public string SpeakerId { get; set; } = "";
    public string Emotion { get; set; } = "";
    public bool IsPlaceholder { get => _isPlaceholder; set => Set(ref _isPlaceholder, value); }
    public string PlaceholderSha256 { get; set; } = "";
    public bool IsArchived { get; set; }
    public string PathValidationState { get => _pathValidationState; set => Set(ref _pathValidationState, value); }
    public string PathValidationMessage { get => _pathValidationMessage; set => Set(ref _pathValidationMessage, value); }

    public event PropertyChangedEventHandler? PropertyChanged;
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
