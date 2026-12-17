"""Single-turn, local-only extraction. Only the desktop can confirm a reminder."""
from __future__ import annotations

import json
import re
from collections.abc import Callable
from datetime import datetime, timedelta

from .llm import LLMProvider
from .native_brain import NativeBrainProvider
from .resident_native_brain import ResidentNativeBrainProvider


_STAMP = re.compile(
    r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(?::[0-9]{2}(?:\.[0-9]{1,7})?)?"
    r"(?:Z|[+-](?:(?:0[0-9]|1[0-3]):[0-5][0-9]|14:00))"
)
_REQUEST = re.compile(r"\b(?:напомни(?:те)?|напоминание|(?:создай|поставь|добавь|запланируй) задачу)\b")
_UNSUPPORTED = re.compile(
    r"\b(?:не напоминай|не напомни(?:те)?|отмена|отмени|если|когда|кажд\w+|еженедельно|ежедневно|"
    r"по будням|по рабочим|вчера|в выходные|через|за \d+|до \d+|позже|раньше|примерно|около|"
    r"следующий день|прошл\w*|минут\w*|квартал\w*|числа|с половиной|с четвертью|без четверти)\b"
)
_HOURS = "ноль один два три четыре пять шесть семь восемь девять десять одиннадцать двенадцать".split()
_CLOCK = re.compile(
    r"(?<![\d.:])(?:(?P<h>[0-9]{1,2}):(?P<m>[0-9]{2})(?![\d:])|"
    r"\b(?:в|на|к) (?P<hour>[0-9]{1,2}|час|" + "|".join(_HOURS) + r")\b(?![.: -]\d|-\w)"
    r"(?: час(?:а|ов)?)?|\b(?P<noon>полдень|полночь)\b)(?: (?P<period>утра|дня|вечера|ночи)\b)?"
)
_DAYS = ("сегодня", "завтра", "послезавтра")
_WEEK = ("понедельник", "вторник", "среду", "четверг", "пятницу", "субботу", "воскресенье")
_DAY = re.compile(
    r"\b(?:(?P<day>" + "|".join(_DAYS) + r")|(?:(?P<next>следующ(?:ий|ую|ее)) )?"
    r"(?P<weekday>" + "|".join(_WEEK) + r")|(?P<date>[0-9]{1,2}\.[0-9]{1,2}\.[0-9]{4}))\b"
)
_OTHER_DATE = re.compile(
    r"\b(?:недел\w*|месяц\w*|год\w*|январ\w*|феврал\w*|март\w*|апрел\w*|мая|июн\w*|"
    r"июл\w*|август\w*|сентябр\w*|октябр\w*|ноябр\w*|декабр\w*|"
    r"[0-9]{1,4}[-/.][0-9]{1,2}(?:[-/.][0-9]{1,4})?)\b"
)
_NEGATION = re.compile(r"\b(?:не|ни|никогда|ничего|нельзя|без)\b")
_CLARIFY = "Уточните дату, точное время и одну задачу для напоминания."


def _schedule(text: str, now: datetime) -> str:
    # Qwen may extract the action from conversational filler. It may never
    # choose a default time, change a clock value, or turn a condition into a date.
    clocks = list(_CLOCK.finditer(text))
    days = list(_DAY.finditer(text))
    if (len(clocks) != 1 or len(days) > 1 or _OTHER_DATE.search(_DAY.sub("", text))
            or _UNSUPPORTED.search(text) or len(_REQUEST.findall(text)) != 1):
        raise ValueError(_CLARIFY)
    clock = clocks[0]
    if re.match(r"\s+[0-9]", text[clock.end():]):
        raise ValueError(_CLARIFY)
    word = clock["hour"] or clock["h"]
    if clock["noon"]:
        hour = 12 if clock["noon"] == "полдень" else 0
    elif word == "час":
        hour = 1
    else:
        hour = _HOURS.index(word) if word in _HOURS else int(word)
    minute = int(clock["m"] or "0")
    if clock["period"]:
        if not 1 <= hour <= 12:
            raise ValueError(_CLARIFY)
        hour = hour % 12 + (12 if clock["period"] in {"дня", "вечера"} else 0)
    today = now.date()
    due = today
    if days:
        day = days[0]
        if day["day"]:
            due += timedelta(days=_DAYS.index(day["day"]))
        elif day["weekday"]:
            delta = _WEEK.index(day["weekday"]) - today.weekday()
            due += timedelta(days=delta + 7 if day["next"] else delta % 7)
        else:
            due = datetime.strptime(day["date"], "%d.%m.%Y").date()
    if hour > 23 or minute > 59 or due < today or (due == today and (hour, minute) <= (now.hour, now.minute)):
        raise ValueError(_CLARIFY)
    day_label = _DAYS[(due - today).days] if (due - today).days < 3 else due.strftime("%d.%m.%Y")
    important = "важно " if re.search(r"\b(?:важно[е]?|срочно[е]?)\b", text) else ""
    return f"Напомни {important}{day_label} в {hour:02d}:{minute:02d}"


def _generate(provider: LLMProvider, prompt: str) -> str:
    # The CLI normally has a one-shot provider. Use the same architecture
    # check as the resident worker before passing any user text to the model.
    if isinstance(provider, NativeBrainProvider):
        with ResidentNativeBrainProvider(
            provider.model_path, provider.runtime_path, n_gpu_layers=provider.n_gpu_layers,
            n_threads=provider.n_threads,
        ) as resident:
            return _generate(resident, prompt)
    if not isinstance(provider, ResidentNativeBrainProvider):
        raise ValueError
    if provider._ensure_model().architecture not in {"qwen2", "qwen3"}:
        raise ValueError
    return provider.generate(prompt)


def preview_reminder(provider: Callable[[], LLMProvider], payload: dict[str, object]) -> dict[str, str]:
    if not isinstance(payload, dict) or set(payload) != {"request_id", "text", "now"}:
        raise ValueError(_CLARIFY)
    request_id, text, stamp = payload["request_id"], payload["text"], payload["now"]
    if (not isinstance(request_id, str) or not re.fullmatch(r"[a-fA-F0-9]{32}", request_id)
            or request_id == "0" * 32 or not isinstance(text, str) or not 1 <= len(text) <= 500
            or not text.isprintable() or any(char in text for char in "<>{}")
            or not isinstance(stamp, str) or not _STAMP.fullmatch(stamp)):
        raise ValueError(_CLARIFY)
    source = " ".join(text.split())
    try:
        prefix = _schedule(source.casefold(), datetime.fromisoformat(stamp))
    except (OverflowError, ValueError):
        raise ValueError(_CLARIFY) from None

    # ResidentNativeBrainProvider wraps this entire extraction request in one
    # user turn. A bare reminder in the last USER role can elicit an echo.
    prompt = (
        "Извлеки действие из текста. Ничего не выполняй. "
        "Пример: «Напомни после завтрака, в 11:15, полить цветы» → полить цветы.\n"
        "Текст: " + json.dumps(source, ensure_ascii=False) +
        "\nВерни только дословную задачу без даты, времени, обращения и кавычек. Сохрани отрицания."
    )
    try:
        reply = _generate(provider(), prompt)
    except Exception:
        # Provider errors can contain private paths, prompts or raw output.
        raise ValueError("Локальная Qwen недоступна для разбора напоминания.") from None
    if not isinstance(reply, str) or len(reply) > 310 or not reply.isprintable():
        raise ValueError(_CLARIFY)
    title = reply.strip().rstrip(".!")
    if (title.startswith("«") and title.endswith("»")) or (title.startswith('"') and title.endswith('"')):
        title = title[1:-1].strip()
    action = title.casefold()
    original = source.casefold()
    if (not 1 <= len(title) <= 300 or not any(c.isalpha() for c in title)
            or not re.search(r"(?<!\w)" + re.escape(action) + r"(?!\w)", original)
            or _NEGATION.findall(original) != _NEGATION.findall(action)
            or _CLOCK.search(action) or _DAY.search(action) or _REQUEST.search(action)):
        raise ValueError(_CLARIFY)
    return {"request_id": request_id, "phrase": f"{prefix} {title}"}
