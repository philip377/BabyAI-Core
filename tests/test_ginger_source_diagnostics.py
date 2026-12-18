"""Rejected lesson previews remain inspectable without leaking into chat or learning."""
import io
import json

import pytest

from babyai.config import BabyAIConfig
from babyai.desktop_commands import DesktopCommands
from babyai.desktop_worker import serve
from babyai.ginger_source_teacher import SourceLessonError, consult_source
from babyai.ginger_teacher import consult


FOCUS = "edp - это концентрация воды"
REQUEST = dict(supplier="Демопоставщик", source="INITIO Oud For Greatness (U) 90ml EDP TECTEP",
               lesson="(U) — унисекс.\n" + FOCUS, focus_lesson=FOCUS)
GOOD = dict(understanding="edp означает концентрацию по новому объяснению.",
            explanation="В исходной строке присутствует EDP; урок определяет его как концентрацию.")
ECHO = GOOD | {"understanding": "focus_lesson: " + FOCUS}
UNOBSERVED = GOOD | {"explanation": "В каталоге PRIVATE-CANDIDATE отсутствует пол."}


class Model:
    def __init__(self, *replies):
        self.replies = iter(replies)
        self.calls = []

    def generate(self, prompt):
        self.calls.append(prompt)
        reply = next(self.replies)
        if isinstance(reply, Exception):
            raise reply
        return json.dumps(reply, ensure_ascii=False) if isinstance(reply, dict) else reply


@pytest.mark.parametrize("field", ["understanding", "explanation"])
def test_observed_transport_label_needs_one_correction(field):
    reply = GOOD | {field: "  FoCuS_LeSsOn : " + FOCUS}
    model = Model(reply, GOOD)
    result = consult_source(model, REQUEST)
    assert result == dict(mode="source_only", candidate=None, **GOOD)
    assert len(model.calls) == 2
    assert "служебная подпись" in model.calls[1]


def test_plain_short_lesson_is_not_rejected_for_sharing_user_words():
    # A short rule can legitimately be repeated; the observed defect is the
    # transport label being offered as an explanation, not string equality.
    model = Model(GOOD | {"understanding": FOCUS})
    assert consult_source(model, REQUEST)["understanding"] == FOCUS
    assert len(model.calls) == 1


@pytest.mark.parametrize("reply", [ECHO, UNOBSERVED])
def test_two_rejected_replies_keep_exact_request_and_reasons_without_authority(reply):
    model = Model(reply, reply)
    with pytest.raises(SourceLessonError) as caught:
        consult_source(model, REQUEST)
    evidence = caught.value.diagnostic
    assert evidence["request"] == REQUEST
    assert evidence["can_match"] is False
    assert [item["stage"] for item in evidence["attempts"]] == ["initial", "correction"]
    for attempt in evidence["attempts"]:
        assert json.loads(attempt["response"]) == reply
        assert attempt["response_truncated"] is False
        assert attempt["reason"]
    assert "PRIVATE-CANDIDATE" not in str(caught.value)
    assert len(model.calls) == 2


@pytest.mark.parametrize("raw,truncated", [("{", False), ("Ж" * 16001, True), (None, False)],
                         ids=["invalid-json", "oversize", "nonstring"])
@pytest.mark.parametrize("correction", [False, True])
def test_malformed_replies_are_bounded_and_do_not_add_another_retry(raw, truncated, correction):
    model = Model(*([ECHO] if correction else []), raw)
    with pytest.raises(SourceLessonError) as caught:
        consult_source(model, REQUEST)
    attempts = caught.value.diagnostic["attempts"]
    assert len(attempts) == len(model.calls) == (2 if correction else 1)
    last = attempts[-1]
    assert last["response"] == (raw[:16000] if isinstance(raw, str) else None)
    assert last["response_truncated"] is truncated
    assert len(last["reason"]) <= 600


def test_nonstring_provider_object_is_not_stringified_for_diagnostics():
    class PrivateObject:
        def __str__(self):
            pytest.fail("Arbitrary provider object was stringified")

        __repr__ = __str__

    with pytest.raises(SourceLessonError) as caught:
        consult_source(Model(PrivateObject()), REQUEST)
    assert caught.value.diagnostic["attempts"][0]["response"] is None


@pytest.mark.parametrize("correction", [False, True])
def test_provider_timeout_identity_and_call_budget_remain_unchanged(correction):
    timeout = TimeoutError("provider timeout")
    model = Model(*([ECHO] if correction else []), timeout)
    with pytest.raises(TimeoutError) as caught:
        consult_source(model, REQUEST)
    assert caught.value is timeout
    assert len(model.calls) == (2 if correction else 1)


def test_invalid_input_is_not_attached_to_diagnostics_or_sent_to_provider():
    model = Model()
    with pytest.raises(ValueError) as caught:
        consult_source(model, REQUEST | {"source": "X" * 2001})
    assert not isinstance(caught.value, SourceLessonError)
    assert not model.calls


def test_failed_focus_in_candidate_preview_never_reaches_pair_comparison():
    model = Model(ECHO, ECHO)
    with pytest.raises(SourceLessonError) as caught:
        consult(model, REQUEST | {"candidates": ["unexamined candidate"]})
    assert len(model.calls) == 2
    assert caught.value.diagnostic["request"] == REQUEST
    assert "candidates" not in caught.value.diagnostic["request"]


@pytest.mark.parametrize("command", ["ginger.teach.source.preview", "ginger.teach.preview"])
@pytest.mark.parametrize("logging", [False, True])
def test_actual_worker_failure_is_local_opt_in_and_does_not_save_a_lesson(tmp_path, monkeypatch, command, logging):
    commands = DesktopCommands(BabyAIConfig(data_dir=tmp_path / "data", provider="echo"))
    model = Model(UNOBSERVED, UNOBSERVED)
    monkeypatch.setattr(commands, "_provider", lambda: model)
    monkeypatch.setattr(commands, "_core", lambda: pytest.fail("No agent or persistence"))
    log = tmp_path / "runtime.log"
    if logging:
        monkeypatch.setenv("BABYAI_RUNTIME_LOG", str(log))
    else:
        monkeypatch.delenv("BABYAI_RUNTIME_LOG", raising=False)
    payload = REQUEST | ({"candidates": ["unexamined candidate"]} if command.endswith("teach.preview") else {})
    snapshot = {p.relative_to(tmp_path): p.read_bytes() for p in tmp_path.rglob("*") if p.is_file()}
    output = io.StringIO()
    requests = [dict(id=1, command=command, payload=payload), dict(id=2, command="worker.shutdown")]
    assert serve(commands, stdin=io.StringIO("\n".join(map(json.dumps, requests)) + "\n"), stdout=output) == 0
    failure, shutdown = map(json.loads, output.getvalue().splitlines())
    assert failure["ok"] is False and shutdown["ok"] is True
    assert "PRIVATE-CANDIDATE" not in output.getvalue()
    assert "diagnostic" not in failure and "attempts" not in failure
    assert {p.relative_to(tmp_path): p.read_bytes() for p in tmp_path.rglob("*") if p.is_file() and p != log} == snapshot
    if logging:
        lines = [line for line in log.read_text(encoding="utf-8").splitlines()
                 if "ginger.lesson.source.failure" in line]
        assert len(lines) == 1
        evidence = json.loads(lines[0].split("evidence=", 1)[1])
        assert evidence["request"] == REQUEST
        assert [json.loads(a["response"]) for a in evidence["attempts"]] == [UNOBSERVED, UNOBSERVED]
        assert evidence["can_match"] is False
    else:
        assert not log.exists()
