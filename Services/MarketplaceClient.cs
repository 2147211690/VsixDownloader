using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VsixDownloader.Models;

namespace VsixDownloader.Services;

/// <summary>Visual Studio Marketplace Gallery 查询客户端（只取元数据，不下载）。</summary>
public sealed class MarketplaceClient
{
    private const string QueryUrl = "https://marketplace.visualstudio.com/_apis/public/gallery/extensionquery";

    // Gallery flags：512 = IncludeLatestVersionOnly，去掉它才会返回全部历史版本。
    private const int FlagsLatestOnly = 951;
    private const int FlagsAllVersions = 439;

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 32,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(120) };
    }

    /// <summary>按关键字搜索 Marketplace 上的 VS Code 扩展（包索引）。</summary>
    public async Task<IReadOnlyList<ExtensionSummary>> SearchAsync(string keyword, CancellationToken ct)
    {
        var payload = await QueryAsync(new GalleryQueryRequest
        {
            Filters =
            [
                new FilterNode
                {
                    Criteria = [new Criterion { FilterType = 10, Value = keyword }], // 10 = SearchText
                    PageNumber = 1,
                    PageSize = 20,
                    SortBy = 0,
                    SortOrder = 0,
                }
            ],
            AssetTypes = ["Microsoft.VisualStudio.Services.VSIXPackage"],
            Flags = FlagsLatestOnly,
        }, ct);

        var summaries = new List<ExtensionSummary>();
        foreach (var extension in payload.Results?.FirstOrDefault()?.Extensions ?? [])
        {
            var publisher = extension.Publisher?.PublisherName ?? "";
            var name = extension.ExtensionName ?? "";
            if (name.Length == 0) continue;

            var id = $"{publisher}.{name}";
            var variants = BuildVariants(id, extension);
            if (variants.Count == 0) continue;

            summaries.Add(new ExtensionSummary
            {
                ExtensionId = id,
                DisplayName = extension.DisplayName ?? name,
                Publisher = publisher,
                ShortDescription = extension.ShortDescription ?? "",
                Installs = (long)(extension.Statistics?.FirstOrDefault(s => s.StatisticName == "install")?.Value ?? 0),
                Variants = variants,
            });
        }

        return summaries;
    }

    /// <summary>取某个扩展的全部历史版本与全部平台（不带 IncludeLatestVersionOnly）。</summary>
    public async Task<IReadOnlyList<PackageVariant>> GetAllVersionsAsync(string extensionId, CancellationToken ct)
    {
        var payload = await QueryAsync(new GalleryQueryRequest
        {
            Filters =
            [
                new FilterNode
                {
                    Criteria = [new Criterion { FilterType = 7, Value = extensionId }], // 7 = ExtensionName
                    PageNumber = 1,
                    PageSize = 1,
                    SortBy = 0,
                    SortOrder = 0,
                }
            ],
            AssetTypes = ["Microsoft.VisualStudio.Services.VSIXPackage"],
            Flags = FlagsAllVersions,
        }, ct);

        var extension = payload.Results?.FirstOrDefault()?.Extensions?.FirstOrDefault()
                        ?? throw new InvalidOperationException($"未找到扩展 “{extensionId}”。");

        return BuildVariants(extensionId, extension);
    }

    private static async Task<GalleryResponse> QueryAsync(GalleryQueryRequest request, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(request, GalleryJsonContext.Default.GalleryQueryRequest);
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var message = new HttpRequestMessage(HttpMethod.Post, QueryUrl) { Content = content };
        message.Headers.Accept.ParseAdd("application/json;api-version=3.0-preview.1");

        using var response = await Http.SendAsync(message, HttpCompletionOption.ResponseContentRead, ct);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonSerializer.DeserializeAsync(stream, GalleryJsonContext.Default.GalleryResponse, ct)
               ?? throw new InvalidOperationException("Gallery 返回了空响应。");
    }

    private static List<PackageVariant> BuildVariants(string extensionId, GalleryExtension extension)
    {
        var result = new List<PackageVariant>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var version in extension.Versions ?? [])
        {
            if (string.IsNullOrWhiteSpace(version.Version)) continue;

            var asset = version.Files?.FirstOrDefault(f => f.AssetType == "Microsoft.VisualStudio.Services.VSIXPackage");
            if (asset?.Source is null) continue;

            var platform = string.IsNullOrEmpty(version.TargetPlatform) ? "universal" : version.TargetPlatform;
            if (!seen.Add($"{version.Version}|{platform}")) continue;

            var sha = version.Properties?.FirstOrDefault(p => p.Key == "Microsoft.VisualStudio.Services.VsixSha256")?.Value;

            result.Add(new PackageVariant
            {
                ExtensionId = extensionId,
                Version = version.Version,
                Platform = platform,
                AssetUrl = asset.Source,
                Sha256 = sha,
            });
        }

        return result;
    }
}
