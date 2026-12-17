using System.Text.RegularExpressions;

namespace BabyAI.Desktop;

// Compare a narrowly defined supplier notation, never the model's paraphrase.
// No translation of bare initials in a fragrance name or of the catalogue text.
internal sealed record GingerSupplierGender(string Code, string Label, bool MayOmit, int Start, int Length)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Symbol = new(@"\(\s*(?<code>[lmu])\s*\)", Options);
    private static readonly Regex Definition = new(
        @"\(\s*(?<code>[lmu])\s*\)\s*(?:[-:–—=]|означает|это)\s*(?<label>жен(?:ский)?|муж(?:ской)?|унисекс)\b", Options);
    private static readonly Regex Explicit = new(@"\(\s*(?<label>жен(?:ский)?|муж(?:ской)?|унисекс|unisex)\s*\)", Options);
    private static readonly Regex Omission = new(
        @"\bунисекс\s+(?:у\s+нас\s+)?(?:это\s+)?в\s+(?:кандидатах|каталоге)\s+(?:указано\s+не\s+будет|не\s+указан[оа]?|не\s+указыва(?:ем|ют))\b", Options);
    private static readonly Regex Doubt = new(
        @"[?？]|\b(?:не\s+(?:означает|жен\w*|муж\w*|унисекс)|ошиб\w*|отмен\w*|неверн\w*|неправил\w*|исключени\w*|возможно|иногда|пример)\b", Options);

    private static string LabelOf(Match entry) => entry.Groups["label"].Value.ToLowerInvariant() switch
    {
        "муж" or "мужской" => "муж",
        "жен" or "женский" => "жен",
        _ => "унисекс"
    };

    internal static GingerSupplierGender? Read(string source, string lesson)
    {
        var codes = Symbol.Matches(source);
        if (codes.Count != 1 || string.IsNullOrWhiteSpace(lesson) || Explicit.IsMatch(source) ||
            Regex.IsMatch(source, @"[?？]|\b(?:не|без|или|not|or|no)\s*\(", Options)) return null;
        var marker = codes[0];
        if (marker.Index == 0 || !char.IsWhiteSpace(source[marker.Index - 1]) ||
            !Regex.IsMatch(source[(marker.Index + marker.Length)..],
                @"\A\s+(?:\d+(?:[.,]\d+)?\s*(?:ml|мл)|edp|edt|edc|пв|тв|extrait)\b", Options)) return null;
        var code = marker.Groups["code"].Value.ToLowerInvariant();
        var label = code switch { "m" => "муж", "l" => "жен", _ => "унисекс" };
        var found = false;
        foreach (var line in lesson.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Symbol.Matches(line).Any(m => m.Groups["code"].Value.ToLowerInvariant() == code)) continue;
            if (Doubt.IsMatch(line)) return null;
            foreach (Match definition in Definition.Matches(line))
            {
                if (definition.Groups["code"].Value.ToLowerInvariant() != code) continue;
                if (LabelOf(definition) != label) return null;
                found = true;
            }
        }
        if (!found) return null;
        var omit = code == "u" && Omission.IsMatch(lesson) &&
            !Omission.Matches(lesson).Any(match =>
                Regex.IsMatch(lesson[(match.Index + match.Length)..], @"\A\s*[?？]", Options)) &&
            !Regex.IsMatch(Omission.Replace(lesson, " "),
                @"\bунисекс\b[^\r\n.?!]{0,80}\b(?:всегда|обязательно|иногда|указан[оа]?|указывают|указываем)\b", Options);
        return new(code, label, omit, marker.Index, marker.Length);
    }

    internal string Replace(string title, string label) =>
        title[..Start] + (label.Length == 0 ? "" : "(" + label + ")") + title[(Start + Length)..];

    internal bool Compatible(string candidate)
    {
        var explicitLabels = Explicit.Matches(candidate);
        if (Symbol.IsMatch(candidate) || candidate.IndexOfAny(['?', '？']) >= 0) return false;
        return explicitLabels.Count == 1 ? LabelOf(explicitLabels[0]) == Label :
            explicitLabels.Count == 0 && MayOmit &&
            !Regex.IsMatch(candidate, @"\b(?:муж\w*|жен\w*|femme|homme|men|man|woman|women|унисекс|unisex)\b", Options);
    }
}
