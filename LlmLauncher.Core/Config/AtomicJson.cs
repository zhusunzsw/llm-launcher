using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LlmLauncher.Core;

/// <summary>状态目录下 JSON 的跨进程串行化与原子替换（写临时文件再 File.Replace，保留 .bak）。</summary>
internal static class AtomicJson
{
    private const int LockTimeoutMs = 3000;

    public static FileStream AcquireLock(string lockPath)
    {
        var deadline = Environment.TickCount64 + LockTimeoutMs;
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(50);
            }
        }
    }

    public static void WriteAtomically(string filePath, string json)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        var tempPath = Path.Combine(
            directory,
            $".{Path.GetFileName(filePath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(
                       tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       bufferSize: 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(filePath))
                File.Replace(tempPath, filePath, filePath + ".bak", ignoreMetadataErrors: true);
            else
                File.Move(tempPath, filePath);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // 临时文件清理失败不覆盖真正的保存结果。
            }
        }
    }

    public static string Fingerprint(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return "<missing>";
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(filePath)));
        }
        catch
        {
            return "<unreadable>";
        }
    }
}
