# Architecture

Target process architecture:

```text
Desktop ─┐
CLI ─────┼──> Agent ──> Application ──> Radio / Audio / Storage
Web ─────┘                    └────────> Domain
```

The Agent is the only owner of a hardware session. Its API is loopback-only by
default. Desktop and normal CLI clients do not open the COM port in parallel;
standalone hardware diagnostics remain an explicit service mode.

Desktop distinguishes two concepts:

- **Node**: a connection method for an Agent;
- **Station**: an operator/hardware profile stored by that Agent.

One node can contain up to 32 stations. Switching the active station requires
the control lease. The Agent disarms automation, stops audio and TX, disconnects
CAT, confirms safe state, and then changes the profile atomically.

Library dependencies point toward the domain:

```text
Desktop ─┐
         ├─> Application ─> Domain
CLI ─────┘        │
                  ├─> Audio
                  ├─> Radio
                  ├─> Storage
                  └─> AI
```

GUI, Web, and CLI share QSO orchestration and Morse timing. Hardware is hidden
behind interfaces with safe simulators.

CW transmission is a separate abstraction from CAT radio control. Changing
frequency can never imply permission to key TX. Hardware TX requires the
station band/power policy, interlocks, explicit confirmation or bounded robot
arm, watchdog, and verified stop/restore.

Key boundaries:

- `CWCopilot.Radio.Discovery`: COM-port discovery;
- `CWCopilot.Audio.Discovery`: active WASAPI endpoint discovery;
- `CWCopilot.Radio.Icom.Civ`: CI-V framing without serial-port access;
- `Storage.Adif`: atomic private ADIF persistence;
- `Application.Qso`: shared deterministic QSO logic;
- `CWCopilot.AI`: provider-neutral conversation generation, isolated from TX.

Virtual-radio verification uses the same client boundary but replaces hardware
with independent virtual endpoints:

```text
Desktop A -> Virtual Agent A --\
Web       -> Virtual Agent B ----> Virtual Ether
Android   -> Virtual Agent C --/
```

`CWCopilot.Simulator.exe` owns only the shared medium. It does not create
stations. Every Virtual Agent owns one independent station state and exposes the
normal Agent API. Several clients connected to one Agent remain several control
surfaces for that single station. See ADR 0004.

AI providers return only a reply body. Local policy adds CW envelopes and
callsigns. Formal QSO uses `StandardQsoAssistant` without AI. AI audit is
metadata-only, and offline dry-run ends before any Agent/CAT/PTT boundary.
