using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PixelWizard.Core.Ai;

/// <summary>
/// Stores the exact text sent to an AI peer in an audit entry's fields without losing any of it to the timeline's
/// per-field length limit (ADR-002 B4: the host timeline records exactly what was sent). The text is split into
/// numbered parts of at most <see cref="PartChars"/> characters, plus the part count and a SHA-256 of its UTF-8 bytes,
/// so a reader can tell a complete record from a damaged one.
/// </summary>
public static class AiAuditText
{
    /// <summary>Far below the timeline's default field limit (4096), so parts survive a stricter configuration too.</summary>
    public const int PartChars = 1024;

    public const string PartsKey = "parts";
    public const string Sha256Key = "sha256";
    public static string PartKey(int index) => "text." + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>Adds <c>parts</c>, <c>text.1</c>..<c>text.N</c> and <c>sha256</c> to <paramref name="fields"/>.</summary>
    public static void Write(string text, IDictionary<string, string> fields)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(fields);
        int index = 0, pos = 0;
        while (pos < text.Length)
        {
            int len = Math.Min(PartChars, text.Length - pos);
            // Never split a surrogate pair across parts.
            if (pos + len < text.Length && char.IsHighSurrogate(text[pos + len - 1])) len--;
            fields[PartKey(++index)] = text.Substring(pos, len);
            pos += len;
        }
        fields[PartsKey] = index.ToString(CultureInfo.InvariantCulture);
        fields[Sha256Key] = Hash(text);
    }

    /// <summary>The recorded text, or null if any part is missing or the result does not match the recorded hash.</summary>
    public static string? Read(IReadOnlyDictionary<string, string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (!fields.TryGetValue(PartsKey, out var p) || !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out int parts)
            || !fields.TryGetValue(Sha256Key, out var sha))
            return null;
        var sb = new StringBuilder();
        for (int i = 1; i <= parts; i++)
        {
            if (!fields.TryGetValue(PartKey(i), out var part)) return null;
            sb.Append(part);
        }
        var text = sb.ToString();
        return string.Equals(Hash(text), sha, StringComparison.Ordinal) ? text : null;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
