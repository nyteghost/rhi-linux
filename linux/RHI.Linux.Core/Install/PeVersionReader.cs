// PeVersionReader.cs -- reads the ProductVersion string from a Windows PE file's version resource.
// .NET's FileVersionInfo only understands managed assemblies on Linux, so RHI's version display
// (ReShade "6.7.3", RenoDX "0.2026.0325.2215") would always be empty without this.

using System.Text;

namespace RhiLinux.Install;

internal static class PeVersionReader
{
    private const uint RtVersion = 16;
    private const int MaxResourceBytes = 64 * 1024 * 1024;

    /// <summary>ProductVersion (else FileVersion, else the fixed-info version), or null.</summary>
    public static string? ReadProductVersion(string path)
    {
        var block = ReadVersionBlock(path);
        if (block == null) return null;
        return FindStringValue(block, "ProductVersion")
            ?? FindStringValue(block, "FileVersion")
            ?? ReadFixedVersion(block);
    }

    /// <summary>Raw VS_VERSIONINFO bytes, or null when the file has no version resource.</summary>
    internal static byte[]? ReadVersionBlock(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var header = new byte[4096];
        int read = fs.Read(header, 0, header.Length);
        if (read < 0x40 || header[0] != 'M' || header[1] != 'Z') return null;

        int pe = BitConverter.ToInt32(header, 0x3C);
        if (pe < 0 || pe + 24 > read || header[pe] != 'P' || header[pe + 1] != 'E') return null;

        int coff = pe + 4;
        int sectionCount = BitConverter.ToUInt16(header, coff + 2);
        int optSize = BitConverter.ToUInt16(header, coff + 16);
        int opt = coff + 20;
        if (opt + optSize > read) return null;

        ushort magic = BitConverter.ToUInt16(header, opt);
        int dataDirs = magic switch { 0x10B => opt + 96, 0x20B => opt + 112, _ => -1 };
        if (dataDirs < 0) return null;
        int rsrcDir = dataDirs + 2 * 8; // IMAGE_DIRECTORY_ENTRY_RESOURCE
        if (rsrcDir + 8 > read) return null;
        uint rsrcRva = BitConverter.ToUInt32(header, rsrcDir);
        if (rsrcRva == 0) return null;

        int secTable = opt + optSize;
        uint secVa = 0, secRaw = 0, secRawSize = 0;
        bool found = false;
        for (int i = 0; i < sectionCount; i++)
        {
            int s = secTable + i * 40;
            if (s + 40 > read) break;
            uint va = BitConverter.ToUInt32(header, s + 12);
            uint vsize = BitConverter.ToUInt32(header, s + 8);
            uint rawSize = BitConverter.ToUInt32(header, s + 16);
            uint raw = BitConverter.ToUInt32(header, s + 20);
            uint span = Math.Max(vsize, rawSize);
            if (rsrcRva >= va && rsrcRva < va + span)
            {
                secVa = va; secRaw = raw; secRawSize = rawSize; found = true;
                break;
            }
        }
        if (!found || secRawSize == 0 || secRawSize > MaxResourceBytes) return null;

        var sec = new byte[secRawSize];
        fs.Seek(secRaw, SeekOrigin.Begin);
        int total = 0;
        while (total < sec.Length)
        {
            int n = fs.Read(sec, total, sec.Length - total);
            if (n <= 0) break;
            total += n;
        }

        // Offsets inside the resource tree are relative to the start of the resource directory
        int root = (int)(rsrcRva - secVa);
        int? typeDir = FindEntry(sec, root, root, RtVersion);
        if (typeDir == null) return null;
        int? nameDir = FirstSubdirectory(sec, root, typeDir.Value);
        if (nameDir == null) return null;
        int? dataEntry = FirstDataEntry(sec, root, nameDir.Value);
        if (dataEntry == null || dataEntry.Value + 8 > sec.Length) return null;

        uint dataRva = BitConverter.ToUInt32(sec, dataEntry.Value);
        uint dataSize = BitConverter.ToUInt32(sec, dataEntry.Value + 4);
        long off = (long)dataRva - secVa;
        if (off < 0 || off + dataSize > sec.Length || dataSize == 0) return null;
        return sec.AsSpan((int)off, (int)dataSize).ToArray();
    }

    // Returns the absolute offset (in sec) of the subdirectory for entry id `id` in directory `dir`.
    private static int? FindEntry(byte[] sec, int root, int dir, uint id)
    {
        if (dir + 16 > sec.Length) return null;
        int named = BitConverter.ToUInt16(sec, dir + 12);
        int ids = BitConverter.ToUInt16(sec, dir + 14);
        for (int i = 0; i < named + ids; i++)
        {
            int e = dir + 16 + i * 8;
            if (e + 8 > sec.Length) return null;
            uint name = BitConverter.ToUInt32(sec, e);
            uint target = BitConverter.ToUInt32(sec, e + 4);
            if ((name & 0x80000000) == 0 && name == id && (target & 0x80000000) != 0)
                return root + (int)(target & 0x7FFFFFFF);
        }
        return null;
    }

    private static int? FirstSubdirectory(byte[] sec, int root, int dir)
    {
        if (dir + 24 > sec.Length) return null;
        uint target = BitConverter.ToUInt32(sec, dir + 16 + 4);
        return (target & 0x80000000) != 0 ? root + (int)(target & 0x7FFFFFFF) : null;
    }

    private static int? FirstDataEntry(byte[] sec, int root, int dir)
    {
        if (dir + 24 > sec.Length) return null;
        uint target = BitConverter.ToUInt32(sec, dir + 16 + 4);
        return (target & 0x80000000) == 0 ? root + (int)target : null;
    }

    /// <summary>Value of a StringFileInfo entry ("ProductVersion"), UTF-16 key followed by a dword-aligned value.</summary>
    internal static string? FindStringValue(byte[] block, string key)
    {
        ReadOnlySpan<byte> needle = Encoding.Unicode.GetBytes(key + "\0");
        ReadOnlySpan<byte> all = block;
        int at = all.IndexOf(needle);
        while (at >= 0)
        {
            int v = at + needle.Length;
            v = (v + 3) & ~3;
            var sb = new StringBuilder();
            for (int i = v; i + 1 < block.Length; i += 2)
            {
                char c = (char)BitConverter.ToUInt16(block, i);
                if (c == '\0') break;
                sb.Append(c);
                if (sb.Length > 128) break;
            }
            var s = sb.ToString().Trim();
            if (s.Length > 0 && s.Length <= 128 && s.All(ch => ch >= ' ' && ch < 0x7F))
                return s;
            int next = all.Slice(at + 2).IndexOf(needle);
            at = next < 0 ? -1 : at + 2 + next;
        }
        return null;
    }

    /// <summary>"a.b.c.d" from VS_FIXEDFILEINFO's product version, or null.</summary>
    internal static string? ReadFixedVersion(byte[] block)
    {
        ReadOnlySpan<byte> sig = BitConverter.GetBytes(0xFEEF04BDu);
        ReadOnlySpan<byte> all = block;
        int at = all.IndexOf(sig);
        if (at < 0 || at + 24 > block.Length) return null;
        uint ms = BitConverter.ToUInt32(block, at + 16);
        uint ls = BitConverter.ToUInt32(block, at + 20);
        if (ms == 0 && ls == 0) return null;
        return $"{ms >> 16}.{ms & 0xFFFF}.{ls >> 16}.{ls & 0xFFFF}";
    }
}
