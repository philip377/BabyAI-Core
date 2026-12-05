# UNIX

> **Product name:** UNIX  
> **Repository / technical codename:** BabyAI Core

UNIX is a local-first personal AI assistant being developed in this repository under the technical name **BabyAI Core**.

The project is no longer just an experimental chat window. It now has a native Windows desktop client, a resident local-model runtime, progressive multi-turn chat, explicit memory and permissions, safe local actions, Workspaces, document registration and retrieval, a Windows installer pipeline, and a growing documentation layer.

The product name is **UNIX**. Existing package names, paths, environment variables, executable names, UI labels, and internal identifiers still use `BabyAI` in many places during development so compatibility work is not mixed into feature development.

## Current status — November 2026

The documented Milestone 2 foundation and the first Workspace / Documents / Retrieval foundation are integrated into `main`. The technical inventory below reflects implemented and previously accepted foundations; new experiments and roadmap goals are described separately rather than presented as shipped features.

PR **#128** rebuilt the resident native conversation path around genuine ChatML turns and fixed the major repetition / progressive-streaming regressions. PR **#131** added the first **model-driven Agent Runtime** and was accepted by owner Windows smoke: the model can request an approved local action, the agent performs it through the protected executor, and a real observation returns to the model before the final conversational answer.

PR **#133** then integrated the bounded microphone/VAD foundation onto the current architecture and passed owner Windows smoke: microphone capture opens correctly, speech start and end are detected, capture is released after the utterance, and normal text chat plus Agent Runtime remain healthy afterwards.

The current bounded integration track is **STT v1**. Detected 16 kHz mono PCM utterances remain process-local, are transcribed by a replaceable local STT provider, and the resulting text is submitted through the same Desktop chat path as keyboard input. The first provider is Vosk with the small Russian `vosk-model-small-ru-0.22` model bundled into the Windows release.

Already working in `main`:

- **PRIMUS** orchestration and bounded agent loop
- **MEMORIA** typed memory with SQLite-backed durable state and bounded process-local session context
- persistent identity, preferences, facts, learned knowledge, project memory, and opt-in local chat history
- native Windows Orb desktop application with Acrylic-style chat UI, tray lifecycle, drag persistence, and assistant states
- resident native model process so the model does not need to reload for every chat turn
- configurable local GGUF execution through the native llama.cpp-based runtime
- Windows **Vulkan GPU acceleration** plus portable / AVX / AVX2 CPU runtime tiers
- safe Desktop protocol v2 with ordered state events and progressive response deltas
- real ChatML `system -> user -> assistant` conversation formatting for the resident native path
- multi-turn session continuity without treating old assistant replies as system instructions
- repetition-aware persistent sampler chain for native generation
- cancellation / Stop without accepting stale or ghost deltas
- fail-closed streaming visibility checks so reasoning, tool JSON, protocol data, synthetic role continuations, and transport markers do not become normal chat output
- first-class **Agent Runtime** between model reasoning and protected local execution
- process-local trusted agent observations returned to the model for grounded follow-ups
- capability-gated Windows actions with deny-by-default permissions
- one-shot approval flow for protected local actions
- filesystem list/read/write boundaries
- process, application, window, fixed diagnostic command, workstation lock, and screen-capture capabilities
- redirected Windows Desktop / OneDrive Known Folder resolution
- executor-confirmed action results: UNIX does not treat a model claim as proof that an action happened
- permissioned screen capture with a capture-only boundary until a real vision provider is connected
- persistent **Workspace registry** with stable IDs and one active Workspace
- Workspace-isolated session context, tasks, project memory, and persisted history
- per-Workspace **document registry** with explicit registration instead of directory scanning
- bounded text document reading behind the existing filesystem permission boundary
- per-Workspace **retrieval index** with deterministic local lexical ranking
- Desktop commands for document ingestion, search, retrieval status, and removal
- retrieved document text treated as untrusted reference data rather than instructions
- owner-tested **microphone capture + adaptive VAD** with 16 kHz mono PCM, no audio persistence, bounded listening time, and visible listening state
- structured project Wiki source under `docs/wiki/`
- Windows installer / portable release pipeline with bundled native CPU and Vulkan runtimes
- side-by-side physical install slots so repeated development builds of the same logical version can be installed safely

## Product direction — personal UNIX

UNIX is intended to become a **personal, locally controlled AI environment**, not merely a chatbot or a collection of automation scripts. The long-term goal is an assistant whose useful experience can grow with its owner while remaining inspectable, transferable and subject to human control.

The next research and product directions include:

- **Accessible personal training:** a user-friendly flow for examples, corrections, validation and reusable skills, without requiring programming knowledge.
- **Memory continuity:** durable, portable knowledge and preferences that can survive model upgrades, with provenance and safeguards against treating model guesses as facts.
- **Model freedom:** experiments with user-selected local models and optional adapters; LoRA/QLoRA fine-tuning is distinct from instant memory updates and is **not claimed as a completed feature**.
- **Developer Mode:** a proposed opt-in environment for advanced model and extension experiments, with clear warnings, isolated tests and rollback paths.
- **Personal agents and desktop companions:** customizable agent profiles, roles, voice and presentation; some work is experimental.
- **Local-only operation by choice:** offline use and user-controlled updates are central design goals. Optional remote or hybrid processing must not silently upload private data.
- **Transparent activity:** understandable action logs and visualizations of memory/skill events, without pretending to expose the literal internal thoughts of a model.

These are **development goals and experiments**, not promises of current availability or release dates.

## Source and privacy policy

The product is developed as a **proprietary project**. Availability of this repository does not imply that every component, model, dataset, internal integration or future version will be published under an open-source license. Check the actual repository licenses and file-level notices before assuming reuse rights.

This README intentionally excludes private operational integrations, customer or supplier data, internal business records and confidential workflows. Real private data should remain on the owner's device unless its owner explicitly authorizes a specific transfer.

## Origins

The project traces its ideas to early experiments in persistent memory, voice, device interaction and self-improvement for a personal assistant. The current UNIX architecture emphasizes measurable execution, explicit permissions and verified learning rather than treating generated code or speculative model output as successful actions.

## Agent architecture

UNIX separates **reasoning**, **coordination**, and **execution** instead of letting the language model pretend that it can directly see or control the computer.

The accepted local-action path is:

```text
User
  ↓
LLM / PRIMUS
  ↓ structured agent request
Agent Runtime
  ↓ permission check
AgentExecutor
  ↓
Windows / filesystem / local capability
  ↓ real result
Agent Runtime observation
  ↓
LLM / PRIMUS
  ↓
User-facing answer
```

The roles are deliberately different:

- **LLM** — understands the request, decides whether an outside observation/action is needed, and writes the final conversational answer.
- **PRIMUS** — supplies bounded context and coordinates the conversation turn.
- **Agent Runtime** — accepts model-selected structured actions, handles the permission handoff, records the latest real observation for conversational follow-ups, and returns evidence to the model.
- **AgentExecutor** — low-level deny-by-default executor. It validates capabilities and is the only layer that actually touches protected local resources.
- **Tools / capabilities** — filesystem, process, window, application, diagnostic, screen-capture, and later external integrations.
- **Observations** — real tool results supplied back to the model as evidence, never proof generated from model text itself.

For example, asking `Какие файлы у меня на рабочем столе?` is not answered from model memory or a Python phrase-specific shortcut. The model requests a filesystem observation, the agent performs the approved scan, and the resulting filenames are returned to the model before it answers.

A follow-up such as `а ещё какие?` can reuse the previously recorded real observation while it remains relevant. If that observation cannot answer the new question, the model should request the agent again rather than inventing local state.

The superseded PR **#129** explored a host-side shortcut where Python answered filesystem follow-ups directly without another model pass. It was closed without merge because that prevented hallucinated filenames but violated the intended architecture: UNIX should use the agent as the bridge to reality while the model remains the conversational decision-maker and answer author.

## Native model status

UNIX does not hard-code one permanent model architecture into the product design. The native runtime and provider boundary are intentionally replaceable.

Two useful real-world baselines have already been exercised during development:

- **Qwen3-8B Q4_K_M + Vulkan** on an RTX 2060 SUPER, used during Milestone 2 acceptance and streaming work
- **Qwen2.5 1.5B + CPU** on the installed owner test path used to diagnose and verify the post-#127 / #128 conversational fixes

Existing user launch settings are preserved rather than silently overwritten by new builds. A future model/runtime migration should therefore be treated as its own compatibility-conscious change, not hidden inside unrelated feature work.

## Latest Windows acceptance

The Windows owner smoke after PR #128 verified the important user-visible parts of the resident native path:

- Russian input receives Russian output
- a second and third message are treated as new conversational turns rather than restarting the assistant introduction
- previous assistant replies remain conversational history instead of becoming system instructions
- progressive text appears before generation is complete
- internal `babyai-visible` marker text does not appear in the UI or canonical reply
- local permission requests remain separate from ordinary answer streaming

The subsequent PR #131 owner smoke verified the first model-driven local-observation loop:

- a local-machine request can produce a structured agent action instead of a model guess
- the protected action remains behind one-shot permission approval
- the real tool result is returned to the model as an observation before the final answer
- local state is grounded in executed tools rather than invented filenames or other host facts
- native safety validation remains fail-closed instead of being weakened to make the agent path pass

The PR #133 owner smoke then verified the microphone/VAD foundation:

- the microphone button opens capture on the installed Windows build
- silence does not immediately become a false phrase
- normal speech produces the visible `Слышу речь…` state
- the end-of-speech silence window is detected and capture is released
- text chat and Agent Runtime still work after microphone use
- raw microphone audio is not persisted to disk

## Workspace, Documents, and Retrieval

Workspace is no longer only a roadmap item.

The current foundation supports:

- creating and selecting persistent Workspaces
- stable Workspace IDs and optional project-root metadata
- no implicit scanning or reading merely because a root path is registered
- separate task files and session context per active Workspace
- isolated project memory and chat history
- explicit document registration with stable document IDs
- document metadata removal without deleting the original file
- explicit text ingestion behind `filesystem.read`
- bounded local chunking and lexical retrieval
- automatic retrieval of relevant chunks into Workspace chat context
- retrieval filtering so documents from another Workspace cannot leak into the active one
- Desktop-level ingest/search/status wiring

The current retrieval layer is deliberately deterministic and local. Semantic embeddings, reranking, richer binary/PDF/DOCX parsing, editing, and preview/diff workflows are later layers.

## Voice status

The first bounded microphone foundation is now in `main` and owner-smoke tested. It provides user-initiated 16 kHz mono capture, adaptive RMS VAD, a small in-memory pre-roll, bounded utterance handling, and visible listening/speech states. Audio frames are not written to disk.

The current **STT v1** integration keeps speech recognition as another replaceable provider boundary:

```text
Microphone
  ↓
VAD
  ↓ bounded in-memory utterance
STT provider
  ↓ recognized text
Normal Desktop Send/chat path
  ↓
PRIMUS / Agent Runtime / LLM
```

The first development provider is **Vosk 0.3.38** with the lightweight Russian `vosk-model-small-ru-0.22` model. The model is bundled into the Windows release and may be overridden for development with `BABYAI_STT_MODEL_DIR`. No microphone audio is sent to the language model; only recognized text enters normal chat.

Not implemented as completed product features yet:

- accepted/owner-tested STT
- streaming partial transcription
- streaming TTS
- interruption / barge-in
- full conversational voice loop

These remain separate stages so microphone capture, speech recognition, speech synthesis, and interruption can each be tested independently.

## Development naming

For now, two names intentionally coexist:

- **UNIX** — the product name and long-term assistant identity.
- **BabyAI Core / BabyAI** — repository name and current technical identifiers used throughout the codebase and installed development builds.

A full code/package/installer rename is **not** being done opportunistically. It should be handled as a dedicated migration with compatibility coverage for paths, state, installer upgrades, shortcuts, environment variables, and user data.

## Architecture direction

The project is being built as bounded layers rather than one large autonomous system.

Current progression:

1. **Core assistant / PRIMUS foundation** — completed
2. **Safe permissions and Windows action boundary** — completed
3. **Resident native runtime and Windows packaging** — completed foundation
4. **Versioned progressive response streaming** — completed
5. **Native multi-turn ChatML conversation path** — completed and owner-smoke tested
6. **Workspace registry and context isolation** — completed foundation
7. **Documents and local retrieval** — completed foundation
8. **First-class Agent Runtime + observation loop** — completed foundation and owner-smoke tested
9. **Voice capture / VAD foundation** — completed foundation and owner-smoke tested
10. **Local STT v1** — current integration / owner-smoke track
11. **Streaming / partial STT** — planned after STT v1 acceptance
12. **Streaming TTS** — planned
13. **Barge-in** — planned
14. **Durable jobs** — planned; tasks that can survive beyond one chat turn and pause for approval
15. **Vision understanding** — planned beyond the current capture-only boundary
16. **External agent capabilities** — browser workflows, GitHub, business software, databases, and other connectors behind explicit action boundaries

The engineering rule remains simple:

> **Add one bounded capability, make it observable and testable, then build the next layer on top of it.**

## Long-term communication vision

UNIX is intended to grow beyond a one-person assistant window into an **AI-centered communication and work client**.

The long-term idea is to make the AI a native participant in the same space where people communicate and work, rather than keeping it in a separate chatbot tab. A future UNIX client can combine:

- persistent project spaces with their own context, memory, files, goals, and history
- human-to-human and human-to-AI chats inside the same project
- shared conversations where UNIX participates as another member
- integrated documents, files, notes, tasks, and decisions attached to the conversation that produced them
- context that persists across chats so the AI understands the project, not only the latest message
- collaboration between several people and UNIX while retaining explicit permissions for local or external actions
- summaries, unresolved-decision tracking, retrieval of project material, and later approved execution from the same workspace

This remains a long-term product direction. The lower-level Workspace, Documents, Retrieval, permissions, memory, runtime, and agent layers are being built first so the future communication client sits on reliable foundations.

## First Windows development run

Requirements: Windows 10/11 x64, Python 3.11+ and the .NET 10 SDK.

Ollama remains available as a development provider, but the packaged Windows release path supports the native runtime and does not require Ollama for native inference.

From PowerShell in the repository root, the simplest UI smoke test is:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\windows\start.ps1 -Provider echo
```

`start.ps1` checks whether Core and the runnable Orb already exist. On the first run, or after an incomplete setup, it runs bootstrap; on later runs it launches the existing executable directly.

Echo mode verifies the Windows application, bridge, state initialization, and UI without needing an LLM.

For the Ollama development provider:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\windows\start.ps1 -Provider ollama
```

For troubleshooting or manual control:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\windows\bootstrap.ps1 -Provider echo
powershell -ExecutionPolicy Bypass -File .\scripts\windows\run.ps1 -Provider echo
```

If Windows launch is failing, export a compact support report:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\windows\diagnose.ps1 -Provider echo
```

This creates `babyai-diagnostics.txt` in the repository root. The report deliberately excludes MEMORIA contents, chats, task/identity contents, permission contents, and user-file contents.

Local Core state currently lives under `~/.babyai`, while Desktop-specific state is stored under `%LocalAppData%\BabyAI`. These paths retain the technical codename for compatibility.

## Core quick start

Requirements: Python 3.11+ and Ollama for the default CLI development provider.

```bash
python -m pip install -e ".[dev]"
ollama pull qwen3:8b
babyai-setup init
babyai-setup doctor
babyai chat
```

For diagnostics without Ollama:

```bash
BABYAI_PROVIDER=echo babyai-setup doctor
```

## Controlled learning workflow

Set a task and inspect the learning loop:

```bash
babyai task set "Understand a problem"
babyai hypothesis propose "What explanation should we test?"
babyai-evidence add "An explicit observation"
babyai-evidence assess
babyai-loop status
```

When evidence is insufficient, CURIOSA can propose one missing question. When a durable lesson is available, AUTODIDACT can propose it, but MEMORIA changes only after explicit approval:

```bash
babyai-curiosa propose "Current task, hypothesis and evidence context"
babyai-learn propose "Verified learning context"
babyai-learn show
babyai-learn approve
```

## Permissions

UNIX starts with no protected system capabilities granted.

```bash
babyai permissions list
babyai permissions grant system.info
babyai observe
babyai permissions grant filesystem.list
babyai ls .
babyai permissions grant filesystem.read
babyai cat README.md
```

Capabilities can be revoked at any time:

```bash
babyai permissions revoke filesystem.read
```

The CLI still uses the `babyai` technical command namespace during development.

## Configuration

Current environment variables retain the BabyAI technical namespace:

- `BABYAI_PROVIDER=native|ollama|echo`
- `BABYAI_MODEL=qwen3:8b`
- `BABYAI_OLLAMA_URL=http://127.0.0.1:11434`
- `BABYAI_DATA_DIR=...`
- `BABYAI_NAME=BabyAI`
- `BABYAI_OWNER=owner`
- `BABYAI_STT_MODEL_DIR=...` — optional development override for the local STT model directory

Native Windows builds additionally use native model/runtime configuration managed by installer and launch settings. Existing explicit model choices are preserved rather than silently replaced during unrelated updates.

## Protocols

Implemented foundations:

**PRIMUS · MEMORIA · AUTODIDACT · CURIOSA · HYPOTHESIS · COGNITION · OBSERVER**

Planned / evolving protocol work:

**METAMORPHOSIS · LINGUA · TEMPUS · PHANTOM · EVOLUTIO · CURA**

## Documentation

The repository contains both canonical technical documents and a readable Wiki layer.

Useful entry points:

- `docs/MILESTONE_2_READINESS.md`
- `docs/MILESTONE_3_COMPANION_WORKSPACE_PLAN.md`
- `docs/STREAMING_PROTOCOL_V2.md`
- `docs/NATIVE_BRAIN.md`
- `docs/SECURITY_MODEL.md`
- `docs/wiki/Home.md`
- `docs/wiki/Architecture.md`
- `docs/wiki/Roadmap.md`
- `docs/wiki/Workspace.md`
- `docs/wiki/Voice.md`
- `docs/wiki/Build-and-Install.md`
- `docs/wiki/Troubleshooting.md`

When readable Wiki text and implementation details disagree, current code and canonical technical contracts are authoritative.

## Principles

- **Local-first** — local capability and local state are the default direction
- **Model decides, agent observes/acts** — the model requests outside work; the agent performs it and returns evidence
- **Explicit permissions** — protected actions are deny-by-default
- **Truthful execution** — model output is not treated as proof of an external action
- **Ground local facts in observations** — local files, processes, windows, and other machine state come from executed agent tools, not model guesses
- **No host-authored fake conversation** — deterministic safety code may block or request approval, but normal local-data answers belong to the LLM after it receives real observations
- **Human-approved durable learning** — persistent learning is intentional, not silent
- **Fail closed** — ambiguous internal model output is withheld rather than exposed as trusted UI
- **Portable state** — important state should remain inspectable and movable
- **Modular providers** — model/runtime choices stay replaceable
- **Small, testable increments** — capability growth is intentionally bounded

---

**UNIX is the product. BabyAI Core is the working technical name while we build it.**
