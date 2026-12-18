"""Synthetic names, scripted model outputs and no real desktop input."""
import json

import pytest

from babyai.ginger_lesson_evidence import _guard_variant
from babyai.ginger_marking_evidence import InvalidMarkingQuote, _parse
from babyai.ginger_snapshot_comparison import review_snapshot
from babyai.ginger_teacher import consult


LESSON = 'Пол указан так. (L) — жен, (M) - муж, (U) означает унисекс.'
SOURCE = 'Veluma Lumen (M) EDP 30ml'
BASE = 'Veluma LUMEN (муж) EDP 30ml'


class PositiveModel:
    """Deliberately agrees on every attribute, including impossible pairs."""

    def __init__(self, bad_field=None):
        self.bad_field = bad_field

    def generate(self, prompt):
        data = json.loads(prompt.rsplit('\n', 1)[-1])
        if 'catalog_brands' in data:
            answer = dict(brand='Veluma', fragrance=data['title'].split()[1])
        elif 'source_title' in data:
            answer = dict(identity='match', reason='Полное название совпадает.')
        elif 'attribute' in data:
            answer = dict(status='match')
        elif set(data) == {'lesson'}:
            answer = dict(rules=[])
        elif 'title' in data:
            answer = dict(concentration=dict(value='edp', evidence='EDP'),
                          tester=dict(value='regular', evidence=None))
            if self.bad_field:
                answer[self.bad_field] = dict(value='unknown', evidence='EDP')
        elif 'candidates' in data:
            answer = dict(candidate=data['candidates'][0], understanding='Урок понят.',
                          explanation='По мнению модели всё совпало.')
        else:
            assert set(data) == {'source', 'candidate', 'supplier'}
            answer = dict.fromkeys(('identity', 'volume', 'concentration', 'tester', 'variant'), 'match')
        return json.dumps(answer, ensure_ascii=False)


def request(source, candidate, lesson=LESSON):
    return dict(supplier='Synthetic', source=source, candidates=[candidate], lesson=lesson)


@pytest.mark.parametrize('source, candidate, expected, note', [
    (SOURCE, BASE.replace('(муж)', '(жен)'), 'conflict', 'разный пол'),
    (SOURCE.replace('(M)', '(L)'), BASE, 'conflict', 'разный пол'),
    (SOURCE, BASE.replace('(муж) ', ''), 'unknown', 'только с одной стороны'),
    (SOURCE.replace('(M) ', ''), BASE, 'unknown', 'только с одной стороны'),
    (SOURCE, BASE + ' МАРКА', 'unknown', 'МАРКА'),
    (SOURCE + ' (марка)', BASE, 'unknown', 'МАРКА'),
])
def test_five_positive_votes_cannot_override_direct_evidence(source, candidate, expected, note):
    payload = request(source, candidate)
    report = review_snapshot(PositiveModel, dict(payload, request_id='a' * 32))
    assert report['can_match'] is False
    row, = report['candidates']
    assert row['identity'] == 'match'
    assert row['physical'] == dict(variant=expected, tester='match', concentration='match')
    assert note in row['marking_note']
    for mode in (False, True):
        response = consult(PositiveModel(), payload, identity_first=mode)
        assert response['candidate'] is None
        assert note in response['explanation']
        assert response['lesson_evidence']['attributes']['variant'] == expected
        assert response['lesson_evidence']['can_match'] is False


def test_match_is_preserved_when_present_code_is_defined_and_consistent():
    response = consult(PositiveModel(), request(SOURCE, BASE), identity_first=True)
    assert response['candidate'] == BASE
    assert response['lesson_evidence']['marking_evidence']['can_match'] is False
    assert _guard_variant(SOURCE, BASE + ' (маркация)', 'match', LESSON) == 'match'
    assert _guard_variant(SOURCE, BASE.replace('(муж)', '(женский)'), 'match', LESSON) == 'conflict'
    assert _guard_variant(SOURCE, BASE.replace('(муж)', '(мужской)'), 'match', LESSON) == 'match'
    assert _guard_variant(SOURCE, BASE, 'match', LESSON + ' (M) значит женский.') == 'unknown'
    assert _guard_variant(SOURCE, BASE, 'match', LESSON + ' (L) значит мужской.') == 'match'


def test_omission_is_directional_and_cannot_override_other_evidence():
    source = SOURCE.replace('(M)', '(U)')
    candidate = BASE.replace('(муж) ', '')
    lesson = LESSON + ' В кандидатах унисекс не указан.'
    assert _guard_variant(source, candidate, 'match', lesson) == 'match'
    assert _guard_variant(source, candidate, 'match', lesson.rstrip('.') + '?') == 'unknown'
    assert _guard_variant(source, candidate, 'match', lesson + ' Унисекс в каталоге всегда указан.') == 'unknown'
    assert _guard_variant(source, candidate, 'match', LESSON) == 'unknown'
    assert _guard_variant(SOURCE, candidate, 'match', lesson) == 'unknown'
    assert _guard_variant(source, BASE, 'match', lesson) != 'match'
    assert _guard_variant(source, candidate + ' vintage', 'match', lesson) == 'unknown'
    for verdict in ('unknown', 'conflict'):
        assert _guard_variant(source, candidate, verdict, lesson) == verdict


def test_recognition_without_lessons_does_not_infer_gender_or_mark_approval():
    result = consult(PositiveModel(), request(SOURCE.replace('(M)', '(муж)'), BASE.replace('(муж)', '(жен)')),
                     recognize=True)
    assert result['candidate'] is None
    assert result['comparisons'][0]['attributes']['variant'] == 'conflict'
    marked = consult(PositiveModel(), request(SOURCE, BASE + ' МАРКА'), recognize=True)
    assert marked['candidate'] is None
    assert marked['comparisons'][0]['status'] != 'match'


@pytest.mark.parametrize('field', ['concentration', 'tester'])
def test_quoted_unknown_defers_whole_preview_without_recovery_or_retry(tmp_path, monkeypatch, field):
    from babyai.config import BabyAIConfig
    from babyai.desktop_commands import DesktopCommands

    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path, provider='echo'), persistent=True)
    model = PositiveModel(field)
    monkeypatch.setattr(commands, '_provider', lambda: model)
    result = commands.execute('ginger.teach.preview', dict(request(SOURCE, BASE), identity_first=True))
    assert result['ok'] and result['candidate'] is None
    assert 'цитату' in result['explanation']
    assert 'lesson_evidence' not in result and 'identity_evidence' not in result
    assert list(tmp_path.iterdir()) == []


def test_quoted_unknown_cannot_hide_a_malformed_tester_or_become_a_positive_literal():
    field = dict(value='unknown', evidence='EDP')
    good = dict(concentration=field, tester=dict(value='regular', evidence=None))
    with pytest.raises(InvalidMarkingQuote):
        _parse(json.dumps(good), SOURCE, literal=dict(value='edp', evidence='EDP'))
    bad = dict(good, tester=dict(value='bad', evidence=None))
    with pytest.raises(ValueError, match='Некорректный признак'):
        _parse(json.dumps(bad), SOURCE)
