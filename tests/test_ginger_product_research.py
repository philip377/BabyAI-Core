import asyncio
from copy import deepcopy
from datetime import datetime, timedelta, timezone
import json

import pytest

from babyai import ginger_bottle_research as bottle
from babyai import ginger_product_research as product
from babyai.public_search_settings import SearchAccess
from babyai.public_web import WebPage, WebReadError


NOW = datetime(2026, 11, 29, 14, 0, tzinfo=timezone.utc)
QUERY = 'Oria Bloom EDP 100ml'
URL = 'https://example.com/bloom'
QUOTE = 'Oria Bloom Eau de Parfum is a fragrance for women and men.'


@pytest.fixture(autouse=True)
def clock(monkeypatch):
    class Clock(datetime):
        @classmethod
        def now(cls, tz=None):
            return NOW.astimezone(tz) if tz is not None else NOW.replace(tzinfo=None)
    monkeypatch.setattr(bottle, 'datetime', Clock)
    monkeypatch.setattr(product, '_now', lambda: NOW)


class Model:
    def __init__(self, excerpts=None, *, raw=None):
        self.excerpts = excerpts if excerpts is not None else [
            dict(page_id='s1', field='identity', quote=QUOTE),
            dict(page_id='s1', field='gender', quote=QUOTE),
        ]
        self.raw, self.prompts = raw, []

    def generate(self, prompt):
        self.prompts.append(prompt)
        return self.raw if self.raw is not None else json.dumps(dict(excerpts=self.excerpts))


class Site:
    def __init__(self, text=QUOTE, *, failure=None):
        self.text, self.failure, self.calls = text, failure, []

    def __call__(self, url, **kwargs):
        self.calls.append((url, kwargs))
        if self.failure is not None:
            raise self.failure
        assert url == URL  # Product mode must not fetch the advertised image.
        return WebPage(url, 'text/html', ('<title>Oria Bloom</title>'
            '<meta property="og:image" content="/photo.png"><p>' + self.text + '</p>').encode())


def create(directory, **kwargs):
    model, site = Model(), Site()
    report = product.study(QUERY, directory=directory, source_url=URL,
                           provider=model, fetch=site, **kwargs)
    return report, model, site


def read_envelope(directory):
    files = list(directory.glob('*.json'))
    assert len(files) == 1
    return files[0], json.loads(files[0].read_text(encoding='utf-8'))


def write_envelope(path, envelope, *, rehash=True):
    if rehash:
        envelope['report_id'] = product._digest(envelope['report'])
    path.write_text(json.dumps(envelope, ensure_ascii=False), encoding='utf-8')


def no_call(*args, **kwargs):
    pytest.fail('A usable exact-query cache must not access the network/model/settings')


def test_real_product_extraction_persists_only_bounded_untrusted_references(tmp_path):
    result, model, site = create(tmp_path)
    assert result['cached'] is False and len(result['report_id']) == 64
    assert result['can_match'] is False and result['visual_comparison'] is False
    assert [item['field'] for item in result['excerpts']] == ['identity', 'gender']
    assert len(model.prompts) == len(site.calls) == 1
    assert result['sources'][0]['image_base64'] is None
    path, envelope = read_envelope(tmp_path)
    assert envelope['report_id'] == result['report_id']
    assert envelope['query'] == QUERY and envelope['source_url'] == URL
    assert envelope['report']['sources'][0]['source_kind'] == 'unverified'
    assert not (set(envelope['report']['sources'][0]) & {'text', 'body', 'image_url', 'image_base64', 'image_type'})
    assert not (set(envelope['report']) & {'lesson', 'supplier', 'reward', 'candidate', 'learned', 'api_key'})
    assert path.stat().st_size <= product._MAX_BYTES
    assert not list(tmp_path.glob('*.tmp'))
    class Settings:
        access = no_call
    again = product.study(QUERY, directory=tmp_path, source_url=URL,
                          provider_factory=no_call, settings=Settings(), fetch=no_call)
    assert again == dict(result, cached=True)


def test_cache_reuses_only_existing_whitespace_and_url_fragment_normalization(tmp_path):
    result, _, _ = create(tmp_path)
    reused = product.study('  Oria   Bloom EDP 100ml  ', directory=tmp_path,
                           source_url=URL + '#details', provider_factory=no_call, fetch=no_call)
    assert reused == dict(result, cached=True)


@pytest.mark.parametrize('query,url', [
    ('Oria Bloom EDT 100ml', URL), ('Oria Bloom EDP 50ml', URL),
    ('Oria Bloom EDP 100ml tester', URL), ('Oria Bloom EDP 100ml vintage', URL),
    ('Oria Bloom Platinum EDP 100ml', URL), ('Oria Bloom EDP 100ml (M)', URL),
    ('oria bloom EDP 100ml', URL), ('Oria-Bloom EDP 100ml', URL),
    (QUERY, 'https://example.com/other'), (QUERY, ''),
])
def test_exact_query_and_source_key_never_alias_versions_or_sources(tmp_path, monkeypatch, query, url):
    create(tmp_path)
    calls = []
    def unavailable(value, **kwargs):
        calls.append((value, kwargs))
        return dict(query=value, checked_at=NOW.isoformat(), status='unavailable', sources=[], excerpts=[],
                    warnings=['Недоступно.'], can_match=False, visual_comparison=False, conclusion='Нужна проверка.')
    monkeypatch.setattr(product, 'research', unavailable)
    result = product.study(query, directory=tmp_path, source_url=url)
    assert not result['cached'] and len(calls) == 1
    assert calls[0][0] == query and calls[0][1]['source_url'] == url and calls[0][1]['product'] is True
    assert len(list(tmp_path.glob('*.json'))) == 1


@pytest.mark.parametrize('age,hit', [(timedelta(0), True), (timedelta(days=7, microseconds=-1), True),
                                    (timedelta(days=7), False), (timedelta(days=8), False),
                                    (timedelta(microseconds=-1), False)])
def test_seven_day_boundary_and_future_timestamp(tmp_path, monkeypatch, age, hit):
    create(tmp_path)
    path, envelope = read_envelope(tmp_path)
    envelope['report']['checked_at'] = (NOW - age).isoformat()
    write_envelope(path, envelope)
    previous = path.read_bytes()
    model, site = Model(), Site(failure=WebReadError('Недоступно.'))
    result = product.study(QUERY, directory=tmp_path, source_url=URL, provider=model, fetch=site)
    assert result['cached'] is hit
    assert len(site.calls) == (0 if hit else 1) and not model.prompts
    assert path.read_bytes() == previous  # Failed refresh never destroys useful historical evidence.


def mutations():
    return [
        lambda e: e.update(version=True),
        lambda e: e.update(version=2),
        lambda e: e.update(query='Other product'),
        lambda e: e.update(source_url='https://example.com/other'),
        lambda e: e.update(extra='not allowed'),
        lambda e: e['report'].update(query='Other product'),
        lambda e: e['report'].update(can_match=True),
        lambda e: e['report'].update(can_match=0),
        lambda e: e['report'].update(visual_comparison=True),
        lambda e: e['report'].update(status='verified'),
        lambda e: e['report'].update(status='unavailable'),
        lambda e: e['report'].update(checked_at='2026-11-29T14:00:00'),
        lambda e: e['report'].update(checked_at='tomorrow'),
        lambda e: e['report'].update(excerpts=[]),
        lambda e: e['report'].update(excerpts=e['report']['excerpts'] * 3),
        lambda e: e['report'].update(warnings=['x'] * 9),
        lambda e: e['report'].update(warnings=['x' * 1001]),
        lambda e: e['report'].update(lesson='Untrusted web text must not become a lesson'),
        lambda e: e['report']['sources'][0].update(id='s2'),
        lambda e: e['report']['sources'][0].update(source_kind='official'),
        lambda e: e['report']['sources'][0].update(status='unavailable'),
        lambda e: e['report']['sources'][0].update(url='https://127.0.0.1/'),
        lambda e: e['report']['sources'][0].update(image_base64='raw image'),
        lambda e: e['report']['sources'][0].update(text='raw page'),
        lambda e: e['report']['sources'][0].update(title='x' * 601),
        lambda e: e['report']['sources'].append(dict(e['report']['sources'][0], id='s2')),
        lambda e: e['report']['excerpts'][0].update(page_id='s2'),
        lambda e: e['report']['excerpts'][0].update(field='match'),
        lambda e: e['report']['excerpts'][0].update(quote='x' * 221),
        lambda e: e['report']['excerpts'][0].update(quote='short'),
        lambda e: e['report']['excerpts'][0].update(tool='click'),
        lambda e: e['report']['excerpts'][1].update(quote='Bloom has an elegant golden bottle.'),
        lambda e: e['report']['excerpts'].append(dict(e['report']['excerpts'][0])),
    ]


@pytest.mark.parametrize('mutate', mutations())
def test_invalid_cache_cannot_be_used_even_with_recomputed_checksum(tmp_path, mutate):
    create(tmp_path)
    path, envelope = read_envelope(tmp_path)
    mutate(envelope)
    write_envelope(path, envelope)
    previous = path.read_bytes()
    site = Site(failure=WebReadError('Недоступно.'))
    result = product.study(QUERY, directory=tmp_path, source_url=URL, provider_factory=no_call, fetch=site)
    assert result['cached'] is False and result['status'] == 'unavailable' and len(site.calls) == 1
    assert path.read_bytes() == previous


@pytest.mark.parametrize('raw', [b'{', b'null', b'[]', b'\xff', b'{"version":1,"version":1}',
                                b'{"version":NaN}', b'x' * (product._MAX_BYTES + 1)],
                         ids=['truncated', 'null', 'array', 'encoding', 'duplicate', 'nan', 'oversize'])
def test_corrupt_bounded_json_is_a_cache_miss_not_a_retry(tmp_path, raw):
    create(tmp_path)
    path, _ = read_envelope(tmp_path)
    path.write_bytes(raw)
    site = Site(failure=WebReadError('Недоступно.'))
    result = product.study(QUERY, directory=tmp_path, source_url=URL, provider_factory=no_call, fetch=site)
    assert not result['cached'] and len(site.calls) == 1 and path.read_bytes() == raw


def test_modified_quote_without_matching_checksum_is_not_reused(tmp_path):
    create(tmp_path)
    path, envelope = read_envelope(tmp_path)
    envelope['report']['excerpts'][0]['quote'] = 'Another perfume product entirely.'
    write_envelope(path, envelope, rehash=False)
    site = Site(failure=WebReadError('Недоступно.'))
    assert not product.study(QUERY, directory=tmp_path, source_url=URL, fetch=site)['cached']
    assert len(site.calls) == 1


@pytest.mark.parametrize('excerpts', [[], [dict(page_id='s9', field='identity', quote=QUOTE)],
    [dict(page_id='s1', field='identity', quote='A fabricated quotation not on this page.')],
    [dict(page_id='s1', field='gender', quote='Oria Bloom looks like a bottle for women.')],
    [dict(page_id='s1', field='match', quote=QUOTE)]])
def test_empty_or_forged_model_output_does_not_create_a_dossier(tmp_path, excerpts):
    model, site = Model(excerpts), Site()
    result = product.study(QUERY, directory=tmp_path, source_url=URL, provider=model, fetch=site)
    assert not result['cached'] and result['excerpts'] == [] and result['can_match'] is False
    assert len(model.prompts) == len(site.calls) == 1 and not list(tmp_path.iterdir())


def test_read_pages_without_a_provider_are_not_cached_as_learned_facts(tmp_path):
    result = product.study(QUERY, directory=tmp_path, source_url=URL, fetch=Site())
    assert result['status'] == 'sources' and result['excerpts'] == []
    assert not result['cached'] and not list(tmp_path.iterdir())


def test_literal_quote_does_not_prove_product_identity_or_override_conflicting_sources(tmp_path):
    first = 'Bloom is a fragrance for women only.'
    second = 'Bloom is a fragrance for men only.'
    model = Model([dict(page_id='s1', field='gender', quote=first),
                   dict(page_id='s2', field='gender', quote=second)])
    def fetch(url, **kwargs):
        if 'duckduckgo.com' in url:
            return WebPage(url, 'text/html', ('<a class="result__a" href="https://example.com/a">A</a>'
                '<a class="result__a" href="https://example.com/b">B</a>').encode())
        return WebPage(url, 'text/html', ('<p>' + (first if url.endswith('/a') else second) + '</p>').encode())
    class Settings:
        def access(self): return SearchAccess('duckduckgo')
    result = product.study(QUERY, directory=tmp_path, provider=model, settings=Settings(), fetch=fetch)
    assert [e['quote'] for e in result['excerpts']] == [first, second]
    assert all(s['source_kind'] == 'unverified' for s in result['sources'])
    assert result['can_match'] is False and 'gender' not in result and 'candidate' not in result


@pytest.mark.parametrize('failure', [OSError('private path or key'), ValueError('private internal detail')])
def test_persist_failure_warns_without_leaking_details_or_changing_old_cache(tmp_path, monkeypatch, failure):
    create(tmp_path)
    path, envelope = read_envelope(tmp_path)
    envelope['report']['checked_at'] = (NOW - timedelta(days=8)).isoformat()
    write_envelope(path, envelope)
    previous = path.read_bytes()
    def fail(*args): raise failure
    monkeypatch.setattr(product, '_publish', fail)
    result, model, site = create(tmp_path)
    assert not result['cached'] and result['excerpts'] and result['warnings']
    assert 'private' not in json.dumps(result) and path.read_bytes() == previous
    assert len(model.prompts) == len(site.calls) == 1


def test_atomic_replace_failure_preserves_previous_file_and_cleans_own_temp(tmp_path, monkeypatch):
    create(tmp_path)
    path, envelope = read_envelope(tmp_path)
    envelope['report']['checked_at'] = (NOW - timedelta(days=8)).isoformat()
    write_envelope(path, envelope)
    previous = path.read_bytes()
    def fail(source, destination):
        assert destination == path and source != str(path)
        assert path.read_bytes() == previous
        raise OSError('replace failed')
    monkeypatch.setattr(product.os, 'replace', fail)
    result, _, _ = create(tmp_path)
    assert result['warnings'] and path.read_bytes() == previous
    assert list(tmp_path.iterdir()) == [path]


@pytest.mark.parametrize('where', ['fetch', 'provider', 'factory'])
def test_cancellation_propagates_without_retry_or_partial_dossier(tmp_path, where):
    calls = []
    def cancel(*args, **kwargs):
        calls.append(where)
        raise asyncio.CancelledError()
    site, model, factory = Site(), Model(), None
    if where == 'fetch': site = cancel
    if where == 'provider': model.generate = cancel
    if where == 'factory': model, factory = None, cancel
    with pytest.raises(asyncio.CancelledError):
        product.study(QUERY, directory=tmp_path, source_url=URL,
                      provider=model, provider_factory=factory, fetch=site)
    assert calls == [where] and not list(tmp_path.iterdir())


def test_legacy_bottle_mode_still_fetches_images_and_rejects_new_fields():
    calls = []
    def fetch(url, **kwargs):
        calls.append(url)
        if url.endswith('.png'):
            return WebPage(url, 'image/png', b'\x89PNG\r\n\x1a\nphoto')
        return WebPage(url, 'text/html', ('<meta property="og:image" content="/photo.png"><p>' + QUOTE + '</p>').encode())
    model = Model()
    report = bottle.research(QUERY, source_url=URL, provider=model, fetch=fetch)
    assert calls == [URL, 'https://example.com/photo.png']
    assert report['sources'][0]['image_base64'] and report['excerpts'] == []
    assert report['warnings'] and 'cached' not in report


@pytest.mark.parametrize('value', [None, 'true', 1, [], {}])
def test_product_flag_is_strictly_boolean_before_network(value):
    with pytest.raises(ValueError):
        bottle.research(QUERY, product=value, fetch=no_call)


@pytest.mark.parametrize('query,url', [(None, URL), ('x', URL), ('https://secret.example.com', URL),
    ('Name\nprivate', URL), (QUERY, 'https://127.0.0.1/'), (QUERY, False)])
def test_invalid_request_never_reads_cache_network_or_model(tmp_path, query, url):
    with pytest.raises(ValueError):
        product.study(query, directory=tmp_path, source_url=url, provider_factory=no_call, fetch=no_call)
    assert not list(tmp_path.iterdir())


def test_fresh_invalid_report_fails_closed_before_persistence(tmp_path, monkeypatch):
    result, _, _ = create(tmp_path)
    path, _ = read_envelope(tmp_path)
    previous = path.read_bytes()
    result = {key: value for key, value in result.items() if key not in {'cached', 'report_id'}}
    result['can_match'] = True
    monkeypatch.setattr(product, '_now', lambda: NOW + timedelta(days=8))
    monkeypatch.setattr(product, 'research', lambda *args, **kwargs: deepcopy(result))
    with pytest.raises(ValueError):
        product.study(QUERY, directory=tmp_path, source_url=URL)
    assert path.read_bytes() == previous
