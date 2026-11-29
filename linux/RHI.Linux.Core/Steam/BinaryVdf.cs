// BinaryVdf.cs -- reader for Steam's binary KeyValues (shortcuts.vdf).
// Layout: a type byte, a null-terminated key, then the value.
//   0x00 = nested map (ends with 0x08), 0x01 = null-terminated UTF-8 string, 0x02 = int32 (little-endian),
//   0x07 = uint64, 0x08 = end of the current map.

using System.Text;

namespace RhiLinux.Steam;

public static class BinaryVdf
{
    /// <summary>Parses the whole file into a VdfNode tree (ints and uint64s become decimal strings).</summary>
    public static VdfNode Parse(byte[] data)
    {
        int pos = 0;
        var root = new VdfNode();
        ReadMap(data, ref pos, root);
        return root;
    }

    private static void ReadMap(byte[] d, ref int pos, VdfNode into)
    {
        while (pos < d.Length)
        {
            byte type = d[pos++];
            if (type == 0x08) return;
            var key = ReadString(d, ref pos);
            switch (type)
            {
                case 0x00:
                    var child = new VdfNode();
                    ReadMap(d, ref pos, child);
                    into.Add(key, child);
                    break;
                case 0x01:
                    into.Add(key, new VdfNode(ReadString(d, ref pos)));
                    break;
                case 0x02:
                    if (pos + 4 > d.Length) throw new InvalidDataException("Truncated int32 in binary VDF");
                    into.Add(key, new VdfNode(BitConverter.ToInt32(d, pos).ToString()));
                    pos += 4;
                    break;
                case 0x07:
                    if (pos + 8 > d.Length) throw new InvalidDataException("Truncated uint64 in binary VDF");
                    into.Add(key, new VdfNode(BitConverter.ToUInt64(d, pos).ToString()));
                    pos += 8;
                    break;
                default:
                    throw new InvalidDataException($"Unknown binary VDF type 0x{type:X2} at offset {pos - 1}");
            }
        }
    }

    private static string ReadString(byte[] d, ref int pos)
    {
        int start = pos;
        while (pos < d.Length && d[pos] != 0) pos++;
        var s = Encoding.UTF8.GetString(d, start, pos - start);
        pos++; // terminator
        return s;
    }
}
