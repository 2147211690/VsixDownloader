using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace VsixDownloader.Services;

public readonly record struct DownloadProgress(long Received, long Total, double BytesPerSecond, int Chunks)
{
    public double Percent => Total <= 0 ? 0 : Math.Min(100, Received * 100.0 / Total);
}

/// <summary>
/// 基于 HTTP Range 的分段并发下载器：
/// 先探测总长度，再按连接数切分区间并发拉取，最后拼接并校验 SHA-256。
/// </summary>
public static class ChunkedDownloader
{
    private static HttpClient CreateClient(int connections) => new(new SocketsHttpHandler
    {
        MaxConnectionsPerServer = Math.Max(connections, 4),
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(30),
    })
    {
        Timeout = TimeSpan.FromMinutes(30),
    };

    /// <summary>探测远端文件总长度（优先 Content-Range，其次 Content-Length）。</summary>
    public static async Task<long> ProbeLengthAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(0, 0);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var range = response.Content.Headers.ContentRange;
        if (range?.Length is long total && total > 0) return total;

        var length = response.Content.Headers.ContentLength;
        if (length is long len && len > 0) return len;

        throw new InvalidOperationException("服务器未返回 Content-Range / Content-Length，无法分段下载。");
    }

    public static async Task DownloadAsync(
        string url,
        string destinationFile,
        int connections,
        string? expectedSha256,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        connections = Math.Clamp(connections, 1, 16);
        using var http = CreateClient(connections);

        var total = await ProbeLengthAsync(http, url, ct);
        var partDir = destinationFile + ".parts";
        Directory.CreateDirectory(partDir);

        var received = 0L;
        var stopwatch = Stopwatch.StartNew();
        var lastReportTick = 0L;

        void AddBytes(int count)
        {
            Interlocked.Add(ref received, count);
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref lastReportTick) < 120) return;
            Interlocked.Exchange(ref lastReportTick, now);
            var snapshot = Interlocked.Read(ref received);
            var speed = snapshot / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001);
            progress?.Report(new DownloadProgress(snapshot, total, speed, connections));
        }

        try
        {
            var chunkSize = total / connections;
            if (chunkSize <= 0)
            {
                connections = 1;
                chunkSize = total;
            }

            var tasks = new Task[connections];
            for (var i = 0; i < connections; i++)
            {
                var start = chunkSize * i;
                var end = i == connections - 1 ? total - 1 : chunkSize * (i + 1) - 1;
                var partPath = Path.Combine(partDir, $"part{i:D2}.bin");
                tasks[i] = DownloadRangeAsync(http, url, start, end, total, partPath, AddBytes, ct);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);

            await using (var output = new FileStream(destinationFile, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
            {
                for (var i = 0; i < connections; i++)
                {
                    var partPath = Path.Combine(partDir, $"part{i:D2}.bin");
                    await using var part = File.OpenRead(partPath);
                    await part.CopyToAsync(output, 1 << 20, ct).ConfigureAwait(false);
                }
            }

            stopwatch.Stop();
            progress?.Report(new DownloadProgress(total, total, total / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001), connections));

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                var actual = await ComputeSha256Async(destinationFile, ct).ConfigureAwait(false);
                if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"SHA-256 校验失败。\n期望：{expectedSha256}\n实际：{actual}");
            }
        }
        finally
        {
            try { Directory.Delete(partDir, true); } catch { /* 忽略清理失败 */ }
        }
    }

    private static async Task DownloadRangeAsync(
        HttpClient http, string url, long start, long end, long total, string partPath, Action<int> addBytes, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            // 服务器忽略 Range 时会把整个文件塞进单个分段，拼接结果必然损坏，这里直接失败而不是产出坏包。
            if (response.StatusCode == HttpStatusCode.OK && (start != 0 || end != total - 1))
                throw new InvalidOperationException("服务器未按 Range 返回 206 Partial Content，无法分段下载。请把并发连接数设为 1 后重试。");

            response.EnsureSuccessStatusCode();
        }

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            addBytes(read);
        }
    }

    public static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }
}
