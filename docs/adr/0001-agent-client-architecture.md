# ADR 0001: Agent and separate clients

- Status: accepted
- Date: 2026-07-14

## Context

Manual and semi-automatic operation need a Windows GUI, while QSO and AI robots
must support headless execution. The transceiver may be attached to a different
Windows computer. COM and USB audio cannot be shared safely by several clients.

## Decision

`CWCopilot.Agent` is the sole owner of radio and audio. Desktop, CLI, Web, and
future clients use one versioned API and event stream. Local connections use
loopback. Remote listeners require an explicit trusted-network configuration
and credentials.

Shared Agent-facing orchestration lives in `CWCopilot.Runtime`. Desktop and Web
reference it directly and do not depend on the CLI executable. CLI is another
client, not a hidden GUI launcher or runtime dependency.

The Agent grants one time-limited operator lease while allowing multiple
observers. Emergency STOP is independent of the lease and has highest priority.

## Consequences

- clients do not duplicate QSO or hardware logic;
- Desktop/Web releases need not ship `CWCopilot.Cli.exe`;
- the Agent can remain beside the radio without an interactive desktop;
- local GUI setup is more complex because of the client/server boundary;
- protocol versioning, reconnect, events, and disconnect handling are required;
- standalone diagnostics remain explicit recovery/setup tools, never a second
  concurrent radio runtime.
