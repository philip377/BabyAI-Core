"""Vetoes for existing model verdicts. No candidate selection or write authority."""
import re

from .ginger_variant_evidence import variant_evidence


_DEFERRED = re.compile(r'\bмарка\b', re.I)
_CODE = re.compile(r'\(\s*([lmu])\s*\)', re.I)
_DEFINITION = re.compile(
    r'\(\s*([lmu])\s*\)\s*(?:[-–—:=]|означает|значит|это|means|is)\s*'
    r'(?:(муж(?:ской)?|male)|(жен(?:ский)?|female)|(унисекс|unisex))\b', re.I)
_OMIT_UNISEX = re.compile(
    r'\b(?:если\s+парфюм\s+)?унисекс\s+(?:у\s+нас\s+)?(?:это\s+)?в\s+(?:кандидатах|каталоге)\s+'
    r'(?:указано\s+не\s+будет|не\s+указ(?:ан[оа]?|ыва(?:ют|ем)))\b|'
    r'\bв\s+(?:кандидатах|каталоге)\s+унисекс\s+не\s+указ(?:ан[оа]?|ыва(?:ют|ем))\b', re.I)
_QUESTIONED = re.compile(r'[?？]|\b(?:не|без|или|not|or|no)\s*\(', re.I)


def _literal(title):
    _, labels = variant_evidence(title)
    if re.search(r'\(\s*мужской\s*\)', title, re.I):
        labels.add('homme')
    if re.search(r'\(\s*женский\s*\)', title, re.I):
        labels.add('femme')
    if re.search(r'\b(?:унисекс|unisex)\b', title, re.I):
        labels.add('unisex')
    return labels


def _unisex_omission(lesson):
    # Do not let an omission sentence exempt a contradictory rule elsewhere.
    matches = list(_OMIT_UNISEX.finditer(lesson))
    if not matches or any(re.match(r'\s*[?？]', lesson[m.end():]) for m in matches):
        return False
    rest = _OMIT_UNISEX.sub(' ', lesson)
    return not re.search(
        r'\bунисекс\b[^\r\n.?!]{0,80}\b(?:указан[оа]?|указывают|указываем|обязательно|иногда)\b',
        rest, re.I)


def variant_veto(source, candidate, lesson):
    """Only direct definitions of codes present in the supplier title apply.

    Never project a supplier's abbreviation into the catalogue, assign a sex
    to an unlabelled item, or upgrade an unknown verdict to a match.
    """
    if _DEFERRED.search(source) or _DEFERRED.search(candidate):
        return 'unknown', 'Позиция с пометкой МАРКА исключена из сопоставления.'
    left, right = _literal(source), _literal(candidate)
    codes = {code.casefold() for code in _CODE.findall(source)}
    for symbol, male, female, _ in _DEFINITION.findall(lesson):
        if symbol.casefold() in codes:
            left.add('homme' if male else 'femme' if female else 'unisex')
    if (len(left) > 1 or len(right) > 1 or len(codes) > 1
            or ((left or right) and (_QUESTIONED.search(source) or _QUESTIONED.search(candidate)))):
        return 'unknown', 'Противоречивые обозначения пола. Нужна ручная проверка.'
    if left == right:
        return None
    if left and right:
        return 'conflict', 'В прайсе и каталоге явно указан разный пол.'
    # A lesson about omitting unisex in the catalogue is directional and
    # cannot exempt a missing male/female label or an explicit contradiction.
    if left == {'unisex'} and _unisex_omission(lesson) and not _CODE.search(candidate):
        return None
    return 'unknown', 'Пол указан только с одной стороны. Совпадение не подтверждено.'
