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
    def __init__(self, request=None, *, attributes=None, identities=None, replies=None):
        self.request = copy.deepcopy(request or REQUEST)
        self.attributes = attributes or {}
        self.identities = identities or {}
        self.replies = replies or {}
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
            assert data['candidate'] == 'Mont Blanc EXPLORER edp 30ml'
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
                         tester=dict(value='regular', evidence=None))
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
    assert provider.calls == ['identity-extract'] * 4 + ['identity-compare'] * 3
    assert len(result['lesson_scope_evidence']['candidates']) == 3


def test_unknown_extraction_has_full_audit_without_comparison_or_pair_inference():
    provider = ScriptedProvider(replies={'identity-extract': dict(brand=None, fragrance=None)})
    result = consult(provider, REQUEST, identity_first=True)
    assert result['candidate'] is None
    assert provider.calls == ['identity-extract'] * 4
    assert all(row['identity'] == 'unknown' for row in result['lesson_scope_evidence']['candidates'])


def test_same_fragrance_tester_alternative_stays_manual_before_pair_review():
    request = copy.deepcopy(REQUEST)
    request['candidates'].append('Mont Blanc EXPLORER edp 30ml tester')
    provider = ScriptedProvider(request)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert sum(row['identity'] == 'match' for row in result['lesson_scope_evidence']['candidates']) == 2
    assert not any(stage.startswith('attribute:') for stage in provider.calls)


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


@pytest.mark.parametrize('marker', ['Travel Spray', 'TRAVEL\tSPRAY', 'vintage', 'винтаж'])
def test_explicit_packaging_withdraws_five_positive_model_checks(marker):
    request = REQUEST | {'source': REQUEST['source'] + ' ' + marker}
    provider = ScriptedProvider(request)
    result = consult(provider, request, identity_first=True)
    assert result['candidate'] is None
    assert result['lesson_evidence']['attributes']['variant'] == 'unknown'
    assert 'marking-lessons' not in provider.calls


@pytest.mark.parametrize('marker', ['Travel Spray', 'vintage', 'винтаж'])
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


@pytest.mark.parametrize('source,status', [('Mont Blanc Explorer 50ml EDP', 'conflict'),
                                         ('Mont Blanc Explorer EDP', 'unknown')])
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
