"""Exact-query public references, separate from confirmed lessons and authority.

The cache retains bounded quotes and their public source URLs, not page bodies,
images, credentials, supplier data, or model-generated facts. A cache hit does
not establish that a web page describes the supplier's exact product.
"""
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import stat
import tempfile

from .ginger_bottle_research import research, supports_field, validate_query
from .public_web import public_url, read_public


_TTL = timedelta(days=7)
_MAX_BYTES = 128 * 1024
_FIELDS = {'identity', 'gender', 'design', 'volume', 'concentration', 'tester', 'packaging'}
_REPORT_FIELDS = {'query', 'checked_at', 'status', 'sources', 'excerpts', 'warnings',
                  'can_match', 'visual_comparison', 'conclusion'}
_SOURCE_FIELDS = {'id', 'url', 'title', 'status', 'source_kind'}
_IMAGE_FIELDS = {'image_url', 'image_base64', 'image_type'}


def _now():
    return datetime.now(timezone.utc)


def _json_bytes(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(',', ':'),
                      allow_nan=False).encode('utf-8')


def _digest(value):
    return hashlib.sha256(_json_bytes(value)).hexdigest()


def _unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError('Повтор поля в сохранённой интернет-справке.')
        result[key] = value
    return result


def _no_constant(_):
    raise ValueError('Недопустимое число в интернет-справке.')


def _fields(value, expected):
    if not isinstance(value, dict) or set(value) != expected:
        raise ValueError('Некорректные поля интернет-справки.')


def _text(value, maximum, *, minimum=1):
    if not isinstance(value, str) or not minimum <= len(value) <= maximum or (minimum and not value.strip()):
        raise ValueError('Некорректный текст интернет-справки.')
    return value


def _timestamp(value):
    _text(value, 80)
    timestamp = datetime.fromisoformat(value)
    if timestamp.tzinfo is None or timestamp.utcoffset() is None:
        raise ValueError('Время интернет-справки не содержит часовой пояс.')
    return timestamp.astimezone(timezone.utc)


def _validate_report(value, query, *, wire):
    """Validate provenance shape, never promote quotation semantics to truth."""
    _fields(value, _REPORT_FIELDS)
    if value['query'] != query or value['can_match'] is not False or value['visual_comparison'] is not False:
        raise ValueError('Интернет-справка не относится к запросу или содержит недопустимые права.')
    _timestamp(value['checked_at'])
    if value['status'] not in ('sources', 'no_results', 'unavailable'):
        raise ValueError('Неизвестное состояние интернет-справки.')
    _text(value['conclusion'], 1000)
    if (not isinstance(value['sources'], list) or len(value['sources']) > 3
            or not isinstance(value['excerpts'], list) or len(value['excerpts']) > 5
            or not isinstance(value['warnings'], list) or len(value['warnings']) > 8):
        raise ValueError('Превышены границы интернет-справки.')
    warnings = [_text(warning, 1000) for warning in value['warnings']]
    sources, read_ids, urls = [], set(), set()
    for index, source in enumerate(value['sources'], 1):
        _fields(source, _SOURCE_FIELDS | _IMAGE_FIELDS if wire else _SOURCE_FIELDS)
        if wire and any(source[name] is not None for name in _IMAGE_FIELDS):
            raise ValueError('Досье товара не должно содержать изображения.')
        if source['id'] != f's{index}' or source['source_kind'] != 'unverified':
            raise ValueError('Источник не имеет однозначной неподтверждённой привязки.')
        if source['status'] not in ('read', 'unavailable'):
            raise ValueError('Неизвестное состояние источника.')
        url = public_url(source['url'])
        # Do not silently rewrite a persisted source or count one redirect target
        # twice as independently read sources.
        if url != source['url'] or url in urls:
            raise ValueError('Неоднозначный адрес источника.')
        urls.add(url)
        _text(source['title'], 600, minimum=0)
        sources.append({key: source[key] for key in _SOURCE_FIELDS})
        if source['status'] == 'read':
            read_ids.add(source['id'])
    excerpts, seen = [], set()
    for excerpt in value['excerpts']:
        _fields(excerpt, {'page_id', 'field', 'quote'})
        _text(excerpt['page_id'], 8)
        _text(excerpt['field'], 30)
        _text(excerpt['quote'], 220, minimum=10)
        if (excerpt['page_id'] not in read_ids or excerpt['field'] not in _FIELDS
                or not supports_field(excerpt['field'], excerpt['quote'])):
            raise ValueError('Выдержка не привязана к прочитанному источнику.')
        key = (excerpt['page_id'], excerpt['field'], excerpt['quote'])
        if key in seen:
            raise ValueError('Повтор выдержки в интернет-справке.')
        seen.add(key)
        excerpts.append(dict(excerpt))
    if ((value['status'] == 'sources') != bool(read_ids)
            or value['status'] == 'no_results' and sources):
        raise ValueError('Состояние интернет-справки противоречит источникам.')
    return dict(value, sources=sources, excerpts=excerpts, warnings=warnings)


def _reparse(path):
    info = path.lstat()
    return stat.S_ISLNK(info.st_mode) or bool(getattr(info, 'st_file_attributes', 0) & 0x400)


def _read_cache(path, query, source_url, now):
    try:
        if _reparse(path.parent) or _reparse(path):
            return None
        with path.open('rb') as stream:
            raw = stream.read(_MAX_BYTES + 1)
        if len(raw) > _MAX_BYTES:
            return None
        envelope = json.loads(raw, object_pairs_hook=_unique, parse_constant=_no_constant)
        _fields(envelope, {'version', 'query', 'source_url', 'report_id', 'report'})
        if (type(envelope['version']) is not int or envelope['version'] != 1
                or envelope['query'] != query or envelope['source_url'] != source_url):
            return None
        report = _validate_report(envelope['report'], query, wire=False)
        if (envelope['report_id'] != _digest(report) or not _useful(report)
                or not timedelta(0) <= now - _timestamp(report['checked_at']) < _TTL):
            return None
        return report
    except (OSError, ValueError, TypeError, RecursionError, OverflowError):
        return None  # Cache corruption never becomes evidence or an implicit retry.


def _useful(report):
    return report['status'] == 'sources' and bool(report['excerpts'])


def _publish(path, envelope):
    raw = _json_bytes(envelope)
    if len(raw) > _MAX_BYTES:
        raise ValueError('Интернет-справка слишком большая для сохранения.')
    path.parent.mkdir(parents=True, exist_ok=True)
    if _reparse(path.parent) or (path.exists() and _reparse(path)):
        raise OSError('Каталог интернет-справок перенаправлен.')
    temporary = None
    try:
        fd, temporary = tempfile.mkstemp(prefix='.product-', suffix='.tmp', dir=path.parent)
        with os.fdopen(fd, 'wb') as stream:
            stream.write(raw)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
    finally:
        if temporary is not None:
            Path(temporary).unlink(missing_ok=True)


def _response(report, *, cached):
    # Keep the existing desktop source shape, including explicitly absent images.
    return dict(report, sources=[dict(source, image_url=None, image_base64=None, image_type=None)
                                 for source in report['sources']],
                cached=cached, report_id=_digest(report))


def study(query, *, directory, source_url='', provider=None, provider_factory=None, settings=None, fetch=read_public):
    """One bounded research or an exact-query cache hit; no lesson/model writes.

    ``directory`` is the dedicated dossier directory, supplied by the trusted
    caller. Query case, punctuation, numbers and every product qualifier remain
    in the key; only the existing whitespace normalization is reused.
    """
    query = validate_query(query)
    if not isinstance(source_url, str):
        raise ValueError('Ссылка источника должна быть текстом.')
    source_url = public_url(source_url) if source_url else ''
    path = Path(directory) / (_digest(dict(query=query, source_url=source_url)) + '.json')
    cached = _read_cache(path, query, source_url, _now())
    if cached is not None:
        return _response(cached, cached=True)
    # Cancellation/errors propagate. There is no retry, model fallback, or
    # promotion of an older stale report when this observation fails.
    result = research(query, source_url=source_url, provider=provider, provider_factory=provider_factory,
                      settings=settings, fetch=fetch, product=True)
    report = _validate_report(result, query, wire=True)
    if _useful(report) and timedelta(0) <= _now() - _timestamp(report['checked_at']) < _TTL:
        envelope = dict(version=1, query=query, source_url=source_url, report_id=_digest(report), report=report)
        try:
            _publish(path, envelope)
        except (OSError, ValueError):
            # Saving reference data is optional; retain the fresh bounded result.
            # Do not expose filesystem paths, permissions or exception contents.
            report = dict(report, warnings=report['warnings'][:7] + [
                'Не удалось сохранить интернет-справку. Текущие источники доступны; прежнее досье не заменено.'])
    return _response(report, cached=False)
