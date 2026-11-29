"""Literal packaging differences that can only withhold automatic approval.

This is deliberately not a product classifier. Equal or absent labels provide
no evidence that two products match; all independent comparison checks remain
necessary. A catalog-wide vintage fallback cannot be proved by one pair.
"""

from __future__ import annotations

import re


_MARKERS = (
    re.compile(r"(?<!\w)travel[\s/\-‐‑‒–—]+spray(?!\w)", re.IGNORECASE),
    re.compile(r"(?<!\w)(?:vintage|винтаж)(?!\w)", re.IGNORECASE),
)


def has_unilateral_packaging_marker(source: str, candidate: str) -> bool:
    """Return True only when a known explicit label occurs on just one side.

    Callers may downgrade a positive variant verdict to unknown. They must not
    promote a verdict when this returns False or replace an existing conflict.
    """
    if not isinstance(source, str) or not isinstance(candidate, str):
        raise TypeError("Packaging comparison requires two title strings.")
    return any(bool(marker.search(source)) != bool(marker.search(candidate)) for marker in _MARKERS)
