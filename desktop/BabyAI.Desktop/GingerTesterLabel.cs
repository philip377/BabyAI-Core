using System.Text.RegularExpressions;

namespace BabyAI.Desktop;

// Inspect the original spelling before tokenization can erase a question mark.
// False means no printed label, not a verdict about a supplier's learned codes.
internal static class GingerTesterLabel
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Word = @"(?<!\w)(?:tester|[tт][eе][cс][tт][eе][pр])(?!\w)";
    private const string Negation = @"(?<!\w)(?:не|not|non|no|без|without)(?:\s+|[-–—])(?:(?:a|an)\s+)?[([]?\s*";
    internal static readonly Regex Literal = new(Word, Options);
    private static readonly Regex Dented = new(@"\bнемного\s+подмят\b", Options);
    internal static readonly Regex NegativePrefix = new(Negation + "$", Options);
    private static readonly Regex Question = new(@"^\s*[)\]]?\s*[?？]", Options);
    private static readonly Regex WithPrefix = new(@"(?:" + Negation + ")?" + Word, Options);

    internal static bool? Read(string title) => Read(title, Literal);
    internal static bool ConfirmedDentedCondition(string title) => Read(title, Dented) is true;

    private static bool? Read(string title, Regex pattern)
    {
        title = title.Normalize(System.Text.NormalizationForm.FormKC);
        var labels = pattern.Matches(title);
        if (labels.Count == 0) return false;
        var label = labels[0];
        if (labels.Count != 1 || NegativePrefix.IsMatch(title[..label.Index]) ||
            Question.IsMatch(title[(label.Index + label.Length)..])) return null;
        return true;
    }

    // Only for finding a possible rival. This text can never authorize a pair.
    internal static string WithoutLabelForVeto(string title) =>
        WithPrefix.Replace(title.Normalize(System.Text.NormalizationForm.FormKC), " ");
}
