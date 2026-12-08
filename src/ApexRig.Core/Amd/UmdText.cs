using System.Text;

namespace ApexRig.Core.Amd;

/// <summary>
/// Many AMD UMD settings are REG_BINARY values holding short UTF-16LE text ("1" = 31 00). Explore edits those as text
/// and writes them back in the same shape; anything that isn't clean printable text stays read-only hex.
/// </summary>
public static class UmdText
{
    /// <returns>The text, or null when the bytes aren't UTF-16LE printable ASCII (optionally ending in one 00 00).</returns>
    public static string? Decode(byte[] data)
    {
        if (data.Length < 2 || data.Length % 2 != 0) return null;
        var chars = new List<char>(data.Length / 2);
        for (var i = 0; i < data.Length; i += 2)
        {
            var c = (char)(data[i] | data[i + 1] << 8);
            if (c == '\0') return i == data.Length - 2 && chars.Count > 0 ? new string([.. chars]) : null;   // only a final terminator
            if (c is < ' ' or > '~') return null;
            chars.Add(c);
        }
        return new string([.. chars]);
    }

    public static bool HasTerminator(byte[] data) => data.Length >= 2 && data[^1] == 0 && data[^2] == 0;

    /// <exception cref="ArgumentException">text that isn't non-empty printable ASCII.</exception>
    public static byte[] Encode(string text, bool withTerminator)
    {
        if (string.IsNullOrEmpty(text) || text.Any(c => c is < ' ' or > '~'))
            throw new ArgumentException("Only letters, digits and plain punctuation can be stored here.", nameof(text));
        return Encoding.Unicode.GetBytes(withTerminator ? text + '\0' : text);
    }
}
