"""Numbered-name admission with scripted Qwen-shaped replies, not model quality."""
from copy import deepcopy
import json

import pytest

from babyai.ginger_search_attributes import literal_attribute, numbered_name_spans
from babyai.ginger_search_teacher import consult_search_word


REQUEST_ID = '9240a46b2f3f449ea2af1072810f2da6'
LESSON = (
    '1. у этого поставщика метки (L) (U) (M) - означают пол, где (L) - жен, (U) - унисекс, (M) - муж\r\r'
    'а edt это значит "туалетная вода" в нашем случае "тв"\r'
    'P.S если парфюм унисекс у нас это в кандидатах указано не будет.\n\n'
    '2. тут момент такой: Поставщик указывает метку (L) но у нас наоборот, пол в кандидатах не указан, '
    'поэтому звездочку не надо ставить.\r\rвторой момент: мы пишем так как указано на упаковке\\флаконе, '
    'а поставщик сократил и не стал расписывать, указал только номер')


class Script:
    def __init__(self, *replies):
        self.replies, self.calls = iter(replies), []

    def generate(self, prompt):
        self.calls.append(json.loads(prompt.split('\n', 1)[1]))
        reply = next(self.replies)  # No retry or hidden selection is permitted.
        return reply if isinstance(reply, str) else json.dumps(reply, ensure_ascii=False)


def choice(word='5', role='name'):
    return dict(request_id=REQUEST_ID, word=word, role=role,
                reason='Число обозначает версию по оценке модели; сопоставлять уже можно.')


def request(source, *words, lesson=''):
    return dict(request_id=REQUEST_ID, supplier='Synthetic supplier', source=source,
                lesson=lesson, words=[dict(word=w, search=w, checked=False) for w in words],
                candidate_count=16, history=[])


def rosendo():
    # Captured request shape/source/state, 2026-11-29 session 20261129-134253,
    # child 0ef475c5... after L removal. Replies below are synthetic, not Qwen runs.
    rows = [
        ('Rosendo', 'Поиск: "Rosendo"', True),
        ('Mateu', 'Поиск: "Mateu"', True),
        ('#', 'Поиск: "#", "N", "Nina", "NO", "№", "без"', None),
        ('5', 'Поиск: "5", "FIFTH", "First", "FIVE", "V", "V\'E"', None),
        ('(', 'Поиск: "("', None),
        ('L', 'Поиск: "fem", "feme", "femme", "her", "L", "lady", "LAUREN", "Leau", "ledy", "W", "wom', None),
        (')', 'Поиск: ")"', None),
        ('100', 'Поиск: "100", "100,"', True),
        ('ml', 'Поиск: "g", "ml", "мл"', None),
        ('EDP', 'Поиск: "edp", "edpar", "edр", "парфюм", "парфюмерная", "парфюмерной", "парфюмированная', True),
        ('TECTEP', 'Поиск: "edpTESTER", "mTESTER", "te", "TEC", "TECTEP", "TECTER", "terster", "TES", "Tes', True),
    ]
    return dict(request_id=REQUEST_ID, supplier='Демопоставщик', source='Rosendo Mateu # 5 (L) 100ml EDP TECTEP',
                lesson=LESSON, words=[dict(word=w, search=s, checked=c) for w, s, c in rows],
                candidate_count=16, history=[dict(word='L', before_count=0, after_count=16, enabled=False)])


def real_rules():
    quote = 'у этого поставщика метки (L) (U) (M) - означают пол, где (L) - жен, (U) - унисекс, (M) - муж'
    return [dict(term=term, role='gender', quote=quote) for term in ['(L)', '(U)', '(M)']] + [
        dict(term=term, role='concentration', quote='а edt это значит "туалетная вода" в нашем случае "тв"')
        for term in ['edt', 'тв']]


@pytest.mark.parametrize('role', ['name', 'variant'])
def test_actual_rosendo_after_gender_removal_reaches_qwen_with_number_only(role):
    payload, rules = rosendo(), real_rules()
    original = deepcopy(payload)
    proposed = choice(role=role)
    model = Script(dict(rules=rules), proposed)
    result = consult_search_word(model, payload)
    assert payload == original and len(model.calls) == 2
    assert model.calls[0] == dict(lesson=LESSON)
    assert model.calls[1]['eligible_words'] == ['5']
    assert model.calls[1]['numbered_name_words'] == ['5']
    assert model.calls[1]['words'] == payload['words'] and model.calls[1]['history'] == payload['history']
    assert 'attribute_roles' not in model.calls[1]
    assert result['word'] == '5' and result['can_match'] is False
    assert result['search_evidence'] == dict(version=2, definitions=rules, proposal=proposed,
        source_evidence=dict(origin='observed_source', derived_by='host', quote='5'), blocked_reason=None)
    assert 'сопоставлять уже можно' not in result['reason']  # Raw model authority claim stays audit data.


def test_single_numeric_option_still_requires_model_and_null_is_not_replaced():
    payload = rosendo()
    model = Script(dict(rules=real_rules()), choice(None, 'unknown'))
    result = consult_search_word(model, payload)
    assert len(model.calls) == 2 and model.calls[1]['eligible_words'] == ['5']
    assert result['word'] is None and result['search_evidence']['source_evidence'] is None
    assert result['search_evidence']['proposal']['word'] is None


@pytest.mark.parametrize('source,word', [
    ('Oria #5 100ml EDP', '5'), ('Oria # 5 (L) 100ml EDP', '5'),
    ('Oria #\u00a012 100 ml', '12'), ('Oria (#27) EDP 100ml', '27'),
    ('Oria #18 100ml', '18'), ('Ex #7 100ml', '7'),
])
def test_numbered_admission_is_generic_literal_and_not_a_global_numeric_exception(source, word):
    model = Script(choice(word))
    result = consult_search_word(model, request(source, word))
    assert literal_attribute(word) is True
    assert result['word'] == word and result['can_match'] is False and len(model.calls) == 1
    assert model.calls[0]['numbered_name_words'] == [word]
    spans = numbered_name_spans(word, source)
    assert len(spans) == 1 and source[slice(*spans[0])] == word


def test_split_compact_designation_offers_digits_with_exact_source_citation():
    payload = request('Oria N26 (L) 80ml edt ТЕСТЕР', 'Oria', 'N', '26', '(', 'L', ')',
                      '80', 'ml', 'edt', 'ТЕСТЕР')
    for row in payload['words']:
        row['checked'] = True if row['word'] in {'Oria', '80', 'edt'} else None
    model = Script(choice('26'))
    result = consult_search_word(model, payload)
    assert model.calls[0]['eligible_words'] == model.calls[0]['numbered_name_words'] == ['26']
    assert result['word'] == result['search_evidence']['source_evidence']['quote'] == '26'
    assert not result['can_match']


@pytest.mark.parametrize('term', ['26', 'N26', 'N'])
def test_cited_nonidentity_role_blocks_number_inside_compact_designation(term):
    quote = f'{term} — складской код.'
    model = Script(dict(rules=[dict(term=term, role='service', quote=quote)]))
    result = consult_search_word(model, request('Oria N26 edt 80ml', '26', lesson=quote))
    assert result['word'] is None and len(model.calls) == 1


def test_compact_designation_does_not_override_model_abstention_or_tester_status():
    payload = request('Oria N26 ТЕСТЕР 80ml', '26', 'ТЕСТЕР')
    for reply in [choice(None, 'unknown'), choice('ТЕСТЕР', 'name')]:
        model = Script(reply)
        assert consult_search_word(model, payload)['word'] is None
        assert model.calls[0]['eligible_words'] == ['26']


def test_model_cannot_reclassify_digits_in_compact_sku_even_if_another_word_is_available():
    model = Script(choice('26'))
    result = consult_search_word(model, request('Oria Bloom SKU N26 80ml', 'Bloom', '26'))
    assert model.calls[0]['eligible_words'] == ['Bloom']
    assert result['word'] is None and result['search_evidence']['source_evidence']['quote'] == '26'


@pytest.mark.parametrize('label,word', [
    ('SKU N37', 'N37'), ('SKU N37', '37'), ('артикул #37', '#37'),
    ('batch #37', '37'), ('batch #37', '#37'), ('партия # 37', '37'),
    ('ref. #37', '#37'), ('год #2024', '2024'), ('year N2024', 'N2024'),
    ('N2024', 'N2024'), ('N037', 'N037'), ('N37 37ml', 'N37'),
    ('N37 N41', 'N37'), ('#37-41', '#37'), ('#37.5', '#37'),
])
def test_metadata_and_ambiguous_numbers_cannot_bypass_veto_as_one_visible_word(label, word):
    source = f'Oria Bloom {label} 80ml edt'
    assert consult_search_word(Script(), request(source, word))['word'] is None
    for role in ('name', 'variant', 'brand'):
        model = Script(choice(word, role))  # Deliberately ignore the allowed list.
        result = consult_search_word(model, request(source, 'Bloom', word))
        assert model.calls[0]['eligible_words'] == ['Bloom']
        assert result['word'] is None and result['can_match'] is False
        assert result['search_evidence']['blocked_reason']


@pytest.mark.parametrize('label,word', [('N37', 'N37'), ('n37', 'N37'), ('#37', '#37'), ('# 37', '# 37')])
def test_whole_numbered_word_uses_exact_visible_token_and_cites_the_source(label, word):
    payload = request(f'Oria {label} 80ml edt', word)
    for role in ('name', 'variant', 'brand'):
        model = Script(choice(word, role))
        result = consult_search_word(model, payload)
        assert model.calls[0]['numbered_name_words'] == [word]
        assert result['word'] == (None if role == 'brand' else word)
        assert result['search_evidence']['source_evidence']['quote'] == label
        assert result['can_match'] is False


@pytest.mark.parametrize('term', ['N', '37', 'N37'])
def test_whole_numbered_word_respects_supplier_code_lessons(term):
    quote = f'{term} — складской код.'
    model = Script(dict(rules=[dict(term=term, role='service', quote=quote)]))
    result = consult_search_word(model, request('Oria N37 80ml edt', 'N37', lesson=quote))
    assert result['word'] is None and len(model.calls) == 1


@pytest.mark.parametrize('source,word', [
    ('Oria 5 100ml', '5'), ('Oria No.5 100ml', '5'), ('Oria №5 100ml', '5'),
    ('Oria #05 100ml', '05'), ('Oria #0 100ml', '0'), ('Oria #５ 100ml', '５'),
    ('Oria #-5 100ml', '5'), ('Oria #5.5 100ml', '5'), ('Oria #5,5 100ml', '5'),
    ('Oria #5.0 100ml', '5'), ('Oria #5a 100ml', '5'), ('Oria A#5 100ml', '5'),
    ('Oria ##5 100ml', '5'), ('Oria #\n5 100ml', '5'), ('Oria #5_ 100ml', '5'),
    ('Oria #5 oz', '5'), ('Oria #5 g', '5'), ('Oria #5 (ml)', '5'),
    ('Oria #5/6 100ml', '5'), ('Oria #5-6 100ml', '5'), ('Oria #5 + 6 100ml', '5'),
    ('Oria #5 x 2 100ml', '5'), ('Oria #5*2 100ml', '5'), ('Oria 2 x #5 100ml', '5'),
    ('Oria set #5 100ml', '5'), ('Oria набор #5 100ml', '5'), ('Oria #5 2 шт.', '5'),
    ('Oria #5 6 100ml', '5'), ('Oria 2 #5 100ml', '5'),
    ('Oria #5 #6 100ml', '5'), ('Oria #5 #06 100ml', '5'), ('Oria #5 #6a 100ml', '5'),
    ('Oria #5 #5 100ml', '5'), ('Oria #5 5ml', '5'), ('Oria #5 50ml', '5'),
    ('Oria #5 code5 100ml', '5'), ('Oria SKU #5 100ml', '5'), ('Oria sku:#5 100ml', '5'),
    ('Oria арт. #5 100ml', '5'), ('Oria артикул #5 100ml', '5'), ('Oria код #5 100ml', '5'),
    ('Oria code #5 100ml', '5'), ('Oria No #5 100ml', '5'), ('Oria № #5 100ml', '5'),
    ('Oria не #5 100ml', '5'), ('Oria not #5 100ml', '5'), ('Oria без #5 100ml', '5'),
    ('Oria without #5 100ml', '5'), ('Oria not volume #5 100ml', '5'),
    ('Oria N2020 80ml', '2020'), ('Oria год N26 80ml', '26'), ('Oria SKU N26 80ml', '26'),
    ('Oria код N26 80ml', '26'), ('Oria REF: N26 80ml', '26'), ('Oria XN26 80ml', '26'),
    ('Oria N26-B 80ml', '26'), ('Oria N26/27 80ml', '26'), ('Oria N26 N27 80ml', '26'),
    ('Oria N26 26ml', '26'), ('Oria N26ml', '26'), ('Oria N26-80ml', '26'),
    ('Oria #5 N26 80ml', '26'),
])
def test_ambiguous_or_metadata_number_is_not_offered_to_model(source, word):
    model = Script()
    result = consult_search_word(model, request(source, word))
    assert numbered_name_spans(word, source) == []
    assert result['word'] is None and result['search_evidence']['proposal'] is None
    assert not model.calls and result['can_match'] is False


@pytest.mark.parametrize('source', ['Oria #5ml', 'Oria #5 ml', 'Oria #5L', 'Oria #5 l'])
def test_measure_after_hash_keeps_legacy_volume_role_but_never_becomes_name(source):
    assert numbered_name_spans('5', source) == []
    for role in ['volume', 'name', 'variant']:
        model = Script(choice(role=role))
        result = consult_search_word(model, request(source, '5'))
        assert model.calls[0]['attribute_roles'] == {'5': 'volume'}
        assert 'numbered_name_words' not in model.calls[0]
        assert (result['word'] == '5') is (role == 'volume')


@pytest.mark.parametrize('role', ['brand', 'volume', 'concentration', 'packaging', 'service', 'tester', 'gender', 'unknown'])
def test_numeric_interpretation_cannot_change_to_another_role(role):
    proposed = choice(role=role)
    model = Script(proposed)
    result = consult_search_word(model, request('Oria #5 100ml EDP', '5'))
    assert model.calls[0]['eligible_words'] == ['5']
    assert result['word'] is None and result['search_evidence']['proposal'] == proposed
    assert result['search_evidence']['source_evidence']['quote'] == '5'


@pytest.mark.parametrize('role', ['name', 'variant'])
def test_postproposal_number_guard_cannot_be_bypassed_when_another_word_was_eligible(role):
    model = Script(choice(role=role))
    result = consult_search_word(model, request('Oria Bloom SKU #5 100ml', 'Bloom', '5'))
    assert model.calls[0]['eligible_words'] == ['Bloom']
    assert result['word'] is None and result['search_evidence']['proposal']['word'] == '5'


@pytest.mark.parametrize('mode', ['checked', 'duplicate', 'history_add', 'history_remove'])
def test_existing_snapshot_and_history_guards_are_unchanged(mode):
    payload = request('Oria #5 100ml', '5')
    if mode == 'checked': payload['words'][0]['checked'] = True
    elif mode == 'duplicate': payload['words'].append(dict(payload['words'][0]))
    else:
        payload['history'] = [dict(word='5', before_count=20, after_count=16,
                                   enabled=mode == 'history_add')]
    model = Script()
    result = consult_search_word(model, payload)
    assert not model.calls and result['word'] is None


@pytest.mark.parametrize('role', ['packaging', 'service', 'volume', 'concentration', 'gender', 'tester', 'unknown'])
@pytest.mark.parametrize('term', ['5', '#5'])
def test_lesson_roles_still_veto_marked_number(role, term):
    quote = f'{term} — роль {role}.'
    rules = [dict(term=term, role=role, quote=quote)]
    model = Script(dict(rules=rules))
    result = consult_search_word(model, request('Oria #5 100ml', '5', lesson=quote))
    assert result['word'] is None and len(model.calls) == 1
    assert result['search_evidence']['definitions'] == rules


@pytest.mark.parametrize('reverse', [False, True])
def test_conflicting_numeric_lesson_roles_have_no_precedence(reverse):
    rules = [dict(term='#5', role='name', quote='#5 — название аромата.'),
             dict(term='5', role='service', quote='5 — служебный код.')]
    if reverse: rules.reverse()
    model = Script(dict(rules=rules))
    result = consult_search_word(model, request('Oria #5 100ml', '5',
        lesson='\n'.join(rule['quote'] for rule in rules)))
    assert result['word'] is None and len(model.calls) == 1
    assert result['search_evidence']['definitions'] == rules


@pytest.mark.parametrize('word', ['#', '#5', 'FIFTH', 'V', '6'])
def test_aliases_and_punctuation_cannot_replace_exact_observed_number(word):
    payload = request('Oria #5 100ml', '#', '5')
    payload['words'][1]['search'] = '5, FIFTH, V'
    model = Script(choice(word))
    with pytest.raises(ValueError):
        consult_search_word(model, payload)
    assert len(model.calls) == 1


def test_numeric_name_does_not_promote_the_adjacent_volume_to_identity():
    payload = request('Oria #5 (L) 100ml EDP', '5', '100', 'EDP', 'ml')
    for word, role, accepted in [('5', 'name', True), ('100', 'volume', True),
                                 ('100', 'name', False), ('EDP', 'name', False)]:
        model = Script(choice(word, role))
        result = consult_search_word(model, payload)
        assert model.calls[0]['eligible_words'] == ['5', '100', 'EDP']
        assert model.calls[0]['attribute_roles'] == {'100': 'volume', 'EDP': 'concentration'}
        assert model.calls[0]['numbered_name_words'] == ['5']
        assert (result['word'] == word) is accepted
        assert result['can_match'] is False


def test_kenzo_deduplicated_L_is_not_given_one_role_for_two_occurrences():
    lesson = '(L) — женский пол.'
    payload = request('Kenzo L*eau (L) 100ml edt', 'Kenzo', 'L', '*', 'eau', '(', ')', '100', 'ml', 'edt', lesson=lesson)
    payload['candidate_count'] = 48
    for row in payload['words']:
        row['checked'] = row['word'] in {'Kenzo', 'eau', '100', 'edt'}
    model = Script(dict(rules=[dict(term='(L)', role='gender', quote=lesson)]))
    result = consult_search_word(model, payload)
    assert result['word'] is None and result['search_evidence']['proposal'] is None
    assert len(model.calls) == 1  # Neither a word-choice retry nor a guessed L meaning.
