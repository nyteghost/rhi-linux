// LinuxArchiveExtractor.cs -- ISevenZipExtractor for ReShadeUpdateService. The ReShade setup exe is a PE
// with a zip appended, so the zip is read in-process (System.IO.Compression); the distro's 7z is the fallback.

using System.Diagnostics;
using System.IO.Compression;

namespace RenoDXCommander.Services;

public sealed class LinuxArchiveExtractor : ISevenZipExtractor
{
    public async Task ExtractFileAsync(string exePath, string entryName, string outputPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        if (TryExtractFromAppendedZip(exePath, entryName, outputPath))
            return;

        var sevenZip = AppPaths.Find7Zip()
            ?? throw new FileNotFoundException(
                $"Couldn't read '{entryName}' from {Path.GetFileName(exePath)} and 7-Zip isn't installed (pacman -S 7zip).");

        var tempDir = Path.Combine(Path.GetTempPath(), "rhi-7z-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var psi = new ProcessStartInfo(sevenZip)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("e");
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-o" + tempDir);
            psi.ArgumentList.Add(exePath);
            psi.ArgumentList.Add(entryName);
            using var proc = Process.Start(psi) ?? throw new IOException("Couldn't start 7-Zip.");
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync().ConfigureAwait(false);
            if (proc.ExitCode >= 2)
                throw new IOException($"7-Zip failed ({proc.ExitCode}): {(await stderr).Trim()} {(await stdout).Trim()}");

            var extracted = Directory.GetFiles(tempDir, "*", SearchOption.AllDirectories)
                .FirstOrDefault(f => Path.GetFileName(f).Equals(entryName, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"'{entryName}' not found in {Path.GetFileName(exePath)}.");
            File.Copy(extracted, outputPath, overwrite: true);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException ex) { CrashReporter.Log($"[LinuxArchiveExtractor] Temp cleanup failed — {ex.Message}"); }
        }
    }

    public Task<string?> Find7ZipExeAsync() => Task.FromResult(AppPaths.Find7Zip());

    public List<string> ListEntries(string exePath)
    {
        try
        {
            using var zip = OpenAppendedZip(exePath);
            return zip?.Entries.Select(e => e.FullName).ToList() ?? new List<string>();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            CrashReporter.Log($"[LinuxArchiveExtractor.ListEntries] {ex.Message}");
            return new List<string>();
        }
    }

    private static bool TryExtractFromAppendedZip(string exePath, string entryName, string outputPath)
    {
        try
        {
            using var zip = OpenAppendedZip(exePath);
            var entry = zip?.Entries.FirstOrDefault(e => e.Name.Equals(entryName, StringComparison.OrdinalIgnoreCase));
            if (entry == null) return false;
            var tmp = outputPath + ".tmp";
            entry.ExtractToFile(tmp, overwrite: true);
            File.Move(tmp, outputPath, overwrite: true);
            CrashReporter.Log($"[LinuxArchiveExtractor] Extracted '{entryName}' ({entry.Length} bytes) from appended zip");
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[LinuxArchiveExtractor] Appended zip read failed for '{entryName}' — {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Opens a zip appended to another file (self-extractor). Finds the end-of-central-directory record,
    /// works out where the zip really starts and hands ZipArchive just that part.
    /// </summary>
    internal static ZipArchive? OpenAppendedZip(string path)
    {
        var bytes = File.ReadAllBytes(path);
        int eocd = -1;
        int min = Math.Max(0, bytes.Length - 22 - 65535);
        for (int i = bytes.Length - 22; i >= min; i--)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x05 && bytes[i + 3] == 0x06)
            { eocd = i; break; }
        }
        if (eocd < 0) return null;

        uint cdSize   = BitConverter.ToUInt32(bytes, eocd + 12);
        uint cdOffset = BitConverter.ToUInt32(bytes, eocd + 16);
        long cdStart  = eocd - (long)cdSize;
        long zipStart = cdStart - cdOffset;
        if (zipStart < 0 || cdStart < 0) return null;

        var slice = new MemoryStream(bytes, (int)zipStart, bytes.Length - (int)zipStart, writable: false);
        return new ZipArchive(slice, ZipArchiveMode.Read, leaveOpen: false);
    }
}
