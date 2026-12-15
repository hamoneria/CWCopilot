# Диагностика оборудования

Для обычной работы запустите `CWCopilot.exe`, выберите станцию и откройте вкладку оборудования. Приём, выбор диапазона, ограничения мощности и журнал доступны из панели оператора. Встроенный учебный эфир воспроизводит оба аппаратных пути. [Первый запуск](FIRST_RUN.md), [Xiegu X6100](XIEGU_X6100.md), [учебный эфир](SIMULATION.md)

Далее приведены сервисные команды из исходного проекта для отдельной диагностики оборудования разработчиком.

## Antenna profile and TX interlock

Allowed transmit bands belong to the private station profile under
`local/settings/station-profiles.json`. An empty list means default-deny: RX
remains available, while manual and automatic TX are rejected. The Agent checks
the active band when a robot is armed and again immediately before every
transmission. Changing the allowlist disarms the current robot arm.

Desktop exposes these values in station settings. The equivalent local CLI
command uses synthetic values:

```powershell
CWCopilot.Cli.exe settings ic7100 set --tx-bands "20 m,2 m"
```

The list describes the connected antenna system, not the radio's capabilities.
Update it before TX whenever the antenna system changes.

## Device discovery

```powershell
dotnet run --project src/CWCopilot.Cli -- devices serial
dotnet run --project src/CWCopilot.Cli -- devices audio
```

`devices serial` only lists port names. It neither opens a port nor writes data.
`devices audio` lists active WASAPI input/output endpoints and marks system
defaults. Internal device IDs are intentionally omitted and must not be posted
without anonymization.

## Icom CI-V

A frame has this structure:

```text
FE FE <destination> <source> <command> <data...> FD
```

IC-7100 defaults:

- transceiver address `0x88`;
- controller address `0xE0`;
- read frequency `0x03`;
- read mode `0x04`;
- set frequency `0x05`;
- set mode/filter `0x06`;
- read/set SQL `0x14`, subcommand `0x03`.

The automated CLI commands do not expose PTT, TX, or CW keying. DTR and RTS are
disabled.

### Удалённое чтение индикаторов IC-7100

По таблице CI-V из IC-7100 Full Manual, раздел 20, страницы 20-3 и 20-4, запрос `0F` без данных читает SPLIT/DUP, `15 11` читает Po, `15 12` читает КСВ. Шкала регулировки `14 0A` используется независимо. Для Po используются опорные точки 0, 143 и 213 (0%, 50% и 100%), для КСВ 0, 48, 80 и 120 (1, 1,5, 2 и 3 соответственно). Между ними выводится линейная оценка. Верхние значения обозначаются знаком ≥.

В ответе состояния станции необязательное поле `radio.splitMode` описывает режим VFO, `txMeter` содержит пиковые отсчёты, число измерений и время последнего опроса. Подробнее в [инструкции](FIRST_RUN.md).

## CW preflight and controlled TX

The IC-7100 Full Manual documents:

- `0x16/0x47`: Break-In;
- `0x14/0x0C`: key speed, 6–48 WPM;
- `0x17`: a CW message up to 30 ASCII characters;
- `0x17` payload `0xFF`: stop the current message.

This command performs read-only checks:

```powershell
dotnet run --project src/CWCopilot.Cli -- radio cw-preflight ic7100 --port COM999 --baud 19200
```

`Icom7100CwKeyer` saves mode/filter, Break-In, and key speed before TX. It sends
stop and restores all values after completion, cancellation, or failure.
Hardware keying is inaccessible to ordinary application paths until an explicit
interlocked scenario validates the frequency and confirmation. Diagnostic
`radio transmit-test ic7100` and manual `radio send-cw ic7100` remain separate,
explicit commands and are never invoked by a robot.

## Read-only IC-7100 probe

```powershell
dotnet run --project src/CWCopilot.Cli -- radio probe ic7100 --port COM999 --baud 19200
```

`COM999` is synthetic. The probe handles USB echo, reads only frequency/mode,
and stores the result in private `local/diagnostics`. Real station parameters
remain in ignored settings. `settings ic7100 show` deliberately omits the
internal WASAPI ID.

## USB audio

```powershell
dotnet run --project src/CWCopilot.Cli -- audio probe --input 1 --seconds 10
```

The input number comes from `devices audio`. The probe writes a private WAV and
a log with the negotiated WASAPI format, peak/RMS levels, and clipped-sample
count. It does not print the endpoint ID.

## Combined receive/audio probe and monitor

```powershell
dotnet run --project src/CWCopilot.Cli -- radio receive-audio-probe ic7100 --port COM999 --baud 19200 --input 1 --seconds 10
dotnet run --project src/CWCopilot.Cli -- radio receive-audio-probe ic7100 --port COM999 --input 1 --seconds 600 --frequency-hz 145500000 --mode FM
dotnet run --project src/CWCopilot.Cli -- radio monitor ic7100 --port COM999 --input 1 --frequency-hz 145500000 --mode FM --seconds 600
```

`--frequency-hz` and `--mode` must be provided together. Supported modes are
`CW`, `CWReverse`, `USB`, `LSB`, `AM`, and `FM`. Morse carried as an audio tone
inside an FM channel requires radio mode `FM`.

The automatic probe saves the current radio state, opens SQL temporarily, and
checks 21 points across ±5 kHz for a stable 300–1200 Hz tone. Every state change
requires CI-V acknowledgement and read-back. Frequency, mode, filter, and SQL
are restored in a protected `finally` path. Close other CAT/audio applications
before starting.

The monitor analyzes overlapping windows and emits the most complete decoded
message without duplicates. `Ctrl+C` stops it and restores the radio. Received
text, WAV files, and CAT traces are private diagnostics.

Private recordings can be reprocessed without a radio:

```powershell
dotnet run --project src/CWCopilot.Cli -- audio analyze --wav local/diagnostics/example.wav
dotnet run --project src/CWCopilot.Cli -- audio decode --wav local/diagnostics/example.wav
```

The current deterministic decoder targets clean machine-generated CW. Weak,
fading, or hand-keyed signals require validation against appropriately
anonymized real recordings.

## Hardware-test rules

1. Tests do not open a real COM port by default.
2. Hardware checks require an explicit command.
3. TX is available only through an interlocked path.
4. CAT traces and recordings remain private until reviewed and anonymized.
5. USB disconnect must not leave the radio in an unknown state.

Protocol source: the official IC-7100 Full Manual, “Remote jack (CI-V)
information”.
