# CWCopilot

[Русская версия](README.ru.md) · [RC7 notes](docs/RC7.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)

[Download RC7 for Windows and Android](https://github.com/hamoneria/CWCopilot/releases/tag/v1.0.0-rc.7) · [Report a bug](https://github.com/hamoneria/CWCopilot/issues/new)

CWCopilot is a Windows 10/11 x64 application for amateur Morse radio. It decodes CW from USB audio, displays the waterfall, tone, timing and speed, guides a contact and records completed QSOs in ADIF. The Windows station owns CAT and audio. The desktop, browser and [Android client](android/README.md) share its session.

## Try a contact without radio hardware

1. Start `CWCopilot.exe`, choose **Create training room** and open the training panel. Keep both stations in training mode.
2. Start a receive exercise or open a second station. Each station has its own synthetic operator and logbook. They exchange simulated audio and decode it independently.
3. On the first station take control, select semi-automatic mode and prepare CQ. Review the draft. **Send** or Ctrl+Enter starts it immediately.
4. Take control of the second station, select the received call, review the proposed reply and send it. Follow the exchange and check the logbook. Try adding noise or fading.

See the [simulation guide](docs/SIMULATION.md) and [first run](docs/FIRST_RUN.md). Detailed operator guides are currently in Russian.

## Choose a setup

- **Local station** runs the station and desktop together. Closing that window shuts down its server.
- **Station server** stays in the tray. Connect a remote desktop client, a browser at `/operator/` or an Android client. Clients start as observers. One operator at a time holds control. Use a trusted LAN or VPN for cleartext access. Use HTTPS for untrusted networks. See [remote operation](docs/REMOTE_MODE.md).
- **Manual** lets you type a message. **Semi-automatic** proposes editable replies. **QSO robot** follows a formal exchange. **AI robot** can also use an optional conversation provider. A server robot can continue after a client disconnects. Check the station status before leaving it unattended.
- For hardware operation configure the operator, radio, audio devices and band limits. The IC-7100 uses its built-in keyer. The [X6100](docs/XIEGU_X6100.md) uses USB audio output and CAT. Check the setup and your authorization before any on-air operation. A TX to RX transition alone does not establish that RF reached another receiver.

## Build locally

Use Git, PowerShell 7 and .NET SDK 10.0.301 with the roll-forward policy in [global.json](global.json). The portable product includes its runtime. Node.js 24 runs the browser tests. For Android 6.0 or later use JDK 21, the Android SDK 36 platform, build tools 36.0.0 and the included wrapper. Set `JAVA_HOME` and `ANDROID_HOME`. A first build needs access to package repositories or a populated cache. No operator profile, service credentials or release keystore are required for a debug build.

```powershell
dotnet restore CWCopilot.sln
dotnet build CWCopilot.sln -c Release --no-restore
./scripts/Publish-LocalPortable.ps1 -ReleaseVersion 1.0.0-rc.7 -BuildInstaller -InstallerVersion 0.99.7 -SkipDelivery
./android/gradlew.bat -p android :app:assembleDebug
```

Look in `artifacts/product-unified/win-x64` and `android/app/build/outputs/apk/debug`. See [verification](CONTRIBUTING.md) for all test commands. Keep personal profiles, logs, recordings, diagnostic data and keys outside the source snapshot.

## Verify the candidate

Run `Get-FileHash -Algorithm SHA256 .\CWCopilot.exe` in the download folder. Compare the entire hash with the matching filename in a trusted copy of `SHA256SUMS.txt`. Repeat for the installer, ZIP or APK you intend to use. Windows packages lack Authenticode signatures. Checksums check integrity only. The application's [update signature checks](docs/UPDATES.md) are separate.

RC7 is a preview. Simulated tests do not establish on-air decoder accuracy, hardware compatibility or long-term reliability. Verify each target setup separately. External [AI](docs/AI_ROBOT.md) and [notification](docs/NOTIFICATIONS.md) services are optional. Providers can receive message content and charge for usage. Leave them disabled for training.

[Privacy](docs/PRIVACY.md) · [MIT license](LICENSE)
