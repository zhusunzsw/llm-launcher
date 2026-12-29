using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LlmLauncher.Core;

public enum ModelImportError
{
    None,
    NoEngine,
    ModelDirectoryUnavailable,
    SourceUnavailable,
    UnsupportedExtension,
    AlreadyInModelDirectory,
    DestinationExists,
    InsufficientSpace,
}

public sealed record ModelImportCheck(
    ModelImportError Error,
    string SourcePath,
    string DestinationPath,
    long SizeBytes,
    string Message)
{
    public bool Ok => Error == ModelImportError.None;
}

public sealed record ModelDirectoryState(bool DirectoryExists, bool IsEmpty, IReadOnlyList<string> OtherModelFormats);

/// <summary>本地模型导入：只做扩展名/目标/空间校验、临时文件复制与取消；不联网、不覆盖已有模型。</summary>
public static class ModelImportService
{
    private const int BufferSize = 1024 * 1024;
    private const string TempSuffix = ".importing-";

    public static string NormalizeFormat(string? format)
        => (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();

    public static ModelImportCheck Validate(
        string sourcePath,
        string? modelDir,
        string? engineDisplay,
        string? engineFormat,
        long? availableFreeBytes = null)
    {
        var format = NormalizeFormat(engineFormat);
        if (format.Length == 0)
            return new ModelImportCheck(ModelImportError.NoEngine, sourcePath, string.Empty, 0,
                "请先选择一个推理引擎，再导入模型。");
        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir))
            return new ModelImportCheck(ModelImportError.ModelDirectoryUnavailable, sourcePath, string.Empty, 0,
                "未设置可用的模型目录，请先在「目录」中选择模型目录。");

        var name = Path.GetFileName(sourcePath);
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return new ModelImportCheck(ModelImportError.SourceUnavailable, sourcePath, string.Empty, 0,
                $"找不到要导入的模型文件：{name}");

        var fullSrc = Path.GetFullPath(sourcePath);
        var fullDir = Path.GetFullPath(modelDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dest = Path.Combine(modelDir, Path.GetFileName(fullSrc));
        var ext = Path.GetExtension(fullSrc).TrimStart('.').ToLowerInvariant();
        var size = new FileInfo(fullSrc).Length;

        if (!string.Equals(ext, format, StringComparison.Ordinal))
        {
            var got = ext.Length == 0 ? "无扩展名" : "." + ext;
            var display = string.IsNullOrWhiteSpace(engineDisplay) ? "当前引擎" : $"当前引擎「{engineDisplay}」";
            return new ModelImportCheck(ModelImportError.UnsupportedExtension, fullSrc, dest, size,
                $"格式不匹配：{display}需要 .{format} 模型，选中的文件是 {got}。");
        }

        var dirPrefix = fullDir + Path.DirectorySeparatorChar;
        if (fullSrc.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase))
            return new ModelImportCheck(ModelImportError.AlreadyInModelDirectory, fullSrc, fullSrc, size,
                $"{Path.GetFileName(fullSrc)} 已在模型目录中。");

        if (File.Exists(dest))
            return new ModelImportCheck(ModelImportError.DestinationExists, fullSrc, dest, size,
                $"模型目录中已有同名文件：{Path.GetFileName(dest)}（未覆盖）。");

        var free = availableFreeBytes ?? GetAvailableFreeBytes(modelDir);
        if (free.HasValue && free.Value < size)
            return new ModelImportCheck(ModelImportError.InsufficientSpace, fullSrc, dest, size,
                $"磁盘剩余空间不足：需要 {FormatSize(size)}，可用 {FormatSize(free.Value)}。");

        return new ModelImportCheck(ModelImportError.None, fullSrc, dest, size, string.Empty);
    }

    public static long? GetAvailableFreeBytes(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrWhiteSpace(root)) return null;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (ArgumentException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    /// <summary>复制到同目录临时文件，完成后再原子改名；取消或失败时删除临时文件，不留下半截模型。</summary>
    public static async Task CopyAsync(
        string sourcePath,
        string destinationPath,
        IProgress<long>? progress,
        CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var temp = destinationPath + TempSuffix + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await using (var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                             BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             BufferSize, FileOptions.Asynchronous))
            {
                var total = src.Length;
                var buffer = new byte[BufferSize];
                long copied = 0;
                var lastReport = Stopwatch.GetTimestamp();
                progress?.Report(0);
                while (true)
                {
                    var read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), cancel).ConfigureAwait(false);
                    if (read <= 0) break;
                    await dst.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                    copied += read;
                    var now = Stopwatch.GetTimestamp();
                    if (copied >= total || Stopwatch.GetElapsedTime(lastReport, now) >= TimeSpan.FromMilliseconds(150))
                    {
                        lastReport = now;
                        progress?.Report(copied);
                    }
                }
                await dst.FlushAsync(cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                progress?.Report(copied);
            }
            File.Move(temp, destinationPath, overwrite: false);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public static ModelDirectoryState InspectDirectory(
        string? modelDir,
        string? currentFormat,
        IEnumerable<string>? knownFormats = null)
    {
        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir))
            return new ModelDirectoryState(false, false, Array.Empty<string>());
        var isEmpty = true;
        try { isEmpty = !Directory.EnumerateFileSystemEntries(modelDir).Any(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        var current = NormalizeFormat(currentFormat);
        var formats = (knownFormats ?? Array.Empty<string>())
            .Select(NormalizeFormat)
            .Where(f => f.Length > 0 && !string.Equals(f, current, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var found = new List<string>();
        foreach (var format in formats)
        {
            try
            {
                if (Directory.EnumerateFiles(modelDir, "*." + format, SearchOption.AllDirectories).Any())
                    found.Add(format);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return new ModelDirectoryState(true, isEmpty, found);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024L) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024d:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024):0.#} MB";
        return $"{bytes / (1024d * 1024 * 1024):0.##} GB";
    }

    public static void RunSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-model-import-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var models = Path.Combine(root, "models");
            Directory.CreateDirectory(models);
            Check(!InspectDirectory(null, "gguf").DirectoryExists, "null model dir missing");
            Check(InspectDirectory(models, "gguf").IsEmpty, "empty model dir detected");

            File.WriteAllText(Path.Combine(models, "other.basalt"), "x");
            var other = InspectDirectory(models, "gguf", new[] { "gguf", "basalt", "ninfer" });
            Check(!other.IsEmpty && other.OtherModelFormats.SequenceEqual(new[] { "basalt" }),
                "other model format detected");

            var srcDir = Path.Combine(root, "src");
            Directory.CreateDirectory(srcDir);
            var good = Path.Combine(srcDir, "m.gguf");
            var payload = new byte[64 * 1024];
            for (var i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 251);
            File.WriteAllBytes(good, payload);
            var wrong = Path.Combine(srcDir, "m.bin");
            File.WriteAllText(wrong, "wrong");

            var noEngine = Validate(good, models, "llama", "", 1_000_000);
            Check(noEngine.Error == ModelImportError.NoEngine, "missing engine rejected");
            var noDir = Validate(good, Path.Combine(root, "missing"), "llama", "gguf");
            Check(noDir.Error == ModelImportError.ModelDirectoryUnavailable, "missing model dir rejected");
            var badExt = Validate(wrong, models, "llama", "gguf", 1_000_000);
            Check(badExt.Error == ModelImportError.UnsupportedExtension && badExt.Message.Contains("格式不匹配", StringComparison.Ordinal),
                "extension mismatch rejected");
            var lowSpace = Validate(good, models, "llama", "gguf", 10);
            Check(lowSpace.Error == ModelImportError.InsufficientSpace && lowSpace.Message.Contains("空间不足", StringComparison.Ordinal),
                "insufficient space rejected");

            var dest = Path.Combine(models, "m.gguf");
            File.WriteAllText(dest, "existing");
            var exists = Validate(good, models, "llama", "gguf", 1_000_000);
            Check(exists.Error == ModelImportError.DestinationExists, "destination exists rejected");
            File.Delete(dest);

            var ok = Validate(good, models, "llama", "gguf", 1_000_000);
            Check(ok.Ok && ok.DestinationPath == dest && ok.SizeBytes == payload.Length, "valid import accepted");
            long lastProgress = -1;
            var progressCount = 0;
            var progress = new InlineProgress(v => { lastProgress = v; progressCount++; });
            CopyAsync(good, dest, progress, CancellationToken.None).GetAwaiter().GetResult();
            Check(File.Exists(dest) && File.ReadAllBytes(dest).SequenceEqual(payload), "copy content preserved");
            Check(lastProgress == payload.Length && progressCount > 0, "progress reported");
            Check(!Directory.EnumerateFiles(models, "*.importing-*").Any(), "no temp file after success");

            File.Delete(dest);
            using (var cts = new CancellationTokenSource())
            {
                var cancelProgress = new InlineProgress(v => { if (v > 0) cts.Cancel(); });
                var canceled = false;
                try { CopyAsync(good, dest, cancelProgress, cts.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { canceled = true; }
                Check(canceled, "cancel observed");
                Check(!File.Exists(dest), "cancel leaves no destination");
                Check(!Directory.EnumerateFiles(models, "*.importing-*").Any(), "cancel leaves no temp file");
            }

            var inside = Validate(dest.Length > 0 ? Path.Combine(models, "other.basalt") : good, models, "llama", "basalt", 1_000_000);
            Check(inside.Error == ModelImportError.AlreadyInModelDirectory, "source inside model dir detected");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class InlineProgress : IProgress<long>
    {
        private readonly Action<long> _report;
        public InlineProgress(Action<long> report) => _report = report;
        public void Report(long value) => _report(value);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ModelImportService selftest " + message);
    }
}
