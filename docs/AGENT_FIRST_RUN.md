> Для единого CWCopilot.exe используйте [профили продукта](PRODUCT_PROFILES.md). Ниже сохранено описание прежних компонентов для совместимости и диагностики.

# First CWCopilot Agent check with an IC-7100

This package verifies the process architecture: a separate headless Agent owns
the COM port while CLI controls it through a local API. The basic CAT check is
entirely read-only. A separate monitor scenario changes receiver parameters
only and always restores them; it contains no PTT or transmit commands.

## Included behavior

- Both executables are self-contained; .NET does not need to be installed.
- Startup runs `doctor` checks for Windows, architecture, COM, and USB audio.
- Normal Agent startup listens only on `127.0.0.1:7310` and is not reachable
  from the network.
- `Start-CWCopilot-Agent-Remote.cmd` listens on IPv4 interfaces with a required
  access token and is intended for a VPN. See `README-REMOTE-MODE.md`.
- The CAT session opens only after an explicit connect command.
- DTR and RTS are disabled.
- Agent console output is also written to the private
  `local/diagnostics/cwcopilot-agent-*.log`.
- The saved profile is read from `local/settings/ic7100.json`.

If `doctor` cannot find a required device or driver, startup stops and writes
recommendations to the log. Unknown drivers are never installed automatically
without operator confirmation.

## Preparation

Extract the new ZIP **over the same directory** used for earlier tests. The
`local` directory is not removed and is never included in the ZIP, so the real
COM port, audio input, and other local values remain available. Close JTDX and
other applications that may use the transceiver COM port.

## Read-only test

1. Power on the IC-7100 and connect USB.
2. Start `Start-CWCopilot-Agent.cmd` and keep its window open.
3. Wait for the line that says it is listening on `http://127.0.0.1:7310`.
4. Run `Connect-Icom7100.cmd`.
5. Expect `Radio: Connected` with the current frequency and mode.
6. Wait 10–15 seconds and run `Refresh-Agent-Status.cmd`.
7. Run `Disconnect-Icom7100.cmd`.
8. Return to the Agent window and press `Ctrl+C`.

If anything fails, run `Emergency-Stop.cmd` first and then stop the Agent with
`Ctrl+C`. Keep the new `cwcopilot-agent-*.log` in the project's private
`local/diagnostics` directory for analysis.

## Continuous reception of a known beacon

After the read-only CAT check succeeds:

1. Start `Start-CWCopilot-Agent.cmd` and leave the Agent running.
2. Start `Start-Icom7100-Beacon-Monitor.cmd`.
3. The Agent connects CAT, applies the configured test frequency and mode,
   filter 1 and open SQL, then opens the saved USB audio input.
4. Keep the monitor open. Decoded messages appear there and in the private
   Agent log. During beacon silence the Agent writes an RMS/peak heartbeat
   every 30 seconds.
5. After a message is received or enough observation time has passed, press
   `Ctrl+C` in the monitor window.
6. Run `Stop-Icom7100-Beacon-Monitor.cmd`. It stops the audio pipeline, restores
   the original frequency, mode, filter, and SQL, and releases the COM port.

If normal shutdown fails, `Emergency-Stop.cmd` performs the same high-priority
stop/restore without a control lease.

You can finish immediately after `CW decoded`. If no message appears, 10–15
minutes is sufficient for diagnosis: the heartbeat distinguishes beacon
silence from absent or excessively quiet audio.

The `CW detector heartbeat` contains no audio or text, only counters:

- `stable-tone 0` — no stable tone was found in analysis windows;
- `stable-tone > 0`, `keyed-envelope 0` — a tone or interference was present
  without clear telegraph keying;
- `keyed-envelope > 0`, `decoded-candidate 0` — CW-like activity was detected
  but could not be converted into characters;
- `decoded-candidate > 0` — one or more windows contained recognizable CW;
  final text is still published only through a separate `CW decoded` event.

Framework health/status polling logs are suppressed, so long monitoring
sessions do not create large volumes of routine service messages.

Neither the ZIP nor the repository contains real callsigns, COM ports, WASAPI
endpoint identifiers, audio recordings, or diagnostic logs.

## Separate QSO-robot TX test

Normal `Start-CWCopilot-Agent.cmd` and `Start-CWCopilot.cmd` disable automatic
TX capability. Only after a separately approved hardware test:

1. Close the normal Agent, Desktop, JTDX, and all other CAT/audio owners.
2. In **Desktop → Settings**, mark only bands on which the connected antenna
   actually permits TX. An empty list keeps RX available but blocks all TX.
3. Start `Start-CWCopilot-Agent-QsoRobot-Test.cmd`. Its capability exists only
   in that process and does not itself enable TX.
4. In another window run `Run-QsoRobot-Tx-Test.cmd`.
5. Review the proposed low WPM and power, enter a permitted clear CW frequency,
   and one short message containing the local station's callsign.
6. The command creates an arm lasting at most 90 seconds and exactly one
   message. The Agent rechecks lease, CW segment, WPM, power, TX→RX, and
   restoration.
7. After TX, CLI verifies that USB audio resumes and unconditionally issues
   STOP. Close the special Agent; the permission is not persisted.

On error or uncertainty, run `Emergency-Stop.cmd` immediately. Do not start the
full QSO robot until the one-message test and its logs have been reviewed.

After that test is confirmed, `Run-QsoRobot-Live-Test.cmd` runs one bounded
standard QSO. It requires a permitted clear CW frequency and the exact
`QSO_ROBOT_TX_ARM` phrase, works with one decoded correspondent, allows no more
than three automatic transmissions, and ends after one QSO or timeout. Every
transmission is flushed immediately as metadata-only audit data in
`local/diagnostics`; received and transmitted text is excluded.

`Run-CqRobot-Live-Test.cmd` is the outbound variant. After the same explicit
arm, it starts CW reception. It answers a decoded foreign CQ, or after a quiet
period sends up to three of its own CQ calls and waits for an addressed reply
after each. Without a reply it returns to extended RX and later begins another
series. It exits on QSO, STOP, interlock, total timeout, or TX limit. Lease and
hardware arm are renewed in short windows of no more than five minutes and five
messages within the explicitly confirmed session.

On a normal timeout or TX limit, auto-TX is disarmed and the lease is released,
but CAT and USB-audio reception stay active in manual mode. Decoding and the
operator log continue without automatic replies until an explicit STOP. This
protects against decoded activity; it is not a complete channel-busy detector,
so the operator must still verify that the frequency is clear before starting.

On a remote computer use normal `Start-CWCopilot.cmd` and the **CQ robot** mode.
Desktop prominently shows RX/TX, series number, countdown, and CQ count. Arm
uses a separate dialog and the red STOP button remains available throughout.
Capability does not itself enable TX and remains off when the Agent executable
is started directly.

**CW traffic** shows received and confirmed transmitted messages as separate
RX/TX rows with newest first. During TX, the main editor displays the actual
current text and becomes read-only. That operator-facing text remains in GUI
memory and is not added to technical diagnostics or metadata-only audit.

The central three-line live player shows character progress, Morse, and a timed
status bar. It is neutral gray in RX and turns red only after hardware-confirmed
TX. Reaching 100% means the keying plan has ended. The player returns to neutral
gray after RX confirmation but remains visible.

If the operator presses STOP during TX, Desktop shows the interrupted attempt
and RX restore result. Metadata-only audit stores only cancellation, planned
character count, and restore state—never CW text.
`Start-CWCopilot-CqRobot-Test.cmd` remains only as a compatibility diagnostic
launcher for older procedures.

