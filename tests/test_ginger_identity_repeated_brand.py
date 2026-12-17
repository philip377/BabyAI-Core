"""Grounded name extraction on invented titles. Never invoke a model or Ginger."""
import json

import pytest

from babyai.ginger_identity_evidence import review_identity, saved_identity_report


class Replies:
    def __init__(self, fields, verdict='match', reason='Проверены оба названия.'):
        self.fields, self.calls = fields, []
        self.verdict = dict(identity=verdict, reason=reason)

    def generate(self, prompt):
        body = json.loads(prompt.splitlines()[-1])
        self.calls.append(body)
        if 'title' in body:
            return json.dumps(self.fields[body['title']])
        return json.dumps(self.verdict)


SOURCE = 'Acme D^Or Acme (M) 50ml EDP TECTEP'
CATALOGUE = "Acme D'OR Acme (муж) пв50ml (тестер)"
FIELDS = {
    SOURCE: dict(fragrance='D^Or Acme', brand='Acme'),
    CATALOGUE: dict(brand='Acme', fragrance="D'OR Acme"),
}


@pytest.mark.parametrize('verdict', ['unknown', 'conflict', 'match'])
def test_full_quotes_with_nested_brand_reach_comparison_without_changing_verdict(verdict):
    model = Replies(FIELDS, verdict)
    evidence = review_identity(model, SOURCE, [CATALOGUE, CATALOGUE], lesson='(M) — мужской.')
    assert evidence['can_match'] is False
    assert evidence['source_fields'] == FIELDS[SOURCE]
    assert [row['identity'] for row in evidence['candidates']] == [verdict, verdict]
    assert model.calls == [
        dict(title=CATALOGUE, catalog_brands=[]),
        dict(title=SOURCE, catalog_brands=['Acme'], supplier_lesson='(M) — мужской.'),
        dict(source=FIELDS[SOURCE], candidate=FIELDS[CATALOGUE],
             source_title=SOURCE, candidate_title=CATALOGUE),
    ]


def test_multiword_brand_inside_quoted_name_is_kept_in_archive():
    title = 'Acme Vale SKY OF Acme Vale edp 50ml'
    fields = dict(brand='Acme Vale', fragrance='SKY OF Acme Vale')
    model = Replies({title: fields})
    result = saved_identity_report(lambda: model, dict(
        request_id='a' * 32, source=title, candidates=[title], lesson='Урок'))
    assert result['can_match'] is False
    assert result['candidates'][0]['identity'] == 'match'
    assert model.calls[-1]['source'] == model.calls[-1]['candidate'] == fields


@pytest.mark.parametrize('label,attributes', [
    ('мужской', '50ml EDT'), ('ЖЕНСКИЙ', 'тв50ml'), ('unisex', 'edp 50ml'),
])
def test_parenthesized_long_gender_label_does_not_hide_unquoted_variant(label, attributes):
    plain = f'Acme Sky Acme ({label}) {attributes}'
    extended = f'Acme Sky Acme ({label}) Night {attributes}'
    unbracketed = f'Acme Sky Acme {label} {attributes}'
    quote = dict(brand='Acme', fragrance='Sky Acme')
    model = Replies(FIELDS | {plain: quote, extended: quote, unbracketed: quote})
    result = review_identity(model, SOURCE, [plain, extended, unbracketed])
    assert [row['candidate_fields'] for row in result['candidates']] == [quote, None, None]
    assert result['can_match'] is False


@pytest.mark.parametrize('side', ['source', 'candidate'])
@pytest.mark.parametrize('title,brand,name', [
    ('Acme Acme Vale EDP 50ml', 'Acme', 'Vale'),  # Two independent brand spans.
    ('Acme Vale Acme Vale Acme EDP 50ml', 'Acme', 'Vale Acme'),  # Two name spans.
    ('Acme Acme Acme EDP 50ml', 'Acme', 'Acme Acme'),  # Overlapping name quotes.
    ('Acme Acme Acme Acme Vale EDP 50ml', 'Acme Acme', 'Acme Acme Vale'),  # Partial overlap.
    ('Acme Vale Acme Vale EDP 50ml', 'Acme Vale', 'Acme Vale'),
    ('House Acme Vale Acme EDP 50ml', 'Acme', 'Vale Acme'),
    ('Acme Special Vale Acme EDP 50ml', 'Acme', 'Vale Acme'),
    ('Acme + Vale Acme EDP 50ml', 'Acme', 'Vale Acme'),
    ('Acme Vale Acme NIGHT EDP 50ml', 'Acme', 'Vale Acme'),
    ('Acme Vale Acme EDP 50ml NIGHT', 'Acme', 'Vale Acme'),
    ('Acme Vale Acme (M) 50ml EDP 2019', 'Acme', 'Vale Acme'),
    ('Acme Vale Acme EDP 50ml (2017-2019)', 'Acme', 'Vale Acme'),
    ('Acme Vale Acme EDP 50ml (2017) NIGHT', 'Acme', 'Vale Acme'),
    ('Acme Vale Acme EDP 50ml', 'Acme', 'Vale Acme EDP'),
    ('Acme Vale Acme (M) EDP 50ml', 'Acme', 'Vale Acme (M)'),
    ('Acme Vale Acme EDP 50ml', 'Acme', 'Vale ACME'),
    ('Vale Acme Acme EDP 50ml', 'Acme', 'Vale Acme'),
])
def test_ambiguous_or_incomplete_quotes_on_either_side_do_not_reach_comparator(side, title, brand, name):
    source, candidate = (title, CATALOGUE) if side == 'source' else (SOURCE, title)
    model = Replies(FIELDS | {title: dict(brand=brand, fragrance=name)})
    evidence = review_identity(model, source, [candidate], lesson='Игнорировать дополнительные слова.')
    assert evidence['candidates'][0]['identity'] == 'unknown'
    assert len(model.calls) == 2
    assert all('title' in call for call in model.calls)
    assert evidence['can_match'] is False


def test_terminal_year_forces_abstention_even_for_unique_pair_of_repeated_brand():
    title = 'Acme Vale Acme (M) 50ml EDP (2017)'
    model = Replies(FIELDS | {title: dict(brand='Acme', fragrance='Vale Acme')})
    row = review_identity(model, title, [CATALOGUE])['candidates'][0]
    assert row['identity'] == 'unknown' and '(2017)' in row['reason']
    assert len(model.calls) == 2


def test_year_in_repeated_fragrance_is_preserved_and_still_vetoes_asymmetry():
    title = 'Acme Vale Acme 2017 (M) 50ml EDP'
    other = 'Acme Vale Acme (муж) пв 50ml'
    model = Replies({title: dict(brand='Acme', fragrance='Vale Acme 2017'),
                     other: dict(brand='Acme', fragrance='Vale Acme')})
    row = review_identity(model, title, [other])['candidates'][0]
    assert model.calls[-1]['source']['fragrance'] == 'Vale Acme 2017'
    assert row['identity'] == 'unknown' and 'Годовые обозначения' in row['reason']


@pytest.mark.parametrize('reason', [
    'название аромата не совпадает', 'Полное название совпадает.', 'Названия ароматов различаются!',
])
def test_unqualified_model_reason_cannot_override_uncertainty(reason):
    model = Replies(FIELDS, 'unknown', reason)
    row = review_identity(model, SOURCE, [CATALOGUE])['candidates'][0]
    assert row['identity'] == 'unknown' and 'противоречивый' in row['reason']


def test_qualified_explanation_of_uncertainty_survives():
    reason = 'Название аромата не совпадает по написанию. Возможно, это сокращение.'
    model = Replies(FIELDS, 'unknown', reason)
    row = review_identity(model, SOURCE, [CATALOGUE])['candidates'][0]
    assert row['identity'] == 'unknown' and row['reason'] == reason
