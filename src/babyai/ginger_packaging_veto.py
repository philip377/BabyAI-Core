"""Literal packaging differences that can only withhold automatic approval.

This is deliberately not a product classifier. Equal or absent labels provide
no evidence that two products match; all independent comparison checks remain
necessary. A catalog-wide vintage fallback cannot be proved by one pair.
"""

from __future__ import annotations

import re

from .ginger_volume_evidence import _MEASURE, _read as read_single_bottle_measure


_MARKERS = (
    (re.compile(r"(?<!\w)travel[\s/\-‐‑‒–—]+spray(?!\w)", re.IGNORECASE), "Travel Spray",
     "Уточни, поставляется ли товар в дорожном формате."),
    (re.compile(r"(?<!\w)(?:vintage|винтаж)(?!\w)", re.IGNORECASE), None,
     "Уточни версию по флакону или коробке."),
)

# A single declared size and perfume strength, versus an explicitly itemized kit.
_SIZE = r'(?:[1-9][0-9]{0,5}(?:[.,][0-9]{1,3})?|0[.,][0-9]{0,2}[1-9])\s*(?:ml|мл)'
_STRENGTH = r'(?:edp|edt|edc|пв|тв)'
_BOTTLE_END = re.compile(r'(?<!\w)(?:' + _SIZE + r'\s+' + _STRENGTH + '|' +
                         _STRENGTH + r'\s+' + _SIZE + r')(?:\s+(?:тестер|tester)|\s*\((?:тестер|tester)\))?\s*$', re.I)
_KIT_PART = _STRENGTH + r'\s*' + _SIZE
_TWO_BOTTLE_SET = re.compile(r'(?<!\w)(?:набор|комплект|set|kit)\s+(?:2\s*(?:пр\.?|предмета|pcs?\.?)\s*)?'
                             r'(?P<bracket>\()?\s*' + _KIT_PART + r'\s*\+\s*' + _KIT_PART +
                             r'\s*(?(bracket)\))\s*$', re.I)
_ITEMIZED_SET = re.compile(r'(?<!\w)(?:набор|комплект|set|kit)\s+([2-9])\s*'
                           r'(?:пр\.?|предмета|предметов|pcs?\.?)\s*\(([^()]*)\)\s*$', re.I)
_QUANTIFIED_CONTENT = re.compile(r'[1-9][0-9]{0,5}(?:[.,][0-9]{1,3})?\s*'
                                 r'[а-яёa-z]+(?:\s+[а-яёa-z]+)*', re.I)
_CARE_ABBREVIATION = re.compile(r'(?<![а-яёa-z])(?:г[/\\]д|п[/\\]б)(?!\w)', re.I)
_CARE_PRODUCT = re.compile(r'(?<![а-яёa-z])(?:гель|крем|бальзам|лосьон|мыло|шампунь|'
                           r'gel|cream|balm|lotion|soap|shampoo)(?!\w)', re.I)
_UNCERTAIN = re.compile(r'(?<!\w)(?:без|не|нет|not|non|no|without|or|или|либо|вместо|instead|'
                        r'возможно|maybe|около|примерно|approx|about)(?!\w)|[?/~≈±]', re.I)
_EXTRA_CONTENTS = re.compile(r'[+×*]|(?<!\w)(?:with|с|плюс|лосьон|крем|гель|шампунь|lotion|cream|gel|shampoo)(?!\w)', re.I)
_VIAL = re.compile(r'(?<!\w)(?:tube|vial|пробирка)(?!\w)', re.I)


def _vial_note(source: str, candidate: str) -> str:
    # A word in the fragrance name before the measure is not packaging.
    # Never use the label to infer a tester or to resolve a model abstention.
    labels = []
    for title, side in ((source, 'поставщика'), (candidate, 'кандидата')):
        measure = _MEASURE.search(title)
        suffix = title[measure.end():] if measure else ''
        matches = list(_VIAL.finditer(suffix))
        if not matches:
            continue
        if len(matches) != 1 or _UNCERTAIN.search(suffix) or '+' in suffix:
            return f'В названии {side} неоднозначно указана пробирка. Уточни форму выпуска.'
        labels.append((matches[0].group(), side))
    if len(labels) != 1:
        return ''
    label, side = labels[0]
    return f'Пометка «{label}» встречается только в названии {side}. Уточни, оба ли товара в пробирках.'


def _itemized_set(candidate: str) -> bool:
    kit = _ITEMIZED_SET.search(candidate)
    if not kit or _UNCERTAIN.search(candidate[:kit.start(2)]):
        return False
    # A slash inside a short component label (e.g. г/д) is not a size range.
    # Keep slashes everywhere else ambiguous. The names of the extras need not be inferred.
    parts = [part.strip() for part in kit[2].split('+')]
    if len(parts) != int(kit[1]):
        return False
    if not re.fullmatch(_KIT_PART, parts[0], re.I):
        return False
    extras = parts[1:]
    if not any(_CARE_ABBREVIATION.search(part) or _CARE_PRODUCT.search(part) for part in extras):
        return False
    for part in extras:
        normalized = _CARE_ABBREVIATION.sub('care', part)
        if not _QUANTIFIED_CONTENT.fullmatch(normalized) or _UNCERTAIN.search(normalized):
            return False
    return True


def has_single_to_set_conflict(source: str, candidate: str) -> bool:
    if not _BOTTLE_END.search(source):
        return False
    two_bottles = _TWO_BOTTLE_SET.search(candidate) and not _UNCERTAIN.search(candidate)
    if not two_bottles and not _itemized_set(candidate):
        return False
    return (not _EXTRA_CONTENTS.search(source)
            and not _CARE_PRODUCT.search(source) and not _CARE_ABBREVIATION.search(source)
            and len(re.findall(r'\d\s*(?:ml|мл|l|л)(?!\w)', source, re.I)) == 1
            and not _UNCERTAIN.search(source)
            and read_single_bottle_measure(source)['millilitres'] is not None)


def _unilateral_markers(source: str, candidate: str):
    if not isinstance(source, str) or not isinstance(candidate, str):
        raise TypeError("Packaging comparison requires two title strings.")
    for pattern, label, clarification in _MARKERS:
        left, right = pattern.search(source), pattern.search(candidate)
        if bool(left) != bool(right):
            yield label or (left or right).group(), bool(left), clarification


def has_unilateral_packaging_marker(source: str, candidate: str) -> bool:
    """Withhold approval for a missing counterpart or an unclear vial label."""
    return any(_unilateral_markers(source, candidate)) or bool(_vial_note(source, candidate))


def explain_unilateral_packaging(source: str, candidate: str) -> str:
    notes = []
    for label, in_source, clarification in _unilateral_markers(source, candidate):
        side = "в названии поставщика" if in_source else "в названии кандидата"
        notes.append(f"Пометка «{label}» встречается только {side}. {clarification}")
    if note := _vial_note(source, candidate):
        notes.append(note)
    return " ".join(notes)
