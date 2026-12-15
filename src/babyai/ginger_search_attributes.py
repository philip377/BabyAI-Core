"""Literal secondary search attributes; no inferred codes or product selection."""
import re

from .ginger_marking_evidence import _CANONICAL_CONCENTRATION, _LITERAL_TESTER, _negated_at
from .ginger_volume_evidence import _COMPOSITE, _MEASURE, _read


_NUMBER = re.compile(r"\d+(?:[.,]\d+)?")
_VIAL = re.compile(r"(?<!\w)(?:пробирка|vial|tube)(?!\w)", re.IGNORECASE)
_METADATA_PREFIX = re.compile(
    r"(?<!\w)(?:sku|арт\.?|артикул|код|code|no\.?|№)\s*[:#№=]?\s*[([]?\s*$",
    re.IGNORECASE,
)
_NEGATED_ATTRIBUTE_PREFIX = re.compile(
    r"(?<!\w)(?:не|not|non|no|без|without)(?:\s+|[-–—])"
    r"(?:объ[её]м|volume|концентрация|concentration)\s*[:=]?\s*[([]?\s*$",
    re.IGNORECASE,
)
_NUMBERED = re.compile(r"(?<![\w#])(?:#[^\S\r\n]*|(?P<n_prefix>[Nn]))(?P<number>\d+)")
_CODE_OR_YEAR = re.compile(
    r"(?<!\w)(?:id|ref\.?|item|lot|batch|ean|barcode|serial|year|год|партия|штрихкод)\s*[:#№=]?\s*[([]?\s*$",
    re.IGNORECASE,
)
_NUMBERED_BEFORE = re.compile(r"(?:[/\\+*=×−\-–—.,:~≈±]|(?<!\w)[xх]|(?<!\w)[0-9]+\s+)\s*$", re.I)
_NUMBERED_AFTER = re.compile(
    r"^\s*(?:[/\\+*=×−\-–—.,:~≈±]|[xх](?!\w)|"
    r"(?:ml|мл|l|л|oz|g|гр|г|pcs?\.?|шт\.?)(?!\w)|"
    r"[([]\s*(?:ml|мл|oz|g|гр|г)(?!\w))", re.I)


def literal_attribute(word):
    """Keep attributes and numbered tokens out of the generic identity path."""
    return bool(_NUMBERED.fullmatch(word) or _CANONICAL_CONCENTRATION.fullmatch(word) or _VIAL.fullmatch(word)
                or _LITERAL_TESTER.fullmatch(word) or re.fullmatch(
        r"(?:ml|мл|oz|g|гр|г|\d+(?:[.,]\d+)?\s*(?:ml|мл|l|л|oz|g|гр|г)?)",
        word, re.IGNORECASE))


def volume_amount_spans(word, source):
    """Only exact numeric groups gain a boundary exception, including lesson vetoes.

    These are literal occurrences, not approval of a measure: ranges, sets and
    negatives still need the stricter attribute_spans checks before selection.
    """
    if not _NUMBER.fullmatch(word):
        return []
    return [match.span("amount") for match in _MEASURE.finditer(source)
            if match["amount"] == word]


def compact_number_spans(word, source):
    """Literal citations only, including compact codes that cannot be chosen."""
    if not word.isascii() or not word.isdigit():
        return []
    return [match.span("number") for match in _NUMBERED.finditer(source)
            if match["n_prefix"] and match["number"] == word]


def _blocked_prefix(source, start):
    return (_negated_at(source, start) or _METADATA_PREFIX.search(source[:start])
            or _NEGATED_ATTRIBUTE_PREFIX.search(source[:start]))


def _only_occurrence(word, source, span):
    # A second literal occurrence may be a model/stock number or another label.
    # Do not guess which meaning the single visible search row represents.
    return [match.span() for match in re.finditer(re.escape(word), source, re.IGNORECASE)] == [span]


def numbered_name_spans(word, source):
    """Admit one explicitly marked number for model assessment.

    Ordinary numbers remain attributes. This narrow spelling exception neither
    names a fragrance nor interprets search aliases; an unlabelled stock number
    can still look like #5 or N26, so the model must assess the role or abstain.
    """
    # Ginger may expose the entire designation or just the digits. Validate
    # the same number in both cases, but never substitute one row for another.
    whole = _NUMBERED.fullmatch(word)
    digits = whole['number'] if whole else word
    if not re.fullmatch(r"[1-9][0-9]*", digits):
        return []  # No fractional/negative numbers, leading zeroes, or conversion.
    marked = list(_NUMBERED.finditer(source))
    if len(marked) != 1 or marked[0]['number'] != digits:
        return []
    match = marked[0]
    if whole and match[0].casefold() != word.casefold():
        return []
    span = match.span('number')
    if _CODE_OR_YEAR.search(source[:match.start()]) or (match['n_prefix'] and len(digits) > 3):
        return []
    if (re.match(r"\w", source[span[1]:]) or not _only_occurrence(digits, source, span)
            or _blocked_prefix(source, match.start()) or _blocked_prefix(source, span[0])
            or _COMPOSITE.search(source) or _NUMBERED_BEFORE.search(source[:match.start()])
            or _NUMBERED_AFTER.search(source[span[1]:])):
        return []
    measures = list(_MEASURE.finditer(source))
    if any(max(span[0], measure.start()) < min(span[1], measure.end()) for measure in measures):
        return []
    following = re.match(r"\s+(?P<number>[0-9]+(?:[.,][0-9]+)?)(?!\w)", source[span[1]:])
    if following:
        a, b = (span[1] + offset for offset in following.span('number'))
        if not any(measure.start() <= a and b <= measure.end() for measure in measures):
            return []  # #5 6 is not one unambiguous numbered designation.
    return [match.span() if whole else span]


def attribute_spans(word, source, role):
    """Return a source-preserving word span only for one unambiguous attribute."""
    if role == "volume":
        if _read(source)["millilitres"] is None:
            return []
        measure = next(_MEASURE.finditer(source))  # _read verified exactly one.
        if word == measure["amount"]:
            span = measure.span("amount")
        elif word.casefold() == measure[0].casefold():
            span = measure.span()
        else:
            return []  # No unit-only words, conversions or partial decimals.
        start = measure.start()
    elif role == "concentration":
        concentrations = list(_CANONICAL_CONCENTRATION.finditer(source))
        if len(concentrations) != 1:
            return []
        concentration = concentrations[0]
        if word.casefold() != concentration[0].casefold():
            return []  # No components of a full label or unexplained codes.
        span, start = concentration.span(), concentration.start()
    elif role == "packaging":
        forms = list(_VIAL.finditer(source))
        if (len(forms) != 1 or forms[0][0].casefold() != word.casefold()
                or _read(source)["millilitres"] is None):
            return []
        form = forms[0]
        if (form.start() < next(_MEASURE.finditer(source)).end()
                or re.search(r"^\s*(?:\?|/|или\b|or\b|отсутствует\b)", source[form.end():], re.I)):
            return []
        span, start = form.span(), form.start()
    else:
        return []
    if _blocked_prefix(source, start) or not _only_occurrence(word, source, span):
        return []
    return [span]
