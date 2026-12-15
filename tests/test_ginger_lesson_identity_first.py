"""Synthetic provider responses through production reviews, never live-model quality claims."""
import copy
import json

import pytest

from babyai.ginger_teacher import consult


REQUEST = dict(
    supplier='Synthetic supplier', source='Mont Blanc Explorer 30ml EDP',
    lesson='У нас полное название аромата написано большими буквами.',
    candidates=['Mont Blanc EXPLORER PLATINUM edp 30ml',
                'Mont Blanc EXPLORER edp 30ml',
                'Mont Blanc EXPLORER ULTRA BLUE edp 30ml'],
)
FIELDS = ['identity', 'volume', 'concentration', 'tester', 'variant']


class ScriptedProvider:
    def __init__(self, request=None, *, attributes=None, identities=None, replies=None,
                 markings=None, pair_candidate='Mont Blanc EXPLORER edp 30ml'):
        self.request = copy.deepcopy(request or REQUEST)
        self.attributes = attributes or {}
        self.identities = identities or {}
        self.replies = replies or {}
        self.markings = markings or {}
        self.pair_candidate = pair_candidate
        self.calls = []
        self.inputs = []

    def generate(self, prompt):
        data = json.loads(prompt.rsplit('\n', 1)[1])
        if 'catalog_brands' in data:
            title = data['title']
            assert title in [self.request['source'], *self.request['candidates']]
            if title == self.request['source']:
                if self.request['lesson']:
                    assert data['supplier_lesson'] == self.request['lesson']
                else:
                    assert 'supplier_lesson' not in data
                fragrance = 'Explorer'
            else:
                assert 'supplier_lesson' not in data
                fragrance = title.split('Mont Blanc ', 1)[1].split(' edp ', 1)[0]
            stage = 'identity-extract'
            reply = dict(brand='Mont Blanc', fragrance=fragrance)
        elif set(data) == {'source', 'candidate', 'source_title', 'candidate_title'}:
            assert data['source_title'] == self.request['source']
            assert data['candidate_title'] in self.request['candidates']
            assert data['source'] == dict(brand='Mont Blanc', fragrance='Explorer')
            assert data['candidate'] == dict(brand='Mont Blanc', fragrance=(
                data['candidate_title'].split('Mont Blanc ', 1)[1].split(' edp ', 1)[0]))
            stage = 'identity-compare'
            fragrance = data['candidate']['fragrance']
            reply = dict(identity=self.identities.get(fragrance, 'match' if fragrance == 'EXPLORER' else 'conflict'),
                         reason='Synthetic independent identity verdict.')
        elif 'attribute' in data:
            assert data['supplier'] == self.request['supplier']
            assert data['source'] == self.request['source']
            assert data['lesson'] == self.request['lesson']
            assert data['candidate'] == self.pair_candidate
            stage = 'attribute:' + data['attribute']
            reply = dict(status=self.attributes.get(data['attribute'], 'match'))
        elif set(data) == {'supplier', 'source', 'candidate'}:
            stage = 'recognition-attributes'
            reply = dict.fromkeys(FIELDS, 'match')
            if data['candidate'] != 'Mont Blanc EXPLORER edp 30ml':
                reply['identity'] = 'conflict'
        elif set(data) == {'lesson'}:
            assert data['lesson'] == self.request['lesson']
            stage = 'marking-lessons'
            reply = dict(rules=[])
        elif 'title' in data:
            stage = 'marking-extract'
            source = data['title'] == self.request['source']
            if source:
                assert data['supplier_lesson'] == self.request['lesson']
            else:
                assert set(data) == {'title'}
            reply = dict(concentration=dict(value='edp', evidence='EDP' if source else 'edp'),
                         tester=(dict(value='tester', evidence='tester') if 'tester' in data['title']
                                 else dict(value='regular', evidence=None)))
            reply = self.markings.get(data['title'], reply)
        else:
            pytest.fail('Unexpected broad proposal or request: ' + str(data))
        self.calls.append(stage)
        self.inputs.append(data)
        reply = self.replies.get(stage, reply)
        if isinstance(reply, Exception):
            raise reply
        return reply if isinstance(reply, str) else json.dumps(reply, ensure_ascii=False)


def generated_fixture():
    provider = ScriptedProvider()
    result = consult(provider, copy.deepcopy(REQUEST), identity_first=True)
    return dict(provenance=dict(kind='synthetic_contract_fixture', live_model_called=False,
                               production_entry='babyai.ginger_teacher.consult(identity_first=True)',
                               review_functions_monkeypatched=False, calls=provider.calls),
                request=REQUEST, result=result)


def generated_tester_fixture():
    request = copy.deepcopy(REQUEST)
    request['candidates'].append('Mont Blanc EXPLORER edp 30ml tester')
    provider = ScriptedProvider(request)
    result = consult(provider, request, identity_first=True)
    return dict(provenance=dict(kind='synthetic_contract_fixture', live_model_called=False,
                               production_entry='babyai.ginger_teacher.consult(identity_first=True)',
                               review_functions_monkeypatched=False, calls=provider.calls),
                request=request, result=result)


@pytest.mark.parametrize('order', [[0, 1, 2], [1, 2, 0], [2, 0, 1]])
def test_full_production_path_checks_identity_once_then_every_pair_attribute(order, tmp_path, monkeypatch):
    request = copy.deepcopy(REQUEST)
    request['candidates'] = [request['candidates'][index] for index in order]
    provider = ScriptedProvider(request)
    monkeypatch.chdir(tmp_path)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == 'Mont Blanc EXPLORER edp 30ml'
    assert provider.calls == ['identity-extract'] * 4 + ['identity-compare'] * 3 + \
        ['attribute:' + field for field in FIELDS] + ['marking-lessons', 'marking-extract', 'marking-extract']
    assert [row['candidate'] for row in result['identity_evidence']['candidates']] == request['candidates']
    assert result['lesson_evidence']['identity_evidence'] == result['identity_evidence'] == result['lesson_scope_evidence']
    assert result['lesson_evidence']['attributes'] == dict.fromkeys(FIELDS, 'match')
    assert result['lesson_evidence']['can_match'] is False
    assert result['lesson_scope_evidence']['can_match'] is False
    assert list(tmp_path.iterdir()) == []


@pytest.mark.parametrize('identities', [
    {'EXPLORER': 'unknown'}, {'EXPLORER': 'conflict'},
    {'EXPLORER PLATINUM': 'unknown'}, {'EXPLORER ULTRA BLUE': 'match'},
])
def test_no_unique_identity_abstains_without_fabricated_pair_or_attribute_calls(identities):
    provider = ScriptedProvider(identities=identities)
    result = consult(provider, REQUEST, identity_first=True)
    assert result['candidate'] is None
    assert set(result) == {'candidate', 'understanding', 'explanation', 'lesson_scope_evidence'}
    expected = ['identity-extract'] * 4 + ['identity-compare'] * 3
    if identities == {'EXPLORER ULTRA BLUE': 'match'}:
        expected += ['marking-lessons', 'marking-extract', 'marking-extract'] * 2
    assert provider.calls == expected
    assert len(result['lesson_scope_evidence']['candidates']) == 3


def test_vial_explanation_distinguishes_supplier_uncertainty_from_catalog_status():
    source = 'Mont Blanc Explorer 2ml EDP ПРОБИРКА'
    candidate = 'Mont Blanc EXPLORER edp 2ml tube'
    request = dict(REQUEST, source=source, candidates=[candidate])
    model = ScriptedProvider(request, pair_candidate=candidate, markings={
        source: dict(concentration=dict(value='edp', evidence='EDP'),
                     tester=dict(value='unknown', evidence=None))})
    result = consult(model, request, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes']['tester'] == 'unknown'
    assert 'в прайсе — статус не определён, в каталоге — обычная позиция' in result['explanation']


def test_unknown_extraction_has_full_audit_without_comparison_or_pair_inference():
    provider = ScriptedProvider(replies={'identity-extract': dict(brand=None, fragrance=None)})
    result = consult(provider, REQUEST, identity_first=True)
    assert result['candidate'] is None
    assert provider.calls == ['identity-extract'] * 4
    assert all(row['identity'] == 'unknown' for row in result['lesson_scope_evidence']['candidates'])


def test_same_fragrance_tester_alternative_has_full_scope_then_five_pair_checks():
    request = copy.deepcopy(REQUEST)
    request['candidates'].append('Mont Blanc EXPLORER edp 30ml tester')
    provider = ScriptedProvider(request)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == REQUEST['candidates'][1]
    assert sum(row['identity'] == 'match' for row in result['lesson_scope_evidence']['candidates']) == 2
    scope = result['lesson_evidence']['tester_scope_evidence']
    assert scope['source'] == request['source'] and scope['can_match'] is False
    assert [row['index'] for row in scope['candidates']] == [0, 1, 2, 3]
    assert [row['candidate'] for row in scope['candidates']] == request['candidates']
    assert scope['candidates'][0]['marking_evidence'] is None
    assert scope['candidates'][2]['marking_evidence'] is None
    assert scope['candidates'][1]['marking_evidence'] == result['lesson_evidence']['marking_evidence']
    assert scope['candidates'][3]['marking_evidence']['attributes']['tester'] == 'conflict'
    assert provider.calls == ['identity-extract'] * 5 + ['identity-compare'] * 4 + \
        ['marking-lessons', 'marking-extract', 'marking-extract'] * 2 + \
        ['attribute:' + field for field in FIELDS]


@pytest.mark.parametrize('tester_source', [False, True])
def test_one_bottle_vs_explicit_kit_preserves_tester_checks_and_full_scope(tester_source):
    regular = REQUEST['candidates'][1]
    tester = regular + ' tester'
    kit = regular + ' набор 2пр.(edp30ml + edp5ml)'
    request = REQUEST | dict(candidates=[kit, tester, regular],
                             source=REQUEST['source'] + (' tester' if tester_source else ''))
    chosen = tester if tester_source else regular
    provider = ScriptedProvider(request, pair_candidate=chosen)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == chosen
    evidence = result['lesson_evidence']
    assert evidence['volume_scope_evidence']['candidates'][0]['volume'] == 'unknown'
    kit_row, tester_row, regular_row = evidence['tester_scope_evidence']['candidates']
    assert kit_row['marking_evidence'] is None
    assert tester_row['marking_evidence']['attributes']['tester'] == ('match' if tester_source else 'conflict')
    assert regular_row['marking_evidence']['attributes']['tester'] == ('conflict' if tester_source else 'match')
    assert provider.calls[-5:] == ['attribute:' + field for field in FIELDS]
    assert evidence['can_match'] is False


def test_packaging_cannot_resolve_an_unknown_line():
    regular = REQUEST['candidates'][1]
    kit = regular + ' набор 2пр.(edp30ml + edp5ml)'
    gold = 'Mont Blanc EXPLORER GOLD edp 30ml'
    request = REQUEST | dict(candidates=[regular, regular + ' tester', gold, kit])
    provider = ScriptedProvider(request, identities={'EXPLORER GOLD': 'unknown'})
    assert consult(provider, request, identity_first=True)['candidate'] is None
    assert not any(stage.startswith('attribute:') for stage in provider.calls)


@pytest.mark.parametrize('variant,selected', [('match', True), ('unknown', False)])
def test_tester_proposal_requires_full_pair_checks_after_a_catalog_quote_recheck(variant, selected):
    regular = REQUEST['candidates'][1]
    tester = regular + ' tester'
    lesson = 'EDP specifies concentration.'
    request = REQUEST | dict(source=REQUEST['source'] + ' tester', candidates=[regular, tester], lesson=lesson)
    rules = [dict(marking='EDP', attribute='concentration', value='edp', quote=lesson)]
    bad = dict(concentration=dict(value='edt', evidence='edp'), tester=dict(value='tester', evidence='tester'))

    class RecheckingProvider(ScriptedProvider):
        def generate(self, prompt):
            payload = json.loads(prompt.rsplit('\n', 1)[1])
            if 'catalog_title' in payload:
                assert payload == {'catalog_title': tester}
                self.calls.append('catalog-recheck')
                return json.dumps(dict(value='edp', evidence='edp'))
            return super().generate(prompt)

    provider = RecheckingProvider(request, markings={tester: bad}, attributes={'variant': variant},
                                  replies={'marking-lessons': {'rules': rules}}, pair_candidate=tester)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == (tester if selected else None)
    assert provider.calls.count('catalog-recheck') == 1
    assert provider.calls[-5:] == ['attribute:' + field for field in FIELDS]
    assert result['lesson_evidence']['can_match'] is False


@pytest.mark.parametrize('contents', ['edp30ml + edp5ml', 'edp30ml + 15ml shower gel'])
def test_recognition_keeps_kit_volume_unknown_but_rules_out_the_composition(contents):
    regular = REQUEST['candidates'][1]
    request = REQUEST | dict(lesson='', candidates=[regular, regular + f' набор 2пр.({contents})'])
    provider = ScriptedProvider(request, replies={'recognition-attributes': dict.fromkeys(FIELDS, 'match')})
    result = consult(provider, request, recognize=True)
    assert result['candidate'] == regular
    kit = result['comparisons'][1]
    assert kit['status'] == kit['attributes']['variant'] == 'conflict'
    assert kit['attributes']['volume'] == 'unknown'


def test_excluding_a_care_kit_cannot_clear_an_uncertain_vintage_alternative():
    regular = REQUEST['candidates'][1]
    request = REQUEST | dict(lesson='', candidates=[regular, regular + ' vintage',
                             regular + ' набор 2пр.(EDP30ml + 15мл крем)'])
    provider = ScriptedProvider(request, replies={'recognition-attributes': dict.fromkeys(FIELDS, 'match')})
    result = consult(provider, request, recognize=True)
    assert [r['attributes']['variant'] for r in result['comparisons']] == ['match', 'unknown', 'conflict']
    assert result['candidate'] is None
    assert '№2. Пометка «vintage» встречается только в названии кандидата.' in result['explanation']
    assert 'Уточни версию по флакону или коробке.' in result['explanation']


@pytest.mark.parametrize('source_tester', [False, True])
@pytest.mark.parametrize('order', [[0, 1, 2, 3], [3, 2, 1, 0], [2, 0, 3, 1]])
def test_tester_scope_tracks_complete_original_order_in_both_directions(source_tester, order):
    request = copy.deepcopy(REQUEST)
    regular = request['candidates'][1]
    tester = regular + ' tester'
    request['candidates'].append(tester)
    request['candidates'] = [request['candidates'][index] for index in order]
    if source_tester:
        request['source'] += ' tester'
    chosen = tester if source_tester else regular
    provider = ScriptedProvider(request, pair_candidate=chosen)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == chosen
    scope = result['lesson_evidence']['tester_scope_evidence']
    assert [(row['index'], row['candidate']) for row in scope['candidates']] == list(enumerate(request['candidates']))
    for row, identity in zip(scope['candidates'], result['identity_evidence']['candidates']):
        if identity['identity'] == 'conflict':
            assert row['marking_evidence'] is None
        else:
            assert row['marking_evidence']['attributes']['tester'] == ('match' if row['candidate'] == chosen else 'conflict')
    assert provider.calls.count('marking-lessons') == 2
    assert provider.calls.count('marking-extract') == 4  # Selected proof is reused after all five checks.


@pytest.mark.parametrize('field', FIELDS)
@pytest.mark.parametrize('status', ['unknown', 'conflict'])
def test_tester_unique_scope_does_not_rescue_a_failed_selected_pair_check(field, status):
    request = copy.deepcopy(REQUEST)
    request['candidates'].append(request['candidates'][1] + ' tester')
    provider = ScriptedProvider(request, attributes={field: status})
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes'][field] == status
    assert 'tester_scope_evidence' in result['lesson_evidence']
    assert 'marking_evidence' not in result['lesson_evidence']


@pytest.mark.parametrize('source_unknown', [False, True])
def test_unknown_tester_cannot_exclude_an_alternative(source_unknown):
    request = copy.deepcopy(REQUEST)
    tester = request['candidates'][1] + ' tester'
    request['candidates'].append(tester)
    target = request['source'] if source_unknown else tester
    markings = {target: dict(concentration=dict(value='edp', evidence='EDP' if source_unknown else 'edp'),
                             tester=dict(value='unknown', evidence=None))}
    provider = ScriptedProvider(request, markings=markings)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None and 'lesson_evidence' not in result
    assert not any(stage.startswith('attribute:') for stage in provider.calls)
    audit = result['lesson_scope_evidence']
    assert len(audit['tester_scope_evidence']['candidates']) == 4
    assert 'не определён' in audit['tester_scope_reason']
    assert audit['tester_scope_reason'] in result['explanation']


def test_unknown_identity_prevents_tester_fallback_even_with_two_name_matches():
    request = copy.deepcopy(REQUEST)
    request['candidates'].append(request['candidates'][1] + ' tester')
    provider = ScriptedProvider(request, identities={'EXPLORER PLATINUM': 'unknown'})
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert 'marking-lessons' not in provider.calls
    assert 'совпадают: 2' in result['explanation'] and 'не определены: 1' in result['explanation']
    assert 'EXPLORER PLATINUM' in result['explanation']


@pytest.mark.parametrize('difference', ['source', 'lesson', 'source-with-grounded-rule'])
def test_inconsistent_source_or_lesson_interpretation_abstains_before_five_pair_checks(difference):
    request = copy.deepcopy(REQUEST)
    request['candidates'].append(request['candidates'][1] + ' tester')
    request['lesson'] = 'EDP означает парфюмерную воду.'
    class InconsistentProvider(ScriptedProvider):
        def generate(self, prompt):
            data = json.loads(prompt.rsplit('\n', 1)[1])
            answer = super().generate(prompt)
            if difference.startswith('source') and data.get('title') == request['source'] and self.calls.count('marking-lessons') == 2:
                changed = json.loads(answer)
                changed['concentration'] = dict(value='unknown', evidence=None)
                return json.dumps(changed)
            if set(data) == {'lesson'} and (difference == 'source-with-grounded-rule' or
                    difference == 'lesson' and self.calls.count('marking-lessons') == 2):
                return json.dumps(dict(rules=[dict(marking='EDP', attribute='concentration', value='edp', quote=request['lesson'])]))
            return answer
    provider = InconsistentProvider(request)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None and 'lesson_evidence' not in result
    assert not any(stage.startswith('attribute:') for stage in provider.calls)
    audit = result['lesson_scope_evidence']
    assert len(audit['tester_scope_evidence']['candidates']) == 4
    assert 'по-разному' in audit['tester_scope_reason']
    assert audit['tester_scope_reason'] in result['explanation']


@pytest.mark.parametrize('change', ['authority', 'missing', 'invalid', 'contradictory', 'unbound', 'lesson'])
def test_malformed_locally_produced_tester_scope_proof_is_rejected_before_pair_calls(monkeypatch, change):
    fixture = generated_tester_fixture()
    request = fixture['request']
    source_evidence = fixture['result']['lesson_evidence']['tester_scope_evidence']['candidates'][1]['marking_evidence']
    broken = copy.deepcopy(source_evidence)
    if change == 'authority':
        broken['can_match'] = True
    elif change == 'missing':
        del broken['attributes']['tester']
    elif change == 'invalid':
        broken['source']['tester']['value'] = []
    elif change == 'contradictory':
        broken['attributes']['tester'] = 'conflict'
    elif change == 'unbound':
        broken['candidate']['tester'] = dict(value='tester', evidence='tester')
        broken['attributes']['tester'] = 'conflict'
    else:
        broken['lesson_evidence']['can_match'] = True
    monkeypatch.setattr('babyai.ginger_lesson_evidence.review_markings', lambda *args, **kwargs: broken)
    provider = ScriptedProvider(request)
    with pytest.raises(ValueError):
        consult(provider, request, identity_first=True)
    assert not any(stage.startswith('attribute:') for stage in provider.calls)


def test_tester_fallback_keeps_ten_candidate_budget_and_reuses_selected_proof():
    request = copy.deepcopy(REQUEST)
    request['candidates'].append(request['candidates'][1] + ' tester')
    request['candidates'].extend(f'Mont Blanc EXPLORER VERSION{index} edp 30ml' for index in range(6))
    provider = ScriptedProvider(request)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == REQUEST['candidates'][1]
    assert len(result['lesson_evidence']['tester_scope_evidence']['candidates']) == 10
    assert len(provider.calls) == 32


def test_explicit_volume_distinguishes_two_regular_bottles():
    request = copy.deepcopy(REQUEST)
    alternate = 'Mont Blanc EXPLORER edp 50ml'
    request['candidates'].append(alternate)
    provider = ScriptedProvider(request, markings={alternate: dict(
        concentration=dict(value='unknown', evidence=None), tester=dict(value='regular', evidence=None))})
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == REQUEST['candidates'][1]
    assert result['lesson_evidence']['volume_scope_evidence']['candidates'][-1]['volume'] == 'conflict'


@pytest.mark.parametrize('false_quote', ['Mont Blanc', 'EXPLORER', 'edp', '30ml'])
def test_catalogue_name_brand_concentration_or_volume_cannot_prove_tester_exclusion(false_quote):
    request = copy.deepcopy(REQUEST)
    ordinary_alternative = 'Mont Blanc EXPLORER edp 30ml regular'
    request['candidates'].append(ordinary_alternative)
    provider = ScriptedProvider(request, markings={ordinary_alternative: dict(
        concentration=dict(value='edp', evidence='edp'), tester=dict(value='tester', evidence=false_quote))})
    # These are exact, unique title quotes. The former literal-span-only check
    # accepted them and wrongly excluded this ordinary alternative as a tester.
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert 'ручная проверка' in result['lesson_scope_evidence']['tester_scope_reason']
    assert not any(stage.startswith('attribute:') for stage in provider.calls)


@pytest.mark.parametrize('marker', ['tester', 'TESTER', 'тестер', 'ТЕСТЕР', 'TECTEP', 'тEcТeР'])
@pytest.mark.parametrize('wrapping', ['', '()'])
def test_catalogue_tester_proof_accepts_only_the_bare_literal_inside_title(marker, wrapping):
    request = copy.deepcopy(REQUEST)
    literal_title = '(' + marker + ')' if wrapping else marker
    alternate = 'Mont Blanc EXPLORER edp 30ml ' + literal_title
    request['candidates'].append(alternate)
    provider = ScriptedProvider(request, markings={alternate: dict(
        concentration=dict(value='edp', evidence='edp'), tester=dict(value='tester', evidence=marker))})
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == REQUEST['candidates'][1]
    assert result['lesson_evidence']['tester_scope_evidence']['candidates'][-1]['marking_evidence']['candidate']['tester']['evidence'] == marker


def test_parenthesized_tester_quote_supplies_the_admitted_bare_literal():
    request = copy.deepcopy(REQUEST)
    alternate = 'Mont Blanc EXPLORER edp 30ml (tester)'
    request['candidates'].append(alternate)
    provider = ScriptedProvider(request, markings={alternate: dict(
        concentration=dict(value='edp', evidence='edp'), tester=dict(value='tester', evidence='(tester)'))})
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == REQUEST['candidates'][1]
    row = result['lesson_evidence']['tester_scope_evidence']['candidates'][-1]
    assert row['marking_evidence']['candidate']['tester']['evidence'] == 'tester'


@pytest.mark.parametrize('suffix', ['not tester', 'без тестер', 'tester tester', 'tester ТЕСТЕР'])
def test_negated_or_repeated_catalogue_tester_stays_unknown(suffix):
    request = copy.deepcopy(REQUEST)
    alternate = 'Mont Blanc EXPLORER edp 30ml ' + suffix
    request['candidates'].append(alternate)
    literal = 'тестер' if 'тестер' in suffix else 'tester'
    provider = ScriptedProvider(request, markings={alternate: dict(
        concentration=dict(value='edp', evidence='edp'), tester=dict(value='tester', evidence=literal))})
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert not any(stage.startswith('attribute:') for stage in provider.calls)


@pytest.mark.parametrize('regular_label', ['regular', 'ordinary', 'обычный', 'обычный товар'])
def test_explicit_regular_literal_is_valid_but_cannot_exclude_another_regular(regular_label):
    request = copy.deepcopy(REQUEST)
    alternate = 'Mont Blanc EXPLORER edp 30ml ' + regular_label
    request['candidates'].append(alternate)
    provider = ScriptedProvider(request, markings={alternate: dict(
        concentration=dict(value='edp', evidence='edp'), tester=dict(value='regular', evidence=regular_label))})
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert 'несколько альтернатив' in result['lesson_scope_evidence']['tester_scope_reason']
    assert not any(stage.startswith('attribute:') for stage in provider.calls)


def test_ambiguous_lesson_scope_names_the_marker_without_claiming_a_pair_review():
    regular = REQUEST['candidates'][1]
    request = REQUEST | dict(candidates=[regular, regular + ' vintage'])
    provider = ScriptedProvider(request)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None and 'lesson_evidence' not in result
    assert '№2. Пометка «vintage» встречается только в названии кандидата.' in result['explanation']
    assert not any(stage.startswith('attribute:') for stage in provider.calls)


@pytest.mark.parametrize('false_quote', ['Mont Blanc', 'EXPLORER', 'edp', '30ml'])
def test_arbitrary_catalogue_quote_cannot_prove_regular_even_when_source_is_tester(false_quote):
    request = copy.deepcopy(REQUEST)
    request['source'] += ' tester'
    alternate = 'Mont Blanc EXPLORER edp 30ml tester'
    request['candidates'].append(alternate)
    provider = ScriptedProvider(request, pair_candidate=alternate, markings={request['candidates'][1]: dict(
        concentration=dict(value='edp', evidence='edp'), tester=dict(value='regular', evidence=false_quote))})
    with pytest.raises(ValueError, match='неотрицательной метки'):
        consult(provider, request, identity_first=True)
    assert not any(stage.startswith('attribute:') for stage in provider.calls)


def test_tester_scope_reuses_native_proof_with_fixed_per_call_budgets(tmp_path, monkeypatch):
    from babyai.resident_native_brain import ResidentNativeBrainProvider, ResidentNativeStreamResult
    request = copy.deepcopy(REQUEST)
    request['candidates'].append(request['candidates'][1] + ' tester')
    scripted = ScriptedProvider(request)
    budgets = []
    def generate(self, prompt, callback, *, max_tokens=None):
        assert callback is None
        budgets.append(max_tokens)
        raw = scripted.generate(prompt)
        return ResidentNativeStreamResult(text=raw, generated_tokens=1, output_bytes=len(raw.encode()), stop_reason='eog')
    monkeypatch.setattr(ResidentNativeBrainProvider, 'generate_stream', generate)
    provider = ResidentNativeBrainProvider(model_path=tmp_path / 'absent.gguf', runtime_path=tmp_path / 'absent.dll')
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == request['candidates'][1]
    assert budgets == [256] * 9 + [768, 256, 256] * 2 + [96] * 5
    assert list(tmp_path.iterdir()) == []


def test_ten_candidates_have_linear_bounded_calls_and_complete_scope():
    request = copy.deepcopy(REQUEST)
    request['candidates'].extend(f'Mont Blanc EXPLORER VERSION{index} edp 30ml' for index in range(7))
    provider = ScriptedProvider(request)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] == REQUEST['candidates'][1]
    assert len(result['identity_evidence']['candidates']) == 10
    assert len(provider.calls) == 29


@pytest.mark.parametrize('change', ['source', 'missing', 'extra', 'reordered', 'duplicate', 'authority', 'status'])
def test_mismatched_review_scope_cannot_reach_pair_checks(monkeypatch, change):
    scope = generated_fixture()['result']['identity_evidence']
    if change == 'source':
        scope['source'] = 'Different source'
    elif change == 'missing':
        scope['candidates'].pop()
    elif change == 'extra':
        scope['candidates'].append(copy.deepcopy(scope['candidates'][0]))
    elif change == 'reordered':
        scope['candidates'].reverse()
    elif change == 'duplicate':
        scope['candidates'][0] = copy.deepcopy(scope['candidates'][1])
    elif change == 'authority':
        scope['can_match'] = True
    else:
        scope['candidates'][0]['identity'] = []
    monkeypatch.setattr('babyai.ginger_lesson_evidence.review_identity', lambda *args, **kwargs: scope)
    provider = ScriptedProvider()
    with pytest.raises(ValueError, match='списку'):
        consult(provider, REQUEST, identity_first=True)
    assert provider.calls == []


def test_native_provider_uses_local_budgets_without_loading_runtime(tmp_path, monkeypatch):
    from babyai.resident_native_brain import ResidentNativeBrainProvider, ResidentNativeStreamResult
    scripted = ScriptedProvider()
    budgets = []
    def generate(self, prompt, callback, *, max_tokens=None):
        assert callback is None
        budgets.append(max_tokens)
        raw = scripted.generate(prompt)
        return ResidentNativeStreamResult(text=raw, generated_tokens=1, output_bytes=len(raw.encode()), stop_reason='eog')
    monkeypatch.setattr(ResidentNativeBrainProvider, 'generate_stream', generate)
    provider = ResidentNativeBrainProvider(model_path=tmp_path / 'absent.gguf', runtime_path=tmp_path / 'absent.dll')
    result = consult(provider, REQUEST, identity_first=True)
    assert result['candidate'] == REQUEST['candidates'][1]
    assert budgets == [256] * 7 + [96] * 5 + [768, 256, 256]
    assert provider.max_tokens == 128
    assert list(tmp_path.iterdir()) == []


def test_caller_list_mutation_cannot_replace_frozen_scope():
    request = copy.deepcopy(REQUEST)
    provider = ScriptedProvider(request)
    generate = provider.generate
    def mutate_after_first_request(prompt):
        if not provider.calls:
            request['candidates'][:] = ['Unrelated title']
        return generate(prompt)
    provider.generate = mutate_after_first_request
    result = consult(provider, request, identity_first=True)
    assert [row['candidate'] for row in result['identity_evidence']['candidates']] == REQUEST['candidates']
    assert result['candidate'] == REQUEST['candidates'][1]


@pytest.mark.parametrize('field', FIELDS)
@pytest.mark.parametrize('status', ['unknown', 'conflict'])
def test_full_identity_does_not_rescue_any_failed_pair_attribute(field, status):
    provider = ScriptedProvider(attributes={field: status})
    result = consult(provider, REQUEST, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes'][field] == status
    assert 'marking-lessons' not in provider.calls
    assert provider.calls.count('identity-extract') == 4
    assert result['identity_evidence'] == result['lesson_scope_evidence']


def test_travel_spray_difference_is_not_resolved_by_typography_lesson():
    request = REQUEST | {'source': REQUEST['source'] + ' Travel Spray'}
    provider = ScriptedProvider(request, attributes={'variant': 'unknown'})
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes']['variant'] == 'unknown'


@pytest.mark.parametrize('marker', ['Travel Spray', 'TRAVEL\tSPRAY', 'vintage', 'винтаж', 'tube', 'vial', 'ПРОБИРКА'])
def test_explicit_packaging_withdraws_five_positive_model_checks(marker):
    request = REQUEST | {'source': REQUEST['source'] + ' ' + marker}
    provider = ScriptedProvider(request)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes']['variant'] == 'unknown'
    assert 'marking-lessons' not in provider.calls
    if marker in ('tube', 'vial', 'ПРОБИРКА'):
        assert f'Пометка «{marker}» встречается только в названии поставщика.' in result['explanation']


@pytest.mark.parametrize('marker', ['Travel Spray', 'vintage', 'винтаж', 'tube', 'vial', 'ПРОБИРКА'])
def test_recognition_also_withdraws_packaging_match_without_lessons(marker):
    request = REQUEST | {'source': REQUEST['source'] + ' ' + marker}
    class RecognitionProvider(ScriptedProvider):
        def generate(self, prompt):
            data = json.loads(prompt.rsplit('\n', 1)[1])
            if set(data) == {'supplier', 'source', 'candidate'}:
                return json.dumps(dict.fromkeys(FIELDS, 'match'))
            if 'catalog_brands' in data and data['title'] == self.request['source']:
                return json.dumps(dict(brand='Mont Blanc', fragrance='Explorer'))
            return super().generate(prompt)
    result = consult(RecognitionProvider(request), request, recognize=True)
    assert result['candidate'] is None
    assert all(row['attributes']['variant'] == 'unknown' for row in result['comparisons'])


@pytest.mark.parametrize('left,right,side', [
    ('', ' (тестер)', 'кандидата'), (' TECTEP', '', 'поставщика'),
    (' tester', ' (не тестер)', 'кандидата'), (' (тестер?)', ' tester', 'поставщика'),
    (' tester', ' tester tester', 'кандидата'),
])
def test_recognition_withdraws_false_tester_agreement(left, right, side):
    request = REQUEST | dict(lesson='', source=REQUEST['source'] + left,
                             candidates=[REQUEST['candidates'][1] + right])
    provider = ScriptedProvider(request, replies={'recognition-attributes': dict.fromkeys(FIELDS, 'match')})
    result = consult(provider, request, recognize=True)
    assert result['candidate'] is None
    assert result['comparisons'][0]['attributes']['tester'] == 'unknown'
    assert side in result['explanation'] and 'тестер' in result['explanation']


@pytest.mark.parametrize('left,right', [('', ''), (' TECTEP', ' (тестер)'), (' tester', ' TESTER')])
def test_literal_tester_guard_preserves_independently_supported_pairs(left, right):
    request = REQUEST | dict(lesson='', source=REQUEST['source'] + left,
                             candidates=[REQUEST['candidates'][1] + right])
    provider = ScriptedProvider(request, replies={'recognition-attributes': dict.fromkeys(FIELDS, 'match')})
    assert consult(provider, request, recognize=True)['candidate'] == request['candidates'][0]


def test_missed_tester_cannot_eliminate_a_same_name_alternative():
    ordinary = REQUEST['candidates'][1]
    request = REQUEST | dict(lesson='', candidates=[ordinary, ordinary + ' (тестер)'])
    provider = ScriptedProvider(request, replies={'recognition-attributes': dict.fromkeys(FIELDS, 'match')})
    result = consult(provider, request, recognize=True)
    assert [row['status'] for row in result['comparisons']] == ['match', 'unknown']
    assert result['candidate'] is None


def recognize_with_tester_conflict(request, preferred):
    class TesterProvider(ScriptedProvider):
        def generate(self, prompt):
            data = json.loads(prompt.rsplit('\n', 1)[1])
            if set(data) == {'supplier', 'source', 'candidate'}:
                status = 'match' if data['candidate'] == preferred else 'conflict'
                return json.dumps(dict.fromkeys(FIELDS, 'match') | {'tester': status})
            return super().generate(prompt)

    return consult(TesterProvider(request), request, recognize=True)


@pytest.mark.parametrize('tester_first', [True, False])
@pytest.mark.parametrize('label,confirmed', [(' (тестер)', True), (' (тестер?)', False)])
def test_recognition_keeps_the_ordinary_product_only_when_the_tester_difference_is_confirmed(tester_first, label, confirmed):
    ordinary = REQUEST['candidates'][1]
    titles = [ordinary, ordinary + label]
    request = REQUEST | dict(lesson='', candidates=titles[::-1] if tester_first else titles)
    result = recognize_with_tester_conflict(request, ordinary)
    assert result['candidate'] == (ordinary if confirmed else None)
    assert {row['attributes']['tester'] for row in result['comparisons']} == {'match', 'conflict' if confirmed else 'unknown'}


@pytest.mark.parametrize('reverse', [False, True])
@pytest.mark.parametrize('source_label,rival_label', [('tester', 'TECTEP'), ('TECTEP', 'тестер'), ('тестер', 'ТEcТеP')])
def test_recognition_cannot_exclude_a_second_printed_tester_by_spelling(reverse, source_label, rival_label):
    base = REQUEST['candidates'][1]
    preferred = base + ' tester'
    rival = base + f' ({rival_label})'
    titles = [rival, preferred] if reverse else [preferred, rival]
    request = REQUEST | dict(lesson='', source=REQUEST['source'] + ' ' + source_label, candidates=titles)
    result = recognize_with_tester_conflict(request, preferred)
    assert result['candidate'] is None
    assert [row['candidate'] for row in result['comparisons']] == titles
    alternative = result['comparisons'][titles.index(rival)]
    assert alternative['status'] == alternative['attributes']['tester'] == 'unknown'
    assert 'в обоих названиях' in result['explanation']


@pytest.mark.parametrize('rival_suffix,field', [('30ml', 'tester'), ('50ml TECTEP', 'volume')])
def test_recognition_keeps_independent_differences_between_tester_candidates(rival_suffix, field):
    preferred = REQUEST['candidates'][1] + ' (тестер)'
    rival = REQUEST['candidates'][1].replace('30ml', rival_suffix)
    request = REQUEST | dict(lesson='', source=REQUEST['source'] + ' tester', candidates=[preferred, rival])
    result = recognize_with_tester_conflict(request, preferred)
    assert result['candidate'] == preferred
    assert result['comparisons'][1]['attributes'][field] == 'conflict'


@pytest.mark.parametrize('source,status', [('Mont Blanc Explorer 50ml EDP', 'conflict'),
                                         ('Mont Blanc Explorer EDP', 'unknown'),
                                         ('Mont Blanc Explorer 30ml EDP (3 пробирки)', 'unknown')])
def test_explicit_volume_withdraws_an_all_match_model_verdict(source, status):
    request = REQUEST | {'source': source}
    result = consult(ScriptedProvider(request), request, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes']['volume'] == status
    assert 'marking_evidence' not in result['lesson_evidence']


def test_independent_markings_can_veto_all_five_positive_field_answers():
    provider = ScriptedProvider(replies={'marking-extract': dict(
        concentration=dict(value='unknown', evidence=None), tester=dict(value='regular', evidence=None))})
    result = consult(provider, REQUEST, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes']['concentration'] == 'unknown'
    assert result['lesson_evidence']['marking_evidence']['attributes']['concentration'] == 'unknown'


@pytest.mark.parametrize('reverse', [False, True])
def test_all_conflicting_lessons_reach_field_review_without_last_rule_priority(reverse):
    rules = ['K4 означает EDP.', 'K4 означает EDT.']
    request = REQUEST | {'lesson': '\n'.join(reversed(rules) if reverse else rules)}
    provider = ScriptedProvider(request, attributes={'concentration': 'unknown'})
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert all(data['lesson'] == request['lesson'] for data in provider.inputs if 'attribute' in data)


@pytest.mark.parametrize('stage,reply', [
    ('identity-extract', []), ('identity-extract', {'brand': 'Mont Blanc'}),
    ('identity-compare', {'identity': 'match'}),
    ('identity-compare', {'identity': 'maybe', 'reason': 'Invalid'}),
    ('attribute:volume', {'status': 'match', 'can_match': True}),
    ('attribute:tester', '{"status":"unknown","status":"match"}'),
    ('attribute:variant', {'status': None}),
    ('marking-lessons', []), ('marking-extract', {'concentration': 'edp'}),
    ('attribute:concentration', TimeoutError('Synthetic timeout')),
])
def test_invalid_or_failed_review_stops_without_retry_or_partial_selection(stage, reply):
    provider = ScriptedProvider(replies={stage: reply})
    with pytest.raises((ValueError, TimeoutError)):
        consult(provider, REQUEST, identity_first=True)
    assert provider.calls[-1] == stage
    assert provider.calls.count(stage) == 1


@pytest.mark.parametrize('candidates', [[], ['same', 'same'], [None], [''], ['x' * 2001],
                                         [f'name {index}' for index in range(11)]])
def test_invalid_bounded_scope_is_rejected_before_model_call(candidates):
    provider = ScriptedProvider()
    with pytest.raises(ValueError):
        consult(provider, REQUEST | {'candidates': candidates}, identity_first=True)
    assert provider.calls == []


@pytest.mark.parametrize('flag', [None, 1, 0, 'true', [], {}])
def test_opt_in_is_a_strict_internal_boolean(flag):
    provider = ScriptedProvider()
    with pytest.raises(ValueError):
        consult(provider, REQUEST, identity_first=flag)
    assert provider.calls == []


def test_payload_cannot_opt_in_legacy_consult():
    class LegacyNullProvider:
        def generate(self, prompt):
            return json.dumps(dict(candidate=None, understanding='Legacy consultation', explanation='No proposal.'))
    result = consult(LegacyNullProvider(), REQUEST | {'identity_first': True})
    assert set(result) == {'candidate', 'understanding', 'explanation'}
    assert result['candidate'] is None


def test_desktop_teach_command_opts_in_without_core_or_user_data_writes(tmp_path, monkeypatch):
    from babyai.config import BabyAIConfig
    from babyai.desktop_commands import DesktopCommands
    provider = ScriptedProvider()
    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path, provider='echo'))
    monkeypatch.setattr(commands, '_provider', lambda: provider)
    monkeypatch.setattr(commands, '_core', lambda: pytest.fail('Must not enter action runtime'))
    result = commands.execute('ginger.teach.preview', REQUEST | {'identity_first': True})
    assert result['candidate'] == REQUEST['candidates'][1]
    assert result['command'] == 'ginger.teach.preview' and result['ok'] is True
    assert len(provider.calls) == 15
    assert list(tmp_path.iterdir()) == []


@pytest.mark.parametrize('count', [1, 11, 100])
@pytest.mark.parametrize('options', [{}, {'identity_first': False}])
def test_manual_command_keeps_full_legacy_scope_and_model_understanding(count, options, tmp_path, monkeypatch):
    from babyai.config import BabyAIConfig
    from babyai.desktop_commands import DesktopCommands
    calls = []
    request = REQUEST | {'candidates': [f'Synthetic catalog title {index}' for index in range(count)]}
    response = dict(candidate=None, understanding='Понял: урок описывает оформление названия в каталоге.',
                    explanation='Synthetic original model explanation, preserved for manual review.')
    class LegacyProvider:
        def generate(self, prompt):
            calls.append(json.loads(prompt.rsplit('\n', 1)[1]))
            return json.dumps(response, ensure_ascii=False)
    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path, provider='echo'))
    monkeypatch.setattr(commands, '_provider', lambda: LegacyProvider())
    monkeypatch.setattr(commands, '_core', lambda: pytest.fail('Must not enter action runtime'))
    result = commands.execute('ginger.teach.preview', request | options)
    assert result == dict(ok=True, command='ginger.teach.preview', **response)
    assert calls == [request]
    assert list(tmp_path.iterdir()) == []


@pytest.mark.parametrize('command', ['ginger.teach.preview', 'ginger.recognize.preview'])
@pytest.mark.parametrize('flag', [None, 1, 0, 'true', 'false', [], {}])
def test_invalid_payload_flag_rejected_before_provider_construction(command, flag, tmp_path, monkeypatch):
    from babyai.config import BabyAIConfig
    from babyai.desktop_commands import DesktopCommands
    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path, provider='echo'))
    monkeypatch.setattr(commands, '_provider', lambda: pytest.fail('Invalid mode must not create a provider'))
    with pytest.raises(ValueError):
        commands.execute(command, REQUEST | {'identity_first': flag})
    assert list(tmp_path.iterdir()) == []


def test_recognition_command_is_unchanged_with_chat_flag(tmp_path, monkeypatch):
    from babyai.config import BabyAIConfig
    from babyai.desktop_commands import DesktopCommands
    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path, provider='echo'))
    request = REQUEST | {'lesson': ''}
    results = []
    for options in [{}, {'identity_first': True}]:
        provider = ScriptedProvider(request)
        monkeypatch.setattr(commands, '_provider', lambda: provider)
        results.append(commands.execute('ginger.recognize.preview', request | options))
        assert provider.calls == ['identity-extract'] * 4 + ['identity-compare'] * 3 + ['recognition-attributes'] * 3
    assert results[0] == results[1]
    assert results[0]['candidate'] == REQUEST['candidates'][1]
    assert 'lesson_scope_evidence' not in results[0]

@pytest.mark.parametrize('bad_quote', ['', '   ', ['tester'], 'x' * 501])
def test_unusable_marking_quote_defers_entire_desktop_row(tmp_path, monkeypatch, bad_quote):
    from babyai.config import BabyAIConfig
    from babyai.desktop_commands import DesktopCommands
    from babyai.ginger_marking_evidence import InvalidMarkingQuote

    request = copy.deepcopy(REQUEST)
    tester = 'Mont Blanc EXPLORER edp 30ml tester'
    request['candidates'].append(tester)
    fields = dict(concentration=dict(value='edp', evidence='edp'),
                  tester=dict(value='tester', evidence=bad_quote))
    provider = ScriptedProvider(request, markings={tester: fields})
    with pytest.raises(InvalidMarkingQuote):
        consult(provider, request, identity_first=True)
    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path, provider="echo"), persistent=True)
    monkeypatch.setattr(commands, "_provider", lambda: provider)
    result = commands.execute("ginger.teach.preview", dict(request, identity_first=True))
    assert result["ok"] and result["candidate"] is None
    assert "цитату" in result["explanation"]
    assert set(result) == {"ok", "command", "understanding", "explanation", "candidate"}


def test_bad_marking_quote_does_not_hide_another_invalid_field(tmp_path, monkeypatch):
    from babyai.config import BabyAIConfig
    from babyai.desktop_commands import DesktopCommands

    fields = dict(concentration=dict(value="edp", evidence=""), tester=dict(value="unexpected", evidence=""))
    provider = ScriptedProvider(REQUEST, replies={"marking-extract": fields})
    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path, provider="echo"), persistent=True)
    monkeypatch.setattr(commands, "_provider", lambda: provider)
    with pytest.raises(ValueError, match="Некорректный признак"):
        commands.execute("ginger.teach.preview", dict(REQUEST, identity_first=True))
    with pytest.raises(ValueError, match="список кандидатов"):
        commands.execute("ginger.teach.preview", dict(REQUEST, identity_first=True, candidates=[]))
