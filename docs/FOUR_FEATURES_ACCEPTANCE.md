# Four-feature acceptance gate

This gate covers the four product areas implemented together: Xiegu X6100,
Desktop localization, notifications, and safe simulation. A section may be
marked complete only after its automated checks and the full clean build pass.
Any failure returns the whole gate to implementation.

## L — Desktop localization

- [x] L-01: `en`, `ru`, and `de` resource key and placeholder parity.
- [x] L-02: no Cyrillic values in the English or German catalogs.
- [x] L-03: every Desktop window explicitly attaches production localization.
- [x] L-04: rendered STA checks cover Main, Settings, Logbook, Connection,
  Station profiles, Notifications, Simulation, and Startup for `en` and `de`.
- [x] L-05: Settings assertions cover the complete screen that originally
  exposed the mixed-language defect.
- [x] L-06: user values are not translated as application-owned UI text.
- [x] L-07: localized display strings are not used as internal sentinels.
- [x] L-08: satellite cultures are discovered without a hard-coded language list.
- [x] L-09: black-box UI Automation passes against the unpacked portable archive.

## X — Xiegu X6100

- [x] X-01: CI-V address/identity, BCD frequency, mode, filter, SQL, and T/RX decode.
- [x] X-02: documented RX ranges (0.5–30 MHz and 50–54 MHz) are enforced before CAT.
- [x] X-03: unsupported `Data`, 2 m, and 70 cm operations are blocked.
- [x] X-04: fake-transport session covers connect, identity, initial state,
  configure, read-back, STOP/disconnect, and state restoration.
- [x] X-05: RX/restore tests prove that no text-CW/PTT command is emitted.
- [x] X-06: Desktop filters unsupported bands/modes and disables Send/CQ.
- [x] X-07: the main window explains the verified CAT/RX and text-CW boundary.
- [x] X-08: station profiles persist radio, CAT, audio, operator, bands, and power.
- [ ] X-09: one combined, RX-only real X6100 acceptance test.

## N — notifications

- [x] N-01: Telegram personal/group/channel/topic contracts.
- [x] N-02: MAX `chat:` and `user:` contracts.
- [x] N-03: Discord and generic HTTPS webhook payloads and credentials.
- [x] N-04: SMTP mapping through an injectable transport.
- [x] N-05: per-event filters, disabled destinations, dedupe, rate limit, and digest.
- [x] N-06: timeout/failure/non-success handling and retry after failure.
- [x] N-07: secrets and private endpoints are absent from JSON and errors.
- [x] N-08: stable event codes replace parsing localized UI text.
- [x] N-09: synthetic notification data uses reserved test callsigns only.

## S — safe simulation

This section records acceptance of the former single-station scenario
simulator. ADR 0004 supersedes that product workflow. Current multi-station
acceptance is maintained in `VIRTUAL_ETHER_ACCEPTANCE.md`.

- [x] S-01: manual CW injection uses the normal Agent event contract.
- [x] S-02: independent broadcast subscriptions prevent consumers stealing events.
- [x] S-03: scenario selection, pause, resume, step, and reset are stateful.
- [x] S-04: lease token, expiry, confirmations, robot arm, and remaining messages
  are enforced.
- [x] S-05: STOP/reset/dispose cancel in-flight TX and delayed replies and leave RX safe.
- [x] S-06: scenario replies respect the production post-TX receive guard.
- [x] S-07: `CompleteQso` runs through the normal Desktop QSO robot to a structured log.
- [x] S-08: `AiChat` runs through the normal Desktop AI robot and offline provider.
- [x] S-09: SimulatorHost health/status/SSE/injection remains physically read-only.
- [x] S-10: simulation UI and safety banner are localized.

## P — final product gate

- [x] P-01: clean Release restore/build has zero errors.
- [x] P-02: all unit tests pass with zero acceptance skips.
- [x] P-03: all integration tests pass with zero acceptance skips.
- [x] P-04: public-repository privacy scan passes.
- [x] P-05: archive is named `CWCopilot-Product-win-x64.zip`.
- [x] P-06: archive contains Agent/Desktop/Web and `ru`/`de` resources.
- [x] P-07: archive contains no local settings, diagnostics, logs, secrets,
  scripts, or PDB files.
- [x] P-08: unpacked Desktop starts in simulation without Agent or hardware.
- [x] P-09: an independent verifier repeats this entire gate.
