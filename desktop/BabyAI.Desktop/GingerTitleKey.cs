using System.Globalization;
using System.Text.RegularExpressions;

namespace BabyAI.Desktop;

// Keys are for comparison only. The driver and all evidence retain Ginger's exact text.
internal static class GingerTitleKey
{
    internal const string VialWord = @"\b(?:tube|vial|пробирка)\b";
    internal const string Volume = @"\b\d+(?:[.,]\d+)?\s+ml\b";
    internal const string Concentration = @"\b(?:edp|edt|edc|extrait(?:\s+de\s+parfum)?)\b";

    // Veto attribute-only fragments. An arbitrary supplier code in a taught
    // pair need not be a standard retail title or even contain a measure.
    internal static bool AttributesOnly(string key)
    {
        if (!Regex.IsMatch(key, Volume)) return false;
        var remainder = Regex.Replace(Regex.Replace(key, Volume, " "), Concentration, " ");
        remainder = Regex.Replace(remainder, VialWord, " ");
        remainder = Regex.Replace(remainder, @"\b(?:tester|муж(?:ской)?|жен(?:ский)?|unisex|унисекс|m|l|u|vintage|винтаж|lux|travel|spray)\b", " ");
        return !Regex.IsMatch(remainder, @"\p{L}");
    }

    // Only withhold a proposal. Another copy of a tester cannot become a
    // different product merely by changing alphabet, punctuation or position.
    internal static string? TesterVeto(string selected, string[] candidates)
    {
        var status = GingerTesterLabel.Read(selected);
        if (status is null)
            return "У выбранного кандидата неоднозначная метка тестера. Проверь форму выпуска.";
        static string RivalKey(string title) =>
            Regex.Replace(Canonical(GingerTesterLabel.WithoutLabelForVeto(title)), VialWord, "пробирка");
        string? selectedKey = null;
        foreach (var other in candidates)
        {
            if (other == selected || GingerChatItem.IsDeferredMark(other)) continue;
            var rival = GingerTesterLabel.Read(other);
            if (rival is false || (rival is true && status is false)) continue;
            if (RivalKey(other) != (selectedKey ??= RivalKey(selected))) continue;
            return rival is null
                ? "У одноимённого кандидата неоднозначная метка тестера. Нужна проверка пары."
                : "В списке несколько одинаковых тестеров. Проверь дубли в каталоге.";
        }
        return null;
    }

    internal static string NormalizeAttributes(string title)
    {
        var text = title.Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant();
        // Normalize only the validated dose, before punctuation is lost. Count
        // 1,50 ml and 1.5 ml as the same amount even when one is a literal hit.
        if (GingerBottleMeasure.Read(text, allowLitres: false) is { } dose)
            text = GingerBottleMeasure.Label.Replace(text,
                dose.Millilitres.ToString("0.############################", CultureInfo.InvariantCulture) + " ml", 1);
        // A spelling alias scoped to the exact brand, not general word joining.
        text = Regex.Replace(text, @"\bmoschino\s+cheapandchic\b", "moschino cheap and chic");
        text = GingerTesterLabel.Literal.Replace(text, "tester");
        text = Regex.Replace(text, @"\bтв\b", "edt");
        text = Regex.Replace(text, @"\bпв\b", "edp");
        text = Regex.Replace(text, @"(\d)\s*(?:ml|мл)\b", "$1 ml");
        // Move the entire phrase. Splitting "extrait de parfum" at "extrait"
        // would put the dose inside the name of the concentration.
        if (Regex.Matches(text, Volume).Count == 1 && Regex.Matches(text, Concentration).Count == 1)
        {
            text = Regex.Replace(text, "(" + Volume + @")\s+(" + Concentration + ")", "$2 $1");
            // Only a single, affirmative tester label immediately before a
            // complete trailing dose. Never strip it or move it across a name.
            if (GingerTesterLabel.Read(title) is true)
                text = Regex.Replace(text,
                    @"(?<!\S)(?:tester|\(\s*tester\s*\))\s+(" + Concentration + @"\s+" + Volume + @")\s*\z",
                    "$1 tester");
        }
        return text;
    }

    internal static string Canonical(string title)
    {
        var text = NormalizeAttributes(title);
        // Keep every lexical token: vintage, lux, gender, concentration and flankers are not noise.
        return string.Join(" ", Regex.Matches(text, @"[\p{L}\p{N}]+(?:[.,]\d+)?").Select(m => m.Value));
    }
}
