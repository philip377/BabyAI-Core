import pytest

from babyai.ginger_packaging_veto import (
    explain_unilateral_packaging, has_single_to_set_conflict, has_unilateral_packaging_marker,
)


SOURCE = "Mont Blanc Explorer 30ml EDP"
CANDIDATE = "Mont Blanc EXPLORER edp 30ml"


@pytest.mark.parametrize('source', ['Orbit 50ml EDP', 'Orbit EDT 50мл (тестер)', 'Orbit 50 ml ПВ'])
@pytest.mark.parametrize('kit', ['Orbit набор 2пр.(edp50ml + edp5ml)', 'Orbit kit 2 pcs EDT 50 ml + ПВ 0,5мл'])
def test_two_labelled_components_prove_a_packaging_difference(source, kit):
    assert has_single_to_set_conflict(source, kit)


@pytest.mark.parametrize('kit', [
    r'Orbit набор 2пр.(тв 40мл + 20г\д)',
    'Orbit комплект 3 предмета (edt 40ml + 15 бальзам п/б + 5 мыло)',
    'Orbit kit 2 pcs (EDT40ml + 20ml shower gel)',
])
def test_counted_kit_contains_a_perfume_and_separately_quantified_care_product(kit):
    assert has_single_to_set_conflict('Orbit 40ml EDT', kit)
    assert not has_single_to_set_conflict('Orbit set 40ml EDT', kit)
    assert not has_single_to_set_conflict(r'Orbit 20г\д 40ml EDT', kit)


@pytest.mark.parametrize('description', [
    'набор 3пр.(тв 40мл + 20г/д)', 'набор (тв 40мл + 20г/д)',
    'набор 2пр.(тв 40мл + г/д)', 'набор 2пр.(тв 40мл + 0г/д)',
    'набор 2пр.(тв 40мл + 15/20гель)', 'набор 2пр.(тв 40мл + 20г/д?)',
    'набор 2пр.(тв 40мл + 20гель или мыло)', 'набор 2пр.(тв 40мл + 20руб)',
    'набор 2пр.(тв 40мл + 20а/б)', 'не набор 2пр.(тв 40мл + 20г/д)',
    'набор 3пр.(тв 40мл + 20г/д + )', 'набор 2пр.(40мл + 20г/д)',
])
def test_uncertain_contents_cannot_exclude_a_candidate(description):
    assert not has_single_to_set_conflict('Orbit 40ml EDT', 'Orbit ' + description)


@pytest.mark.parametrize('source', ['Orbit', 'Orbit EDP', 'Orbit подмятая', 'Orbit Set EDP 50ml',
    'Orbit EDP 30ml + EDP 50ml', 'Orbit EDP30ml EDP 50ml', 'Orbit 2x50ml EDP',
    'Orbit with lotion EDP 50ml', 'Orbit примерно 50ml EDP', 'Orbit 20-50ml EDP', 'Orbit 0ml EDP'])
def test_ambiguous_source_does_not_exclude_a_set(source):
    assert not has_single_to_set_conflict(source, 'Orbit набор 2пр.(edp50ml + edp5ml)')


@pytest.mark.parametrize('candidate', ['Orbit GOLD LINE EDP 50ml', 'Orbit EDP 50ml (tester)',
    'Orbit EDP50ml + EDP5ml', 'Orbit kit 50ml + 5ml', 'Orbit набор 2пр.(edp50ml + edp5ml',
    'Orbit не набор 2пр.(edp50ml + edp5ml)', 'Orbit kit EDT of unknown size', 'Orbit набор EDP50ml/EDP5ml'])
def test_uncertain_or_unlabelled_alternative_is_kept(candidate):
    assert not has_single_to_set_conflict('Orbit 50ml EDP', candidate)


@pytest.mark.parametrize(
    "label",
    [
        "Travel Spray", "TRAVEL SPRAY", "travel  spray", "Travel\tSpray",
        "travel\nSpray", "Travel\u00a0Spray", "(Travel-Spray)", "Travel—Spray",
        "Travel / Spray", "vintage", "VINTAGE", "(vintage)", "винтаж", "ВИНТАЖ",
        "tube", "(ПРОБИРКА)", "Vial",
    ],
)
def test_explicit_one_sided_packaging_withholds_approval_in_both_directions(label):
    assert has_unilateral_packaging_marker(SOURCE + " " + label, CANDIDATE)
    assert has_unilateral_packaging_marker(SOURCE, CANDIDATE + " " + label)


@pytest.mark.parametrize(
    "source_label,candidate_label",
    [
        ("", ""), ("Travel Spray", "TRAVEL SPRAY"),
        ("Travel-Spray", "travel / spray"), ("vintage", "ВИНТАЖ"),
        ("винтаж", "VINTAGE"), ("(Vintage)", "vintage"),
        ("Vintage Travel Spray", "TRAVEL-SPRAY ВИНТАЖ"),
        ("tube", "(ПРОБИРКА)"), ("VIAL", "tube"), ("пробирка", "vial"),
    ],
)
def test_same_or_absent_categories_add_no_veto(source_label, candidate_label):
    assert not has_unilateral_packaging_marker(SOURCE + " " + source_label, CANDIDATE + " " + candidate_label)


@pytest.mark.parametrize(
    "near_label",
    [
        "Vintageous", "Previntage", "vintage2", "vintage_name", "винтажный",
        "супервинтаж", "aвинтаж", "Travel Sprayer", "Pretravel Spray",
        "Travel Spray2", "Travel Spray_name", "TravelSpray", "Travel new Spray",
        "Travel", "Spray", "travel_size", "vintagé",
        "microtube", "пробирка2", "Vialette",
    ],
)
def test_substrings_and_other_descriptions_are_not_new_marker_rules(near_label):
    assert not has_unilateral_packaging_marker(SOURCE + " " + near_label, CANDIDATE)
    assert not has_unilateral_packaging_marker(SOURCE, CANDIDATE + " " + near_label)


def test_each_category_is_checked_independently():
    assert has_unilateral_packaging_marker(SOURCE + " vintage", CANDIDATE + " Travel Spray")
    assert has_unilateral_packaging_marker(SOURCE + " vintage Travel Spray", CANDIDATE + " винтаж")
    assert has_unilateral_packaging_marker(SOURCE + " Travel Spray", CANDIDATE + " Vintage Travel Spray")
    assert has_unilateral_packaging_marker(SOURCE + " tube", CANDIDATE + " пробирка vintage")


@pytest.mark.parametrize("suffix", ["tube?", "без пробирки (vial)", "tube vial", "пробирка или флакон"])
def test_uncertain_vial_does_not_confirm_a_counterpart(suffix):
    assert has_unilateral_packaging_marker(SOURCE + ' tube', CANDIDATE + ' ' + suffix)
    assert has_unilateral_packaging_marker(SOURCE + ' ' + suffix, CANDIDATE + ' пробирка')


def test_vial_after_volume_keeps_literal_label_and_side():
    assert not has_unilateral_packaging_marker("Acme Tube Bloom 2ml EDP", "Acme Bloom EDP 2ml")
    note = explain_unilateral_packaging("Acme Bloom 1,5 мл EDP", "Acme Bloom EDP 1.5ml (VIAL)")
    assert "«VIAL» встречается только в названии кандидата" in note
    assert "пробирк" in note and "тестер" not in note


def test_empty_text_does_not_supply_missing_marker_evidence():
    assert not has_unilateral_packaging_marker("", "")
    assert has_unilateral_packaging_marker("Travel Spray", "")
    assert has_unilateral_packaging_marker("", "винтаж")


@pytest.mark.parametrize("invalid", [None, False, 1, [], {}])
def test_non_text_is_rejected_instead_of_coerced(invalid):
    with pytest.raises(TypeError):
        has_unilateral_packaging_marker(invalid, CANDIDATE)
    with pytest.raises(TypeError):
        has_unilateral_packaging_marker(SOURCE, invalid)
