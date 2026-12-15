> Для единого CWCopilot.exe используйте [профили продукта](PRODUCT_PROFILES.md). Ниже сохранено описание прежних компонентов для совместимости и диагностики.

# Private CWCopilot data

CWCopilot never stores live settings, logs, diagnostics, or secrets in Git.

## Portable distribution

A portable build stores machine and user data next to the executables:

- `local/settings`: Agent, station, Desktop, and AI settings;
- `local/logbook`: private ADIF logs;
- `local/diagnostics`: private reports and metadata-only audit journals.

`desktop-connection.json` contains named connection nodes and the selected node
ID. Each node describes only how to reach an Agent; credentials remain in
Windows Credential Manager.

`station-profiles.json` belongs to the Agent and contains the active profile ID
and named station profiles. A profile groups operator/QTH data, radio model,
CAT/COM settings, USB audio input, allowed TX bands, and per-band power limits.
Legacy `ic7100.json` and `operator.json` are migrated atomically into the
`default` profile and then mirror its active values for compatibility.

Desktop remembers frequency, mode, SQL, and preferred RF power per band and per
node/station combination. The filename contains only a short one-way identifier;
the network address is not embedded. LAN, VPN, and tunnel choice do not alter
station radio preferences.

WPM and CW rhythm (`even` or `humanized`) are global operator preferences. They
do not depend on band, radio, or operating mode. A per-transmission random timing
seed is not persisted.

The Agent enforces an allowed-band list and a maximum `0–255` RF power value per
band. All clients and all operating modes share this hardware-side ceiling. A
legacy allowed band without an explicit value receives the conservative
`25/255` ceiling.

The `default` profile continues to use `cwcopilot.adi`. Other profiles use
`cwcopilot-<profile-id>.adi`. Deleting a station profile never deletes its log.

## Installed distribution

The installer places an empty `.cwcopilot-installed` marker beside the
executables. When present, data is separated by responsibility:

- Agent machine settings, hardware profile, ADIF, and diagnostics:
  `%ProgramData%\CWCopilot\Agent`;
- Desktop connection settings, per-band preferences, AI settings, and Desktop
  diagnostics: `%LocalAppData%\CWCopilot\Desktop`;
- API keys and access credentials: Windows Credential Manager only.

The marker contains no installation identifiers or settings. Users should not
create or delete it manually.

