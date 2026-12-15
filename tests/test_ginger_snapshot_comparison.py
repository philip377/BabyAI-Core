import json

import pytest

from babyai import ginger_snapshot_comparison as snapshot


SOURCE = 'Veluma Lumen 50ml EDP'
REGULAR = 'Veluma LUMEN EDP 50ml'
TESTER = REGULAR + ' (тестер)'
UNKNOWN = 'Veluma Unclear EDP'


class Model:
    def __init__(self):
        self.calls = []

    def generate(self, prompt):
        data = json.loads(prompt.split('\n')[-1])
        self.calls.append(data)
        if 'title' in data:
            title = data['title']
            return json.dumps(dict(brand='Veluma', fragrance=None if title == UNKNOWN else title.split()[1]))
        if 'attribute' in data:
            conflict = data['attribute'] == 'tester' and data['candidate'] == TESTER
            return json.dumps(dict(status='conflict' if conflict else 'match'))
        return json.dumps(dict(identity='match' if data['candidate']['fragrance'] == 'LUMEN' else 'conflict',
                               reason='Сравнение полного названия.'))


def test_snapshot_keeps_vial_packaging_separate_from_tester_status(monkeypatch):
    def ordinary(provider, source, title, *, lesson, source_extractions):
        fields = dict(concentration=dict(value='edp', evidence='EDP'), tester=dict(value='regular', evidence=None))
        source_extractions.append(fields)
        return dict(source=fields, candidate=dict(fields), attributes=dict(tester='match', concentration='match'),
                    can_match=False)

    monkeypatch.setattr(snapshot, 'review_markings', ordinary)
    request = dict(request_id='1' * 32, supplier='Synthetic', source=SOURCE + ' tube', lesson='',
                   candidates=[REGULAR, REGULAR + ' (ПРОБИРКА)', REGULAR + ' vial?'])
    result = snapshot.review_snapshot(Model, request)
    missing, paired, unclear = result['candidates']
    assert missing['physical']['variant'] == unclear['physical']['variant'] == 'unknown'
    assert '«tube» встречается только в названии поставщика' in missing['marking_note']
    assert 'кандидата' in unclear['marking_note']
    assert paired['physical']['variant'] == 'match'
    assert all(row['physical']['tester'] == 'match' for row in result['candidates'])
    assert 'candidate' not in result and result['can_match'] is False


def test_snapshot_explains_the_observed_side_without_choosing_a_candidate(monkeypatch):
    def missing_markings(*args, **kwargs):
        raise ValueError('Недостаточно данных.')

    monkeypatch.setattr(snapshot, 'review_markings', missing_markings)
    request = dict(request_id='1' * 32, supplier='Synthetic', source=SOURCE, lesson='',
                   candidates=[REGULAR, REGULAR + ' ВИНТАЖ', REGULAR + ' Vintageous'])
    result = snapshot.review_snapshot(Model, request)
    regular, vintage, near = result['candidates']
    assert vintage['physical']['variant'] == 'unknown'
    assert 'Пометка «ВИНТАЖ» встречается только в названии кандидата.' in vintage['marking_note']
    assert 'Уточни версию по флакону или коробке.' in vintage['marking_note']
    assert 'Не удалось подтвердить обозначения' in vintage['marking_note']
    assert all('Пометка' not in row['marking_note'] for row in (regular, near))
    assert 'candidate' not in result and result['can_match'] is False


@pytest.mark.parametrize('fault', ['', 'inconsistent', 'bad_quote', 'disagreement'])
def test_frozen_scope_review_reuses_names_and_retains_uncertain_alternatives(monkeypatch, fault):
    def markings(provider, source, title, *, lesson, source_extractions):
        left = dict(concentration=dict(value='edp', evidence='EDP'), tester=dict(value='regular', evidence=None))
        right = dict(left)
        source_extractions.append(dict(left, different=True) if fault == 'inconsistent' and title == TESTER else left)
        if title == TESTER:
            right['tester'] = dict(value='tester', evidence='absent' if fault == 'bad_quote' else 'тестер')
        attrs = dict(concentration='match', tester='conflict' if title == TESTER else 'match')
        return dict(source=left, candidate=right, attributes=attrs, can_match=False)

    monkeypatch.setattr(snapshot, 'review_markings', markings)
    if fault == 'disagreement':
        original = snapshot._review_attribute
        monkeypatch.setattr(snapshot, '_review_attribute', lambda p, k, s, src, l, c:
                            'match' if k == 'tester' and c == TESTER else original(p, k, s, src, l, c))
    titles = [f'Veluma Edition{i} EDP 50ml' for i in range(13)] + [REGULAR, UNKNOWN, TESTER, REGULAR]
    request = dict(request_id='1' * 32, supplier='Synthetic', source=SOURCE, candidates=titles, lesson='')
    model = Model()
    result = snapshot.review_snapshot(lambda: model, request)
    rows = result['candidates']
    assert result['can_match'] is False and 'candidate' not in result
    assert [(r['position'], r['candidate']) for r in rows] == list(enumerate(titles, 1))
    assert rows[14]['identity'] == 'unknown' and rows[14]['physical'] is None
    assert all(r['physical'] is None for r in rows[:13])
    assert rows[13]['physical'] == rows[16]['physical']
    assert rows[13]['physical']['tester'] == ('unknown' if fault == 'inconsistent' else 'match')
    assert rows[15]['physical']['tester'] == ('unknown' if fault in ('bad_quote', 'inconsistent') else 'conflict')
    if fault == 'disagreement':
        assert 'Попарная оценка — совпадение, раздельное чтение — различие' in rows[15]['marking_note']
    assert result['inconsistent_source'] == (fault == 'inconsistent')
    assert sum('title' in c for c in model.calls) == len(set(titles)) + 1
    assert len([c for c in model.calls if 'attribute' in c]) in (5, 6)
    with pytest.raises(ValueError):
        snapshot.review_snapshot(lambda: pytest.fail('Loaded a model for an invalid request'), dict(request, choose=REGULAR))
