[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

Write-Host '=== CWCopilot one-QSO live robot test ==='
Write-Host 'Requires Start-CWCopilot-Agent-QsoRobot-Test.cmd in another window.'
Write-Host 'The robot listens for CQ and may transmit up to three replies without confirmation.'
Write-Host 'It stops after one completed standard QSO or the session timeout.'
Write-Host 'Use only on a clear permitted CW frequency with a matched antenna and no amplifier.'
Write-Host 'The frequency must be allowed by the saved antenna TX-band profile.'
Write-Host 'Emergency-Stop.cmd remains available at all times.'
Write-Host

$frequency = Read-Host 'Clear permitted CW frequency in Hz (required)'
if ([string]::IsNullOrWhiteSpace($frequency)) {
    Write-Host 'Frequency was not specified. QSO-robot was not armed.'
    exit 2
}

$wpm = Read-Host 'WPM [20]'
if ([string]::IsNullOrWhiteSpace($wpm)) { $wpm = '20' }
$power = Read-Host 'RF power 0-255, within the saved station band limit [13]'
if ([string]::IsNullOrWhiteSpace($power)) { $power = '13' }
$seconds = Read-Host 'Maximum session duration 30-240 seconds [180]'
if ([string]::IsNullOrWhiteSpace($seconds)) { $seconds = '180' }

Write-Host
Write-Host 'After arming, a matching decoded CQ can trigger TX immediately.'
$confirmation = Read-Host 'Type QSO_ROBOT_TX_ARM exactly to continue'
if ($confirmation -cne 'QSO_ROBOT_TX_ARM') {
    Write-Host 'Confirmation did not match. QSO-robot was not armed.'
    exit 2
}

Write-Host
Write-Host 'Starting one-QSO robot session. Close with Emergency-Stop.cmd if needed.'
$cli = Join-Path $PSScriptRoot 'CWCopilot.Cli.exe'
& $cli `
    'agent', 'robot', 'qso', `
    '--frequency-hz', $frequency, `
    '--wpm', $wpm, `
    '--power', $power, `
    '--seconds', $seconds, `
    '--confirm', $confirmation
exit $LASTEXITCODE
