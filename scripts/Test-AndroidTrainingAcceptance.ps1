[CmdletBinding()]
param([Parameter(Mandatory)][string]$Executable, [switch]$Offline)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repository = Split-Path -Parent $PSScriptRoot
$executablePath = (Resolve-Path -LiteralPath $Executable).Path
if ([IO.Path]::GetFileName($executablePath) -ne 'CWCopilot.exe') {
    throw 'Нужен проверенный единый CWCopilot.exe, а не отдельный Agent/Simulator.'
}
$buildId = (Get-FileHash -LiteralPath $executablePath -Algorithm SHA256).Hash
$runId = [guid]::NewGuid().ToString('N')
$runRoot = Join-Path $repository "local/diagnostics/android-training-acceptance/$runId"
$dataRoot = Join-Path ([IO.Path]::GetTempPath()) "cwcopilot-android-training-$runId"
$profileId = [guid]::NewGuid().ToString('N')
$null = New-Item -ItemType Directory -Path $runRoot, (Join-Path $dataRoot 'settings') -Force
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
try { $listener.Start(); $port = $listener.LocalEndpoint.Port } finally { $listener.Stop() }
$origin = "http://127.0.0.1:$port"
@{ version = 1; revision = 1; selectedId = $profileId; profiles = @(@{
    id = $profileId; name = 'Synthetic Android acceptance'; role = 'Local'; training = $true
    hostsTrainingRoom = $true; port = $port; serverUrl = $origin; allowNetwork = $false
    accessMode = 'TrustedNetwork'
}) } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $dataRoot 'settings/launch-profiles.json')
$operatorDirectory = Join-Path $dataRoot "training/$profileId/settings"
$null = New-Item -ItemType Directory -Path $operatorDirectory -Force
@{ Callsign = 'XX9TEST' } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $operatorDirectory 'operator.json')

$start = [Diagnostics.ProcessStartInfo]::new($executablePath)
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WorkingDirectory = $runRoot
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
foreach ($argument in @('--server-host', '--launch-profile', $profileId, '--data-root', $dataRoot)) {
    [void]$start.ArgumentList.Add($argument)
}
$server = $null
$verifiedTraining = $false
$summary = [ordered]@{ trainingVerified = $false; gradleExitCode = $null; serverExitCode = $null; tests = @() }
$http = [Net.Http.HttpClient]::new()
$http.Timeout = [TimeSpan]::FromSeconds(5)
$http.DefaultRequestHeaders.Add('X-CWCopilot-Client-Instance', 'synthetic-android-ci')
function Read-Station([string]$Path) {
    $response = $http.GetAsync($origin + $Path).GetAwaiter().GetResult()
    try {
        [void]$response.EnsureSuccessStatusCode()
        return $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    } finally { $response.Dispose() }
}
try {
    $server = [Diagnostics.Process]::Start($start)
    $stdout = $server.StandardOutput.ReadToEndAsync()
    $stderr = $server.StandardError.ReadToEndAsync()
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        if ($server.HasExited) { throw 'Учебный сервер завершился до проверки готовности.' }
        try {
            $health = Read-Station '/api/v1/health'
            $settings = Read-Station '/api/v1/settings'
            # При несоответствии не отправляем ни STOP, ни другую изменяющую команду.
            if (-not $settings.isTraining -or $health.capabilities -notcontains 'simulation' -or
                $health.buildId -ne $buildId -or $settings.operator.callsign -ne 'XX9TEST') {
                throw 'Сервер не соответствует отдельной учебной установке и выбранной сборке.'
            }
            $verifiedTraining = $true
            $summary.trainingVerified = $true
            break
        } catch [Net.Http.HttpRequestException] { }
        catch [Threading.Tasks.TaskCanceledException] { }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    if (-not $verifiedTraining) { throw 'Учебный сервер не подтвердил готовность.' }

    $testClasses = @('AgentTrainingSseIntegrationTest', 'StationTrainingAcceptanceTest')
    $testTask = 'testDebugUnitTest'
    $testResults = Join-Path $runRoot "test-results/$testTask"
    $initScript = Join-Path $runRoot 'acceptance.gradle'
    # Уникальный каталог исключает чтение XML от прежнего запуска или другой задачи.
    @'
import org.gradle.api.tasks.testing.Test
gradle.projectsEvaluated {
    gradle.rootProject.allprojects { project ->
        project.tasks.withType(Test).configureEach {
            if (name == System.getProperty('cwcopilot.acceptance.task')) {
                reports.junitXml.outputLocation.set(new File(System.getProperty('cwcopilot.acceptance.results')))
                outputs.upToDateWhen { false }
            }
        }
    }
}
'@ | Set-Content -LiteralPath $initScript
    $gradleArguments = @('-p', (Join-Path $repository 'android'), ":app:$testTask",
        "-PtrainingOrigin=$origin", '--no-daemon', '--max-workers=1', '--init-script', $initScript,
        "-Dcwcopilot.acceptance.task=$testTask", "-Dcwcopilot.acceptance.results=$testResults")
    if ($Offline) { $gradleArguments += @('--offline', '-Pkotlin.compiler.execution.strategy=in-process') }
    if (-not $env:GRADLE_OPTS) { $gradleArguments += '-Dorg.gradle.jvmargs=-Xmx1536m -Dfile.encoding=UTF-8' }
    foreach ($testClass in $testClasses) {
        $gradleArguments += @('--tests', "app.cwcopilot.mobile.core.network.$testClass")
    }
    # Две JVM-проверки настоящего транспорта, без AVD и подключённых телефонов.
    & (Join-Path $repository 'android/gradlew.bat') @gradleArguments *> $null
    $summary.gradleExitCode = $LASTEXITCODE
    if ($LASTEXITCODE -ne 0) { throw 'Приёмка Android не прошла; сведения сохранены в локальном диагностическом отчёте.' }
    foreach ($testClass in $testClasses) {
        $reportPath = Join-Path $testResults "TEST-app.cwcopilot.mobile.core.network.$testClass.xml"
        if (-not (Test-Path -LiteralPath $reportPath -PathType Leaf)) { throw "Не создан свежий JUnit XML: $testClass." }
        try { [xml]$report = Get-Content -LiteralPath $reportPath -Raw }
        catch { throw "Некорректный JUnit XML: $testClass." }
        $summary.tests += @{ name = $testClass; count = [int]$report.testsuite.tests
            failed = [int]$report.testsuite.failures; errors = [int]$report.testsuite.errors; skipped = [int]$report.testsuite.skipped }
        if ([int]$report.testsuite.tests -lt 1 -or [int]$report.testsuite.failures -ne 0 -or
            [int]$report.testsuite.errors -ne 0 -or [int]$report.testsuite.skipped -ne 0) {
            throw "Проверка $testClass пропущена или завершилась ошибкой."
        }
    }
    Write-Host 'Android: штатные учебные PCM/SSE и сессия станции проверены.'
} finally {
    if ($server) {
        if (-not $server.HasExited) {
            if ($verifiedTraining) {
                try {
                    $response = $http.PostAsync($origin + '/api/v1/control/stop', $null).GetAwaiter().GetResult()
                    try { [void]$response.EnsureSuccessStatusCode() } finally { $response.Dispose() }
                } catch { Write-Warning 'Не получен ответ STOP от собственной учебной станции.' }
            }
            # Штатное завершение именно созданного профиля; никакого поиска чужих процессов.
            $identity = [IO.Path]::GetFullPath($dataRoot).ToUpperInvariant() + '/' + $profileId
            $eventName = 'Local\CWCopilot-server-' + [Convert]::ToHexString(
                [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identity)))
            try {
                $shutdown = [Threading.EventWaitHandle]::OpenExisting($eventName)
                try { [void]$shutdown.Set() } finally { $shutdown.Dispose() }
            } catch [Threading.WaitHandleCannotBeOpenedException] { }
            if (-not $server.WaitForExit(10000)) { $server.Kill($true); $server.WaitForExit() }
        }
        # Сырые stdout/stderr не становятся переносимым отчётом с путями и stack trace.
        $null = $stdout.GetAwaiter().GetResult()
        $null = $stderr.GetAwaiter().GetResult()
        $summary.serverExitCode = $server.ExitCode
        $server.Dispose()
    }
    $http.Dispose()
    $summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $runRoot 'summary.json')
}
