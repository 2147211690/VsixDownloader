using System.IO;

namespace VsixDownloader.ViewModels;

public sealed class DownloadItem : ObservableObject
{
    public const string StatusWaiting = "等待中";
    public const string StatusDownloading = "下载中";
    public const string StatusCompleted = "完成";
    public const string StatusFailed = "失败";
    public const string StatusCanceled = "已取消";

    public required string ExtensionId { get; init; }
    public required string Version { get; init; }
    public required string Platform { get; init; }
    public required string Url { get; init; }
    public string? Sha256 { get; init; }

    private string _filePath = "";
    public required string FilePath
    {
        get => _filePath;
        set
        {
            if (!Set(ref _filePath, value)) return;
            OnPropertyChanged(nameof(FileName));
            OnPropertyChanged(nameof(Subtitle));
        }
    }

    public string Title => $"{ExtensionId}  {Version}";
    public string Subtitle => $"{Platform} · {FileName}";
    public string FileName => Path.GetFileName(FilePath);

    private string _status = StatusWaiting;
    public string Status
    {
        get => _status;
        set
        {
            if (!Set(ref _status, value)) return;
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsFinished));
            OnPropertyChanged(nameof(IsWaiting));
            OnPropertyChanged(nameof(IsCompleted));
            OnPropertyChanged(nameof(IsFailed));
            OnPropertyChanged(nameof(IsCanceled));
        }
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
        set
        {
            if (!Set(ref _isDone, value)) return;
            OnPropertyChanged(nameof(IsFinished));
        }
    }

    /// <summary>当前是否正在下载（下载中的条目不允许从队列移除）。</summary>
    public bool IsActive => Status == StatusDownloading;

    public bool IsWaiting => Status == StatusWaiting;
    public bool IsCompleted => Status == StatusCompleted;
    public bool IsFailed => Status == StatusFailed;
    public bool IsCanceled => Status == StatusCanceled;

    /// <summary>已完成，或因失败 / 取消而结束，可从队列清理。</summary>
    public bool IsFinished => IsDone || Status is StatusFailed or StatusCanceled;
}
