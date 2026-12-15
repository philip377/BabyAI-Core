using System.Globalization;
using System.Text.RegularExpressions;

namespace BabyAI.Desktop;

// Read the original spelling, before token cleanup can turn .5ml into 5ml
// or move EDP inside a range or multiplier such as 2*2ml.
internal readonly record struct GingerBottleMeasure(decimal Millilitres, int End)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    internal static readonly Regex Label = new(
        @"(?<![\w.,])(?<amount>\d{1,8}(?:[.,]\d{1,6})?)\s*(?<unit>ml|мл|l|л)(?!\w)", Options);
    private static readonly Regex AnyQuantity = new(@"\d\s*(?:ml|мл|l|л|oz|g|гр|г)\b", Options);
    private static readonly Regex Composite = new(
        @"\b(?:набор|комплект|set|kit|multipack|duo|trio)\b|\b\d+\s*(?:шт|pcs?|флакон\w*|bottles?|[- ]?packs?)\b|" +
        @"\b\d+\s*(?:[-‐‑–—]\s*)?(?:vials|tubes|пробирки|пробирок)\b", Options);
    private static readonly Regex Before = new(
        @"(?:[×*/+−\-–—~≈±]|\d[.,]|(?<!\p{L})[xх]|\b(?:около|примерно|до|от|about|approx\.?)|\b\d+\s+)\s*\(?\s*$", Options);
    private static readonly Regex After = new(
        @"^\s*\(?\s*(?:[xх×*/+−\-–—±]\s*\d|(?:примерно|approx\.?)(?!\w))", Options);

    internal static decimal? Amount(Match measure)
    {
        if (!measure.Success || !decimal.TryParse(measure.Groups["amount"].Value.Replace(',', '.'),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
            return null;
        return measure.Groups["unit"].Length == 1 ? value * 1000 : value;
    }

    internal static GingerBottleMeasure? Read(string title, bool allowLitres = true)
    {
        var measure = Label.Match(title);
        if (Amount(measure) is not decimal value || (!allowLitres && measure.Groups["unit"].Length == 1) ||
            AnyQuantity.Matches(title).Count != 1 || Composite.IsMatch(title))
            return null;
        var end = measure.Index + measure.Length;
        if (Before.IsMatch(title[..measure.Index]) || After.IsMatch(title[end..])) return null;
        return new GingerBottleMeasure(value, end);
    }
}
