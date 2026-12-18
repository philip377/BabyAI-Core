"""Regression for a new explanation being replaced by an older lesson summary."""
import json

import pytest

from babyai.ginger_source_teacher import consult_source
from babyai.ginger_teacher import consult


OLD = '(L) — женский, (U) — унисекс, (M) — мужской. edt — туалетная вода.'
FOCUS = 'Приписка POUR FEMME может отсутствовать у поставщика; она означает то же, что (L).'
REQUEST = dict(supplier='Демопоставщик', source="Kenzo L'eau (L) 100ml edt",
               lesson=OLD + '\n' + FOCUS, focus_lesson=FOCUS)
GOOD = dict(understanding='POUR FEMME означает женский пол, как (L); поставщик может опускать приписку.',
            explanation='В исходной строке есть (L), обозначающая женский пол по новому объяснению.')
STALE = dict(understanding='(L), (U), (M) обозначают пол; edt — туалетная вода.',
             explanation='В исходном названии присутствует (L).')


class Model:
    def __init__(self, *responses):
        self.responses = iter(responses)
        self.calls = []

    def generate(self, prompt):
        self.calls.append(prompt)
        return json.dumps(next(self.responses), ensure_ascii=False)


def test_new_lesson_is_explicit_and_all_original_lessons_remain_context():
    model = Model(GOOD)
    result = consult_source(model, REQUEST)
    assert result == dict(mode='source_only', candidate=None, **GOOD)
    assert json.loads(model.calls[0].split('\n', 1)[1]) == REQUEST
    assert len(model.calls) == 1


def test_stale_summary_gets_one_bounded_correction():
    model = Model(STALE, GOOD)
    assert consult_source(model, REQUEST)['understanding'] == GOOD['understanding']
    assert len(model.calls) == 2
    assert 'пропустило обозначение' in model.calls[1]


def test_repeated_stale_summary_is_not_ready_to_save():
    model = Model(STALE, STALE)
    with pytest.raises(ValueError, match='Новое объяснение пока не разобрано'):
        consult_source(model, REQUEST)
    assert len(model.calls) == 2


@pytest.mark.parametrize('text', [
    'В кандидатах пол не указан, поэтому звездочку не ставят.',
    'В каталоге нет женской версии.',
    'Сопоставление выполнено.',
])
def test_source_only_does_not_report_unobserved_catalog_state(text):
    model = Model(GOOD | {'explanation': text}, GOOD)
    assert consult_source(model, REQUEST)['explanation'] == GOOD['explanation']
    assert len(model.calls) == 2


@pytest.mark.parametrize('text', ['Кандидаты не проверялись.', 'Каталог не проверялся.',
                                'Для сопоставления нужно отдельно проверить кандидатов.'])
def test_source_only_can_explicitly_state_its_limits(text):
    model = Model(GOOD | {'explanation': GOOD['explanation'] + ' ' + text})
    consult_source(model, REQUEST)
    assert len(model.calls) == 1


def test_disclaimer_does_not_hide_a_positive_catalog_claim():
    model = Model(GOOD | {'explanation': 'Каталог не проверялся. В кандидатах пол не указан.'}, GOOD)
    consult_source(model, REQUEST)
    assert len(model.calls) == 2


@pytest.mark.parametrize('focus', [None, False, '', 'not in lessons', 'x' * 4001])
def test_invalid_focus_rejected_before_inference(focus):
    model = Model()
    with pytest.raises(ValueError):
        consult_source(model, REQUEST | {'focus_lesson': focus})
    assert not model.calls


def test_preview_with_candidates_retains_new_understanding_when_comparison_abstains():
    comparison = dict(understanding=STALE['understanding'], candidate=None,
                      explanation='Для выбора пары недостаточно данных.')
    model = Model(GOOD, comparison)
    result = consult(model, REQUEST | {'candidates': ['Kenzo candidate']})
    assert result['understanding'] == GOOD['understanding']
    assert result['candidate'] is None
    assert result['explanation'] == comparison['explanation']
    assert len(model.calls) == 2


@pytest.mark.parametrize('options', [dict(recognize=True), dict(identity_first=True)])
def test_focused_teaching_does_not_bypass_automatic_comparison_mode(options):
    model = Model()
    with pytest.raises(ValueError):
        consult(model, REQUEST | {'candidates': ['Kenzo candidate']}, **options)
    assert not model.calls


def test_worker_citation_failure_keeps_bounded_details_in_local_log_only(tmp_path, monkeypatch):
    import io
    from babyai.desktop_worker import serve
    from babyai.ginger_lesson_citations import LessonCitationError

    diagnostic = dict(response='{"rules":[{"term":"U","quote":"unconfirmed"}]}',
                      response_truncated=False, failures=[dict(index=0, error='citation')])

    class FailingCommands:
        def execute(self, command, payload):
            raise LessonCitationError('U означает унисекс.', [diagnostic], 'citation_still_unconfirmed')

    log = tmp_path / 'runtime.log'
    monkeypatch.setenv('BABYAI_RUNTIME_LOG', str(log))
    output = io.StringIO()
    serve(FailingCommands(), stdin=io.StringIO(json.dumps(dict(id=1,
        command='ginger.search.word.preview', payload={})) + '\n'), stdout=output)
    response = json.loads(output.getvalue())
    assert response['ok'] is False
    assert 'unconfirmed' not in response['error']
    failure = next(line for line in log.read_text(encoding='utf-8').splitlines()
                   if 'ginger.lesson.citation.failure' in line)
    evidence = json.loads(failure.split('evidence=', 1)[1])
    assert evidence['lesson'] == 'U означает унисекс.'
    assert evidence['attempts'] == [diagnostic]
    assert evidence['can_match'] is False
