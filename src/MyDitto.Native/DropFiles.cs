using System.Text;

namespace MyDitto.Native;

/// <summary>Parses and builds CF_HDROP (DROPFILES) payloads.</summary>
public static class DropFiles
{
    private const int HeaderSize = 20; // DWORD pFiles; POINT pt; BOOL fNC; BOOL fWide

    public static List<string> Parse(byte[] data)
    {
        var result = new List<string>();
        if (data.Length < HeaderSize) return result;
        int offset = BitConverter.ToInt32(data, 0);
        bool wide = BitConverter.ToInt32(data, 16) != 0;
        if (offset < 0 || offset >= data.Length) return result;

        if (wide)
        {
            int start = offset;
            for (int i = offset; i + 1 < data.Length; i += 2)
            {
                if (data[i] == 0 && data[i + 1] == 0)
                {
                    if (i == start) break; // double NUL terminates the list
                    result.Add(Encoding.Unicode.GetString(data, start, i - start));
                    start = i + 2;
                }
            }
        }
        else
        {
            int start = offset;
            for (int i = offset; i < data.Length; i++)
            {
                if (data[i] == 0)
                {
                    if (i == start) break;
                    result.Add(Encoding.Default.GetString(data, start, i - start));
                    start = i + 1;
                }
            }
        }
        return result;
    }

    public static byte[] Build(IEnumerable<string> paths)
    {
        var sb = new StringBuilder();
        foreach (var p in paths) sb.Append(p).Append('\0');
        sb.Append('\0');
        var chars = Encoding.Unicode.GetBytes(sb.ToString());
        var data = new byte[HeaderSize + chars.Length];
        BitConverter.TryWriteBytes(data.AsSpan(0), HeaderSize);
        BitConverter.TryWriteBytes(data.AsSpan(16), 1);
        chars.CopyTo(data, HeaderSize);
        return data;
    }
}
