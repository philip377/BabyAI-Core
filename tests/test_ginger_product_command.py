import pytest

from babyai.config import BabyAIConfig
from babyai.desktop_commands import DesktopCommands
from babyai.permissions import Capability, PermissionStore


def test_product_study_requires_explicit_grant_and_keeps_matching_out(tmp_path, monkeypatch):
    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path, provider='echo'))
    calls = []
    def study(query, **kwargs):
        calls.append((query, kwargs))
        return dict(query=query, can_match=False, cached=False)
    monkeypatch.setattr('babyai.ginger_product_research.study', study)
    monkeypatch.setattr(commands, '_core', lambda: pytest.fail('No general agent or Ginger'))
    for permission in (None, False, 1, 'true'):
        with pytest.raises(PermissionError):
            commands.execute('ginger.product.research', dict(query='Kenzo L*eau (L) 100ml edt', allow_public_web=permission))
    assert not calls
    result = commands.execute('ginger.product.research', dict(
        query='Kenzo L*eau (L) 100ml edt', allow_public_web=True, source_url='https://example.com/product',
        supplier='PRIVATE', candidates=['PRIVATE'], price=999, lesson='PRIVATE'))
    assert result['command'] == 'ginger.product.research' and result['can_match'] is False
    assert calls[0][0] == 'Kenzo L*eau (L) 100ml edt'
    assert set(calls[0][1]) == {'directory', 'source_url', 'settings', 'provider_factory'}
    assert calls[0][1]['directory'] == tmp_path / 'ginger-product-research'
    assert PermissionStore(commands.config.permissions_file).list() == []
    assert not commands.config.permissions_file.exists()


def test_product_study_accepts_existing_permission_and_rejects_bad_query(tmp_path, monkeypatch):
    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path, provider='echo'))
    permissions = PermissionStore(commands.config.permissions_file)
    permissions.grant(Capability.PUBLIC_WEB_READ)
    original = commands.config.permissions_file.read_bytes()
    calls = []
    monkeypatch.setattr('babyai.ginger_product_research.study', lambda query, **kw: calls.append(query) or dict(can_match=False))
    commands.execute('ginger.product.research', dict(query='Rosendo Mateu # 5 100ml EDP'))
    with pytest.raises(ValueError):
        commands.execute('ginger.product.research', dict(query='x\nPRIVATE', allow_public_web=True))
    assert calls == ['Rosendo Mateu # 5 100ml EDP']
    assert commands.config.permissions_file.read_bytes() == original
