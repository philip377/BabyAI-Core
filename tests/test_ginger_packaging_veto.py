import pytest

from babyai.ginger_packaging_veto import has_unilateral_packaging_marker


SOURCE = "Mont Blanc Explorer 30ml EDP"
CANDIDATE = "Mont Blanc EXPLORER edp 30ml"


@pytest.mark.parametrize(
    "label",
    [
        "Travel Spray", "TRAVEL SPRAY", "travel  spray", "Travel\tSpray",
        "travel\nSpray", "Travel\u00a0Spray", "(Travel-Spray)", "Travel—Spray",
        "Travel / Spray", "vintage", "VINTAGE", "(vintage)", "винтаж", "ВИНТАЖ",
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
    ],
)
def test_substrings_and_other_descriptions_are_not_new_marker_rules(near_label):
    assert not has_unilateral_packaging_marker(SOURCE + " " + near_label, CANDIDATE)
    assert not has_unilateral_packaging_marker(SOURCE, CANDIDATE + " " + near_label)


def test_each_category_is_checked_independently():
    assert has_unilateral_packaging_marker(SOURCE + " vintage", CANDIDATE + " Travel Spray")
    assert has_unilateral_packaging_marker(SOURCE + " vintage Travel Spray", CANDIDATE + " винтаж")
    assert has_unilateral_packaging_marker(SOURCE + " Travel Spray", CANDIDATE + " Vintage Travel Spray")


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
