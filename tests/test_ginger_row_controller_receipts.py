"""Real Step/Recover journal transitions with a file-backed, UI-free PowerShell driver."""
import json
import os
from pathlib import Path
import re
import subprocess
import sys

import pytest

from babyai.ginger_row_journal import RowNavigationJournal
from test_ginger_row_journal import report


pytestmark = pytest.mark.skipif(sys.platform != "win32", reason="Windows PowerShell controller")
ROOT = Path(__file__).resolve().parents[1]
SCRIPTS = ROOT / "scripts/windows"

# Only the native bootstrap is replaced. The driver logs the actual durable
# intent seen at dispatch, so writing an intent after input cannot pass.
DRIVER = r"""
class GingerMenuAccess {
    static [string] $Trace
    static [string] $Intent
    static [object] $Data
    static [void] Log([string]$line) {
        [IO.File]::AppendAllText([GingerMenuAccess]::Trace, $line + [Environment]::NewLine)
    }
    static [object[]] ReadProductValues($window,$owner) {
        [GingerMenuAccess]::Log('read')
        return [GingerMenuAccess]::Data.before
    }
    static [object[]] ReadProductValuesForRecovery($window,$owner) {
        [GingerMenuAccess]::Log('recovery-read')
        return [GingerMenuAccess]::Data.before
    }
    static [object[]] Dispatch($rows,$position,$confirmed) {
        $event = [IO.File]::ReadAllText([GingerMenuAccess]::Intent) | ConvertFrom-Json
        if (!$confirmed -or $rows.Count -ne 3 -or $position -ne $event.target) {throw 'Bad target'}
        [GingerMenuAccess]::Log($event.kind + ':' + $event.attempt)
        if ([GingerMenuAccess]::Data.fail) {throw 'Second snapshot failed'}
        return [GingerMenuAccess]::Data.after
    }
    static [object[]] SelectNextProductValues($window,$owner,$rows,$confirmed) {
        return [GingerMenuAccess]::Dispatch($rows,2,$confirmed)
    }
    static [object[]] RestoreProductSelectionValuesWithProgress($window,$owner,$rows,$position,$confirmed,$progress) {
        return [GingerMenuAccess]::Dispatch($rows,$position,$confirmed)
    }
}
$window=[IntPtr]1
$ownerId=[uint32]42
$diagnostics=$PSScriptRoot
[GingerMenuAccess]::Trace=Join-Path $PSScriptRoot 'calls.txt'
[GingerMenuAccess]::Intent=Join-Path $QueueDirectory '000001.json'
[GingerMenuAccess]::Data=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'fixture.json') | ConvertFrom-Json
"""


@pytest.fixture
def controller(tmp_path):
    source = (SCRIPTS / "ginger-row-step.ps1").read_text(encoding="utf-8-sig")
    start = "\n$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-navigation.ps1'))"
    end = "\nfunction Save-Rows($Rows,[string]$Name) {"
    assert source.count(start) == source.count(end) == 1 and source.index(start) < source.index(end)
    isolated = source[:source.index(start)] + DRIVER + source[source.index(end):]
    assert not re.search(r"Get-Process|AppData|MainWindowHandle|ginger-navigation|Add-Type|DllImport|"
                         r"Start-Process|Invoke-Expression|ScriptBlock|SendInput", isolated, re.I)
    script = tmp_path / "controller.ps1"
    script.write_text(isolated, encoding="utf-8-sig")
    (tmp_path / "ginger-row-cli.py").write_bytes((SCRIPTS / "ginger-row-cli.py").read_bytes())
    journal = RowNavigationJournal(tmp_path / "journal")
    journal.create(report())
    shell = Path(os.environ["WINDIR"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    env = dict(os.environ, PYTHONPATH=str(ROOT / "src"), PYTHONDONTWRITEBYTECODE="1",
               LOCALAPPDATA=str(tmp_path), APPDATA=str(tmp_path))

    def run(operation, fault="", confirmed=True, observed=None):
        target = 2 if operation == "Step" else 1
        after = report(target)["rows"]
        if fault == "partial":
            after.pop()
        if fault == "missing":
            after = None
        if fault == "changed":
            after[-1]["Observation"]["LinkedProductText"] = "different"
        if observed is None:
            observed = 0 if operation == "Recover" else 1
        data = {"before": report(observed)["rows"],
                "after": after, "fail": fault == "error"}
        (tmp_path / "fixture.json").write_text(json.dumps(data), encoding="utf-8")
        cmd = [str(shell), "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
               "-File", str(script), "-Operation", operation, "-QueueDirectory", str(journal.directory)]
        if confirmed:
            cmd.append("-ConfirmNavigation")
        return subprocess.run(cmd, cwd=tmp_path, env=env, capture_output=True, timeout=30)

    return journal, run, tmp_path / "calls.txt"


@pytest.mark.parametrize("operation", ["Step", "Recover"])
@pytest.mark.parametrize("fault", ["", "partial", "missing", "error", "changed"])
def test_controller_uses_only_verified_receipt(controller, operation, fault):
    journal, run, trace = controller
    step = operation == "Step"
    result = run(operation, fault)
    assert trace.exists(), result.stderr
    event = json.loads((journal.directory / "000001.json").read_text(encoding="utf-8"))
    token = event["attempt"]
    calls = ["read" if step else "recovery-read", ("begin:" if step else "recover:") + token]
    assert trace.read_text().splitlines() == calls
    state = journal.status()
    if fault:
        assert result.returncode != 0 and state["selected_position"] == 1
        assert state["pending_attempt"] == token and state["pending_kind"] == event["kind"]
        retry = run(operation)
        assert retry.returncode != 0 and b"Unresolved row navigation" in retry.stderr
        assert journal.status() == state and trace.read_text().splitlines() == calls
        if fault == "error":
            # Only a separate, read-only observation may resolve the original attempt.
            observed = run("Observe", confirmed=False, observed=2 if step else 1)
            assert observed.returncode == 0, observed.stderr
            assert trace.read_text().splitlines() == calls + ["read"]
            assert journal.status()["pending_attempt"] is None
            receipt = json.loads((journal.directory / "000002.json").read_text(encoding="utf-8"))
            assert receipt["attempt"] == token and receipt["kind"] == ("observed" if step else "restored")
    else:
        assert result.returncode == 0, result.stderr
        assert json.loads(result.stdout)["status"] == state
        assert state["pending_attempt"] is None and state["selected_position"] == (2 if step else 1)
        receipt = json.loads((journal.directory / "000002.json").read_text(encoding="utf-8"))
        assert receipt["attempt"] == token and receipt["kind"] == ("observed" if step else "restored")


@pytest.mark.parametrize("operation", ["Step", "Recover"])
def test_controller_requires_confirmation_before_read(controller, operation):
    journal, run, trace = controller
    result = run(operation, confirmed=False)
    assert result.returncode != 0 and b"Navigation confirmation required" in result.stderr
    assert not trace.exists() and journal.status()["pending_attempt"] is None


def test_last_row_never_dispatches_or_reserves_another_step(controller):
    journal, run, trace = controller
    for selected in (1, 2):
        token = journal.begin(report(selected))
        journal.observe(token, report(selected + 1))
    before = journal.status()
    result = run("Step")
    assert result.returncode == 0 and json.loads(result.stdout) == before
    assert not trace.exists() and journal.status() == before
