# Virtual ether acceptance checklist

This checklist is the release boundary for the multi-station simulation path.
All identities and data used during automated verification must be synthetic.

## Process and isolation

- [x] `CWCopilot.Simulator.exe` starts only the virtual ether.
- [x] Simulator startup does not create a station or open a client window.
- [x] Four independent Virtual Agent instances (A-D) can register and operate
      concurrently; the ether does not encode a two-station limit.
- [x] Every Virtual Agent has a unique station id, API port, and private data
      root.
- [x] A Virtual Agent has no CAT, serial-port, PTT, hardware audio, or physical
      Agent dependency.
- [x] STOP, cancellation, client loss, and process shutdown release TX and
      restore RX.

## Client topology

- [x] Two Desktop processes can run from one installation with different
      `--instance` values.
- [x] Instance connection profiles, preferences, credentials, diagnostics, and
      window state are isolated.
- [x] Desktop and Web can control different Virtual Agents in the same ether.
- [x] Several clients connected to one Agent observe the same station and obey
      its single control lease.
- [x] Normal clients contain no special correspondent or decoded-CW injection
      workflow.

## Shared medium

- [x] Matching frequency and compatible mode deliver CW after its on-air
      duration.
- [x] A source does not receive its own transmission as foreign CW.
- [x] A frequency mismatch produces no decoded delivery.
- [x] One transmission may be received by multiple listening stations.
- [x] Overlapping transmissions are marked as a collision and are not delivered
      as two clean messages.
- [x] Stations can leave and rejoin without restarting the ether.

## QSO correctness

- [x] Two independent synthetic stations complete a timed standard QSO.
- [x] Both QSO state machines independently reach `Completed`.
- [x] Both stations return to RX.
- [x] Each station writes exactly one mirrored QSO record.
- [x] Callsigns, frequency, mode, and time agree across both records.
- [x] No direct injection or one-sided scenario can declare a successful QSO.
- [x] STOP at every QSO phase prevents false completion and duplicate logging.

## Desktop and Web UX

- [x] STOP and the current control action are visible without scrolling.
- [x] Header controls fit at 1050x680 and 1280x720.
- [x] Windows scaling at 100%, 125%, and 150% does not hide primary actions.
- [x] RU, EN, and DE labels do not clip primary actions.
- [x] Enabled, disabled, hover, pressed, and keyboard-focus states remain
      readable.
- [x] No light foreground is rendered on a white or near-white button.
- [x] Actual radio state is visually distinct from an unapplied draft.
- [x] RX/TX, actual payload, next action, countdown, and stop reason remain
      visible during automation.

- [x] A same-band worked-before marker shows the authoritative band and local
      time of the previous QSO directly in the traffic card.
- [x] Reserved and other-band worked-before decisions show a localized,
      non-hover reason in RU, EN, and DE.
- [x] Robot cooldown explains whether exchange or closing retries were
      exhausted without exposing protocol codes or enum names.

## Release and privacy

- [x] Unit, integration, and multi-process end-to-end tests pass.
- [x] The public repository privacy gate passes.
- [x] Public runtime files contain no real callsigns, credentials, local paths,
      device identifiers, or private diagnostics.
- [x] The Windows portable archive contains Simulator, Virtual Agent, Agent,
      Desktop, CLI, Web, localized resources, and current documentation.
- [x] The development archive keeps the stable name
      `CWCopilot-Product-win-x64.zip`.

## Verified evidence

The following checks were rerun against the current source tree:

- `dotnet test tests/CWCopilot.VirtualEtherTests/CWCopilot.VirtualEtherTests.csproj --no-restore -v:minimal`
  — 8 passed, 0 failed. This covers shared-medium delivery, self-echo
  suppression, channel and mode isolation, fan-out, collisions, STOP during
  TX, restart isolation, orphaned TX cleanup, and the absence of hardware
  dependencies in Virtual Agent.
- `dotnet test tests/CWCopilot.IntegrationTests/CWCopilot.IntegrationTests.csproj --no-restore --filter "FullyQualifiedName~MutualVirtualQsoAcceptanceTests|FullyQualifiedName~VirtualAgentContractVerificationTests|FullyQualifiedName~VirtualAgentTxSafetyVerificationTests|FullyQualifiedName~WebVirtualAgentClientTests" -v:minimal`
  — 12 passed, 0 failed. This covers mirrored two-station QSO completion,
  phase-by-phase STOP, production API parity, exclusive control lease, Web
  control, mid-TX STOP/disconnect/request-abort safety, and confirmed RX
  restoration.
- `dotnet test tests/CWCopilot.UnitTests/CWCopilot.UnitTests.csproj --no-restore --filter "FullyQualifiedName~QsoRobotTimelinePresenterTests|FullyQualifiedName~ReceivedTrafficShowsLocalizedAuthoritativeWorkedReason|FullyQualifiedName~CqRobotCooldownDisplaysLocalizedFailureReason|FullyQualifiedName~CopyableOperatorLogTemplatesMaterializeOnStaThread" -v:minimal`
  — 21 passed, 0 failed. This verifies the actual XAML binding for the
  worked-before reason, permanent band/time rendering, localized
  same-band/reserved/other-band states, and exchange/closing cooldown reasons
  in RU, EN, and DE.
- `dotnet test tests/CWCopilot.UnitTests/CWCopilot.UnitTests.csproj --no-restore --filter "FullyQualifiedName~DesktopInstanceContextTests|FullyQualifiedName~DesktopWindowPlacementTests|FullyQualifiedName~MainWindowVisualTemplateTests|FullyQualifiedName~UnappliedFrequencyDraftDoesNotReplaceConfirmedRadioState" -v:minimal`
  — 40 passed, 0 failed. This covers separate settings, credentials,
  diagnostics, simulation data, and window placement for named instances;
  absence of legacy injection controls in the production Desktop; confirmed
  radio state versus an unapplied frequency draft; and 760x600 WPF rendering
  at 96, 120, and 144 DPI (Windows 100%, 125%, and 150% scaling).
- A live 760x600 and maximized Desktop gate was completed with two Virtual
  Agents on one Virtual Ether. Control acquisition, immediate listening state,
  timed CW, waterfall activity, retry/cooldown, worked-before marker, and
  soft-stop to safe RX were observed through the normal Agent API. At 760x600
  the traffic card visibly showed the localized marker, authoritative `2 m`
  band, and local `27.07 00:01` previous-QSO timestamp without a hover action.
- Two Desktop processes were launched concurrently from the same executable as
  `--instance station-a` and `--instance station-b`. Their window titles,
  Agent endpoints, station names, settings, diagnostics, and persisted window
  roots remained independent.
- While the station-B Desktop remained connected to Agent B, a Web client was
  started on a separate local port against Agent A. Its production dashboard
  reported `agentEndpoint` `127.0.0.1:7441`; the Desktop continued to report
  Synthetic station B on Agent B. No direct decoded-CW injection route was
  involved.
- The four-agent Virtual Ether cases register stations A-D concurrently.
  The TX-safety integration cases cover STOP, request cancellation, client
  disconnect, and host shutdown, with observed RX restoration and no orphaned
  delivery.

The portable ZIP was rebuilt after all source and documentation gates passed.
Its contents were inspected for the six product executables, localized
resources, current documentation, and the absence of local settings,
diagnostics, logs, ADIF data, and debug symbols. A previously generated archive
is never accepted as evidence for a newer source tree.
