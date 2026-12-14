using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace VsixDownloader.Models;

public sealed class GalleryQueryRequest
{
    [JsonPropertyName("filters")] public List<FilterNode> Filters { get; set; } = [];
    [JsonPropertyName("assetTypes")] public List<string> AssetTypes { get; set; } = [];
    [JsonPropertyName("flags")] public int Flags { get; set; }
}

public sealed class FilterNode
{
    [JsonPropertyName("criteria")] public List<Criterion> Criteria { get; set; } = [];
    [JsonPropertyName("pageNumber")] public int PageNumber { get; set; }
    [JsonPropertyName("pageSize")] public int PageSize { get; set; }
    [JsonPropertyName("sortBy")] public int SortBy { get; set; }
    [JsonPropertyName("sortOrder")] public int SortOrder { get; set; }
}

public sealed class Criterion
{
    [JsonPropertyName("filterType")] public int FilterType { get; set; }
    [JsonPropertyName("value")] public string Value { get; set; } = "";
}

public sealed class GalleryResponse
{
    [JsonPropertyName("results")] public List<GalleryResult>? Results { get; set; }
}

public sealed class GalleryResult
{
    [JsonPropertyName("extensions")] public List<GalleryExtension>? Extensions { get; set; }
}

public sealed class GalleryExtension
{
    [JsonPropertyName("publisher")] public GalleryPublisher? Publisher { get; set; }
    [JsonPropertyName("extensionName")] public string? ExtensionName { get; set; }
    [JsonPropertyName("displayName")] public string? DisplayName { get; set; }
    [JsonPropertyName("shortDescription")] public string? ShortDescription { get; set; }
    [JsonPropertyName("statistics")] public List<GalleryStatistic>? Statistics { get; set; }
    [JsonPropertyName("versions")] public List<GalleryVersion>? Versions { get; set; }
}

public sealed class GalleryStatistic
{
    [JsonPropertyName("statisticName")] public string? StatisticName { get; set; }
    [JsonPropertyName("value")] public double Value { get; set; }
}

public sealed class GalleryPublisher
{
    [JsonPropertyName("publisherName")] public string? PublisherName { get; set; }
}

public sealed class GalleryVersion
{
    [JsonPropertyName("version")] public string? Version { get; set; }
    [JsonPropertyName("targetPlatform")] public string? TargetPlatform { get; set; }
    [JsonPropertyName("lastUpdated")] public string? LastUpdated { get; set; }
    [JsonPropertyName("properties")] public List<GalleryProperty>? Properties { get; set; }
    [JsonPropertyName("files")] public List<GalleryFile>? Files { get; set; }
}

public sealed class GalleryProperty
{
    [JsonPropertyName("key")] public string? Key { get; set; }
    [JsonPropertyName("value")] public string? Value { get; set; }
}

public sealed class GalleryFile
{
    [JsonPropertyName("assetType")] public string? AssetType { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
}

/// <summary>查询后用于 UI 的单个 (版本 + 平台) 条目。</summary>
public sealed class PackageVariant
{
    public string ExtensionId { get; init; } = "";
    public string Version { get; init; } = "";
    public string Platform { get; init; } = "";
    public string AssetUrl { get; init; } = "";
    public string? Sha256 { get; init; }
    public string Display => $"{Version} · {Platform}";
}

/// <summary>搜索结果中的一个扩展（含其可下载的版本/平台变体）。</summary>
public sealed class ExtensionSummary
{
    public string ExtensionId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string ShortDescription { get; init; } = "";
    public long Installs { get; init; }
    public List<PackageVariant> Variants { get; init; } = [];

    public string Title => string.IsNullOrWhiteSpace(DisplayName) ? ExtensionId : DisplayName;

    public string Subtitle
    {
        get
        {
            var installs = Installs > 0
                ? Installs >= 1_000_000 ? $"{Installs / 1_000_000.0:0.#}M 安装"
                : Installs >= 1_000 ? $"{Installs / 1_000.0:0.#}K 安装"
                : $"{Installs} 安装"
                : "";
            var parts = new[] { ExtensionId, installs }.Where(s => !string.IsNullOrEmpty(s));
            return string.Join(" · ", parts);
        }
    }
}
