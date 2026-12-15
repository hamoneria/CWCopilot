[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

Write-Host '=== CWCopilot CQ patrol robot ==='
Write-Host 'Requires Start-CWCopilot-Agent-QsoRobot-Test.cmd in another window.'
Write-Host 'The robot continuously listens, answers a decoded CQ, or sends bounded CQ series after silence.'
Write-Host 'After an unanswered series it returns to RX patrol instead of exiting.'
Write-Host 'Use only on a clear permitted CW frequency with a matched antenna and no amplifier.'
Write-Host 'The frequency must be allowed by the saved antenna TX-band profile.'
Write-Host 'Emergency-Stop.cmd remains available at all times.'
Write-Host

$frequency = Read-Host 'Clear permitted CW frequency in Hz (required)'
if ([string]::IsNullOrWhiteSpace($frequency)) {
    Write-Host 'Frequency was not specified. CQ-robot was not armed.'
    exit 2
}

$wpm = Read-Host 'WPM [20]'
if ([string]::IsNullOrWhiteSpace($wpm)) { $wpm = '20' }
$power = Read-Host 'RF power 0-255, within the saved station band limit [13]'
if ([string]::IsNullOrWhiteSpace($power)) { $power = '13' }
$seconds = Read-Host 'Maximum session duration 30-28800 seconds [3600]'
if ([string]::IsNullOrWhiteSpace($seconds)) { $seconds = '3600' }
$calls = Read-Host 'Maximum CQ calls per series 1-3 [3]'
if ([string]::IsNullOrWhiteSpace($calls)) { $calls = '3' }
$quiet = Read-Host 'Initial quiet guard 0-3600 seconds [60]'
if ([string]::IsNullOrWhiteSpace($quiet)) { $quiet = '60' }
$reply = Read-Host 'Wait for reply after each CQ 5-120 seconds [25]'
if ([string]::IsNullOrWhiteSpace($reply)) { $reply = '25' }
$cycle = Read-Host 'RX patrol between unanswered CQ series 5-7200 seconds [300]'
if ([string]::IsNullOrWhiteSpace($cycle)) { $cycle = '300' }
$maxTx = Read-Host 'Maximum TX for the whole session 1-60 [60]'
if ([string]::IsNullOrWhiteSpace($maxTx)) { $maxTx = '60' }

Write-Host
Write-Host 'After arming, the robot will initiate TX when the decoded stream is quiet.'
$confirmation = Read-Host 'Type QSO_ROBOT_TX_ARM exactly to continue'
if ($confirmation -cne 'QSO_ROBOT_TX_ARM') {
    Write-Host 'Confirmation did not match. CQ-robot was not armed.'
    exit 2
}

Write-Host
Write-Host 'Starting bounded CQ session. Use Emergency-Stop.cmd immediately if needed.'
$cli = Join-Path $PSScriptRoot 'CWCopilot.Cli.exe'
& $cli `
    'agent', 'robot', 'cq', `
    '--frequency-hz', $frequency, `
    '--wpm', $wpm, `
    '--power', $power, `
    '--seconds', $seconds, `
    '--calls', $calls, `
    '--quiet-seconds', $quiet, `
    '--reply-seconds', $reply, `
    '--cycle-seconds', $cycle, `
    '--max-tx', $maxTx, `
    '--confirm', $confirmation
exit $LASTEXITCODE
