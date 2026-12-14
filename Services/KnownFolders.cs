using System;
using System.IO;
using System.Runtime.InteropServices;

namespace VsixDownloader.Services;

/// <summary>读取 Windows 系统默认的“下载”文件夹（支持被用户重定向的情况）。</summary>
public static class KnownFolders
{
    // FOLDERID_Downloads
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoTaskMemFree(IntPtr ptr);

    public static string GetDownloadsDirectory()
    {
        try
        {
            if (SHGetKnownFolderPath(DownloadsFolderId, 0, IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    var path = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrWhiteSpace(path)) return path;
                }
                finally
                {
                    CoTaskMemFree(ptr);
                }
            }
        }
        catch
        {
            // 忽略，走回退逻辑
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
