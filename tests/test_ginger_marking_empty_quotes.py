"""Model sometimes emits a zero-length string in place of JSON null."""
import json

import pytest

from babyai.ginger_marking_evidence import InvalidMarkingQuote, _parse, review_markings


def _reply(strength='unknown', strength_quote='', tester='regular', tester_quote=''):
    return json.dumps(dict(concentration=dict(value=strength, evidence=strength_quote),
                           tester=dict(value=tester, evidence=tester_quote)))


class _Model:
    def __init__(self, *answers):
        self.answers = iter(answers)

    def generate(self, prompt):
        return next(self.answers)


def test_missing_concentration_does_not_abort_or_prove_a_pair():
    model = _Model(_reply(), _reply('edp', 'EDP'))
    result = review_markings(model, 'Sample Bloom EDP 30ml', 'Sample BLOOM 30ml')
    assert result['candidate']['concentration'] == dict(value='unknown', evidence=None)
    assert result['candidate']['tester'] == dict(value='regular', evidence=None)
    assert result['attributes'] == dict(concentration='unknown', tester='match')
    assert result['can_match'] is False


def test_missing_optional_quotes_preserve_the_same_tester_veto_as_null():
    source, candidate = 'Sample Bloom EDP 30ml tester', 'Sample BLOOM 30ml'
    source_reply = _reply('edp', 'EDP', 'tester', 'tester')
    expected = review_markings(_Model(_reply('unknown', None, 'regular', None), source_reply),
                               source, candidate)
    actual = review_markings(_Model(_reply(), source_reply), source, candidate)
    assert actual == expected
    assert actual['attributes'] == dict(concentration='unknown', tester='conflict')
    assert actual['can_match'] is False


def test_blank_regular_still_obeys_a_conflicting_supplier_lesson():
    lesson = 'T7 means tester.'
    rules = [dict(marking='T7', attribute='tester', value='tester', quote=lesson)]
    model = _Model(json.dumps(dict(rules=rules)), _reply('edp', 'EDP'), _reply('edp', 'EDP'))
    result = review_markings(model, 'Sample Bloom EDP 30ml T7', 'Sample BLOOM EDP 30ml', lesson=lesson)
    assert result['attributes']['tester'] == 'unknown'
    assert result['can_match'] is False


def test_blank_regular_does_not_override_a_literal_tester_or_ambiguity():
    for label in ('tester', 'tester?', 'not tester'):
        fields = _parse(_reply('edp', 'EDP'), 'Sample Bloom EDP 30ml ' + label)
        assert fields['tester'] == dict(value='unknown', evidence=None)
    fields = _parse(_reply(tester='unknown'), 'Sample Bloom 30ml')
    assert fields['tester'] == dict(value='unknown', evidence=None)


@pytest.mark.parametrize('bad', [
    _reply('edp'), _reply(tester='tester'), _reply(strength_quote=' '),
    _reply(tester_quote=' '), _reply(strength_quote='invented'),
    _reply(tester='unknown', tester_quote='tester'), _reply(tester_quote=[]),
])
def test_zero_length_exception_cannot_validate_real_or_malformed_quotes(bad):
    with pytest.raises(InvalidMarkingQuote):
        _parse(bad, 'Sample Bloom 30ml')


@pytest.mark.parametrize('title,literal', [
    ('Sample Bloom 30ml', dict(value='edp', evidence='EDP')),
    ('Sample Bloom EDP 30ml', None), ('Sample Bloom тв 30ml', None),
])
def test_empty_abstention_cannot_activate_concentration_recovery(title, literal):
    with pytest.raises(InvalidMarkingQuote):
        _parse(_reply(), title, literal=literal)
