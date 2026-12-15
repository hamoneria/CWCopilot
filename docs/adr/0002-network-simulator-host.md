# ADR 0002: Safe network SimulatorHost

- Status: superseded by ADR 0004
- Date: 2026-07-25

## Context

The in-process Desktop simulator has no HTTP endpoint. Android and other clients
need a real HTTP/SSE boundary for contract and integration tests before any
connection to a Windows Agent or physical radio.

Reusing the production Agent would be unsafe because it contains CAT, audio, and
CW transports. A test network process must have no path to PTT even when
misconfigured.

## Decision

Create a separate `CWCopilot.SimulatorHost`:

- it references `CWCopilot.Contracts`, never Agent/Radio/Audio/Storage;
- it implements the compatible `/api/v1` surface and SSE `/events`;
- it emits only synthetic data and identifies itself as `SIMULATION`;
- it listens on loopback by default;
- LAN binding requires explicit `--allow-lan`;
- dev-only simulation routes inject synthetic decoded CW and state;
- it has no CAT, PTT, hardware settings, real TX, or ADIF path;
- robot capability is disabled unless a future simulated contract explicitly
  models it.

Simulation routes are not part of the production Agent and must not be used by
an Android client outside tests.

## Consequences

- clients test real HTTP/SSE transport without hardware;
- dependency structure makes accidental COM/PTT access impossible;
- mutating behavior can be verified against synthetic state;
- real TX remains a separate, explicitly coordinated hardware test.

ADR 0004 retains the hardware-free process boundary but separates the shared
virtual medium from any number of independent Agent-compatible virtual
stations. Product clients no longer use direct simulation routes.
