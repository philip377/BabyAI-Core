# Headless lexical regression: compile only the actual production method.
# No dot-source, driver declarations, Accessibility, native API, process lookup or UI.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$sourcePath = Join-Path $PSScriptRoot '../scripts/windows/ginger-navigation.ps1'
$source = Get-Content -LiteralPath $sourcePath -Raw -Encoding UTF8
$signature = '    public static bool SearchWordsDescribeSource(string[] words,string source) {'
$start = $source.IndexOf($signature, [StringComparison]::Ordinal)
if ($start -lt 0 -or $source.IndexOf($signature, $start + $signature.Length, [StringComparison]::Ordinal) -ge 0) {
    throw 'Expected exactly one production SearchWordsDescribeSource definition'
}
$methodMatch = [regex]::Match($source.Substring($start), '(?ms)^    public static bool SearchWordsDescribeSource\(string\[\] words,string source\) \{.*?^    \}')
if (-not $methodMatch.Success) { throw 'Production method closing boundary missing' }
$method = $methodMatch.Value
# Fail if extraction ever extends into another driver member. A changed dependency
# must be reviewed explicitly; this smoke never imports the driver to make it pass.
if ([regex]::Matches($method, '(?m)^    (public|private|internal) ').Count -ne 1) {
    throw 'Extraction unexpectedly included another production member'
}
$code = @'
using System;
using System.Collections.Generic;
public static class GingerQuerySourceProduction {
'@ + "`n" + $method + "`n" + @'
}
public static class GingerQuerySourceSmoke {
    private static int checks;
    private static readonly List<string> failures = new List<string>();
    private static void Case(bool expected, string source, string[] words, string name) {
        checks++;
        bool actual = GingerQuerySourceProduction.SearchWordsDescribeSource(words, source);
        if (actual != expected) failures.Add(name + ": expected " + expected + ", got " + actual);
    }
    private static void Yes(string source, string[] words, string name) { Case(true, source, words, name); }
    private static void No(string source, string[] words, string name) { Case(false, source, words, name); }
    public static int Run() {
        // All expectations below are literal fixtures, not a duplicate tokenization
        // or normalization implementation. Word boundaries may join punctuation.
        Yes("Alpha (L) 30 ml EDP (sample)", new[]{"Alpha","(","L",")","30","ml","EDP","sample"}, "repeated delimiters around trailing word");
        No("Alpha (L) 30 ml EDP (sample)", new[]{"Alpha","(","L",")","30","ml","EDP","tester"}, "different trailing word");
        No("Alpha 30 ml EDP (sample)", new[]{"Alpha","30","ml","EDP","sample"}, "first delimiters cannot disappear");
        const string year="Aster (M) 25ml EDT (2012)";
        Yes(year,new[]{"Aster","(","M",")","25","ml","edt","2012"},"terminal edition retains year");
        No(year,new[]{"Aster","(","M",")","25","ml","edt","2013"},"different edition year");
        No(year,new[]{"Aster","(","M",")","25","ml","edt"},"omitted edition year");
        No(year,new[]{"Aster","(","M",")","2012","25","ml","edt"},"reordered edition year");
        No("Aster 25ml EDT (2012)",new[]{"Aster","25","ml","edt","2012"},"unique year delimiters cannot disappear");
        const string note="Aster Alto (M) 75ml EDT (new design)";
        string[] panel={"Aster","Alto","(","M",")","75","ml","EDT","new","design"};
        Yes(note,panel,"second parentheses omitted but both note words preserved");
        Yes("Aster D*une (L) 75ml EDT (new design)",new[]{"Aster","D","*","une","(","L",")","75","ml","edt","new","design"},"internal star retained");
        Yes("Aster Alto (U)50 ml edp тестер (в коробке)",new[]{"Aster","Alto","(U)","50","ml","edp","тестер","в","коробке"},"tester and two words including single letter");
        Yes("Aster Alto (L) 25ml EDP тестер (слегка мятая коробка)",new[]{"Aster","Alto","(L)","25ml","edp","тестер","слегка","мятая","коробка"},"all three trailing words retained");
        No("Aster Alto (M) 75ml EDT (new design",panel,"unclosed note");
        No("Aster Alto (M) 75ml EDT ((new design))",panel,"nested note");
        No("Aster Alto (M) 75ml EDT (design new)",panel,"note words reordered");
        No("Aster Alto (M) 75ml EDT (old design)",panel,"note word substituted");
        No("Aster Alto (M) 75ml EDT (new design tester)",panel,"missing last note word");
        No("Aster Alto (M) 75ml EDT (new design) tester",panel,"trailing tester dropped");
        No("Aster Alto (M) 75ml EDT tester (new design)",panel,"missing tester before note");
        No("Aster Alto (L) 75ml EDT (new design)",panel,"different gender before note");
        No("Aster Alto (M) 75ml EDP (new design)",panel,"different strength before note");
        No("Aster Alto (M) 25ml EDT (new design)",panel,"different dose before note");
        No("Aster Alto (M) 75ml EDT (new design)",new[]{"Aster","Alto","M","75ml","EDT","(new design)"},"first pair may not disappear");
        No("Aster Alto (M) 75ml EDT (new design)",new[]{"Aster","Alto","(M)","75ml","EDT","(","new","design"},"only closing delimiter missing");
        No("Aster Alto (M) 75ml EDT (new design)",new[]{"Aster","Alto","(M)","75ml","EDT","new","design",")"},"only opening delimiter missing");
        No("Aster Alto (M) 75ml EDT (new 2012)",new[]{"Aster","Alto","(M)","75ml","EDT","new","2012"},"no new numeric note form");
        No("Aster 2012 Alto 2012 75ml EDT",new[]{"Aster","2012","Alto","75ml","EDT"},"repeated year missing, cannot certify query");
        No("Aster Alto (L) SET (75ml EDT + 25g/l)",new[]{"Aster","Alto","(L)","SET","75ml","EDT","+","25","g","/"},"abbreviation lost inside set");
        const string kit="Aster Alto (L) (30ml edp + 5ml";
        Yes(kit,new[]{"Aster","Alto","(","L",")","30","ml","edp","+","5"},"pack reuses opening delimiter and unit");
        No(kit,new[]{"Aster","Alto","(","L",")","5","ml","edp","+","30"},"reordered pack quantities");
        No(kit,new[]{"Aster","Alto","(","L",")","30","ml","edp","+","7"},"different second amount");
        No(kit,new[]{"Aster","Alto","(","L",")","30","ml","edt","+","5"},"different concentration");
        No(kit,new[]{"Aster","Alto","(","L",")","30","ml","edp","5"},"missing pack separator");
        No("Aster Alto (L) (30ml edp + 5g",new[]{"Aster","Alto","(","L",")","30","ml","edp","+","5"},"different second unit");
        No(kit,new[]{"Aster","(","L",")","30","ml","edp","+","5"},"stale shorter product name");
        const string source = "Giv.Songe Precieux (L) 50ml edt L.E.";
        Yes(source, new[]{"Giv.Songe", "Precieux", "(L)", "50ml", "edt", "L.E."}, "real exact grouped tokens");
        Yes(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", "L", ".", "E", "."}, "real exact split tokens");
        Yes(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", ".", "E", "."}, "real legacy letters-only dedup");
        Yes(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", "E"}, "real observed letters-and-dots dedup");
        Yes(source, new[]{"GIV", ".", "SONGE", "PRECIEUX", "(", "l", ")", "50", "ML", "EdT", "e"}, "real invariant case comparison");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt"}, "missing abbreviation E");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "E"}, "missing concentration edt");
        No(source, new[]{"Giv", ".", "Precieux", "(", "L", ")", "50", "ml", "edt", "E"}, "missing name Songe");
        No(source, new[]{"Giv", ".", "Songe", "(", "L", ")", "50", "ml", "edt", "E"}, "missing name Precieux");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "5", "ml", "edt", "E"}, "50 changed to 5");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "100", "ml", "edt", "E"}, "stale different volume");
        No(source, new[]{"Giv", ".", "Precieux", "Songe", "(", "L", ")", "50", "ml", "edt", "E"}, "reordered names");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edp", "E"}, "stale concentration");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", "E", "Blue"}, "foreign extra variant");
        No(source, new[]{"Giv", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", "E"}, "all dots absent");
        No(source, new[]{"Giv", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", ".", "E"}, "missing first dot cannot use later dot");
        No(source, new[]{"Giv", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", "E", "."}, "first dot moved to end");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", ".", "E"}, "only two of three dots retained before E");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", "E", "."}, "only two of three dots retained after E");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", "L", "E"}, "dots-only collapse is not third form");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "L", "50", "ml", "edt", "E"}, "parentheses cannot disappear");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", ")", "50", "ml", "edt", "E"}, "first abbreviation L missing");
        No(source, new[]{"Giv", ".", "Songe", "Precieux", "(", "L", ")", "50", "ml", "edt", "LE"}, "abbreviation letters merged");

        Yes("Alpha Alpha BETA alpha", new[]{"Alpha", "BETA"}, "legacy letter collapse keeps first occurrence");
        Yes("Alpha Alpha BETA alpha", new[]{"Alpha", "Alpha", "BETA", "alpha"}, "legacy exact repeats");
        No("Alpha Alpha BETA alpha", new[]{"Alpha", "BETA", "alpha"}, "partial letter collapse rejected");
        No("Alpha Alpha BETA alpha", new[]{"BETA", "Alpha"}, "letter dedup cannot reorder");
        Yes("L.E. L.E.", new[]{"L", ".", "E"}, "all repeated literal dots and letters collapsed");
        Yes("L.E. L.E.", new[]{"L", ".", "E", ".", ".", "."}, "legacy letters-only preserves every dot");
        No("L.E. L.E.", new[]{"L", ".", "E", ".", "."}, "partial abbreviation dots rejected");
        No("L.E.", new[]{"L", "."}, "unique abbreviation letter never removed");
        No("L.E.", new[]{"E", "."}, "first abbreviation letter never removed");
        Yes("A.A.B", new[]{"A", ".", ".", "B"}, "legacy abbreviation preserves all dots after repeated A");
        Yes("A.A.B", new[]{"A", ".", "B"}, "full abbreviation collapse removes only repeated dot and A");

        Yes("A/B/A", new[]{"A", "/", "B", "/", "A"}, "slash exact");
        Yes("A/B/A", new[]{"A", "/", "B", "/"}, "slash preserved under letter collapse");
        No("A/B/A", new[]{"A", "/", "B"}, "slash cannot collapse");
        Yes("A.B/A.B", new[]{"A", ".", "B", "/"}, "dot collapse preserves slash");
        No("A.B/A.B", new[]{"A", ".", "B"}, "dot collapse cannot remove slash");
        Yes("A-B-A", new[]{"A", "-", "B", "-"}, "hyphen preserved under letter collapse");
        No("A-B-A", new[]{"A", "-", "B"}, "hyphen cannot collapse");
        Yes("A,B,A", new[]{"A", ",", "B", ","}, "comma preserved under letter collapse");
        No("A,B,A", new[]{"A", ",", "B"}, "comma cannot collapse");
        Yes("A․B․A", new[]{"A", "․", "B", "․"}, "unicode dot-like punctuation is preserved");
        No("A․B․A", new[]{"A", "․", "B"}, "unicode dot-like punctuation cannot collapse");
        No("A․B․A", new[]{"A", ".", "B"}, "unicode punctuation cannot become literal dot");
        Yes("A.B.A 50ml 50ml", new[]{"A", ".", "B", "50", "ml", "50"}, "dot and letter collapse preserves repeated number");
        No("A.B.A 50ml 50ml", new[]{"A", ".", "B", "50", "ml"}, "repeated numeric token cannot disappear");
        No("A.B.A 50ml 50ml", new[]{"A", ".", "B", "50", "50", "ml"}, "numeric tokens cannot move through units");

        Yes("A.B.A 1.5ml", new[]{"A", ".", "B", "1", ".", "5", "ml"}, "abbreviation collapse keeps later decimal separator");
        No("A.B.A 1.5ml", new[]{"A", ".", "B", "1", "5", "ml"}, "decimal dot cannot disappear after seen literal dot");
        Yes("1.5ml A.B.", new[]{"1", ".", "5", "ml", "A", ".", "B"}, "numeric dot does not consume first literal dot");
        No("1.5ml A.B.", new[]{"1", ".", "5", "ml", "A", "B"}, "numeric dot cannot dedup first abbreviation dot");
        Yes("1.5ml 2.5ml", new[]{"1", ".", "5", "ml", "2", ".", "5"}, "both decimal dots survive letter dedup");
        No("1.5ml 2.5ml", new[]{"1", ".", "5", "ml", "2", "5"}, "second decimal separator cannot dedup");
        No("1.5ml 2.5ml", new[]{"1", "5", "ml", "2", ".", "5"}, "first decimal separator cannot disappear");
        No("1.5ml 2.5ml", new[]{"15", "ml", "25"}, "decimal tokens cannot merge");
        Yes("1.5ml 1.5ml", new[]{"1", ".", "5", "ml", "1", ".", "5"}, "same decimal repeats keep numbers and separators");
        No("1.5ml 1.5ml", new[]{"1", ".", "5", "ml"}, "entire repeated decimal cannot dedup");
        Yes("A.B.A 1,5ml 2,5ml", new[]{"A", ".", "B", "1", ",", "5", "ml", "2", ",", "5"}, "decimal commas unaffected");
        No("A.B.A 1,5ml 2,5ml", new[]{"A", ".", "B", "1", ",", "5", "ml", "2", "5"}, "decimal comma cannot dedup");
        Yes("A.B .5ml", new[]{"A", ".", "B", ".", "5", "ml"}, "leading numeric dot retained");
        No("A.B .5ml", new[]{"A", ".", "B", "5", "ml"}, "leading numeric dot cannot collapse");
        Yes("A.B 5.ml", new[]{"A", ".", "B", "5", ".", "ml"}, "trailing numeric dot retained");
        No("A.B 5.ml", new[]{"A", ".", "B", "5", "ml"}, "trailing numeric dot cannot collapse");
        Yes("A.B No.5", new[]{"A", ".", "B", "No", ".", "5"}, "number-marker dot retained");
        No("A.B No.5", new[]{"A", ".", "B", "No", "5"}, "number-marker dot cannot collapse");
        Yes("A.A. 50ml", new[]{"A", ".", ".", "50", "ml"}, "numeric adjacency uses original tokens");
        No("A.A. 50ml", new[]{"A", ".", "50", "ml"}, "original numeric-adjacent dot cannot disappear");
        Yes("A 0.5 ml B.C.D.", new[]{"A", "0", ".", "5", "ml", "B", ".", "C", "D"}, "decimal and first abbreviation dot both retained");

        Yes("Жив.Éclat Жив Ёж.Éclat 50мл", new[]{"ЖИВ", ".", "ÉCLAT", "ЁЖ", "50", "МЛ"}, "unicode letters and literal dots collapse");
        Yes("Жив.Éclat Жив Ёж.Éclat 50мл", new[]{"Жив", ".", "Éclat", "Ёж", ".", "50", "мл"}, "unicode legacy letters-only collapse");
        No("Жив.Éclat Жив Ёж.Éclat 50мл", new[]{"Жив", ".", "Eclat", "Ёж", "50", "мл"}, "diacritic cannot disappear");
        No("Жив.Éclat Жив Ёж.Éclat 50мл", new[]{"Жив", ".", "Éclat", "Еж", "50", "мл"}, "distinct unicode letter cannot substitute");
        No("Жив.Éclat Жив Ёж.Éclat 50мл", new[]{"Жив", ".", "Ёж", "50", "мл"}, "unicode name missing");
        Yes("A.B.A ١.٥ml ٢.٥ml", new[]{"A", ".", "B", "١", ".", "٥", "ml", "٢", ".", "٥"}, "unicode decimal separators and numbers preserved");
        No("A.B.A ١.٥ml ٢.٥ml", new[]{"A", ".", "B", "١", "٥", "ml", "٢", ".", "٥"}, "unicode numeric separator cannot disappear");
        No("A.B.A ١.٥ml ٢.٥ml", new[]{"A", ".", "B", "١", ".", "٥", "ml", "٢", "٥"}, "unicode numeric separator cannot dedup");
        Yes("  Alpha\tBeta\r\n50ml  ", new[]{"alpha", "BETA", "50", "ml"}, "ordinary whitespace and token boundary changes");
        No("Alpha Beta 50ml", new[]{"Alpha", "Beta", "50", "ml", "Gamma"}, "stale extra query word");
        No("Alpha Beta 50ml", new[]{"Alpha", "Gamma", "50", "ml"}, "stale different row name");
        No(null, new[]{"Alpha"}, "null source");
        No("", new[]{"Alpha"}, "empty source");
        No(" \r\n\t", new[]{"Alpha"}, "whitespace source");
        No("Alpha", null, "null words");
        No("Alpha", new string[0], "empty words");
        No("Alpha", new[]{" \r\n\t"}, "whitespace words");
        if (failures.Count != 0)
            throw new InvalidOperationException(failures.Count + " of " + checks + " query/source cases failed:\n" + String.Join("\n", failures));
        return checks;
    }
}
'@
Add-Type -TypeDefinition $code -Language CSharp
$count = [GingerQuerySourceSmoke]::Run()
Write-Output "PASS: $count production SearchWordsDescribeSource cases; no driver import/native/UI."
