using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MyDitto.Core;

/// <summary>
/// Parsed search box text (SRC-1…SRC-7). Words are ANDed in any order; quoted text is an exact
/// phrase; recognized prefixes become filters; anything else is searched as text.
/// </summary>
public sealed partial class SearchQuery
{
    private enum Op { Lt, Le, Gt, Ge, Eq }

    private readonly List<string> _terms = new();
    private readonly List<string> _apps = new();
    private readonly List<string> _formats = new();
    private readonly List<(char Field, Op Op, long Value)> _numeric = new();
    private DateTime? _fromLocal; // inclusive
    private DateTime? _toLocal;   // exclusive

    /// <summary>Folded text terms (words and phrases), used for matching and highlighting.</summary>
    public IReadOnlyList<string> Terms => _terms;

    /// <summary>Type filter from the <c>type:</c> prefix or Alt+1…4.</summary>
    public ClipKind? Kind { get; private set; }

    public bool IsEmpty => _terms.Count == 0 && _apps.Count == 0 && _formats.Count == 0 &&
                           _numeric.Count == 0 && _fromLocal == null && _toLocal == null && Kind == null;

    [GeneratedRegex(@"^(w|h|size)(>=|<=|>|<|=)(\d+(?:\.\d+)?)(b|kb|k|mb|m|gb|g)?$")]
    private static partial Regex NumericFilter();

    public static SearchQuery Parse(string? text, ClipKind? kind = null, DateTime? today = null)
    {
        var q = new SearchQuery { Kind = kind };
        if (string.IsNullOrWhiteSpace(text))
            return q;
        var day = (today ?? DateTime.Today).Date;
        foreach (var (token, quoted) in Tokenize(text))
        {
            if (quoted)
            {
                var phrase = TextFolding.Fold(token);
                if (phrase.Length > 0) q._terms.Add(phrase);
            }
            else if (!q.TryParseFilter(token, day, kind != null))
            {
                q._terms.Add(TextFolding.Fold(token));
            }
        }
        return q;
    }

    private static IEnumerable<(string Token, bool Quoted)> Tokenize(string text)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0) { yield return (sb.ToString(), false); sb.Clear(); }
                i++;
            }
            else if (c == '"')
            {
                int end = text.IndexOf('"', i + 1);
                if (end < 0) end = text.Length;
                var inner = text.Substring(i + 1, end - i - 1);
                if (sb.Length > 0)
                {
                    // prefix:"quoted value" stays one (filter) token
                    sb.Append(inner);
                    yield return (sb.ToString(), false);
                    sb.Clear();
                }
                else if (inner.Length > 0)
                {
                    yield return (inner, true);
                }
                i = end + 1;
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        if (sb.Length > 0) yield return (sb.ToString(), false);
    }

    private bool TryParseFilter(string token, DateTime today, bool kindLocked)
    {
        var lower = token.ToLowerInvariant();
        switch (lower)
        {
            case "today":
                _fromLocal = today; _toLocal = today.AddDays(1);
                return true;
            case "yesterday":
                _fromLocal = today.AddDays(-1); _toLocal = today;
                return true;
        }

        int colon = lower.IndexOf(':');
        if (colon > 0)
        {
            var key = lower[..colon];
            var value = token[(colon + 1)..];
            var valueLower = value.ToLowerInvariant();
            switch (key)
            {
                case "type":
                {
                    ClipKind? k = valueLower switch
                    {
                        "image" or "images" or "img" or "picture" => ClipKind.Image,
                        "text" or "txt" => ClipKind.Text,
                        "file" or "files" => ClipKind.Files,
                        _ => null,
                    };
                    if (k == null) return false;
                    if (!kindLocked) Kind = k;
                    return true;
                }
                case "app":
                    if (value.Length == 0) return false;
                    _apps.Add(TextFolding.Fold(value));
                    return true;
                case "fmt":
                    if (value.Length == 0) return false;
                    _formats.Add(value.ToUpperInvariant());
                    return true;
                case "after":
                case "before":
                {
                    if (!TryParseDate(value, out var date)) return false;
                    if (key == "after") _fromLocal = date; else _toLocal = date;
                    return true;
                }
                default:
                    return false;
            }
        }

        var m = NumericFilter().Match(lower);
        if (m.Success)
        {
            var field = m.Groups[1].Value[0]; // 'w', 'h' or 's'
            var op = m.Groups[2].Value switch
            {
                ">=" => Op.Ge, "<=" => Op.Le, ">" => Op.Gt, "<" => Op.Lt, _ => Op.Eq,
            };
            var number = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            var unit = m.Groups[4].Value;
            if (field == 's')
            {
                number *= unit switch
                {
                    "kb" or "k" => 1024d,
                    "mb" or "m" => 1024d * 1024,
                    "gb" or "g" => 1024d * 1024 * 1024,
                    _ => 1d,
                };
            }
            else if (unit.Length > 0)
            {
                return false;
            }
            _numeric.Add((field, op, (long)number));
            return true;
        }
        return false;
    }

    private static bool TryParseDate(string value, out DateTime date) =>
        DateTime.TryParseExact(value, new[] { "yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd", "yyyy.MM.dd" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public bool Matches(ClipItem item)
    {
        if (Kind is ClipKind k && item.Kind != k)
            return false;

        if (_fromLocal != null || _toLocal != null)
        {
            var local = item.LastUsedUtc.ToLocalTime();
            if (_fromLocal is DateTime from && local < from) return false;
            if (_toLocal is DateTime to && local >= to) return false;
        }

        foreach (var app in _apps)
        {
            if (item.SourceApp == null || !TextFolding.Fold(item.SourceApp).Contains(app, StringComparison.Ordinal))
                return false;
        }

        foreach (var fmt in _formats)
        {
            if (item.ImgFormat == null) return false;
            bool ok = fmt == "DIB"
                ? item.ImgFormat.StartsWith("DIB", StringComparison.OrdinalIgnoreCase)
                : string.Equals(item.ImgFormat, fmt, StringComparison.OrdinalIgnoreCase);
            if (!ok) return false;
        }

        foreach (var (field, op, value) in _numeric)
        {
            long? actual = field switch
            {
                'w' => item.ImgWidth,
                'h' => item.ImgHeight,
                _ => item.SizeBytes,
            };
            if (actual is not long a) return false;
            bool ok = op switch
            {
                Op.Lt => a < value,
                Op.Le => a <= value,
                Op.Gt => a > value,
                Op.Ge => a >= value,
                _ => a == value,
            };
            if (!ok) return false;
        }

        if (_terms.Count > 0)
        {
            var text = item.SearchText;
            foreach (var term in _terms)
            {
                if (!text.Contains(term, StringComparison.Ordinal))
                    return false;
            }
        }
        return true;
    }
}
