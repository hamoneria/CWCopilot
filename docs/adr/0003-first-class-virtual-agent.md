# ADR 0003: First-class virtual Agent

## Status

Superseded by ADR 0004. The common Agent contract remains accepted, but the
fixed single virtual station and special Desktop correspondent controls are no
longer part of the product design.

## Context

CWCopilot needs a safe way to exercise the complete Desktop, network, operator
lease, CW transmission, robot and logbook workflows without CAT, PTT or audio
hardware. An in-process mock is useful for unit tests, but it does not validate
the same process and HTTP boundary used by a real station.

The simulator must also support a remote deployment so that Desktop and future
Android clients can be tested over LAN, VPN or a TCP tunnel.

## Decision

The simulator is a first-class Agent implementation:

- it implements the versioned Agent API and event stream;
- it runs as a separate process for both local and remote use;
- local Desktop may start the process automatically on loopback;
- remote clients connect to an explicitly started simulator process;
- it has no project reference to hardware, CAT, serial-port, PTT or audio-capture
  implementations;
- it reports an explicit simulation capability instead of relying on a model
  name;
- it uses the same operator lease, handoff, arm, STOP and TX/RX state model as
  the production Agent;
- it stores QSO and diagnostics data separately from production station data.

The normal Desktop window remains the operator side. The always-visible
**Simulator** button opens the virtual-correspondent controls only when the
connected Agent advertises the simulation capability. With a real Agent it
offers to open connection selection instead.

Normal simulation runs at real CW time. Accelerated time is an explicit test
setting and is visibly marked.

## Consequences

Desktop does not need a simulator-specific operating workflow. Manual,
semi-automatic, QSO-robot and AI-robot modes use the same client contract and UI
as a real station.

The simulator executable is an additional product component, but normal local
use does not require scripts or manual process management.

An Icom CI-V emulator is out of scope for this layer. Low-level CAT driver tests
may use a separate protocol emulator without changing the virtual Agent API.
