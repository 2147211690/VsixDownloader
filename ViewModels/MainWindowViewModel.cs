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
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _loadCts;

    public MainWindowViewModel()
    {
        DownloadDirectory = KnownFolders.GetDownloadsDirectory();

        SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(SearchText));
        AddCommand = new RelayCommand(AddToQueue, () => !IsBusy && SelectedVariant is not null);
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsBusy && Queue.Any(q => !q.IsDone));
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        ClearDoneCommand = new RelayCommand(ClearDone, () => Queue.Any(q => q.IsDone));
        LoadMoreVersionsCommand = new AsyncRelayCommand(LoadMoreVersionsAsync, () => !IsBusy && HasMoreVersions);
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

            if (!_allVersionsLoaded) _ = EnsureAllVersionsAsync();
        }
    }

    /// <summary>提示当前版本列表的来源：未加载完整列表时只显示最新版本。</summary>
    public string VersionsHint => _allVersions.Count == 0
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
        set => Set(ref _downloadDirectory, value);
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

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            SearchCommand.RaiseCanExecuteChanged();
            AddCommand.RaiseCanExecuteChanged();
            StartCommand.RaiseCanExecuteChanged();
            CancelCommand.RaiseCanExecuteChanged();
            LoadMoreVersionsCommand.RaiseCanExecuteChanged();
        }
    }

    private string _statusText = "输入关键字搜索 Marketplace 扩展，选定版本与平台后加入队列。";
    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    public Func<Task<string?>>? FolderPicker { get; set; }

    public AsyncRelayCommand SearchCommand { get; }
    public RelayCommand AddCommand { get; }
    public AsyncRelayCommand StartCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand ClearDoneCommand { get; }
    public AsyncRelayCommand LoadMoreVersionsCommand { get; }

    private async Task SearchAsync()
    {
        try
        {
            IsBusy = true;
            StatusText = $"正在搜索 “{SearchText}” …";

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
            IsBusy = false;
        }
    }

    private void BeginLoadVariants(ExtensionSummary? summary)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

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
            IsBusy = true;
            StatusText = $"正在加载 {extensionId} 的完整版本列表…";

            var variants = await _client.GetAllVersionsAsync(extensionId, cts.Token);
            if (cts.IsCancellationRequested) return;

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
            StatusText = "加载版本失败：" + ex.Message;
        }
        finally
        {
            _loadingAllVersions = false;
            if (ReferenceEquals(_loadCts, cts)) IsBusy = false;
            LoadMoreVersionsCommand.RaiseCanExecuteChanged();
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
        if (Queue.Any(q => q.ExtensionId == variant.ExtensionId && q.Version == variant.Version && q.Platform == variant.Platform))
        {
            StatusText = "该版本 / 平台已在队列中。";
            return;
        }

        if (!Directory.Exists(DownloadDirectory))
            Directory.CreateDirectory(DownloadDirectory);

        var fileName = $"{variant.ExtensionId}-{variant.Version}-{variant.Platform}.vsix";
        Queue.Add(new DownloadItem
        {
            ExtensionId = variant.ExtensionId,
            Version = variant.Version,
            Platform = variant.Platform,
            Url = variant.AssetUrl,
            Sha256 = variant.Sha256,
            FilePath = Path.Combine(DownloadDirectory, fileName),
        });

        StartCommand.RaiseCanExecuteChanged();
        ClearDoneCommand.RaiseCanExecuteChanged();
        StatusText = $"已加入队列：{fileName}";
    }

    private async Task StartAsync()
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsBusy = true;

        try
        {
            foreach (var item in Queue.Where(q => !q.IsDone).ToList())
            {
                cts.Token.ThrowIfCancellationRequested();

                item.Status = "下载中";
                item.Progress = 0;
                item.Speed = "";

                var progress = new Progress<DownloadProgress>(p =>
                {
                    item.Progress = p.Percent;
                    item.Speed = $"{FormatSize((long)p.BytesPerSecond)}/s   {FormatSize(p.Received)} / {FormatSize(p.Total)}";
                    StatusText = $"{item.FileName}  {p.Percent:F1}%";
                });

                await ChunkedDownloader.DownloadAsync(
                    item.Url,
                    item.FilePath,
                    (int)Connections,
                    VerifyHash ? item.Sha256 : null,
                    progress,
                    cts.Token);

                item.Status = "完成";
                item.Progress = 100;
                item.Speed = "";
                item.IsDone = true;
                StatusText = $"完成：{item.FilePath}";
            }

            StatusText = "全部任务已完成。";
        }
        catch (OperationCanceledException)
        {
            foreach (var item in Queue.Where(q => !q.IsDone && q.Status == "下载中"))
                item.Status = "已取消";
            StatusText = "已取消。";
        }
        catch (Exception ex)
        {
            var current = Queue.FirstOrDefault(q => q.Status == "下载中");
            if (current is not null)
            {
                current.Status = "失败";
                current.Speed = "";
            }
            StatusText = "下载失败：" + ex.Message;
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            StartCommand.RaiseCanExecuteChanged();
            ClearDoneCommand.RaiseCanExecuteChanged();
        }
    }

    private void Cancel()
    {
        _cts?.Cancel();
        StatusText = "正在取消…";
    }

    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(DownloadDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", DownloadDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText = "无法打开目录：" + ex.Message;
        }
    }

    private void ClearDone()
    {
        foreach (var item in Queue.Where(q => q.IsDone).ToList())
            Queue.Remove(item);
        ClearDoneCommand.RaiseCanExecuteChanged();
        StartCommand.RaiseCanExecuteChanged();
    }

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
