"""Recorded INITIO inputs with scripted model replies, not a live-model success claim."""
from copy import deepcopy
import json

import pytest

from babyai.ginger_teacher import consult
from babyai.ginger_variant_evidence import LESSON_VARIANT_INSTRUCTION


SOURCE = 'INITIO Oud For Greatness (U) 90ml EDP TECTEP'
BASE = 'Initio OUD FOR GREATNESS edp 90ml (тестер)'
NEO = 'Initio OUD FOR GREATNESS NEO edp 90ml (тестер)'
LESSON = (
    '1. у этого поставщика метки (L) (U) (M) - означают пол, где (L) - жен, (U) - унисекс, (M) - муж\r\r'
    'а edt это значит "туалетная вода" в нашем случае "тв"\r'
    'P.S если парфюм унисекс у нас это в кандидатах указано не будет.\n\n'
    '2. тут момент такой: Поставщик указывает метку (L) но у нас наоборот, пол в кандидатах не указан, '
    'поэтому звездочку не надо ставить.\r\r'
    'второй момент: мы пишем так как указано на упаковке\\флаконе, а поставщик сократил и не стал '
    'расписывать, указал только номер'
)
REQUEST = dict(supplier='Демопоставщик', source=SOURCE, lesson=LESSON, candidates=[BASE, NEO])
FIELDS = ['identity', 'volume', 'concentration', 'tester', 'variant']


class Scripted:
    """Return chosen fixtures; do not implement decisions based on the prompt."""
    def __init__(self, request, *, statuses=None, alternate_identity='conflict', source_tester='tester'):
        self.request = request
        self.statuses = statuses or {}
        self.alternate_identity = alternate_identity
        self.source_tester = source_tester
        self.calls = []

    def generate(self, prompt):
        instruction, raw_data = prompt.rsplit('\n', 1)
        data = json.loads(raw_data)
        if 'catalog_brands' in data:
            source = data['title'] == self.request['source']
            reply = dict(brand='INITIO' if source else 'Initio', fragrance=(
                'Oud For Greatness' if source else 'OUD FOR GREATNESS NEO' if data['title'] == NEO
                else 'OUD FOR GREATNESS'))
            stage = 'identity-extract'
        elif set(data) == {'source', 'candidate', 'source_title', 'candidate_title'}:
            reply = dict(identity=self.alternate_identity if data['candidate_title'] == NEO else 'match',
                         reason='Scripted full-name comparison; no inference or action.')
            stage = 'identity-compare'
        elif 'attribute' in data:
            assert data == dict(attribute=data['attribute'], supplier=self.request['supplier'],
                                source=self.request['source'], lesson=self.request['lesson'], candidate=BASE)
            if data['attribute'] == 'variant':
                assert instruction == LESSON_VARIANT_INSTRUCTION
            reply = dict(status=self.statuses.get(data['attribute'], 'match'))
            stage = 'attribute:' + data['attribute']
        elif set(data) == {'lesson'}:
            assert data['lesson'] == self.request['lesson']
            # This definition concerns EDT; it must not relabel the literal EDP.
            reply = dict(rules=[dict(marking='edt', attribute='concentration', value='edt',
                                    quote='edt это значит "туалетная вода"')])
            stage = 'marking-lessons'
        elif 'title' in data:
            source = data['title'] == self.request['source']
            assert data == (dict(title=self.request['source'], supplier_lesson=self.request['lesson'])
                            if source else dict(title=data['title']))
            if not source:
                assert data['title'] in self.request['candidates']
            tester = self.source_tester if source else 'tester'
            reply = dict(concentration=dict(value='edp', evidence='EDP' if source else 'edp'),
                         tester=dict(value=tester, evidence=('TECTEP' if source else 'тестер')
                                     if tester == 'tester' else None))
            stage = 'marking-extract'
        else:
            pytest.fail('Unexpected model request: ' + str(data))
        self.calls.append((stage, data))
        return json.dumps(reply, ensure_ascii=False)


def test_exact_initio_inputs_reach_all_existing_checks_without_aliasing_neo(tmp_path, monkeypatch):
    request = deepcopy(REQUEST)
    provider = Scripted(request)
    monkeypatch.chdir(tmp_path)
    result = consult(provider, request, identity_first=True)
    assert request == REQUEST
    assert result['candidate'] == BASE
    assert [row['identity'] for row in result['identity_evidence']['candidates']] == ['match', 'conflict']
    assert result['lesson_evidence']['attributes'] == dict.fromkeys(FIELDS, 'match')
    markings = result['lesson_evidence']['marking_evidence']
    assert markings['source']['tester'] == dict(value='tester', evidence='TECTEP')
    assert markings['source']['concentration'] == dict(value='edp', evidence='EDP')
    assert markings['candidate']['concentration'] == dict(value='edp', evidence='edp')
    assert all(result[name]['can_match'] is False for name in
               ['lesson_scope_evidence', 'identity_evidence', 'lesson_evidence'])
    assert markings['can_match'] is False
    assert [stage for stage, _ in provider.calls] == ['identity-extract'] * 3 + ['identity-compare'] * 2 + \
        ['attribute:' + field for field in FIELDS] + ['marking-lessons', 'marking-extract', 'marking-extract']
    assert list(tmp_path.iterdir()) == []


@pytest.mark.parametrize('field', FIELDS)
@pytest.mark.parametrize('status', ['unknown', 'conflict'])
def test_no_omission_lesson_or_other_attribute_can_promote_model_nonmatch(field, status):
    provider = Scripted(REQUEST, statuses={field: status})
    result = consult(provider, REQUEST, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes'][field] == status
    assert 'marking_evidence' not in result['lesson_evidence']
    assert len(provider.calls) == 10  # No corrective comparison or retry.


@pytest.mark.parametrize('suffix', [' Travel Spray', ' vintage'])
def test_gender_omission_cannot_remove_independent_unilateral_packaging_veto(suffix):
    request = dict(REQUEST, source=SOURCE + suffix)
    provider = Scripted(request)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes']['variant'] == 'unknown'
    assert f'Пометка «{suffix.strip()}» встречается только в названии поставщика.' in result['explanation']
    assert len(provider.calls) == 10


@pytest.mark.parametrize('tester', ['unknown', 'regular'])
def test_literal_tester_does_not_rescue_independent_uncertainty_or_wrong_absence(tester):
    provider = Scripted(REQUEST, source_tester=tester)
    result = consult(provider, REQUEST, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes']['tester'] == 'unknown'
    assert len(provider.calls) == 13


@pytest.mark.parametrize('identity', ['unknown', 'match'])
def test_neo_not_independently_excluded_prevents_pair_checks(identity):
    provider = Scripted(REQUEST, alternate_identity=identity)
    result = consult(provider, REQUEST, identity_first=True)
    assert result['candidate'] is None
    assert 'lesson_evidence' not in result
    assert not any(stage.startswith('attribute:') for stage, _ in provider.calls)
    assert len(provider.calls) == (5 if identity == 'unknown' else 11)
    if identity == 'match':
        scope = result['lesson_scope_evidence']['tester_scope_evidence']
        assert [row['candidate'] for row in scope['candidates']] == [BASE, NEO]
        assert all(row['marking_evidence']['attributes']['tester'] == 'match' for row in scope['candidates'])
        assert 'несколько альтернатив' in result['lesson_scope_evidence']['tester_scope_reason']
