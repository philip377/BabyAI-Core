"""Reproducible Python-to-C# contract fixture; no real provider or UI.

Running this file directly regenerates only its checked-in synthetic fixture.
Every review function is production code. Only provider.generate is scripted.
"""
import json
from pathlib import Path

from babyai.ginger_teacher import consult


FIXTURE = Path(__file__).parent / 'GingerAutomaticComparison.Smoke' / 'actual-lesson-multiple.json'
REQUEST = dict(
    supplier='Synthetic contract supplier',
    source='Mont Blanc Explorer 30ml EDP',
    candidates=[
        'Mont Blanc EXPLORER PLATINUM edp 30ml',
        'Mont Blanc EXPLORER edp 30ml',
        'Mont Blanc EXPLORER ULTRA BLUE edp 30ml',
    ],
    lesson='EXPLORER, EXPLORER PLATINUM и EXPLORER ULTRA BLUE — разные полные названия ароматов. '
           'Регистр букв не позволяет отбрасывать слова полного названия.',
)


class ScriptedExplorerProvider:
    def __init__(self):
        self.calls = []

    def generate(self, prompt):
        data = json.loads(prompt.rsplit('\n', 1)[1])
        if set(data) == {'supplier', 'source', 'lesson', 'candidates'}:
            assert data == REQUEST
            stage = 'proposal'
            reply = dict(candidate=REQUEST['candidates'][1],
                         understanding='Synthetic response: preserve the full fragrance name.',
                         explanation='Synthetic proposal; independent production checks follow.')
        elif 'attribute' in data:
            assert data == dict(attribute=data['attribute'], supplier=REQUEST['supplier'],
                                source=REQUEST['source'], lesson=REQUEST['lesson'], candidate=REQUEST['candidates'][1])
            assert data['attribute'] in {'identity', 'volume', 'concentration', 'tester', 'variant'}
            stage = 'attribute:' + data['attribute']
            reply = dict(status='match')
        elif 'catalog_brands' in data:
            names = dict(zip(REQUEST['candidates'], ['EXPLORER PLATINUM', 'EXPLORER', 'EXPLORER ULTRA BLUE']))
            names[REQUEST['source']] = 'Explorer'
            if data['title'] == REQUEST['source']:
                assert data['supplier_lesson'] == REQUEST['lesson']
            else:
                assert 'supplier_lesson' not in data
            stage = 'identity-extract'
            reply = dict(brand='Mont Blanc', fragrance=names[data['title']])
        elif set(data) == {'source', 'candidate', 'source_title', 'candidate_title'}:
            assert data['source_title'] == REQUEST['source']
            assert data['candidate_title'] in REQUEST['candidates']
            assert data['source'] == dict(brand='Mont Blanc', fragrance='Explorer')
            expected_names = dict(zip(REQUEST['candidates'],
                                      ['EXPLORER PLATINUM', 'EXPLORER', 'EXPLORER ULTRA BLUE']))
            assert data['candidate'] == dict(brand='Mont Blanc',
                                             fragrance=expected_names[data['candidate_title']])
            stage = 'identity-compare'
            reply = dict(identity='match' if data['candidate']['fragrance'] == 'EXPLORER' else 'conflict',
                         reason='Scripted full-name verdict for a contract test, not live model evidence.')
        elif set(data) == {'lesson'}:
            assert data['lesson'] == REQUEST['lesson']
            stage = 'marking-lesson-extract'
            reply = dict(rules=[])  # This lesson defines names, not concentration/tester codes.
        elif 'title' in data:
            assert data['title'] in [REQUEST['source'], REQUEST['candidates'][1]]
            if data['title'] == REQUEST['source']:
                assert data['supplier_lesson'] == REQUEST['lesson']
            else:
                assert set(data) == {'title'}
            stage = 'marking-extract'
            reply = dict(concentration=dict(value='edp', evidence='EDP' if data['title'] == REQUEST['source'] else 'edp'),
                         tester=dict(value='regular', evidence=None))
        else:
            raise AssertionError('Unexpected production request shape')
        self.calls.append(stage)
        return json.dumps(reply, ensure_ascii=False)


def generated_fixture():
    provider = ScriptedExplorerProvider()
    result = consult(provider, REQUEST)
    assert provider.calls == ['proposal'] + ['attribute:' + field for field in
        ['identity', 'volume', 'concentration', 'tester', 'variant']] + ['identity-extract'] * 4 + \
        ['identity-compare'] * 3 + ['marking-lesson-extract'] + ['marking-extract'] * 2
    assert result['candidate'] == REQUEST['candidates'][1]
    assert [row['identity'] for row in result['identity_evidence']['candidates']] == ['conflict', 'match', 'conflict']
    assert result['lesson_evidence']['identity_evidence'] == result['identity_evidence']
    assert result['lesson_evidence']['attributes'] == dict.fromkeys(
        ['identity', 'volume', 'concentration', 'tester', 'variant'], 'match')
    assert result['lesson_evidence']['marking_evidence']['attributes'] == dict(concentration='match', tester='match')
    return dict(
        provenance=dict(kind='synthetic_contract_fixture', generator='tests/test_ginger_lesson_bridge_fixture.py',
                        production_entry='babyai.ginger_teacher.consult',
                        review_functions_monkeypatched=False, live_model_called=False,
                        scripted_provider_calls=provider.calls,
                        scope='Regular perfume titles with explicit 30ml EDP; no Travel Spray or packaging equivalence claim.'),
        request=REQUEST, result=result)


def test_frozen_multiple_lesson_fixture_matches_production_consult(tmp_path, monkeypatch):
    # Only isolate filesystem effects; no production review/provider dispatch is patched.
    monkeypatch.chdir(tmp_path)
    assert generated_fixture() == json.loads(FIXTURE.read_text(encoding='utf-8'))
    assert list(tmp_path.iterdir()) == []


if __name__ == '__main__':
    FIXTURE.write_text(json.dumps(generated_fixture(), ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print('Wrote synthetic production-consult fixture:', FIXTURE)
