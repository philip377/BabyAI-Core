"""Scripted responses exercise both production extractors; no model-quality claim."""
import json

import pytest

from babyai.ginger_lesson_citations import LessonCitationError
from babyai.ginger_marking_lessons import review_marking_lessons
from babyai.ginger_search_teacher import _lesson_definitions, consult_search_word


class Script:
    def __init__(self, *responses):
        self.responses = iter(responses)
        self.calls = []

    def generate(self, prompt):
        self.calls.append(prompt)
        response = next(self.responses)  # Any extra retry fails the test.
        if isinstance(response, Exception):
            raise response
        return json.dumps(response, ensure_ascii=False) if isinstance(response, dict) else response


def repairs(*items):
    return dict(repairs=[dict(index=index, quote_id=quote_id) for index, quote_id in items])


def payload(model):
    return json.loads(model.calls[1].split('\n')[-1])


@pytest.fixture(params=['search', 'marking'])
def endpoint(request):
    kind = request.param

    def rule(term='Ж/42', quote='Ж/42 означает тестер.', *, alternative=False):
        return (dict(term=term, role='name' if alternative else 'tester', quote=quote)
                if kind == 'search' else
                dict(marking=term, attribute='tester', value='regular' if alternative else 'tester', quote=quote))

    def run(model, lesson):
        if kind == 'search':
            return _lesson_definitions(model, lesson)
        result = review_marking_lessons(model, lesson)
        assert result['can_match'] is False
        return result['rules']

    return rule, run


def test_case_whitespace_alignment_returns_original_evidence_without_retry(endpoint):
    rule, run = endpoint
    lesson = 'Действующий урок:\nЖ/42\u00a0означает\n\tтестер. Другой текст.'
    original = rule('ж/42', 'ж/42 означает тестер.')
    model = Script(dict(rules=[original]))
    expected = rule('Ж/42', 'Ж/42\u00a0означает\n\tтестер.')
    assert run(model, lesson) == [expected]
    assert len(model.calls) == 1 and expected['quote'] in lesson
    assert original == rule('ж/42', 'ж/42 означает тестер.')


def test_single_quote_requires_model_choice_and_preserves_complete_context(endpoint):
    rule, run = endpoint
    lesson = 'Ж/42\n\nне означает тестер.\nЭто важно.'
    first = rule(quote='Ж/42 means tester.')
    model = Script(dict(rules=[first]), repairs((0, 'q0')))
    assert run(model, lesson) == [dict(first, quote=lesson)]  # Provenance, NOT repaired semantics.
    assert len(model.calls) == 2
    data = payload(model)
    term_field = 'term' if 'term' in first else 'marking'
    assert data['lesson'] == lesson
    assert data['rules'] == [dict(index=0, **{term_field: 'Ж/42'}, quote_ids=['q0'])]
    assert data['quotes'] == [dict(quote_id='q0', start=0, end=len(lesson), text=lesson)]
    assert data['failures'] == [dict(index=0, error='quote_absent_or_ambiguous')]
    assert first['quote'] not in model.calls[1]
    refused = TimeoutError('no selection')
    with pytest.raises(TimeoutError) as caught:
        run(Script(dict(rules=[first]), refused), lesson)
    assert caught.value is refused  # A sole option is not accepted automatically.


def test_selection_keeps_conflicts_duplicates_order_and_grounded_rules(endpoint):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер. Ж/42 означает обычный товар.'
    first = [rule(quote='translated quote'), rule(quote='Ж/42 означает обычный товар.', alternative=True), rule()]
    model = Script(dict(rules=first), repairs((0, 'q0')))
    assert run(model, lesson) == [dict(first[0], quote=lesson), first[1], first[2]]
    assert [r['index'] for r in payload(model)['rules']] == [0]
    assert first[0]['quote'] == 'translated quote'


def test_unknown_rule_cannot_be_promoted_by_citation_selection(endpoint):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер. Статус X неясен.'
    first = [rule(quote='wrong copy'), rule('X', 'Unknown X status.')]
    field = 'role' if 'role' in first[1] else 'value'
    first[1][field] = 'unknown'
    model = Script(dict(rules=first), repairs((1, 'q0'), (0, 'q0')))
    assert run(model, lesson) == [dict(row, quote=lesson) for row in first]
    assert [r['index'] for r in payload(model)['rules']] == [0, 1]


@pytest.mark.parametrize('extra', ['quote', 'text', 'term', 'marking', 'role', 'attribute', 'value', 'action'])
def test_correction_cannot_return_text_or_change_semantics(endpoint, extra):
    rule, run = endpoint
    correction = repairs((0, 'q0'))
    correction['repairs'][0][extra] = 'invented'
    model = Script(dict(rules=[rule(quote='wrong copy')]), correction)
    with pytest.raises(LessonCitationError) as caught:
        run(model, 'Ж/42 означает тестер.')
    assert caught.value.diagnostic['failure'] == 'invalid_correction_schema'
    assert caught.value.diagnostic['can_match'] is False and len(model.calls) == 2


def test_grounded_rule_index_is_not_editable(endpoint):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер. X означает обычный товар.'
    first = [rule(), rule('X', 'wrong copy', alternative=True)]
    with pytest.raises(LessonCitationError):
        run(Script(dict(rules=first), repairs((0, 'q0'), (1, 'q0'))), lesson)
    assert run(Script(dict(rules=first), repairs((1, 'q0'))), lesson) == [first[0], dict(first[1], quote=lesson)]


@pytest.mark.parametrize('newline', ['\n', '\r', '\r\n'])
@pytest.mark.parametrize('blank', ['', ' \t'])
def test_long_lessons_offer_full_paragraphs_with_exact_offsets_only(endpoint, newline, blank):
    rule, run = endpoint
    first = 'Ж/42' + newline + 'не означает тестер. Продолжение.'
    second = 'X означает обычный товар.'
    sep = newline + blank + newline
    lesson = first + sep + second + sep + 'Контекст: ' + 'я' * 1000
    original = [rule(quote='wrong first'), rule('X', 'wrong second', alternative=True)]
    model = Script(dict(rules=original), repairs((1, 'q1'), (0, 'q0')))
    assert run(model, lesson) == [dict(original[0], quote=first), dict(original[1], quote=second)]
    data = payload(model)
    assert [(r['index'], r['quote_ids']) for r in data['rules']] == [(0, ['q0']), (1, ['q1'])]
    assert data['quotes'] == [
        dict(quote_id='q0', start=0, end=len(first), text=first),
        dict(quote_id='q1', start=len(first + sep), end=len(first + sep + second), text=second)]
    for quote in data['quotes']:
        assert lesson[quote['start']:quote['end']] == quote['text']


@pytest.mark.parametrize('wrong', ['q1', 'q2', 'q999', '0', '', ' q0', None, False, 0, [], {}])
def test_quote_id_belongs_to_this_rule_not_another_term(endpoint, wrong):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер.\n\nX означает обычный товар.\n\n' + 'я' * 1001
    first = [rule(quote='bad'), rule('X', 'bad', alternative=True)]
    model = Script(dict(rules=first), repairs((0, wrong), (1, 'q1')))
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert caught.value.diagnostic['failure'] == 'invalid_correction_schema'
    assert caught.value.diagnostic['correction'] == payload(model) and len(model.calls) == 2


@pytest.mark.parametrize('lesson', ['Ж/42', '(Ж/42)', 'Ж/42 —', 'Ж/42 Ж/42', 'Ж/42\n\n' + 'я' * 1001])
def test_bare_label_has_no_eligible_quote_or_correction_call(endpoint, lesson):
    rule, run = endpoint
    model = Script(dict(rules=[rule(quote='not in lesson')]))
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert caught.value.diagnostic['failure'] == 'correction_quote_unavailable'
    assert caught.value.diagnostic['attempts'][0]['failures'][-1] == dict(index=0, error='no_complete_quote')
    assert len(model.calls) == 1


@pytest.mark.parametrize('term,lesson', [
    ('A7', 'XA7 означает тестер.'), ('A7', 'A7X означает тестер.'), ('A7', '_A7 означает тестер.'),
    ('/42', 'Ж/42 означает тестер.'), ('Ж/4', 'Ж/42 означает тестер.'),
    ('A-7', 'A–7 означает тестер.'), ('М', 'M означает тестер.'),
    ('STRASSE', 'Straße означает тестер.'), ('100', '100ml означает тестер.'),
    ('missing', 'Ж/42 означает тестер.'),
])
def test_missing_partial_transliterated_codes_have_no_choices(endpoint, term, lesson):
    rule, run = endpoint
    original = dict(rules=[rule(term, 'unconfirmed copy')])
    model = Script(original)
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert len(model.calls) == 1
    diagnostic = caught.value.diagnostic
    assert diagnostic['failure'] == 'correction_quote_unavailable'
    assert json.loads(diagnostic['attempts'][0]['response']) == original
    assert 'unconfirmed copy' not in str(caught.value)


def test_no_rule_is_dropped_when_only_one_failed_rule_has_choices(endpoint):
    rule, run = endpoint
    model = Script(dict(rules=[rule(quote='bad'), rule('missing', 'bad')]))
    with pytest.raises(LessonCitationError) as caught:
        run(model, 'Ж/42 означает тестер.')
    assert len(model.calls) == 1
    assert caught.value.diagnostic['attempts'][0]['failures'][-1] == dict(index=1, error='no_complete_quote')


def test_case_space_alignment_does_not_choose_between_definitions(endpoint):
    rule, run = endpoint
    lesson = 'X означает тестер. x  означает обычный товар.'
    first = rule('x', 'x означает tester.')
    assert run(Script(dict(rules=[first]), repairs((0, 'q0'))), lesson) == [dict(first, quote=lesson)]
    # Complete original text preserves both statements, without correcting semantics.
    assert run(Script(dict(rules=[rule('ж/42', 'wrong')]), repairs((0, 'q0'))), 'Ж/42 означает тестер.') == [rule()]
    lesson = 'POUR\u00a0\nFEMME означает женский аромат.'
    first = rule('pour femme', 'wrong')
    result = run(Script(dict(rules=[first]), repairs((0, 'q0'))), lesson)
    field = 'term' if 'term' in first else 'marking'
    assert result == [dict(first, **{field: 'POUR\u00a0\nFEMME'}, quote=lesson)]


@pytest.mark.parametrize('long_lesson', [False, True])
def test_id_choice_keeps_complete_span_when_term_needs_case_alignment(endpoint, long_lesson):
    rule, run = endpoint
    paragraph = '  Ж/42 означает\nтестер.  '
    lesson = paragraph + ('\n\n' + 'я' * 1001 if long_lesson else '')
    model = Script(dict(rules=[rule('ж/42', 'wrong')]), repairs((0, 'q0')))
    assert run(model, lesson) == [rule(quote=paragraph)]
    chosen = payload(model)['quotes'][0]
    assert chosen['text'] == paragraph == lesson[chosen['start']:chosen['end']]


@pytest.mark.parametrize('newline', ['\n', '\r', '\r\n'])
def test_overlong_paragraph_is_not_truncated_or_split_at_single_linebreak(endpoint, newline):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер.' + newline + 'Но это неверно: ' + 'я' * 1001
    model = Script(dict(rules=[rule(quote='translated')]))
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert caught.value.diagnostic['failure'] == 'correction_quote_unavailable' and len(model.calls) == 1


def test_quote_length_boundary_and_initial_bare_literal_compatibility(endpoint):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер.' + 'я' * (1000 - len('Ж/42 означает тестер.'))
    assert run(Script(dict(rules=[rule(quote='wrong')]), repairs((0, 'q0'))), lesson) == [rule(quote=lesson)]
    with pytest.raises(LessonCitationError):
        run(Script(dict(rules=[rule(quote='wrong')])), lesson + 'я')
    # Already literal initial rules are not silently reinterpreted by this change.
    model = Script(dict(rules=[rule(quote='Ж/42')]))
    assert run(model, 'Ж/42 означает тестер.') == [rule(quote='Ж/42')] and len(model.calls) == 1


@pytest.mark.parametrize('bad', ['[]', '{"rules":[],"extra":1}', '{"rules":[],"rules":[]}', 'not JSON', 'x' * 16001])
def test_invalid_initial_schema_is_not_repaired_and_bad_correction_stops(endpoint, bad):
    rule, run = endpoint
    initial = Script(bad)
    with pytest.raises(ValueError):
        run(initial, 'Ж/42 означает тестер.')
    assert len(initial.calls) == 1
    model = Script(dict(rules=[rule(quote='wrong')]), bad)
    with pytest.raises(LessonCitationError) as caught:
        run(model, 'Ж/42 означает тестер.')
    attempt = caught.value.diagnostic['attempts'][-1]
    assert len(model.calls) == 2 and len(attempt['response']) <= 16000
    assert attempt['response_truncated'] is (len(bad) > 16000)


@pytest.mark.parametrize('bad', [
    None, [], {}, {'repairs': None}, {'repairs': {}}, {'repairs': []},
    {'repairs': [], 'lesson': 'echo'}, {'repairs': [None]}, {'repairs': [[]]},
    {'repairs': [{'index': 0}]}, {'repairs': [{'quote_id': 'q0'}]},
    {'repairs': [{'index': 0, 'quote': 'Ж/42 означает тестер.'}]},
    {'repairs': [{'index': 0, 'quote_id': 'q0'}] * 2},
    {'repairs': [{'index': 0, 'quote_id': 'q0'}] * 25},
    '{"repairs":[],"repairs":[]}',
    '{"repairs":[{"index":0,"index":0,"quote_id":"q0"}]}',
    '{"repairs":[{"index":0,"quote_id":"q0","quote_id":"q0"}]}',
    '{"repairs":[{"index":NaN,"quote_id":"q0"}]}',
    '{"repairs":[{"index":Infinity,"quote_id":"q0"}]}',
    '{"repairs":[{"index":1e400,"quote_id":"q0"}]}',
    '[' * 2000 + ']' * 2000, b'{"repairs":[]}', 42,
])
def test_id_response_is_exact_strict_json_without_duplicate_keys(endpoint, bad):
    rule, run = endpoint
    model = Script(dict(rules=[rule(quote='wrong')]), bad)
    with pytest.raises(LessonCitationError) as caught:
        run(model, 'Ж/42 означает тестер.')
    assert caught.value.diagnostic['failure'] == 'invalid_correction_schema' and len(model.calls) == 2


@pytest.mark.parametrize('index', [True, False, 0.0, '0', None, -1, 1, 24, 10**100])
def test_index_must_be_exact_failed_integer(endpoint, index):
    rule, run = endpoint
    model = Script(dict(rules=[rule(quote='wrong')]), repairs((index, 'q0')))
    with pytest.raises(LessonCitationError):
        run(model, 'Ж/42 означает тестер.')
    assert len(model.calls) == 2


def test_missing_duplicate_swapped_indexes_cannot_select_foreign_quotes(endpoint):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер.\n\nX означает обычный товар.\n\n' + 'я' * 1001
    first = [rule(quote='bad'), rule('X', 'bad', alternative=True)]
    for correction in (repairs((0, 'q0')), repairs((1, 'q1')), repairs((0, 'q0'), (0, 'q0')),
                       repairs((0, 'q1'), (1, 'q0'))):
        with pytest.raises(LessonCitationError):
            run(Script(dict(rules=first), correction), lesson)
    assert run(Script(dict(rules=first), repairs((1, 'q1'), (0, 'q0'))), lesson) == [
        rule(), rule('X', 'X означает обычный товар.', alternative=True)]


def test_maximum_rule_count_and_raw_response_size_are_inclusive(endpoint):
    rule, run = endpoint
    first = [rule(quote='wrong')] * 24
    model = Script(dict(rules=first), repairs(*[(index, 'q0') for index in range(24)]))
    assert run(model, 'Ж/42 означает тестер.') == [rule()] * 24
    raw = json.dumps(repairs((0, 'q0'))).ljust(16000)
    assert run(Script(dict(rules=[rule(quote='wrong')]), raw), 'Ж/42 означает тестер.') == [rule()]
    with pytest.raises(LessonCitationError) as caught:
        run(Script(dict(rules=[rule(quote='wrong')]), raw + ' '), 'Ж/42 означает тестер.')
    assert caught.value.diagnostic['attempts'][1]['response_truncated'] is True


def test_actual_edt_miscopy_and_bare_tv_cannot_be_correction_text():
    lesson = ('у этого поставщика метки (L) (U) (M) - означают пол, где (L) - жен, '
              '(U) - унисекс, (M) - муж\r\rа edt это значит "туалетная вода" в нашем случае "тв"')
    gender_quote = 'у этого поставщика метки (L) (U) (M) - означают пол, где (L) - жен'
    copied = 'едт это значит "туалетная вода" в нашем случае "тв"'
    first = [dict(term=term, role='gender', quote=gender_quote) for term in ('(L)', '(U)', '(M)')]
    first += [dict(term=term, role='volume', quote=copied) for term in ('edt', 'тв')]
    model = Script(dict(rules=first), repairs((4, 'q0'), (3, 'q0')))
    grounded = _lesson_definitions(model, lesson)
    assert grounded[:3] == first[:3]
    assert grounded[3:] == [dict(row, quote=lesson) for row in first[3:]]
    assert all(row['role'] == 'volume' for row in grounded[3:])  # Copying is NOT semantic proof.
    assert payload(model)['rules'] == [dict(index=3, term='edt', quote_ids=['q0']), dict(index=4, term='тв', quote_ids=['q0'])]
    assert copied not in model.calls[1]
    assert payload(model)['quotes'] == [dict(quote_id='q0', start=0, end=len(lesson), text=lesson)]
    for bad in (dict(repairs=[dict(index=3, quote=copied), dict(index=4, quote='тв')]),
                repairs((3, 'q0'), (4, 'тв'))):
        with pytest.raises(LessonCitationError):
            _lesson_definitions(Script(dict(rules=first), bad), lesson)


def test_input_echo_fails_once_preserving_answers_and_available_choices(endpoint):
    rule, run = endpoint
    first = dict(rules=[rule(quote='original wrong copy')])

    class Echo(Script):
        def generate(self, prompt):
            if self.calls:
                self.calls.append(prompt)
                return prompt.split('\n')[-1]
            return super().generate(prompt)

    model = Echo(first)
    with pytest.raises(LessonCitationError) as caught:
        run(model, 'Ж/42 означает тестер.')
    diagnostic = caught.value.diagnostic
    assert diagnostic['failure'] == 'invalid_correction_schema' and len(model.calls) == 2
    assert json.loads(diagnostic['attempts'][0]['response']) == first
    assert json.loads(diagnostic['attempts'][1]['response']) == payload(model) == diagnostic['correction']
    assert diagnostic['can_match'] is False


def test_large_feedback_is_rejected_without_truncation_or_extra_generation(endpoint):
    rule, run = endpoint
    original = dict(rules=[rule('X' * 200, quote='not in lesson')] * 24)
    lesson = '\t' * 3500 + '\n\n' + 'X' * 200 + ' означает тестер.'
    model = Script(original)
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert len(model.calls) == 1 and caught.value.diagnostic['failure'] == 'correction_input_limit'
    assert json.loads(caught.value.diagnostic['attempts'][0]['response']) == original


def test_provider_timeout_during_selection_is_preserved_without_retry(endpoint):
    rule, run = endpoint
    timeout = TimeoutError('synthetic provider deadline')
    model = Script(dict(rules=[rule(quote='wrong')]), timeout)
    with pytest.raises(TimeoutError) as caught:
        run(model, 'Ж/42 означает тестер.')
    assert caught.value is timeout and len(model.calls) == 2
    assert timeout.diagnostic['failure'] == 'correction_provider_failed'
    assert timeout.diagnostic['correction'] == payload(model)


@pytest.mark.parametrize('reverse', [False, True])
def test_id_selection_preserves_conflicting_roles_and_stops_before_word_choice(reverse):
    lesson = 'Quiet — название аромата. Quiet — служебная метка.'
    rules = [dict(term='Quiet', role='name', quote='wrong copy'),
             dict(term='Quiet', role='service', quote='Quiet — служебная метка.')]
    if reverse:
        rules.reverse()
    model = Script(dict(rules=rules), repairs((1 if reverse else 0, 'q0')))
    result = consult_search_word(model, dict(request_id='c' * 32, supplier='Демопоставщик',
        source='Quiet 100ml EDP', lesson=lesson, candidate_count=30,
        words=[dict(word='Quiet', search='Quiet', checked=False)], history=[]))
    assert result['word'] is None and result['can_match'] is False
    assert result['search_evidence']['proposal'] is None and len(model.calls) == 2
    assert [r['role'] for r in result['search_evidence']['definitions']] == [r['role'] for r in rules]


def test_each_native_attempt_keeps_768_budget_without_loading_model(endpoint, tmp_path, monkeypatch):
    from babyai.resident_native_brain import ResidentNativeBrainProvider, ResidentNativeStreamResult

    rule, run = endpoint
    observed = []
    replies = iter([dict(rules=[rule(quote='wrong')]), repairs((0, 'q0'))])

    def generate(self, prompt, callback, *, max_tokens=None):
        observed.append((json.loads(prompt.split('\n')[-1]), callback, max_tokens))
        return ResidentNativeStreamResult(text=json.dumps(next(replies), ensure_ascii=False),
            generated_tokens=50, output_bytes=150, stop_reason='eog')

    monkeypatch.setattr(ResidentNativeBrainProvider, 'generate_stream', generate)
    provider = ResidentNativeBrainProvider(model_path=tmp_path / 'missing-model', runtime_path=tmp_path / 'missing-runtime')
    assert run(provider, 'Ж/42 означает тестер.') == [rule()]
    assert [(call[1], call[2]) for call in observed] == [(None, 768), (None, 768)]
    assert observed[0][0] == dict(lesson='Ж/42 означает тестер.')
    assert set(observed[1][0]) == {'lesson', 'quotes', 'rules', 'failures'}
    assert provider.max_tokens == 128 and provider.n_ctx == 4096 and list(tmp_path.iterdir()) == []


def test_combined_gender_concentration_optional_name_uses_unchanged_rules():
    lesson = ('L — женский аромат; U — унисекс; M — мужской аромат.\n\n'
              'тв означает edt, туалетную воду.\n\n'
              'POUR FEMME — указание женского пола; может отсутствовать в полном названии.')
    original = [dict(term=word, role=role, quote='wrong quote') for word, role in [
        ('L', 'gender'), ('U', 'gender'), ('M', 'gender'), ('тв', 'concentration'),
        ('edt', 'concentration'), ('POUR FEMME', 'gender')]]
    model = Script(dict(rules=original), repairs(*[(index, 'q0') for index in range(6)]))
    assert _lesson_definitions(model, lesson) == [dict(row, quote=lesson) for row in original]
    assert len(model.calls) == 2
    first = [dict(marking='тв', attribute='concentration', value='edt', quote='wrong')]
    marking = Script(dict(rules=first), repairs((0, 'q0')))
    result = review_marking_lessons(marking, lesson)
    assert result['rules'] == [dict(first[0], quote=lesson)] and result['can_match'] is False
