using System.Net;
using System.Text.RegularExpressions;

namespace oyinQ.Bot.Integrations.OpenAI;

public static partial class GameDescriptionText
{
    public static string? CleanSource(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw) || maxLength <= 0) return null;
        // The upstream metadata snapshot is limited to 20,000 characters. Bound markup processing too.
        var text = WebUtility.HtmlDecode(raw[..Math.Min(raw.Length, 60_000)]);
        text = HiddenHtml().Replace(text, " ");
        text = BlockTags().Replace(text, " ");
        text = HtmlTags().Replace(text, "");
        text = MarkdownLinks().Replace(text, "$1");
        text = MarkdownPrefixes().Replace(text, "");
        text = text.Replace("**", "").Replace("__", "").Replace("~~", "").Replace((char)96, ' ');
        text = Whitespace().Replace(text, " ").Trim();
        if (text.Length <= maxLength) return text.Length == 0 ? null : text;
        int length = maxLength;
        if (char.IsHighSurrogate(text[length - 1])) length--;
        return length > 0 ? text[..length].TrimEnd() : null;
    }

    // For sources licensed for excerpts, take complete sentences in their original language.
    public static string? Fallback(string? raw, int maxLength)
    {
        if (maxLength <= 0 || CleanSource(raw, 20_000) is not { } text || HasPrivateMarkers(text)) return null;
        var end = SentenceEnds(text).Take(2).TakeWhile(i => i <= maxLength).LastOrDefault();
        return end == 0 || !text[..end].Any(char.IsLetter) ? null : text[..end];
    }

    // Display-only sources can be used verbatim when the whole description already fits.
    public static string? FullFallback(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > maxLength || HasMarkup(raw) || HasPrivateMarkers(raw)
            || !raw.Any(char.IsLetter) || !SentenceEnds(raw).Contains(raw.Length)) return null;
        return raw;
    }

    public static bool IsValidRussian(string? text, int maxLength, int maxSentences = 2)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > maxLength || HasMarkup(text)
            || ServiceText().IsMatch(text) || ContactOrCredential().IsMatch(text)
            || NonRussianCyrillic().IsMatch(text) || text.Contains('…') || text.Contains("..", StringComparison.Ordinal)
            || Unfinished().IsMatch(text)) return false;
        var words = RussianWords().Matches(text);
        if (words.Count < 2 || words.Sum(m => m.Length) * 2 < text.Count(char.IsLetter)) return false;
        var ends = SentenceEnds(text).Take(maxSentences + 1).ToArray();
        return ends.Length > 0 && ends.Length <= maxSentences && ends[^1] == text.Length;
    }

    internal static string[] CleanTaxonomy(IEnumerable<string>? labels) => (labels ?? [])
        .Where(label => !string.IsNullOrWhiteSpace(label) && !HasPrivateMarkers(label))
        .Select(label => CleanSource(label, 120))
        .OfType<string>()
        .Where(label => !HasPrivateMarkers(label))
        .Order(StringComparer.Ordinal)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(32)
        .ToArray();

    internal static bool HasPrivateMarkers(string text) => ContactOrCredential().IsMatch(text);

    private static bool HasMarkup(string text) =>
        text.Any(c => c is '<' or '>' or '*' or '_' or '[' or ']' or '{' or '}' or '#' or '~' or (char)96
            || char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
        || text.StartsWith("- ") || text.StartsWith("•") || !string.Equals(WebUtility.HtmlDecode(text), text, StringComparison.Ordinal);

    private static IEnumerable<int> SentenceEnds(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('.' or '!' or '?' or '。' or '！' or '？')) continue;
            int end = i + 1;
            while (end < text.Length && text[end] is '"' or '\'' or '»' or '”' or ')' or '!' or '?') end++;
            if (end < text.Length && !char.IsWhiteSpace(text[end]) && text[i] is not ('。' or '！' or '？')) continue;
            if (text[i] == '.' && Abbreviation().IsMatch(text.AsSpan(0, i + 1))) continue;
            yield return end;
            i = end - 1;
        }
    }

    [GeneratedRegex(@"<!--.*?(?:-->|$)|<(script|style)\b[^<>]*>.*?(?:</\1\s*>|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HiddenHtml();
    [GeneratedRegex(@"</?(?:p|div|br|li|ul|ol|tr|h[1-6])\b[^<>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTags();
    [GeneratedRegex(@"</?[a-z][^<>]*(?:>|$)", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTags();
    [GeneratedRegex(@"\[([^\[\]\r\n]+)\]\([^()\r\n]+\)")]
    private static partial Regex MarkdownLinks();
    [GeneratedRegex(@"^[ \t]{0,3}(?:#{1,6}|>|[-*])\s+", RegexOptions.Multiline)]
    private static partial Regex MarkdownPrefixes();
    [GeneratedRegex(@"[\s\p{Cc}\p{Cf}]+")]
    private static partial Regex Whitespace();
    [GeneratedRegex(@"\b(?:mr|mrs|ms|dr|prof|e\.g|i\.e|т\.е|т\.к|напр|\p{L})\.$", RegexOptions.IgnoreCase)]
    private static partial Regex Abbreviation();
    [GeneratedRegex(@"[А-Яа-яЁё]+")]
    private static partial Regex RussianWords();
    [GeneratedRegex(@"[\p{IsCyrillic}-[А-Яа-яЁё]]")]
    private static partial Regex NonRussianCyrillic();
    [GeneratedRegex(@"(?:^|[.!?]\s+)(?:вот\s+(?:(?:краткое|готовое|русское)\s+)?(?:описание|вариант|перевод)|(?:краткое описание|описание игры|описание|перевод|результат)\s*[:—-]|(?:конечно|извините|простите|к сожалению|прошу прощения|не удалось)\b)|\b(?:как (?:языковая модель|искусственный интеллект|ии)\b|(?:я\s+)?не могу\b|(?:предоставьте|пришлите|уточните)\s+(?:исходн|описан|данн)|исходное описание|источник не (?:сообщает|указывает|уточняет)\b|в описании нет\b|недостаточно (?:данных|информации))", RegexOptions.IgnoreCase)]
    private static partial Regex ServiceText();
    [GeneratedRegex(@"\b(?:и|или|а|но|для|чтобы|в|с|из|над|под|на|по|где|которы[йех])[.!?](?:[»"")])?$", RegexOptions.IgnoreCase)]
    private static partial Regex Unfinished();
    [GeneratedRegex(@"@[\w.-]+|-100\d{7,}|\b(?:https?://|tg://|t\.me/|sk-(?:proj-)?[a-z0-9_-]{12,}|bearer\s+[a-z0-9._-]{8,}|[0-9]{7,12}:[a-z0-9_-]{20,})|\b(?:telegram[_ ]?(?:user|chat)?[_ ]?id|chat_id|api[_ -]?key|access[_ -]?token|password)\s*[:=]", RegexOptions.IgnoreCase)]
    private static partial Regex ContactOrCredential();
}
