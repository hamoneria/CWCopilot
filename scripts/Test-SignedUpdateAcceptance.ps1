[CmdletBinding()]
param([Parameter(Mandatory)][string]$BaseExecutable, [Parameter(Mandatory)][string]$NewExecutable,
    [string]$SigningKeyPath)
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($SigningKeyPath)) { $SigningKeyPath = Join-Path $repository 'local/keys/release-signing.p8' }
$runRoot = Join-Path $repository ('local/diagnostics/update-acceptance/' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $runRoot -Force
$target = Join-Path $runRoot 'CWCopilot.exe'
Copy-Item -LiteralPath $BaseExecutable -Destination $target
$baseHash = (Get-FileHash -LiteralPath $target).Hash
$newHash = (Get-FileHash -LiteralPath $NewExecutable).Hash
if ($baseHash -eq $newHash) { throw 'Для приёмки нужны разные опубликованные сборки.' }
$dataRoot = Join-Path $runRoot 'synthetic-data'
$profileId = [guid]::NewGuid().ToString('N')
$null = New-Item -ItemType Directory -Path (Join-Path $dataRoot 'settings') -Force
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
$origin = "http://127.0.0.1:$port"
@{ version=1; revision=1; selectedId=$profileId; profiles=@(@{id=$profileId;name='Synthetic updater station';role='Local';training=$true;
    hostsTrainingRoom=$true;port=$port;serverUrl=$origin;accessMode='TrustedNetwork'}) } |
    ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $dataRoot 'settings/launch-profiles.json')
$profilePath = Join-Path $dataRoot 'settings/launch-profiles.json'
$profileHash = (Get-FileHash -LiteralPath $profilePath).Hash
$logPath = Join-Path $dataRoot "training/$profileId/logbook/cwcopilot.adi"
$null = New-Item -ItemType Directory -Path (Split-Path -Parent $logPath) -Force
[IO.File]::WriteAllText($logPath,'<CALL:7>XX1TEST<EOR>')
$logHash = (Get-FileHash -LiteralPath $logPath).Hash

function Start-PrivateProcess([string]$Executable, [string[]]$Arguments, [string]$Name) {
    $start=[Diagnostics.ProcessStartInfo]::new([IO.Path]::GetFullPath($Executable))
    $start.UseShellExecute=$false; $start.CreateNoWindow=$true; $start.WorkingDirectory=$runRoot
    $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
    foreach($argument in $Arguments) { [void]$start.ArgumentList.Add($argument) }
    $process=[Diagnostics.Process]::Start($start)
    # Чтение обоих потоков начинается сразу, чтобы заполненный pipe не блокировал сервер.
    return @{ Process=$process; Output=$process.StandardOutput.ReadToEndAsync(); Error=$process.StandardError.ReadToEndAsync(); Name=$Name }
}
function Finish-PrivateProcess($Run, [int]$Seconds=120) {
    if(-not $Run.Process.WaitForExit($Seconds*1000)) {throw "Процесс приёмки не завершился: $($Run.Name)"}
    [IO.File]::WriteAllText((Join-Path $runRoot ($Run.Name+'.log')), $Run.Output.GetAwaiter().GetResult()+$Run.Error.GetAwaiter().GetResult())
    return $Run.Process.ExitCode
}
function Start-Update([bool]$Rollback, [int]$WaitSeconds=90) {
    $pending=Join-Path $runRoot ('.cwupdates/pending/'+[guid]::NewGuid().ToString('N'))
    $null=New-Item -ItemType Directory -Path $pending -Force
    $helper=Join-Path $pending 'CWCopilot.exe'; Copy-Item -LiteralPath $target -Destination $helper
    $stagedPackage=$null
    if(-not $Rollback) { $stagedPackage=Join-Path $pending 'release.cwupdate'; Copy-Item -LiteralPath $package -Destination $stagedPackage }
    $ticket=Join-Path $pending 'ticket.json'
    @{executable=$target;package=$stagedPackage;rollback=$Rollback;parentProcessId=[int]::MaxValue;dataRoot=$dataRoot;profileId=$profileId;restart=$false;waitSeconds=$WaitSeconds} |
        ConvertTo-Json | Set-Content -LiteralPath $ticket
    return Start-PrivateProcess $helper @('--apply-update',$ticket) ('helper-'+[guid]::NewGuid().ToString('N'))
}
function Send-Station([string]$Method,[string]$Path,$Body=$null) {
    $request=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method),$origin+$Path)
    if($null -ne $Body) { $request.Content=[Net.Http.StringContent]::new(($Body|ConvertTo-Json -Compress),[Text.Encoding]::UTF8,'application/json') }
    try { return $http.SendAsync($request).GetAwaiter().GetResult() } finally { $request.Dispose() }
}
function Wait-TrainingStation([string]$ExpectedHash) {
    $settings=$null
    $deadline=[DateTime]::UtcNow.AddSeconds(35)
    do {
        try {
            $response=Send-Station GET '/api/v1/settings'
            $settings=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()|ConvertFrom-Json; $response.Dispose()
            if($settings.isTraining){break}
        } catch [Net.Http.HttpRequestException] { }
        if($server.Process.HasExited){throw 'Учебный сервер завершился до проверки готовности.'}
        Start-Sleep -Milliseconds 100
    } while([DateTime]::UtcNow -lt $deadline)
    if(-not $settings.isTraining){throw 'Приёмка разрешена только с учебной станцией.'}
    $response=Send-Station GET '/api/v1/health'
    $health=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()|ConvertFrom-Json; $response.Dispose()
    if($health.buildId -ne $ExpectedHash){throw 'Запущен сервер с другим идентификатором сборки.'}
}

$baseVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo([IO.Path]::GetFullPath($BaseExecutable)).ProductVersion
$newVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo([IO.Path]::GetFullPath($NewExecutable)).ProductVersion
$package=Join-Path $runRoot 'release.cwupdate'
$builder=Start-PrivateProcess $target @('--make-update',[IO.Path]::GetFullPath($BaseExecutable),[IO.Path]::GetFullPath($NewExecutable),$package,$baseVersion,$newVersion,[IO.Path]::GetFullPath($SigningKeyPath)) 'package-builder'
if((Finish-PrivateProcess $builder) -ne 0) {throw 'Не удалось создать проверяемый пакет.'}
$builder.Process.Dispose()
$server=Start-PrivateProcess $target @('--server-host','--launch-profile',$profileId,'--data-root',$dataRoot) 'training-server'
$http=[Net.Http.HttpClient]::new(); $http.Timeout=[TimeSpan]::FromSeconds(60)
$http.DefaultRequestHeaders.Add('X-CWCopilot-Client-Instance','synthetic-update-acceptance')
try {
    Wait-TrainingStation $baseHash
    $response=Send-Station POST '/api/v1/operator/lease' @{clientName='Synthetic updater';requestedDurationSeconds=120}
    $response.EnsureSuccessStatusCode()|Out-Null
    $lease=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()|ConvertFrom-Json; $response.Dispose()
    $http.DefaultRequestHeaders.Add('X-CWCopilot-Operator-Lease',$lease.leaseToken)
    $response=Send-Station POST '/api/v1/radio/connect' @{}
    $response.EnsureSuccessStatusCode()|Out-Null; $response.Dispose()
    $response=Send-Station POST '/api/v1/radio/receive/configure' @{frequencyHz=14060000;mode='Cw'}
    $response.EnsureSuccessStatusCode()|Out-Null; $response.Dispose()
    $request=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post,$origin+'/api/v1/radio/cw/send')
    $request.Content=[Net.Http.StringContent]::new((@{text='CQ CQ CQ DE XX0TEST XX0TEST K';wordsPerMinute=20;frequencyHz=14060000;rfPowerLevel=25;confirmation='CW_SEND_AUTHORIZED'}|ConvertTo-Json),[Text.Encoding]::UTF8,'application/json')
    $sending=$http.SendAsync($request)
    $deadline=[DateTime]::UtcNow.AddSeconds(10)
    do { $response=Send-Station GET '/api/v1/status'; $status=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()|ConvertFrom-Json; $response.Dispose(); if($status.radio.isTransmitting){break}; Start-Sleep -Milliseconds 50 } while([DateTime]::UtcNow -lt $deadline)
    if(-not $status.radio.isTransmitting){throw 'Виртуальный TX не начался.'}
    $helper=Start-Update $false 3
    if((Finish-PrivateProcess $helper 15) -eq 0){throw 'Обновление не должно заменять выполняющий TX сервер.'}
    $helper.Process.Dispose()
    if($server.Process.HasExited -or (Get-FileHash -LiteralPath $target).Hash -ne $baseHash){throw 'Активная станция была затронута обновлением.'}
    $response=Send-Station POST '/api/v1/control/stop' @{}; $response.EnsureSuccessStatusCode()|Out-Null; $response.Dispose()
    $sent=$sending.GetAwaiter().GetResult(); $sent.Dispose(); $request.Dispose()
    Start-Sleep -Milliseconds 400
    if($server.Process.HasExited){throw 'Отменённое обновление оставило сигнал остановки сервера.'}
    # Отдельно проверяем зависший виртуальный TX: завершение текста не означает подтверждённый RX.
    $response=Send-Station PUT '/training/v1/faults' @{catDisconnected=$false;audioDisconnected=$false;stuckTransmit=$true}
    $response.EnsureSuccessStatusCode()|Out-Null; $response.Dispose()
    $response=Send-Station POST '/api/v1/radio/connect' @{}
    $response.EnsureSuccessStatusCode()|Out-Null; $response.Dispose()
    $response=Send-Station POST '/api/v1/radio/receive/configure' @{frequencyHz=14060000;mode='Cw'}
    $response.EnsureSuccessStatusCode()|Out-Null; $response.Dispose()
    $response=Send-Station POST '/api/v1/radio/cw/send' @{text='E';wordsPerMinute=48;frequencyHz=14060000;rfPowerLevel=25;confirmation='CW_SEND_AUTHORIZED'}
    if($response.IsSuccessStatusCode){throw 'Зависший виртуальный TX ошибочно признан безопасным.'}; $response.Dispose()
    $response=Send-Station GET '/api/v1/status'
    $status=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()|ConvertFrom-Json; $response.Dispose()
    if($status.activity -ne 'Faulted' -or -not $status.radio.isTransmitting){throw 'Неподтверждённый RX не отражён в состоянии станции.'}
    $helper=Start-Update $false 3
    if((Finish-PrivateProcess $helper 15) -eq 0){throw 'Обновление не должно заменять сервер с неподтверждённым RX.'}; $helper.Process.Dispose()
    if($server.Process.HasExited -or (Get-FileHash -LiteralPath $target).Hash -ne $baseHash){throw 'Сервер с неподтверждённым RX был затронут обновлением.'}
    $response=Send-Station PUT '/training/v1/faults' @{catDisconnected=$false;audioDisconnected=$false;stuckTransmit=$false}
    $response.EnsureSuccessStatusCode()|Out-Null; $response.Dispose()
    $response=Send-Station POST '/api/v1/control/stop' @{}; $response.EnsureSuccessStatusCode()|Out-Null; $response.Dispose()
    Start-Sleep -Milliseconds 400
    if($server.Process.HasExited){throw 'Отменённое обновление оставило сигнал после восстановления RX.'}
    $helper=Start-Update $false
    if((Finish-PrivateProcess $helper) -ne 0){throw 'Установка после безопасного RX не прошла.'}
    $helper.Process.Dispose()
    if((Finish-PrivateProcess $server 20) -ne 0){throw 'Учебный сервер не завершился штатно.'}
    if((Get-FileHash -LiteralPath $target).Hash -ne $newHash){throw 'Не установлен новый EXE.'}
    $versionProbe=Start-PrivateProcess $target @('--version') 'new-version'
    if((Finish-PrivateProcess $versionProbe 15) -ne 0){throw 'Новый EXE не запускается.'}; $versionProbe.Process.Dispose()
    $server.Process.Dispose()
    $server=Start-PrivateProcess $target @('--server-host','--launch-profile',$profileId,'--data-root',$dataRoot) 'updated-training-server'
    Wait-TrainingStation $newHash
    $rollback=Start-Update $true
    if((Finish-PrivateProcess $rollback) -ne 0){throw 'Возврат предыдущего EXE не прошёл.'}; $rollback.Process.Dispose()
    if((Finish-PrivateProcess $server 20) -ne 0){throw 'Обновлённый учебный сервер не завершился штатно при откате.'}
    if((Get-FileHash -LiteralPath $target).Hash -ne $baseHash){throw 'Предыдущий EXE не восстановлен.'}
    if((Get-FileHash -LiteralPath $profilePath).Hash -ne $profileHash -or (Get-FileHash -LiteralPath $logPath).Hash -ne $logHash){throw 'Обновление изменило профиль или журнал.'}
    $versionProbe=Start-PrivateProcess $target @('--version') 'restored-version'
    if((Finish-PrivateProcess $versionProbe 15) -ne 0){throw 'Восстановленный EXE не запускается.'}; $versionProbe.Process.Dispose()
    $server.Process.Dispose()
    $server=Start-PrivateProcess $target @('--server-host','--launch-profile',$profileId,'--data-root',$dataRoot) 'restored-training-server'
    Wait-TrainingStation $baseHash
    @{BaseVersion=$baseVersion;NewVersion=$newVersion;PackageBytes=(Get-Item -LiteralPath $package).Length;ExecutableBytes=(Get-Item -LiteralPath $NewExecutable).Length;
        ActiveTxBlocked=$true;UnknownRxBlocked=$true;Installed=$true;Rollback=$true;ProfileAndLogPreserved=$true} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot 'result.json')
    Write-Host 'Приёмка обновления пройдена: TX заблокировал замену; после RX новый EXE установлен и запущен, затем откатился; профиль и журнал сохранены.'
} finally {
    # Завершаем только созданный здесь учебный процесс; пользовательские установки не затрагиваются.
    if(-not $server.Process.HasExited) {
        try {$response=Send-Station PUT '/training/v1/faults' @{catDisconnected=$false;audioDisconnected=$false;stuckTransmit=$false}; $response.Dispose()} catch {}
        try {$response=Send-Station POST '/api/v1/control/stop' @{}; $response.Dispose()} catch {}
        $identity=[IO.Path]::GetFullPath($dataRoot).ToUpperInvariant()+'/'+$profileId
        $name='Local\CWCopilot-server-'+[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identity)))
        try {
            $shutdown=[Threading.EventWaitHandle]::OpenExisting($name)
            try {$null=$shutdown.Set()} finally {$shutdown.Dispose()}
            $null=$server.Process.WaitForExit(10000)
        } catch [Threading.WaitHandleCannotBeOpenedException] { }
        if(-not $server.Process.HasExited) { Write-Warning 'Созданный учебный сервер не завершился; требуется проверить приватный отчёт приёмки.' }
    }
    $http.Dispose(); $server.Process.Dispose()
}
