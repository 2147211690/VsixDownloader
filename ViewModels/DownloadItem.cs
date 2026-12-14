using System.IO;

namespace VsixDownloader.ViewModels;

public sealed class DownloadItem : ObservableObject
{
    public required string ExtensionId { get; init; }
    public required string Version { get; init; }
    public required string Platform { get; init; }
    public required string Url { get; init; }
    public string? Sha256 { get; init; }
    public required string FilePath { get; init; }

    public string Title => $"{ExtensionId}  {Version}";
    public string Subtitle => $"{Platform} · {FileName}";
    public string FileName => Path.GetFileName(FilePath);

    private string _status = "等待中";
    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    private double _progress;
    public double Progress
    {
        get => _progress;
        set => Set(ref _progress, value);
    }

    private string _speed = "";
    public string Speed
    {
        get => _speed;
        set => Set(ref _speed, value);
    }

    private bool _isDone;
    public bool IsDone
    {
        get => _isDone;
        set => Set(ref _isDone, value);
    }
}
