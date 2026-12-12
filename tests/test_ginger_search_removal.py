"""Synthetic host boundary only: no worker, model runtime, UI or user data."""
import copy
import json

import pytest

from babyai.ginger_search_teacher import consult_search_word, validate_search_payload


LESSON = ('у этого поставщика метки (L) (U) (M) - означают пол, где (L) - жен, '
          '(U) - унисекс, (M) - муж\n\n'
          'а edt это значит "туалетная вода" в нашем случае "тв"\n'
          'P.S если парфюм унисекс у нас это в кандидатах указано не будет.')
RULE = dict(term='(U)', role='gender', quote='(U) - унисекс')


def request():
    return dict(request_id='0123456789abcdef0123456789abcdef', supplier='Synthetic supplier',
                source='INITIO Oud For Greatness (U) 90ml EDP TECTEP', lesson=LESSON,
                words=[dict(word=word, search=word, checked=True)
                       for word in ['INITIO', 'Oud', 'Greatness', 'U', '90', 'EDP', 'TECTEP']],
                candidate_count=0, history=[])


class Model:
    def __init__(self, rules):
        self.rules = rules
        self.calls = []

    def generate(self, prompt):
        self.calls.append(prompt)
        data = json.loads(prompt.split('\n', 1)[1])
        assert set(data) == {'lesson'}, 'Removal must not ask for a new word or action'
        return json.dumps(dict(rules=self.rules), ensure_ascii=False)


def test_real_empty_checked_gender_is_cited_broadening_not_matching():
    data = request()
    original = copy.deepcopy(data)
    model = Model([RULE])
    result = consult_search_word(model, data)
    assert data == original
    assert len(model.calls) == 1
    assert result['word'] == 'U' and result['enabled'] is False and result['can_match'] is False
    evidence = result['search_evidence']
    assert evidence['version'] == 2 and evidence['definitions'] == [RULE]
    assert evidence['proposal']['role'] == 'gender'
    assert evidence['source_evidence'] == dict(origin='observed_source', derived_by='host', quote='U')
    assert evidence['blocked_reason'] is None
    assert 'не будет' not in result['reason']  # No catalogue omission asserted as fact.


@pytest.mark.parametrize('change', ['positive', 'overflow', 'unchecked', 'unknown', 'version', 'tester',
                                   'no_lesson', 'duplicate', 'history', 'partly_grounded', 'foreign_source'])
def test_no_blind_removal(change):
    data = request()
    rules = [RULE]
    if change == 'positive': data['candidate_count'] = 2
    elif change == 'overflow': data['candidate_count'] = 278
    elif change == 'unchecked': data['words'][3]['checked'] = False
    elif change in {'unknown', 'version', 'tester'}:
        role = {'unknown': 'unknown', 'version': 'variant', 'tester': 'tester'}[change]
        rules = [dict(RULE, role=role)]
    elif change == 'no_lesson': data['lesson'] = ''; rules = []
    elif change == 'duplicate': data['words'].append(dict(data['words'][3]))
    elif change == 'history': data['history'] = [dict(word='U', before_count=0, after_count=0, enabled=False)]
    elif change == 'partly_grounded': data['source'] = 'INITIO U Oud For Greatness (U) 90ml EDP TECTEP'
    elif change == 'foreign_source': data['source'] = data['source'].replace('(U)', '(L)')
    result = consult_search_word(Model(rules), data)
    assert result['word'] is None and result.get('enabled', True) is True
    assert result['can_match'] is False


def test_overlapping_identity_definition_vetoes_removal():
    data = request()
    data['lesson'] += '\nGreatness (U) — версия аромата.'
    rules = [RULE, dict(term='Greatness (U)', role='variant', quote='Greatness (U) — версия аромата.')]
    result = consult_search_word(Model(rules), data)
    assert result['word'] is None and result['search_evidence']['blocked_reason']


class GroupReview:
    def __init__(self, rules, index):
        self.rules = rules
        self.index = index
        self.calls = []

    def generate(self, prompt):
        data = json.loads(prompt.split('\n', 1)[1])
        self.calls.append(data)
        if len(self.calls) == 1:
            return json.dumps({'rules': self.rules})
        assert len(self.calls) == 2 and list(data) == ['request_id', 'lesson', 'options']
        return json.dumps({'request_id': data['request_id'], 'index': self.index})


def grouped():
    quote = 'Labels (F) (N) indicate gender, where (F) — feminine, (N) — neutral.'
    data = request() | dict(source='Aria Pine (F) 3ml', lesson=quote, words=[
        dict(word='Aria', search='', checked=True), dict(word='F', search='', checked=True)])
    group = dict(term='(F) (N)', quote=quote, role='gender')
    return data, group


@pytest.mark.parametrize('index', [0, None])
def test_grouped_label_needs_individual_model_confirmation(index):
    data, group = grouped()
    model = GroupReview([group], index)
    result = consult_search_word(model, data)
    exact = dict(group, term='(F)')
    assert model.calls[1]['options'] == [exact]
    assert result['can_match'] is False
    if index is None:
        assert result['word'] is None and result['search_evidence']['definitions'] == [group]
    else:
        assert result['word'] == 'F' and result['enabled'] is False
        assert result['search_evidence']['definitions'] == [group, exact]
        assert result['search_evidence']['source_evidence']['quote'] == 'F'


@pytest.mark.parametrize('case', ['collective_only', 'conflicting_definition', 'mixed_groups',
                                 'repeated', 'already_tried', 'unknown_role'])
def test_group_does_not_override_source_or_lesson_veto(case):
    data, group = grouped()
    rules = [group]
    if case == 'collective_only':
        data['lesson'] = group['quote'] = 'Labels (F) (N) indicate gender.'
    elif case == 'conflicting_definition':
        other = dict(term='(F)', role='variant', quote='(F) is the variant.')
        data['lesson'] += '\n' + other['quote']
        rules.append(other)
    elif case == 'mixed_groups':
        rules.append(dict(group, role='name'))
    elif case == 'repeated':
        data['source'] += ' F'
    elif case == 'already_tried':
        data['history'] = [dict(word='F', before_count=0, after_count=0, enabled=False)]
    else:
        group['role'] = 'unknown'
    model = GroupReview(rules, 0)
    result = consult_search_word(model, data)
    assert len(model.calls) == 1 and result['word'] is None and not result['can_match']


@pytest.mark.parametrize('index', [-1, 1, True, '0', {}])
def test_group_review_cannot_generate_an_unlisted_word_or_change_role(index):
    data, group = grouped()
    with pytest.raises(ValueError):
        consult_search_word(GroupReview([group], index), data)


def test_service_then_gender_history_carries_explicit_direction():
    data = request()
    data['source'] += ' SVC'
    data['lesson'] += '\nSVC — служебная метка.'
    data['words'].insert(0, dict(word='SVC', search='', checked=True))
    rules = [RULE, dict(term='SVC', role='service', quote='SVC — служебная метка.')]
    first = consult_search_word(Model(rules), data)
    assert first['word'] == 'SVC' and first['enabled'] is False
    data['words'][0]['checked'] = False
    data['history'] = [dict(word='SVC', before_count=0, after_count=0, enabled=False)]
    second = consult_search_word(Model(rules), data)
    assert second['word'] == 'U' and second['enabled'] is False
    assert validate_search_payload(data)['history'] == data['history']


@pytest.mark.parametrize('enabled', [None, 'false', 0, 1, [], {}])
def test_history_direction_is_not_coerced(enabled):
    data = request()
    data['history'] = [dict(word='U', before_count=0, after_count=0, enabled=enabled)]
    with pytest.raises(ValueError):
        validate_search_payload(data)


@pytest.mark.parametrize('word', ['90', 'EDP'])
def test_literal_attributes_are_never_removed_as_gender(word):
    data = request()
    quote = word + ' — пол.'
    data['lesson'] = quote
    result = consult_search_word(Model([dict(term=word, role='gender', quote=quote)]), data)
    assert result['word'] is None
