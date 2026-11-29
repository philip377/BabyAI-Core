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


def test_case_whitespace_alignment_returns_exact_original_evidence_without_retry(endpoint):
    rule, run = endpoint
    lesson = 'Действующий урок:\nЖ/42\u00a0означает\n\tтестер. Другой текст.'
    raw = rule('ж/42', 'ж/42 означает тестер.')
    model = Script(dict(rules=[raw]))
    expected = rule('Ж/42', 'Ж/42\u00a0означает\n\tтестер.')
    assert run(model, lesson) == [expected]
    assert len(model.calls) == 1
    assert raw == rule('ж/42', 'ж/42 означает тестер.')  # Input is never mutated.
    assert expected['quote'] in lesson


def test_one_full_correction_keeps_conflicts_duplicates_and_order(endpoint):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер. Ж/42 означает обычный товар.'
    first = [rule(quote='Ж/42 means tester.'),
             rule(quote='Ж/42 означает обычный товар.', alternative=True), rule()]
    fixed = [rule(), first[1], rule()]
    model = Script(dict(rules=first), dict(rules=fixed))
    assert run(model, lesson) == fixed
    assert len(model.calls) == 2
    repair = json.loads(model.calls[1].split('\n')[-1])
    assert repair['lesson'] == lesson and repair['rules'] == first
    assert repair['failures'] == [dict(index=0, error='quote_absent_or_ambiguous')]


def test_unknown_rule_cannot_be_promoted_by_citation_correction(endpoint):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер. Статус X неясен.'
    first = [rule(quote='wrong copy'), rule('X', 'Статус X неясен.')]
    field = 'role' if 'role' in first[1] else 'value'
    first[1][field] = 'unknown'
    fixed = [rule(), first[1]]
    assert run(Script(dict(rules=first), dict(rules=fixed)), lesson) == fixed
    promoted = [rule(), dict(first[1], **{field: 'tester'})]
    with pytest.raises(LessonCitationError, match='Неподтверждённые правила не пропущены'):
        run(Script(dict(rules=first), dict(rules=promoted)), lesson)


@pytest.mark.parametrize('quote', ['Ж/42', '(Ж/42)', 'Ж/42 —', 'Ж/42 Ж/42'])
def test_repair_cannot_shrink_bad_explanation_to_a_bare_label(endpoint, quote):
    rule, run = endpoint
    lesson = quote + ' не означает тестер.'
    model = Script(dict(rules=[rule(quote='Ж/42 means tester')]), dict(rules=[rule(quote=quote)]))
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert len(model.calls) == 2
    assert caught.value.diagnostic['attempts'][-1]['failures'] == [
        dict(index=0, error='citation_has_no_explanation')]


def test_case_alignment_alone_cannot_ground_a_bare_label(endpoint):
    rule, run = endpoint
    raw = dict(rules=[rule('ж/42', 'ж/42')])
    with pytest.raises(LessonCitationError) as caught:
        run(Script(raw, raw), 'Ж/42 не означает тестер.')
    assert caught.value.diagnostic['attempts'][0]['failures'] == [
        dict(index=0, error='citation_has_no_explanation')]


@pytest.mark.parametrize('change', ['drop', 'empty', 'add', 'reorder', 'meaning', 'term'])
def test_correction_cannot_reduce_or_change_rule_meaning(endpoint, change):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер. Ж/42 означает обычный товар. X означает тестер.'
    first = [rule(quote='Ж/42 means tester.'), rule(quote='Ж/42 означает обычный товар.', alternative=True)]
    fixed = [rule(), first[1]]
    if change == 'drop':
        fixed = fixed[:1]
    elif change == 'empty':
        fixed = []
    elif change == 'add':
        fixed.append(rule())
    elif change == 'reorder':
        fixed.reverse()
    elif change == 'meaning':
        fixed[0] = rule(alternative=True)
    else:
        fixed[0] = rule('X', 'X означает тестер.')
    model = Script(dict(rules=first), dict(rules=fixed))
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert len(model.calls) == 2
    assert caught.value.diagnostic['can_match'] is False
    assert len(caught.value.diagnostic['attempts']) == 2


def test_already_grounded_quote_cannot_be_replaced_during_other_rule_repair(endpoint):
    rule, run = endpoint
    lesson = 'Ж/42 означает тестер. Ж/42 не означает тестер. X означает тестер.'
    first = [rule(), rule('X', 'X means tester.')]
    fixed = [rule(quote='Ж/42 не означает тестер.'), rule('X', 'X означает тестер.')]
    model = Script(dict(rules=first), dict(rules=fixed))
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert caught.value.diagnostic['attempts'][1]['failures'] == [dict(index=0, error='grounded_rule_changed')]


@pytest.mark.parametrize('term,quote,lesson', [
    ('A7', 'A7', 'XA7 означает тестер.'),
    ('A7', 'A7', 'A7X означает тестер.'),
    ('A7', 'A7', '_A7 означает тестер.'),
    ('/42', 'Ж/42 означает тестер.', 'Ж/42 означает тестер.'),
    ('Ж/4', 'Ж/42 означает тестер.', 'Ж/42 означает тестер.'),
    ('A-7', 'A–7 означает тестер.', 'A–7 означает тестер.'),
    ('М', 'M означает тестер.', 'M означает тестер.'),  # Cyrillic versus Latin.
    ('STRASSE', 'STRASSE означает тестер.', 'Straße означает тестер.'),
    ('Ж/42', 'Ж/42 означает тестер.', 'Ж/42 означает обычный товар.'),
    ('Ж/42', 'Ж/42 означает тестер. обычный товар.', 'Ж/42 означает тестер. X — обычный товар.'),
])
def test_forged_transliterated_clipped_or_joined_citations_never_pass(endpoint, term, quote, lesson):
    rule, run = endpoint
    raw = dict(rules=[rule(term, quote)])
    model = Script(raw, raw)
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert len(model.calls) == 2
    diagnostic = caught.value.diagnostic
    assert diagnostic['failure'] == 'citation_still_unconfirmed'
    assert diagnostic['lesson'] == lesson
    assert all(json.loads(attempt['response']) == raw for attempt in diagnostic['attempts'])
    assert all(attempt['response_truncated'] is False for attempt in diagnostic['attempts'])
    assert quote not in str(caught.value)


def test_ambiguous_case_whitespace_occurrences_require_literal_repair(endpoint):
    rule, run = endpoint
    lesson = 'X означает тестер. x  означает тестер.'
    original = dict(rules=[rule('x', 'x означает тестер.')])
    model = Script(original, original)
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert caught.value.diagnostic['attempts'][0]['failures'] == [dict(index=0, error='quote_absent_or_ambiguous')]
    literal = rule('X', 'X означает тестер.')
    assert run(Script(original, dict(rules=[literal])), lesson) == [literal]


def test_numeric_word_boundaries_cannot_be_relaxed_by_whitespace_alignment(endpoint):
    rule, run = endpoint
    raw = dict(rules=[rule('100', '100ml означает тестер.')])
    model = Script(raw, raw)
    with pytest.raises(LessonCitationError):
        run(model, '100ml означает тестер.')
    assert len(model.calls) == 2


@pytest.mark.parametrize('bad', ['[]', '{"rules":[] , "extra":1}', '{"rules":[],"rules":[]}',
                                 'not JSON', 'x' * 16001])
def test_invalid_schema_has_no_initial_retry_and_stops_a_correction(endpoint, bad):
    rule, run = endpoint
    initial = Script(bad)
    with pytest.raises(ValueError):
        run(initial, 'Ж/42 означает тестер.')
    assert len(initial.calls) == 1
    retry = Script(dict(rules=[rule(quote='copying failed')]), bad)
    with pytest.raises(LessonCitationError) as caught:
        run(retry, 'Ж/42 означает тестер.')
    assert len(retry.calls) == 2
    attempt = caught.value.diagnostic['attempts'][-1]
    assert len(attempt['response']) <= 16000
    assert attempt['response_truncated'] is (len(bad) > 16000)


def test_large_feedback_is_rejected_without_truncation_or_extra_generation(endpoint):
    rule, run = endpoint
    original = dict(rules=[rule(quote='not in lesson ' + 'x' * 400)] * 24)
    lesson = 'Ж/42 означает тестер.' + ' ' * 3900
    model = Script(original)
    with pytest.raises(LessonCitationError) as caught:
        run(model, lesson)
    assert len(model.calls) == 1
    assert caught.value.diagnostic['failure'] == 'correction_input_limit'
    assert json.loads(caught.value.diagnostic['attempts'][0]['response']) == original


def test_provider_timeout_during_correction_is_preserved_without_retry(endpoint):
    rule, run = endpoint
    timeout = TimeoutError('synthetic provider deadline')
    model = Script(dict(rules=[rule(quote='wrong copy')]), timeout)
    with pytest.raises(TimeoutError) as caught:
        run(model, 'Ж/42 означает тестер.')
    assert caught.value is timeout and len(model.calls) == 2
    assert timeout.diagnostic['failure'] == 'correction_provider_failed'
    assert timeout.diagnostic['lesson'] == 'Ж/42 означает тестер.'
    assert len(timeout.diagnostic['attempts']) == 1
    assert 'wrong copy' in timeout.diagnostic['attempts'][0]['response']


@pytest.mark.parametrize('reverse', [False, True])
def test_corrected_search_definitions_still_veto_conflicts_before_word_choice(reverse):
    lesson = 'Quiet — название аромата. Quiet — только упаковка.'
    rules = [dict(term='Quiet', role='name', quote='Quiet means fragrance name.'),
             dict(term='Quiet', role='packaging', quote='Quiet — только упаковка.')]
    corrected = [dict(rules[0], quote='Quiet — название аромата.'), rules[1]]
    if reverse:
        rules.reverse()
        corrected.reverse()
    model = Script(dict(rules=rules), dict(rules=corrected))
    result = consult_search_word(model, dict(request_id='cafe' * 8, supplier='Synthetic',
        source='Quiet 50ml EDP', lesson=lesson, candidate_count=90, history=[],
        words=[dict(word='Quiet', search='Quiet', checked=False)]))
    assert result['word'] is None and result['can_match'] is False
    assert 'несовместимые роли' in result['reason']
    assert result['search_evidence']['definitions'] == corrected
    assert result['search_evidence']['proposal'] is None and len(model.calls) == 2


def test_each_native_extraction_attempt_has_local_768_budget_and_never_loads_model(endpoint, tmp_path, monkeypatch):
    from babyai.resident_native_brain import ResidentNativeBrainProvider, ResidentNativeStreamResult

    rule, run = endpoint
    observed = []
    replies = iter([dict(rules=[rule(quote='wrong copy')]), dict(rules=[rule()])])

    def generate(self, prompt, callback, *, max_tokens=None):
        observed.append((json.loads(prompt.split('\n')[-1]), callback, max_tokens))
        return ResidentNativeStreamResult(text=json.dumps(next(replies), ensure_ascii=False),
            generated_tokens=50, output_bytes=150, stop_reason='eog')

    monkeypatch.setattr(ResidentNativeBrainProvider, 'generate_stream', generate)
    provider = ResidentNativeBrainProvider(model_path=tmp_path / 'missing-model', runtime_path=tmp_path / 'missing-runtime')
    assert run(provider, 'Ж/42 означает тестер.') == [rule()]
    assert [(call[1], call[2]) for call in observed] == [(None, 768), (None, 768)]
    assert observed[0][0] == dict(lesson='Ж/42 означает тестер.')
    assert set(observed[1][0]) == {'lesson', 'rules', 'failures'}
    assert provider.max_tokens == 128 and provider.n_ctx == 4096
    assert list(tmp_path.iterdir()) == []


def test_combined_russian_gender_concentration_and_optional_name_lessons():
    # Representative combined lesson structure, not a recording of model quality.
    lesson = ('Объяснение 1: L — женский аромат; U — унисекс; M — мужской аромат.\n'
              'Объяснение 2: тв означает edt, туалетную воду.\n'
              'Объяснение 3: POUR FEMME — указание женского пола; может отсутствовать в полном названии.')
    definitions = [dict(term=term, role='gender', quote=quote) for term, quote in [
        ('l', 'L — женский аромат'), ('u', 'U — унисекс'), ('m', 'M — мужской аромат'),
        ('pour femme', 'pour femme — указание женского пола; может отсутствовать в полном названии.')]]
    definitions.append(dict(term='ТВ', role='concentration', quote='ТВ ОЗНАЧАЕТ EDT, ТУАЛЕТНУЮ ВОДУ.'))
    search = Script(dict(rules=definitions))
    grounded = _lesson_definitions(search, lesson)
    assert [r['term'] for r in grounded] == ['L', 'U', 'M', 'POUR FEMME', 'тв']
    assert all(r['quote'] in lesson for r in grounded) and len(search.calls) == 1
    markings = Script(dict(rules=[dict(marking='ТВ', attribute='concentration', value='edt',
                                      quote='тв означает EDT, туалетную воду.')]))
    result = review_marking_lessons(markings, lesson)
    assert result == dict(rules=[dict(marking='тв', attribute='concentration', value='edt',
                                    quote='тв означает edt, туалетную воду.')], can_match=False)
    assert len(markings.calls) == 1
