# Kerbintelligence — Architecture

Target: Kerbal Space Program 1.12.5 (Unity 2019.4, Mono, .NET Framework 4.x API). C# 7.3.

## Guiding rules

- The LLM talks; deterministic code decides. Language models produce dialogue and (later) *proposed* directives.
  Nothing an LLM returns is executed without validation by ordinary code.
- Characters only know what the game actually says. Every prompt carries a labelled fact sheet built from the
  live save, plus an explicit list of what is *not* known.
- Failures are visible. A failed or reasoning-only response produces a diagnostic error, never stand-in dialogue.
- Unity/KSP objects are touched only on the main thread. Network I/O never blocks a frame.

## Assemblies

```
Kerbintelligence.Core.dll   (no Unity / KSP references — unit-tested outside the game)
  Json/        Minimal JSON reader/writer (no Newtonsoft dependency → no DLL conflicts with other mods)
  Llm/         Provider profiles, adapters (OpenAI-compatible, Anthropic, Gemini), reasoning separation,
               LlmService (queue, retries, rate limit, spending cap), connection tester, model catalogue
  Memory/      AgencyMemory model, conversation/long-term memory, schema versioning + migration,
               DataNode tree that maps 1:1 onto KSP ConfigNode
  Characters/  KSC staff catalogue, astronaut personality derivation
  Context/     GameStateSnapshot (plain data, nulls for unknowns) + ContextBuilder (compact, budgeted, role/question-relevant
               briefing) + PromptBuilder (cache-friendly: stable system prompt, live briefing in the last message)
               + ConversationSession (one-to-one, Continue for cut-off replies, character-initiated calls)
               + GroupChat (meetings: Moderated one-speaker-at-a-time [default] / Economical single structured request / Independent per-responder requests, bounded)
               + Moderator (local next-speaker scoring and the hidden [[next: …]] tag parser; no game or LLM dependency)
  Comms/       CommsScheduler: local deterministic triggers → persisted inbox; dialogue only on accept (off by default)
  Options.cs   player options (UI scale, budgets, reply length, group limits, proactive comms)
  Util/        Logging abstraction with secret redaction, clocks

Kerbintelligence.dll        (references Assembly-CSharp, UnityEngine.*)
  KerbintelligenceAddon     Persistent singleton (DontDestroyOnLoad): owns LlmService, settings, UI, ticks queue
  Net/UnityWebRequestTransport   IHttpTransport over UnityWebRequest, polled from Update (main thread)
  Game/GameStateCollector   Reads Funding, R&D, Reputation, ContractSystem, CrewRoster, FlightGlobals,
                            ScenarioUpgradeableFacilities, bodies → GameStateSnapshot
  Game/AgencyEventRecorder  GameEvents → agency history (launches, recoveries, losses, contracts, tech, docking/undocking,
                            crew transfers, EVA, science, discoveries) + astronauts' personal memories
  Game/Integrations         reflection-only bridges: Kerbalism API, SCANsat coverage; detection of kOS, MechJeb,
                            Principia, Kopernicus, CTT, UnKerballed Start, Custom Asteroids
  Persistence/KerbintelligenceScenario  ScenarioModule: AgencyMemory ↔ ConfigNode inside the save file
  UI/                       IMGUI windows: dashboard, staff, astronauts, conversations, provider settings,
                            diagnostics, agency log
```

## Data flow for one conversation turn

```
player types → ConversationController
   → GameStateCollector.Collect()            (main thread, cheap, on demand)
   → ContextBuilder.Build(character, question, snapshot)   facts relevant to role + question, budgeted
   → PromptBuilder (identity, style rules, knowledge rules, memories, facts, recent turns)
   → LlmService.Submit(purpose = Dialogue)   rate limit → spending check → adapter builds HttpRequestSpec
   → UnityWebRequestTransport (async)        polled each frame
   → adapter parses: final text vs reasoning (fields, <think> tags, thought parts)
   → success: append to conversation + memory   |  failure: diagnostic error shown in window + console
```

## Persistence

- Agency memory lives **inside the save** (ScenarioModule node `KERBINTELLIGENCE`), so quicksaves, reverts and
  save switching stay consistent. Free text is escaped for ConfigNode safety (`{ } // newlines`).
- `schemaVersion` + ordered migrations in `MemoryMigrations`.
- Conversations keep a bounded window of recent turns; older turns are folded into a long-term summary
  (LLM summary when a Summarization model is configured, deterministic digest otherwise).
- Provider settings are **global** (`GameData/Kerbintelligence/PluginData/settings.cfg`), not per save.
  API keys can come from an environment variable, a key file, or be typed in-game (stored in
  `PluginData/secrets.cfg`, never in saves or logs).

## Providers

| Type | Endpoint shape | Reasoning control | Reasoning returned in |
|---|---|---|---|
| OpenRouter | `/chat/completions` | `reasoning:{effort|enabled|exclude}` | `message.reasoning`, `reasoning_details` |
| OpenAI | `/chat/completions` | `reasoning_effort`, `max_completion_tokens` | hidden |
| LM Studio / Ollama / Custom | OpenAI-compatible | `reasoning_effort` (if supported) | `reasoning_content`/`reasoning` or `<think>` tags |
| Anthropic | `/v1/messages` | `thinking:{adaptive|enabled}` + `output_config.effort` | `thinking` blocks |
| Gemini | `:generateContent` | `thinkingConfig{thinkingLevel|thinkingBudget, includeThoughts:false}` | parts with `thought:true` |

A response with no final text but with reasoning is a **ReasoningOnly** error (usually the token limit was
consumed by thinking) and is reported with that advice.

## Later milestones (designed for, not built yet)

- Directives: versioned JSON schema proposed by the strategy model → deterministic validator → accepted/rejected.
- Background simulation: event queue keyed on UT, analytical Kepler propagation from `Orbit` elements,
  no per-frame LLM calls; Kerbalism stays authoritative for life support on real vessels.
- kOS controllers for loaded vessels; mission state handoff on load/unload with idempotent event IDs.
