using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Avalonia;

namespace VsixDownloader;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        NativeBootstrap.Load();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}

/// <summary>
/// 单 exe 支撑：SkiaSharp / HarfBuzz / ANGLE 的原生库作为嵌入资源编译进 exe。
/// 它们只能由系统从磁盘文件映射，因此启动时写入 %TEMP%\VsixDownloader\native-&lt;内容哈希&gt;\
/// （同一构建复用同一目录，下次启动会删除其它版本的旧目录），不写 AppData、不碰程序目录。
/// 若原生库已在 exe 同目录（Debug 构建），则直接加载、完全不落盘。
/// </summary>
internal static class NativeBootstrap
{
    private const string ResourcePrefix = "native/";
    private const string CacheFolder = "VsixDownloader";

    public static void Load()
    {
        var assembly = typeof(NativeBootstrap).Assembly;
        var libraries = new List<(string Resource, string FileName, byte[] Content)>();

        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;

            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null) continue;

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            libraries.Add((name, name[ResourcePrefix.Length..], buffer.ToArray()));
        }

        if (libraries.Count == 0) return;

        var exeDir = AppContext.BaseDirectory;
        var besideExe = true;
        foreach (var (_, fileName, _) in libraries)
            besideExe &= File.Exists(Path.Combine(exeDir, fileName));

        if (besideExe)
        {
            foreach (var (_, fileName, _) in libraries)
                NativeLibrary.Load(Path.Combine(exeDir, fileName));
            return;
        }

        var cacheRoot = Path.Combine(Path.GetTempPath(), CacheFolder);
        var targetDir = Path.Combine(cacheRoot, "native-" + ContentHash(libraries));
        RemoveStaleDirectories(cacheRoot, targetDir);

        Directory.CreateDirectory(targetDir);

        foreach (var (_, fileName, content) in libraries)
        {
            var path = Path.Combine(targetDir, fileName);
            if (!File.Exists(path) || new FileInfo(path).Length != content.Length)
                File.WriteAllBytes(path, content);

            NativeLibrary.Load(path);
        }

        // Avalonia 内部按库名加载，搜索路径里加上缓存目录才能命中已加载的同名模块。
        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? "";
        Environment.SetEnvironmentVariable("PATH", targetDir + Path.PathSeparator + pathVariable);
    }

    /// <summary>用原生库内容的摘要做目录名，保证升级后自动换新目录、旧目录可安全删除。</summary>
    private static string ContentHash(List<(string Resource, string FileName, byte[] Content)> libraries)
    {
        using var sha = SHA256.Create();
        foreach (var (_, fileName, content) in libraries)
        {
            var name = System.Text.Encoding.UTF8.GetBytes(fileName);
            sha.TransformBlock(name, 0, name.Length, null, 0);
            sha.TransformBlock(content, 0, content.Length, null, 0);
        }

        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexStringLower(sha.Hash!)[..12];
    }

    /// <summary>删除上次运行留下的旧版本目录（文件仍被占用时跳过，不影响启动）。</summary>
    private static void RemoveStaleDirectories(string cacheRoot, string keepDirectory)
    {
        try
        {
            if (!Directory.Exists(cacheRoot)) return;

            foreach (var directory in Directory.EnumerateDirectories(cacheRoot))
            {
                if (string.Equals(directory, keepDirectory, StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    Directory.Delete(directory, true);
                }
                catch (IOException)
                {
                    // 另一个版本的程序正在运行，下次启动再清理
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
