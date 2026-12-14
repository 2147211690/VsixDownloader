using System;
using System.Collections.Generic;

namespace VsixDownloader.ViewModels;

/// <summary>版本号降序比较：优先按 System.Version 语义，失败的（含预发布后缀）退化为字符串比较。</summary>
public sealed class VersionComparer : IComparer<string>
{
    public static readonly VersionComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        var hasX = Version.TryParse(x, out var vx);
        var hasY = Version.TryParse(y, out var vy);

        if (hasX && hasY) return vx!.CompareTo(vy!);
        if (hasX) return 1;
        if (hasY) return -1;
        return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
    }
}
