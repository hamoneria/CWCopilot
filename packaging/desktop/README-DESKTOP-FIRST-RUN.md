# First run of CWCopilot Desktop

1. Extract the archive into a separate local directory on the Windows computer
   beside the transceiver. Do not run it directly from the ZIP.
2. Close applications that may use the radio's CAT port or USB audio input.
3. For normal local operation, start `CWCopilot.Desktop.exe`.
4. The startup window checks components and the saved private profile, starts
   the Agent invisibly if needed, and opens the main GUI. Agent and Desktop
   startup/runtime logs are written under `local/diagnostics`; no console is
   required.
5. Verify frequency, mode, and SQL in Desktop. **Start receiving** connects CAT,
   configures RX, and starts USB audio.
6. Finish with **Stop and restore**. Closing Desktop after it started reception
   also sends a bounded STOP request.

`Start-CWCopilot.cmd` remains temporarily as a compatibility diagnostic path
for older test packages.

Remote setup is available in the GUI. Start
`CWCopilot.Desktop.exe --configure` or select **Settings → Connection**, choose
a remote Agent, and enter its HTTP address and access token. Enable RustDesk
compatibility only for a local TCP-tunnel port created by RustDesk. The token is
stored in Windows Credential Manager and the internal relay lives only while
Desktop is open. `Start-CWCopilot-Remote.cmd` remains for compatibility.

For radio-free operation, start the shared `CWCopilot.Simulator.exe` and a
separate `CWCopilot.VirtualAgent.exe` instance for every simulated station.
Create a normal connection node that points to the required Virtual Agent.
Desktop uses the same Agent 1.0 contract, timings, visualization, lease, QSO,
and logbook workflow as a hardware station. It has no special simulator button
or correspondent window. Virtual TX cannot reach radio hardware.

Multiple Desktop windows can use separate private configuration spaces:

```powershell
CWCopilot.Desktop.exe --instance station-a
CWCopilot.Desktop.exe --instance station-b
```

## AI setup

The **AI robot setup** panel in Settings includes an **Offline check** that uses
synthetic data only, makes no network request, and cannot reach TX. **Test API**
sends one synthetic request through the selected adapter; a cloud provider may
account for it as a minimal paid request. The result excludes model output,
credentials, and profile text.

The headless AI robot has a separate red gate in Settings. It is off by default
and does not enable TX by itself. The user enters their own API key into a
masked field; it is stored in Windows Credential Manager and never written to
files or logs. Local Ollama, LM Studio, and llama.cpp endpoints normally need
no key but still require a model name.

**AI assistant (preview)** in the main window creates only an editable
suggestion for a message containing both callsigns. Network AI requires the
separate preview permission, which is off by default. Preview does not initiate
TX: sending remains a normal manually confirmed operation through all Agent
interlocks.

The experimental headless `agent robot ai` command is separate from the GUI. It
requires an exact correspondent callsign, confirmation
`AI_ROBOT_TX_AUTHORIZED`, a 1–3 message limit, and Agent arm. It always finishes
with STOP. This path has been verified only against a synthetic Agent; do not
use it with real TX before a separately agreed hardware test.

## TX safety

Manual TX is experimental. Use it only in a deliberate test with a dummy load
or a correctly matched antenna and with any external amplifier disabled.
Before each message Desktop shows frequency, WPM, RF level, and full text. The
Agent rechecks the lease, operator profile, CW segment, physical TX→RX
transition through CI-V, and radio restoration. The GUI shows elapsed time and
automatically requests STOP/restore if the operation exceeds its calculated
deadline. Automatic TX starts disarmed and needs a separate bounded arm.

Before the first TX, open **Settings** and mark only bands permitted for the
currently connected antenna. An empty list keeps RX working but blocks all TX.
Changing the list immediately disarms the QSO robot.

## Semi-automatic mode

Desktop interprets decoded text, tracks standard-QSO phases, and places an
explainable suggestion in the normal editable TX field. A response of at most
120 characters and 45 seconds is split into hardware blocks of at most 30
characters. Every block requires a confirmed TX→RX transition. The entire
response starts only after explicit operator confirmation.

Adjacent short decoder fragments are combined inside the current phase. A
callsign containing unknown `?` characters is never guessed and is not used to
prepare a reply; wait for a more reliable decode or enter text manually.

**Call CQ** starts CW reception, creates a general call using the saved callsign,
and opens normal manual-TX confirmation. After transmission, Desktop listens
for a reply addressed to the local callsign and continues a standard QSO. The
button does not start the QSO robot or repeat CQ automatically.

## QSO robot

The QSO robot is disarmed during normal startup. Select **QSO robot**, choose
either **Reply to CQ only** or **Reply and call CQ periodically**, review the
limits, and select **START QSO ROBOT**. Only a separate prominent arm dialog
grants one bounded Agent session. STOP, Agent shutdown, lease expiry, timeout,
or a limit revokes it immediately. After a completed QSO the ADIF record is
written and the robot returns to waiting for another CQ. The reply-only
strategy programmatically prohibits outgoing CQ and disables its scheduling
fields.

`Start-CWCopilot-Agent-QsoRobot-Test.cmd` and
`Run-QsoRobot-Tx-Test.cmd` remain for low-level hardware diagnostics and are
not required for normal GUI operation.

`Run-QsoRobot-Live-Test.cmd` is a separate one-QSO test with at most three
automatic messages and four minutes total. Do not use it as a normal operating
mode: a matching CQ may trigger TX immediately after arm.

`Run-CqRobot-Live-Test.cmd` is an outbound RX patrol. It answers a decoded
foreign CQ or, after silence, sends up to three CQ calls. Without a reply it
returns to long RX and later starts another series. The session is limited by
time and TX count; lease and arm are granted in windows of at most five minutes
and five messages. Decoded activity is not a complete clear-frequency check.

On a normal timeout or total TX limit, automatic transmission is disarmed while
CAT/USB-audio reception and the operator log continue without automatic
responses. The large STOP button stops reception and restores original radio
state.

## Local and remote operation

For Desktop and Agent on different computers over an existing VPN, run
`Start-CWCopilot-Agent-Remote.cmd` beside the radio and
`Start-CWCopilot-Remote.cmd` on the operator computer. The Agent creates
separate `VIEWER`, `OPERATOR`, and `ROBOT` access tokens and stores them
encrypted. Desktop stores the selected token in Windows Credential Manager;
automatic TX needs `ROBOT`. Never expose the port directly to the Internet.
See `README-REMOTE-MODE.md` for connection-loss behavior.

For a RustDesk TCP tunnel, forward a local port to `localhost:7310` beside the
radio and start `Start-CWCopilot-Remote.cmd`. The launcher enables a local
compatibility relay and strips RustDesk's transport prefix; tokens and request
bodies are not logged.

Desktop initially connects as an observer. Status and decoded events are
visible immediately, but hardware controls are enabled only after **Take
control**. The Agent allows one control lease and displays its owner and expiry.
**Release** returns Desktop to observation, while STOP is always available. The
QSO robot uses the same Desktop lease and cannot start from an observer.

## Operator interface

QSO-robot mode prominently shows active state, RX/TX, series number, countdown,
and CQ count. A separate dialog lists every limit before arm; the large red STOP
button remains available throughout. The older
`Start-CWCopilot-CqRobot-Test.cmd` is retained only for compatibility.

The **NOW** card clearly distinguishes RX and TX, displays full current CW text
during transmission, and shows the next step with an expandable session plan.
The center of **CW traffic** always contains a compact three-line live player:
text, Morse, and a status/time bar. It is neutral gray in RX and shows prepared
or last text. After physical TX confirmation the block and bar turn red:
transmitted text becomes white, the current character red, and the remainder
stays gray. After calculated keying ends, Desktop waits separately for confirmed
RX and then returns the persistent player to neutral gray.

Routine audio/status events do not move the next-CQ deadline. A real decoded CW
fragment postpones the local CQ series and keeps RX active. Timeline and CW
traffic show newest items first. They follow updates while scrolled to the top;
scrolling down disables follow mode until the user returns to the top.

CW traffic uses distinct RX/TX badges. During robot TX the actual text also
appears in the main TX field, which is temporarily read-only. Operator-facing
message text is not copied into technical logs or metadata-only audit.

The Agent remains running after Desktop closes so CLI or a later GUI session can
reuse it. To stop the Agent, first select STOP in the GUI or run
`Emergency-Stop.cmd`, then close its minimized window.

Real COM ports, WASAPI endpoints, callsigns, received text, settings, and logs
remain under `local/`. Never add that directory to Git or publish its contents.
