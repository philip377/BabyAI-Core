"""Read-only comparison of one complete archived candidate list; no selection or match authority."""
from functools import cache

from .ginger_identity_evidence import saved_identity_report
from .ginger_lesson_evidence import _guard_variant, _review_attribute, _validate_scope_markings
from .ginger_marking_evidence import review_markings
from .ginger_packaging_veto import explain_unilateral_packaging
from .ginger_variant_guard import variant_veto


def review_snapshot(provider_factory, payload):
    supplier = payload.get('supplier')
    if not isinstance(supplier, str) or not supplier.strip() or len(supplier) > 512:
        raise ValueError('Для снимка нужен поставщик выбранной позиции.')
    names_request = {key: value for key, value in payload.items() if key != 'supplier'}
    # One provider and one name review per immutable request, including every alternative.
    provider = cache(provider_factory)
    report = saved_identity_report(provider, names_request)
    source, lesson = report['source'], names_request['lesson']
    physical = {}
    notes = {}
    source_readings = []
    for row in report['candidates']:
        title = row['candidate']
        if row['identity'] == 'match' and title not in physical:
            fields = {}
            for key in ('variant', 'tester', 'concentration'):
                try:
                    fields[key] = _review_attribute(provider(), key, supplier, source, lesson, title)
                except ValueError:
                    fields[key] = 'unknown'
            fields['variant'] = _guard_variant(source, title, fields['variant'], lesson)
            raw_source = []
            details = []
            if veto := variant_veto(source, title, lesson):
                details.append(veto[1])
            try:
                marks = review_markings(provider(), source, title, lesson=lesson, source_extractions=raw_source)
                _validate_scope_markings(marks, source, title, lesson)
                if len(raw_source) != 1:
                    raise ValueError('Неполное чтение обозначений поставщика.')
                source_readings.append((raw_source[0], marks['source'], marks.get('lesson_evidence')))
                for key in ('tester', 'concentration'):
                    pair = fields[key]
                    grounded = marks['attributes'][key]
                    if pair != grounded:
                        # As in the live pair review, independently established conflicting
                        # markings can veto a positive vote. They never rescue an uncertain pair.
                        fields[key] = 'conflict' if pair == 'match' and grounded == 'conflict' else 'unknown'
                        label = 'Статус тестера' if key == 'tester' else 'Концентрация'
                        words = {'match': 'совпадение', 'conflict': 'различие', 'unknown': 'не определено'}
                        details.append(f'{label}. Попарная оценка — {words[pair]}, раздельное чтение — {words[grounded]}.')
            except ValueError:
                fields['tester'] = fields['concentration'] = 'unknown'
                details.append('Не удалось подтвердить обозначения по исходным строкам.')
            physical[title] = fields
            if fields['variant'] == 'unknown':
                note = explain_unilateral_packaging(source, title)
                if note:
                    details.append(note)
            notes[title] = ' '.join(details)[:500]  # Windows archive report field limit.
        row['physical'] = physical.get(title) if row['identity'] == 'match' else None
        row['marking_note'] = notes.get(title, '')
    inconsistent = any(reading != source_readings[0] for reading in source_readings[1:])
    if inconsistent:
        for fields in physical.values():
            fields['tester'] = fields['concentration'] = 'unknown'
    return dict(report, inconsistent_source=inconsistent)
