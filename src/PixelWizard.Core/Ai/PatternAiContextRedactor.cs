using System.Text.RegularExpressions;

namespace PixelWizard.Core.Ai;

/// <summary>
/// The host-side pattern redactor (ADR-002 B4). Order matters: secrets first (a token can contain an
/// email-like or number-like run), then structured numbers, then addresses and paths. Replacement text names
/// only the category. Fails closed: if any pattern times out, the whole text is withheld.
///
/// Known limits (documented, tested): phone numbers are matched only when they start with '+', '(' or '0'
/// (so dates and plain counters survive); a user-profile path is redacted up to the first whitespace or quote.
/// </summary>
public sealed class PatternAiContextRedactor : IAiContextRedactor
{
    public const string Unchecked = "[withheld: could not be checked]";
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);
    private const RegexOptions Opts = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private sealed record Rule(string Category, Regex Pattern, Func<Match, string?> Replace);

    private static Rule Plain(string category, string pattern, string placeholder, RegexOptions extra = RegexOptions.None) =>
        new(category, new Regex(pattern, Opts | extra, Timeout), _ => placeholder);

    private static readonly Rule[] Rules =
    {
        Plain("secret", @"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)", "[secret]"),
        Plain("secret", @"\beyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}", "[secret]"),
        // scheme://user:password@host -> scheme://[secret]@host
        new("secret", new Regex(@"\b([a-z][a-z0-9+.-]*://)[^\s/:@]+:[^\s/@]+@", Opts | RegexOptions.IgnoreCase, Timeout),
            m => m.Groups[1].Value + "[secret]@"),
        Plain("secret", @"\bbearer\s+[A-Za-z0-9._~+/-]+=*", "Bearer [secret]", RegexOptions.IgnoreCase),
        // key: value / key=value for secret-looking keys; the key is kept so the context still makes sense.
        new("secret", new Regex(
                @"\b((?:password|passwd|pwd|passphrase|secret|client[_-]?secret|token|access[_-]?token|refresh[_-]?token|api[_-]?key|access[_-]?key|private[_-]?key|authorization|auth)\b[""']?\s*[:=]\s*)(?!Bearer\s)(""[^""]*""|'[^']*'|[^\s,;]+)",
                Opts | RegexOptions.IgnoreCase, Timeout),
            m => m.Groups[1].Value + "[secret]"),
        Plain("secret", @"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\bgh[pousr]_[A-Za-z0-9]{30,}|\bgithub_pat_[A-Za-z0-9_]{20,}|\bxox[abprs]-[A-Za-z0-9-]{10,}|\bsk-[A-Za-z0-9_-]{20,}|\bAIza[0-9A-Za-z_-]{35}", "[secret]"),
        // Long hex (32+) or long base64-like runs that mix letters and digits.
        Plain("secret", @"\b[A-Fa-f0-9]{32,}\b", "[secret]"),
        new("secret", new Regex(@"(?<![A-Za-z0-9+/_-])[A-Za-z0-9+/_-]{40,}={0,2}", Opts, Timeout),
            m => m.Value.Any(char.IsDigit) && m.Value.Any(char.IsLetter) ? "[secret]" : null),
        Plain("email", @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}\b", "[email]"),
        new("iban", new Regex(@"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?\b", Opts, Timeout),
            m => IsIban(m.Value) ? "[iban]" : null),
        new("card", new Regex(@"(?<![\w-])\d(?:[ -]?\d){12,18}(?![\w-])", Opts, Timeout),
            m => PassesLuhn(m.Value) ? "[card]" : null),
        Plain("ip", @"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?![\d.])", "[ip]"),
        // IPv6: either 8 groups, or a compressed form containing "::" (times like 12:30:45 never match).
        Plain("ip", @"(?<![\w:])(?:(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){0,6}[0-9A-Fa-f]{0,4}::(?:[0-9A-Fa-f]{1,4}:){0,6}[0-9A-Fa-f]{0,4})(?:%\w+)?(?![\w:])", "[ip]"),
        new("phone", new Regex(@"(?<![\w+])(?:\+|\(|0)[\d\s()./-]{7,}\d(?!\w)", Opts, Timeout),
            m => m.Value.Count(char.IsDigit) is >= 9 and <= 15 ? "[phone]" : null),
        Plain("path", @"\b[A-Za-z]:\\(?:Users|Documents and Settings)\\[^\s""'<>|]*", "[path]", RegexOptions.IgnoreCase),
        Plain("path", @"(?<![\w/])/(?:Users|home)/[^\s""'<>|]+", "[path]"),
    };

    public AiRedactionResult Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var counts = new Dictionary<string, int>();
        try
        {
            foreach (var rule in Rules)
            {
                text = rule.Pattern.Replace(text, m =>
                {
                    var replacement = rule.Replace(m);
                    if (replacement == null) return m.Value;
                    counts[rule.Category] = counts.GetValueOrDefault(rule.Category) + 1;
                    return replacement;
                });
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new AiRedactionResult(Unchecked, new Dictionary<string, int> { ["unchecked"] = 1 });
        }
        return new AiRedactionResult(text, counts);
    }

    private static bool PassesLuhn(string candidate)
    {
        var digits = candidate.Where(char.IsDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19) return false;
        int sum = 0;
        for (int i = 0; i < digits.Length; i++)
        {
            int d = digits[digits.Length - 1 - i];
            if (i % 2 == 1) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        return sum % 10 == 0 && digits.Any(d => d != 0);
    }

    private static bool IsIban(string candidate)
    {
        var s = candidate.Replace(" ", "");
        if (s.Length is < 15 or > 34) return false;
        var rearranged = s[4..] + s[..4];
        int mod = 0;
        foreach (char c in rearranged)
        {
            if (char.IsDigit(c)) mod = (mod * 10 + (c - '0')) % 97;
            else if (c is >= 'A' and <= 'Z') mod = (mod * 100 + (c - 'A' + 10)) % 97;
            else return false;
        }
        return mod == 1;
    }
}
