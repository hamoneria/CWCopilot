# ADR 0004: Multi-station virtual ether

## Status

Accepted. Supersedes the single-station and built-in correspondent model in
ADR 0003.

## Context

A simulator that is itself one fixed Agent, with a special correspondent
window in Desktop, does not verify the real product topology. The special UI
duplicates radio controls, hides which QSO state machine is active, and cannot
be reused by Desktop, Web, Android, or headless clients on equal terms.

Radio testing needs a shared medium instead of a pre-created pair. Any number
of independent stations must be able to join from one or several computers.

## Decision

`CWCopilot.Simulator.exe` owns only a virtual RF medium. It does not create a
station, open a Desktop window, or emulate a correspondent.

Each simulated station is an independent Agent instance configured with a
virtual-radio backend. It exposes the normal versioned Agent API and owns its
own:

- operator lease and STOP boundary;
- station identity and settings;
- RX/TX state and QSO state machine;
- automation session and AI client relationship;
- event stream, diagnostics, and logbook;
- process port and private data root.

Desktop, Web, Android, and headless clients connect to a virtual Agent exactly
as they connect to a hardware Agent. Several clients connected to one Agent are
several control surfaces for one station. A simulated QSO requires at least two
independent Agent instances.

The virtual ether:

- accepts an arbitrary practical number of registered virtual radios;
- delivers a transmission to every receiving radio on a matching frequency and
  compatible mode;
- never reflects a station's transmission to itself as received CW;
- preserves Morse timing;
- models channel occupancy and overlapping-transmission collisions;
- releases an interrupted transmitter on STOP, cancellation, disconnect, or
  process loss;
- cannot reference CAT, serial-port, PTT, or physical audio implementations.

No simulator-specific button or correspondent window exists in normal clients.
Simulation is selected by connecting to an Agent whose active radio backend is
virtual.

## Example topology

```text
Desktop instance A -> Virtual Agent A --\
Desktop instance B -> Virtual Agent B ----> Virtual Ether
Web client         -> Virtual Agent C --/
```

The components may run on one computer or across a trusted LAN/VPN. The virtual
ether does not need to be exposed to client devices when all virtual Agents run
beside it.

## Consequences

The same Agent API, lease rules, QSO orchestration, timing visualization, and
logbook path are exercised by every client. A future Android client can replace
either Desktop without a simulator-specific protocol.

Local multi-window testing requires an explicit Desktop instance identifier so
preferences, credentials, logs, and connection profiles do not overlap.

The former direct CW injection and built-in correspondent controls are removed
from the product workflow. Low-level injection may remain only in internal
tests and must not create a successful QSO on its own.

