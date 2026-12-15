# CWCopilot Web

`Start-CWCopilot-Web.cmd` starts a local Agent when needed and opens
`http://127.0.0.1:7320/`. The Web host is loopback-only; do not expose it through
Windows Firewall or publish it to the Internet.

`Start-CWCopilot-Web-Remote.cmd` connects the local Web frontend to an Agent
beside the radio. It reuses the protected address and credential configured for
Remote Desktop. Use `Reconfigure-CWCopilot-Web-Remote.cmd` to replace them.

For a RustDesk TCP tunnel, keep the tunnel open and enable the compatibility
relay. Direct LAN/VPN connections do not use that relay.

The browser never receives the Agent credential or handoff claim secret. Both
remain inside `CWCopilot.Web.exe`. Mutating commands also require a same-origin
request header. Closing the Web console stops only the Web process; a remote
Agent continues running.

Technical logs are private `local/diagnostics/cwcopilot-web-*.log` files. They
exclude credentials and decoded CW text.

Web connects as an observer. **Take control** acquires a free lease. If another
client owns the radio, it becomes **Request control** and requires explicit
approval or denial by the current operator. STOP remains available without a
lease.

Manual CW TX requires the lease. **Preview** never keys the transmitter.
**Send** validates the CW segment, station antenna allowlist, WPM, RF level,
text, and duration, then requires explicit confirmation. Red progress begins
only after the Agent reports physical TX. Errors, timeouts, and closing an
active Web session request STOP/restore.

The semi-automatic assistant analyzes locally decoded CW in memory and prepares
an editable reply in the regular TX editor. It never sends without **Send** and
confirmation. Unknown callsign characters (`?`) are not guessed. A confirmed
closing phase is written to the Agent's private ADIF log.

The QSO robot uses the same bounded runner as Desktop and CLI. Wait-only mode
does not initiate CQ. Periodic-CQ mode adds bounded CQ series after a quiet
interval. ARM preview never keys TX. Starting requires the `robot` role, the
control lease, and a separate confirmation containing all limits. Robot STOP
and global STOP remain independent of normal control commands.

The timeline is memory-only and newest-first. All settings, logs, and
diagnostics stay under ignored private storage.
