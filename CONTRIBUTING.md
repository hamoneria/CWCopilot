# Contributing

Keep changes focused. Use only synthetic identifiers such as `XX0TEST`, fictional locations and temporary paths. Keep hardware, paid providers, notification recipients and personal profiles out of automated tests.

For ordinary bugs, [open an issue](https://github.com/hamoneria/CWCopilot/issues/new) with the version, platform, steps to reproduce in training mode, expected result and actual result. Remove personal and station data. Follow the [security policy](SECURITY.md) to report vulnerabilities privately.

## Windows and browser checks

Use the [build prerequisites](README.md). Run from the repository root in PowerShell 7. A clean source ZIP needs an empty local Git repository for the scanner. Use `git init` in the extracted directory without a remote or a commit.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
./scripts/Test-PublicRepository.ps1
./scripts/Test-PublicSourceScanner.ps1
./scripts/Test-VerificationContour.ps1
./scripts/Test-PublicSourceRoundTrip.ps1
dotnet restore CWCopilot.sln
dotnet format CWCopilot.sln --verify-no-changes --no-restore
dotnet build CWCopilot.sln -c Release --no-restore
$previous = $env:CWCOPILOT_TEST_CULTURE
try {
    foreach ($language in 'ru-RU', 'en-US') {
        $env:CWCOPILOT_TEST_CULTURE = $language
        dotnet test CWCopilot.sln -c Release --no-build -m:1 --filter "FullyQualifiedName!~AnyInterfaceServerTests" -- xUnit.MaxParallelThreads=2
    }
} finally { $env:CWCOPILOT_TEST_CULTURE = $previous }
node --test tests/operator-web/audio.test.mjs tests/operator-web/protocol.test.mjs tests/operator-web/send.test.mjs
dotnet build tests/CWCopilot.DecoderBench -c Release
dotnet run --project tests/CWCopilot.DecoderBench -c Release --no-build
```

Each test assembly checks its own culture. Keep the German localization cases. The benchmark is outside the solution. Running it without arguments uses the synthetic corpus.

The filtered runs omit two all-interface server cases. Before release, run `dotnet test CWCopilot.sln -c Release --no-build` on an isolated Windows VM with no external network access. Record omissions explicitly.

## Android and training

```powershell
./android/gradlew.bat -p android --no-daemon --max-workers=1 lint test
./scripts/Publish-LocalPortable.ps1 -OutputDirectory ./artifacts/android-check -SkipDelivery
$build = Get-ChildItem ./artifacts/android-check -Directory -Filter 'release-*' | Sort-Object CreationTimeUtc -Descending | Select-Object -First 1
./scripts/Test-AndroidTrainingAcceptance.ps1 -Executable (Join-Path $build.FullName 'CWCopilot.exe')
```

Use a fresh output directory. With a populated cache, add `--offline` to Gradle and `-Offline` to the acceptance script. The two training classes require the unified EXE. Check the fresh JUnit XML for both classes and zero skipped cases. No phone or transceiver is required for these checks.
