"""Literal packaging differences that can only withhold automatic approval.

This is deliberately not a product classifier. Equal or absent labels provide
no evidence that two products match; all independent comparison checks remain
necessary. A catalog-wide vintage fallback cannot be proved by one pair.
"""

from __future__ import annotations

import re

from .ginger_volume_evidence import _read as read_single_bottle_measure


_MARKERS = (
    re.compile(r"(?<!\w)travel[\s/\-‐‑‒–—]+spray(?!\w)", re.IGNORECASE),
    re.compile(r"(?<!\w)(?:vintage|винтаж)(?!\w)", re.IGNORECASE),
)

# A single declared size and perfume strength, versus two explicitly listed
# perfume bottles in a labelled kit. A slash or a pair of numbers alone is
# insufficient evidence of packaging.
_SIZE = r'(?:[1-9][0-9]{0,5}(?:[.,][0-9]{1,3})?|0[.,][0-9]{0,2}[1-9])\s*(?:ml|мл)'
_STRENGTH = r'(?:edp|edt|edc|пв|тв)'
_BOTTLE_END = re.compile(r'(?<!\w)(?:' + _SIZE + r'\s+' + _STRENGTH + '|' +
                         _STRENGTH + r'\s+' + _SIZE + r')(?:\s+(?:тестер|tester)|\s*\((?:тестер|tester)\))?\s*$', re.I)
_KIT_PART = _STRENGTH + r'\s*' + _SIZE
_TWO_BOTTLE_SET = re.compile(r'(?<!\w)(?:набор|комплект|set|kit)\s+(?:2\s*(?:пр\.?|предмета|pcs?\.?)\s*)?'
                             r'(?P<bracket>\()?\s*' + _KIT_PART + r'\s*\+\s*' + _KIT_PART +
                             r'\s*(?(bracket)\))\s*$', re.I)
_UNCERTAIN = re.compile(r'(?<!\w)(?:без|не|нет|not|non|no|without|or|или|около|примерно|approx|about)(?!\w)|[?/~≈±]', re.I)
_EXTRA_CONTENTS = re.compile(r'[+×*]|(?<!\w)(?:with|с|плюс|лосьон|крем|гель|шампунь|lotion|cream|gel|shampoo)(?!\w)', re.I)


def has_single_to_set_conflict(source: str, candidate: str) -> bool:
    if not _BOTTLE_END.search(source) or not _TWO_BOTTLE_SET.search(candidate):
        return False
    return (not _EXTRA_CONTENTS.search(source)
            and len(re.findall(r'\d\s*(?:ml|мл|l|л)(?!\w)', source, re.I)) == 1
            and not _UNCERTAIN.search(source) and not _UNCERTAIN.search(candidate)
            and read_single_bottle_measure(source)['millilitres'] is not None)


def has_unilateral_packaging_marker(source: str, candidate: str) -> bool:
    """Return True only when a known explicit label occurs on just one side.

    Callers may downgrade a positive variant verdict to unknown. They must not
    promote a verdict when this returns False or replace an existing conflict.
    """
    if not isinstance(source, str) or not isinstance(candidate, str):
        raise TypeError("Packaging comparison requires two title strings.")
    return any(bool(marker.search(source)) != bool(marker.search(candidate)) for marker in _MARKERS)
