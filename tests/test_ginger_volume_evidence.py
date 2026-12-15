import pytest
from babyai.ginger_volume_evidence import review_volume


@pytest.mark.parametrize('source,target,ml', [
    ('Acme 100мл EDP', 'Acme edp 100ml', '100'),
    ('Acme 7,5 мл EDP', 'Acme EDP 7.50ml', '7.5'),
    ('Acme 0.1L EDP', 'Acme 100 мл EDP', '100'),
    ('Acme 1 л', 'Acme 1000ML', '1000'),
    ('Acme 30 ml.', 'Acme (30мл)', '30'),
    ('Acme No5 EDP 1.5ml tube', 'Acme No5 пв 1,50мл (пробирка)', '1.5'),
    ('Acme 5 Tube EDP 2ml', 'Acme 5 Tube пв 2 мл', '2'),
])
def test_explicit_units_and_decimal_quantities(source, target, ml):
    result = review_volume(source, [target])
    assert result['source_measure']['millilitres'] == ml
    assert result['candidates'][0]['measure']['millilitres'] == ml
    assert result['candidates'][0]['volume'] == 'match'
    assert result['can_match'] is False


@pytest.mark.parametrize('name', [
    'Acme Bloom Z9 K4', 'Acme Bloom Z9', 'Acme Bloom К4',
    'Acme No5', 'Acme Fragrance24', 'Acme Аромат24',
])
def test_digits_within_words_do_not_make_the_following_measure_a_quantity(name):
    title = name + ' 100ml'
    for result in (review_volume(title, ['Acme 100ml']), review_volume('Acme 100ml', [title])):
        assert result['source_measure']['millilitres'] == '100'
        assert result['candidates'][0]['measure']['millilitres'] == '100'
        assert result['candidates'][0]['volume'] == 'match'
        assert result['can_match'] is False


@pytest.mark.parametrize('notation', [
    '2x30ml', '2 х 30мл', '30ml x 2', '30ml*2', '30ml / 2',
    '30ml (x2)', '2x(30ml)', '2 × (30ml)', '30ml 2-pack',
    '30ml+30ml', '30ml + 30ml', '30ml 30ml', '100/50ml', '30-50ml',
    'набор 30ml', 'set 30ml', '2 шт. 30ml', '30ml 2pcs', '2 bottles 30ml',
    '3 vials of 30ml', '30ml (3 пробирки)', '30ml (5 пробирок)', '30ml (2 TUBES)',
    '30ml vial (3 vials)', '30ml 2-пробирки', '30ml (3‑vials)', '30ml (2tubes)',
    'примерно 100ml', '~100ml', '100ml ±5', 'about 100ml', '100ml approx.',
    '-100ml', '0ml', '100', 'EDP100ml', '100ml2', '.5ml', '1e3ml',
    '1,234.5ml', '1 250ml', '2 100ml', '12 100ml', '123 100ml', '100mi',
])
def test_composite_absent_or_uncertain_volume_never_becomes_a_single_bottle(notation):
    title = 'Acme Bloom ' + notation
    for result in (review_volume(title, ['Acme 100ml']), review_volume('Acme 100ml', [title])):
        assert result['candidates'][0]['volume'] == 'unknown'


def test_different_explicit_sizes_and_evidence_are_preserved():
    result = review_volume('Acme 100 мл', ['Acme 50ml', 'Acme 0,05 l', 'Acme 50ml'])
    assert result['source_measure']['evidence'] == ['100 мл']
    assert [x['volume'] for x in result['candidates']] == ['conflict'] * 3
    assert result['candidates'][1]['measure']['evidence'] == ['0,05 l']
    assert [x['candidate'] for x in result['candidates']] == ['Acme 50ml', 'Acme 0,05 l', 'Acme 50ml']


@pytest.mark.parametrize('source,candidates', [
    ('', ['a']), (None, ['a']), ('a' * 2001, ['a']), ('a', []), ('a', 'b'),
    ('a', ['a'] * 11), ('a', [None]), ('a', [' ']), ('a', ['a' * 2001]),
])
def test_invalid_or_unbounded_inputs_are_rejected(source, candidates):
    with pytest.raises(ValueError):
        review_volume(source, candidates)


def test_saved_snapshot_command_preserves_every_position_and_never_uses_a_model():
    from babyai.desktop_commands import DesktopCommands
    names = ['Example 50ml'] * 15 + ['Example 0,1 l', 'Example set 50ml']
    # This command needs neither a configured provider nor a live Ginger session.
    result = DesktopCommands.execute(None, 'ginger.snapshot.volumes', dict(source='Example 50 мл', candidates=names))
    assert result['can_match'] is False
    assert [(r['position'], r['candidate']) for r in result['candidates']] == list(enumerate(names, 1))
    assert [r['volume'] for r in result['candidates']] == ['match'] * 15 + ['conflict', 'unknown']
    with pytest.raises(ValueError):
        review_volume('Example 50 мл', names)
    with pytest.raises(ValueError):
        DesktopCommands.execute(None, 'ginger.snapshot.volumes', dict(source='Example', candidates=names, match=True))
