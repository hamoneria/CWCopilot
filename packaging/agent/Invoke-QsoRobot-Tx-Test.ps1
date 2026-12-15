[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

Write-Host '=== CWCopilot one-message QSO-robot TX test ==='
Write-Host 'Requires Start-CWCopilot-Agent-QsoRobot-Test.cmd in another window.'
Write-Host 'Uses saved CAT, USB-audio and operator settings. Text is not logged here.'
Write-Host 'The selected frequency must also be allowed by the saved antenna TX-band profile.'
Write-Host 'Ensure a matched antenna, clear CW frequency and disabled external amplifier.'
Write-Host

$frequency = Read-Host 'Frequency Hz [144030000]'
if ([string]::IsNullOrWhiteSpace($frequency)) { $frequency = '144030000' }
$wpm = Read-Host 'WPM [20]'
if ([string]::IsNullOrWhiteSpace($wpm)) { $wpm = '20' }
$power = Read-Host 'RF power 0-255, within the saved station band limit [13]'
if ([string]::IsNullOrWhiteSpace($power)) { $power = '13' }
$message = Read-Host 'One legal CW test message including your callsign'
if ([string]::IsNullOrWhiteSpace($message)) {
    Write-Host 'Message was not specified. No TX requested.'
    exit 2
}

Write-Host
Write-Host 'Requesting a single short-lived robot arm and one real CW transmission.'
$cli = Join-Path $PSScriptRoot 'CWCopilot.Cli.exe'
& $cli `
    'agent', 'robot', 'send-test', `
    '--frequency-hz', $frequency, `
    '--text', $message, `
    '--wpm', $wpm, `
    '--power', $power, `
    '--confirm', 'QSO_ROBOT_TX_ARM'
exit $LASTEXITCODE
