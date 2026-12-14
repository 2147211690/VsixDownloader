using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VsixDownloader.Models;
using VsixDownloader.Services;

namespace VsixDownloader.ViewModels;

public sealed class MainWindowViewModel : ObservableObject
{
    // 搜索结果只带最新版本；完整历史版本按需拉取，一次只多显示一页。
    private const int InitialVersionCount = 5;
    private const int VersionPageSize = 20;

    private readonly MarketplaceClient _client = new();
    private readonly List<PackageVariant> _variants = [];
    private readonly List<string> _allVersions = [];
    private int _visibleVersionCount = InitialVersionCount;
    private bool _allVersionsLoaded;
    private bool _loadingAllVersions;
    private bool _isSearching;
    private bool _isDownloading;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _loadCts;

    public MainWindowViewModel()
    {
        DownloadDirectory = KnownFolders.GetDownloadsDirectory();

        SearchCommand = new AsyncRelayCommand(SearchAsync, () => !_isSearching && !string.IsNullOrWhiteSpace(SearchText));
        AddCommand = new RelayCommand(AddToQueue, () => SelectedVariant is not null);
        StartCommand = new AsyncRelayCommand(StartAsync, () => !_isDownloading && Queue.Any(q => !q.IsDone));
        CancelCommand = new RelayCommand(Cancel, () => _isDownloading);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        ClearFinishedCommand = new RelayCommand(ClearFinished, () => Queue.Any(q => q.IsFinished));
        RemoveItemCommand = new RelayCommand<DownloadItem>(RemoveItem, item => !item.IsActive);
        LoadMoreVersionsCommand = new AsyncRelayCommand(LoadMoreVersionsAsync, () => !_loadingAllVersions && HasMoreVersions);
    }

    public ObservableCollection<ExtensionSummary> SearchResults { get; } = [];
    public ObservableCollection<string> Versions { get; } = [];
    public ObservableCollection<string> Platforms { get; } = [];
    public ObservableCollection<DownloadItem> Queue { get; } = [];

    private string _searchText = "csharp";
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value)) SearchCommand.RaiseCanExecuteChanged();
        }
    }

    private ExtensionSummary? _selectedExtension;
    public ExtensionSummary? SelectedExtension
    {
        get => _selectedExtension;
        set
        {
            if (!Set(ref _selectedExtension, value)) return;
            BeginLoadVariants(value);
        }
    }

    private string? _selectedVersion;
    public string? SelectedVersion
    {
        get => _selectedVersion;
        set
        {
            if (!Set(ref _selectedVersion, value)) return;
            RefreshPlatforms();
        }
    }

    /// <summary>版本号过滤关键字：只展示包含该文本的版本；输入时若还没拉过完整列表，会顺带拉取一次。</summary>
    private string _versionFilter = "";
    public string VersionFilter
    {
        get => _versionFilter;
        set
        {
            if (!Set(ref _versionFilter, value)) return;
            _visibleVersionCount = InitialVersionCount;
            RefreshVersions();

            if (VersionFilter.Trim().Length > 0 && !_allVersionsLoaded)
                _ = EnsureAllVersionsAsync();
        }
    }

    /// <summary>提示当前版本列表的来源：未加载完整列表时只显示最新版本。</summary>
    public string VersionsHint => _loadingAllVersions
        ? "正在加载完整版本…"
        : _allVersions.Count == 0
            ? ""
            : VersionFilter.Trim().Length > 0
                ? $"匹配 {MatchedVersions().Count} / {_allVersions.Count}，显示 {Versions.Count}"
                : _allVersionsLoaded
                    ? $"{Versions.Count} / {_allVersions.Count} 个版本"
                    : "仅最新版本";

    /// <summary>本地还有没展开的版本，或者完整版本列表还没拉取。</summary>
    public bool HasMoreVersions => !_allVersionsLoaded || Versions.Count < MatchedVersions().Count;

    private string? _selectedPlatform;
    public string? SelectedPlatform
    {
        get => _selectedPlatform;
        set
        {
            if (!Set(ref _selectedPlatform, value)) return;
            OnPropertyChanged(nameof(SelectedVariant));
            OnPropertyChanged(nameof(SelectionSummary));
            AddCommand.RaiseCanExecuteChanged();
        }
    }

    public PackageVariant? SelectedVariant =>
        _variants.FirstOrDefault(v => v.Version == SelectedVersion && v.Platform == SelectedPlatform);

    public string SelectionSummary => SelectedVariant is { } v
        ? $"下载地址：{v.AssetUrl}\nSHA-256：{v.Sha256 ?? "（Gallery 未提供）"}"
        : "请选择版本与平台";

    private string _downloadDirectory = "";
    public string DownloadDirectory
    {
        get => _downloadDirectory;
        set
        {
            if (!Set(ref _downloadDirectory, value)) return;
            RefreshQueuedFilePaths();
        }
    }

    private decimal _connections = 8;
    public decimal Connections
    {
        get => _connections;
        set => Set(ref _connections, Math.Clamp(value, 1, 16));
    }

    private bool _verifyHash = true;
    public bool VerifyHash
    {
        get => _verifyHash;
        set => Set(ref _verifyHash, value);
    }

    public bool IsDownloading => _isDownloading;

    private string _statusText = "输入关键字搜索 Marketplace 扩展，选定版本与平台后加入队列。";
    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    public bool IsQueueEmpty => Queue.Count == 0;

    public Func<Task<string?>>? FolderPicker { get; set; }

    public AsyncRelayCommand SearchCommand { get; }
    public RelayCommand AddCommand { get; }
    public AsyncRelayCommand StartCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand ClearFinishedCommand { get; }
    public RelayCommand<DownloadItem> RemoveItemCommand { get; }
    public AsyncRelayCommand LoadMoreVersionsCommand { get; }

    private async Task SearchAsync()
    {
        _isSearching = true;
        SearchCommand.RaiseCanExecuteChanged();

        try
        {
            StatusText = $"正在搜索 “{SearchText.Trim()}” …";

            var results = await _client.SearchAsync(SearchText.Trim(), CancellationToken.None);

            SearchResults.Clear();
            foreach (var item in results) SearchResults.Add(item);

            SelectedExtension = SearchResults.FirstOrDefault();
            StatusText = SearchResults.Count == 0
                ? "没有匹配的扩展，换个关键字试试。"
                : $"找到 {SearchResults.Count} 个扩展，选择其中一个查看可下载的版本与平台。";
        }
        catch (Exception ex)
        {
            StatusText = "搜索失败：" + ex.Message;
        }
        finally
        {
            _isSearching = false;
            SearchCommand.RaiseCanExecuteChanged();
        }
    }

    private void BeginLoadVariants(ExtensionSummary? summary)
    {
        var oldLoadCts = _loadCts;
        _loadCts = null;
        oldLoadCts?.Cancel();

        _loadingAllVersions = false;
        _variants.Clear();
        _allVersions.Clear();
        _allVersionsLoaded = false;
        _visibleVersionCount = InitialVersionCount;
        _versionFilter = "";
        OnPropertyChanged(nameof(VersionFilter));
        Versions.Clear();
        Platforms.Clear();
        SelectedVersion = null;
        SelectedPlatform = null;

        if (summary is null)
        {
            OnPropertyChanged(nameof(VersionsHint));
            OnPropertyChanged(nameof(HasMoreVersions));
            LoadMoreVersionsCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(SelectedVariant));
            OnPropertyChanged(nameof(SelectionSummary));
            AddCommand.RaiseCanExecuteChanged();
            return;
        }

        // 搜索结果里已带最新版本的包信息，先用它填好界面，完整历史版本等用户点“加载更多”再请求。
        _variants.AddRange(summary.Variants);
        _allVersions.AddRange(summary.Variants
            .Select(v => v.Version)
            .Distinct()
            .OrderByDescending(v => v, VersionComparer.Instance));

        _loadCts = new CancellationTokenSource();
        RefreshVersions();
        StatusText = "已加载最新版本的包信息；需要历史版本时点“加载更多”或输入版本号。";
    }

    /// <summary>按需拉取该扩展的全部历史版本 / 全部平台（搜索结果只带最新一版）。</summary>
    private async Task EnsureAllVersionsAsync()
    {
        if (_allVersionsLoaded || _loadingAllVersions || SelectedExtension is not { } summary) return;

        var cts = _loadCts;
        if (cts is null || cts.IsCancellationRequested)
        {
            cts = new CancellationTokenSource();
            _loadCts = cts;
        }

        var extensionId = summary.ExtensionId;

        try
        {
            _loadingAllVersions = true;
            OnPropertyChanged(nameof(VersionsHint));
            LoadMoreVersionsCommand.RaiseCanExecuteChanged();
            StatusText = $"正在加载 {extensionId} 的完整版本列表…";

            var variants = await _client.GetAllVersionsAsync(extensionId, cts.Token);
            if (!ReferenceEquals(_loadCts, cts) || cts.IsCancellationRequested) return;

            _variants.Clear();
            _variants.AddRange(variants);

            _allVersions.Clear();
            _allVersions.AddRange(variants
                .Select(v => v.Version)
                .Distinct()
                .OrderByDescending(v => v, VersionComparer.Instance));

            _allVersionsLoaded = true;
            _visibleVersionCount = Math.Max(_visibleVersionCount, VersionPageSize);
            RefreshVersions();

            StatusText = $"已加载 {_allVersions.Count} 个版本、{variants.Count} 个 (版本, 平台) 包；当前显示 {Versions.Count} 个。";
        }
        catch (OperationCanceledException)
        {
            // 用户切换了搜索结果，忽略
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_loadCts, cts))
                StatusText = "加载版本失败：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                _loadingAllVersions = false;
                OnPropertyChanged(nameof(VersionsHint));
                LoadMoreVersionsCommand.RaiseCanExecuteChanged();
            }
            cts.Dispose();
        }
    }

    private List<string> MatchedVersions()
    {
        var filter = VersionFilter.Trim();
        if (filter.Length == 0) return _allVersions;
        return _allVersions.Where(v => v.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>按当前过滤条件与展开数量，重建可见版本列表。</summary>
    private void RefreshVersions()
    {
        var previous = SelectedVersion;

        Versions.Clear();
        foreach (var version in MatchedVersions().Take(_visibleVersionCount))
            Versions.Add(version);

        SelectedVersion = previous is not null && Versions.Contains(previous)
            ? previous
            : Versions.FirstOrDefault();

        // SelectedVersion 未变化时 setter 不会刷新平台，这里补一次。
        RefreshPlatforms();

        OnPropertyChanged(nameof(VersionsHint));
        OnPropertyChanged(nameof(HasMoreVersions));
        LoadMoreVersionsCommand.RaiseCanExecuteChanged();
    }

    private async Task LoadMoreVersionsAsync()
    {
        // 第一次点“加载更多”才去拉完整版本列表，之后只是把已拿到的版本多展开一页。
        if (!_allVersionsLoaded)
        {
            await EnsureAllVersionsAsync();
            return;
        }

        _visibleVersionCount += VersionPageSize;
        RefreshVersions();
    }

    private void RefreshPlatforms()
    {
        var previous = SelectedPlatform;
        Platforms.Clear();

        var list = _variants
            .Where(v => v.Version == SelectedVersion)
            .Select(v => v.Platform)
            .Distinct()
            .OrderByDescending(p => p == "win32-x64")
            .ThenBy(p => p, StringComparer.Ordinal);

        foreach (var platform in list) Platforms.Add(platform);

        SelectedPlatform = Platforms.Contains(previous ?? "")
            ? previous
            : Platforms.FirstOrDefault(p => p == "win32-x64") ?? Platforms.FirstOrDefault();

        OnPropertyChanged(nameof(SelectedVariant));
        OnPropertyChanged(nameof(SelectionSummary));
        AddCommand.RaiseCanExecuteChanged();
    }

    private void AddToQueue()
    {
        if (SelectedVariant is not { } variant) return;
        if (Queue.Any(q => q.ExtensionId == variant.ExtensionId
                           && q.Version == variant.Version
                           && q.Platform == variant.Platform))
        {
            StatusText = "该版本 / 平台已在队列中。";
            return;
        }

        var directory = DownloadDirectory.Trim();
        if (directory.Length == 0)
        {
            StatusText = "请先设置下载目录。";
            return;
        }

        try
        {
            Directory.CreateDirectory(directory);

            var fileName = BuildFileName(variant.ExtensionId, variant.Version, variant.Platform);
            Queue.Add(new DownloadItem
            {
                ExtensionId = variant.ExtensionId,
                Version = variant.Version,
                Platform = variant.Platform,
                Url = variant.AssetUrl,
                Sha256 = variant.Sha256,
                FilePath = Path.Combine(directory, fileName),
            });

            NotifyQueueChanged();
            StatusText = $"已加入队列：{fileName}";
        }
        catch (Exception ex)
        {
            StatusText = "无法加入队列：" + ex.Message;
        }
    }

    private async Task StartAsync()
    {
        var pending = Queue.Where(q => !q.IsDone).ToList();
        if (pending.Count == 0) return;

        var directory = DownloadDirectory.Trim();
        if (directory.Length == 0)
        {
            StatusText = "请先设置下载目录。";
            return;
        }

        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex)
        {
            StatusText = "下载目录无效：" + ex.Message;
            return;
        }

        using var cts = new CancellationTokenSource();
        _cts = cts;
        _isDownloading = true;
        NotifyQueueChanged();
        CancelCommand.RaiseCanExecuteChanged();

        var succeeded = 0;
        var failed = 0;

        try
        {
            foreach (var item in pending)
            {
                if (cts.IsCancellationRequested) break;
                if (!Queue.Contains(item)) continue;

                // 开始前统一刷新路径与状态，便于重试之前取消 / 失败的条目。
                item.FilePath = Path.Combine(directory, BuildFileName(item.ExtensionId, item.Version, item.Platform));
                item.Status = DownloadItem.StatusWaiting;
                item.Progress = 0;
                item.Speed = "";
                item.IsDone = false;
            }
            NotifyQueueChanged();

            foreach (var item in pending)
            {
                cts.Token.ThrowIfCancellationRequested();
                if (!Queue.Contains(item)) continue;

                item.Status = DownloadItem.StatusDownloading;
                item.Progress = 0;
                item.Speed = "";
                NotifyQueueChanged();

                var progress = new Progress<DownloadProgress>(p =>
                {
                    if (item.Status != DownloadItem.StatusDownloading) return;
                    item.Progress = p.Percent;
                    item.Speed = $"{FormatSize((long)p.BytesPerSecond)}/s   {FormatSize(p.Received)} / {FormatSize(p.Total)}";
                    StatusText = $"{item.FileName}  {p.Percent:F1}%";
                });

                try
                {
                    await ChunkedDownloader.DownloadAsync(
                        item.Url,
                        item.FilePath,
                        (int)Connections,
                        VerifyHash ? item.Sha256 : null,
                        progress,
                        cts.Token);

                    item.Progress = 100;
                    item.Status = DownloadItem.StatusCompleted;
                    item.Speed = "";
                    item.IsDone = true;
                    succeeded++;
                    StatusText = $"完成：{item.FilePath}";
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    item.Status = DownloadItem.StatusCanceled;
                    item.Speed = "";
                    throw;
                }
                catch (Exception ex)
                {
                    item.Status = DownloadItem.StatusFailed;
                    item.Speed = "";
                    failed++;
                    StatusText = $"失败：{item.FileName} — {ex.Message}";
                }
                finally
                {
                    NotifyQueueChanged();
                }
            }

            StatusText = failed == 0
                ? $"全部任务已完成（{succeeded} 个）。"
                : $"完成 {succeeded} 个，失败 {failed} 个；可点击“开始下载”重试失败项。";
        }
        catch (OperationCanceledException)
        {
            foreach (var item in Queue.Where(q => q.IsActive))
            {
                item.Status = DownloadItem.StatusCanceled;
                item.Speed = "";
            }
            StatusText = "已取消；未完成的条目保留在队列中，可再次点击“开始下载”。";
        }
        finally
        {
            _cts = null;
            _isDownloading = false;
            NotifyQueueChanged();
            CancelCommand.RaiseCanExecuteChanged();
        }
    }

    private void Cancel()
    {
        _cts?.Cancel();
        if (_isDownloading) StatusText = "正在取消…";
    }

    private void OpenFolder()
    {
        var directory = DownloadDirectory.Trim();
        if (directory.Length == 0)
        {
            StatusText = "请先设置下载目录。";
            return;
        }

        try
        {
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo("explorer.exe", directory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText = "无法打开目录：" + ex.Message;
        }
    }

    private void ClearFinished()
    {
        var finished = Queue.Where(q => q.IsFinished).ToList();
        foreach (var item in finished)
            Queue.Remove(item);

        NotifyQueueChanged();
        if (finished.Count > 0)
            StatusText = $"已清除 {finished.Count} 个已结束任务。";
    }

    private void RemoveItem(DownloadItem item)
    {
        if (item.IsActive) return;
        if (!Queue.Remove(item)) return;

        NotifyQueueChanged();
        StatusText = $"已从队列移除：{item.FileName}";
    }

    private void NotifyQueueChanged()
    {
        OnPropertyChanged(nameof(IsQueueEmpty));
        StartCommand.RaiseCanExecuteChanged();
        ClearFinishedCommand.RaiseCanExecuteChanged();
        RemoveItemCommand.RaiseCanExecuteChanged();
    }

    private void RefreshQueuedFilePaths()
    {
        var directory = DownloadDirectory.Trim();
        if (directory.Length == 0) return;

        foreach (var item in Queue)
        {
            if (item.IsDone || item.IsActive) continue;
            item.FilePath = Path.Combine(directory, BuildFileName(item.ExtensionId, item.Version, item.Platform));
        }
    }

    private static string BuildFileName(string extensionId, string version, string platform)
        => $"{extensionId}-{version}-{platform}.vsix";

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }
}
