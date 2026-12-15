[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$cli = Join-Path $PSScriptRoot 'CWCopilot.Cli.exe'

function Get-SavedValue {
    param([Parameter(Mandatory)][string]$Field)

    $value = & $cli settings ic7100 get $Field 2>$null
    if ($LASTEXITCODE -eq 0) {
        return ($value | Select-Object -First 1)
    }

    return $null
}

function Read-WithDefault {
    param(
        [Parameter(Mandatory)][string]$Prompt,
        [AllowEmptyString()][string]$Default
    )

    $suffix = if ([string]::IsNullOrWhiteSpace($Default)) { '' } else { " [$Default]" }
    $value = Read-Host "$Prompt$suffix"
    if ([string]::IsNullOrWhiteSpace($value)) {
        return $Default
    }

    return $value
}

& $cli settings ic7100 migrate *> $null

Write-Host '================================================================'
Write-Host 'WARNING: THIS COMMAND TRANSMITS YOUR TEXT AS REAL CW RF.'
Write-Host '================================================================'
Write-Host 'Use a clear frequency permitted by your license.'
Write-Host 'Disable or disconnect any external power amplifier.'
Write-Host 'Close JTDX and every application using the IC-7100 COM port.'
Write-Host 'This first manual version accepts up to 30 characters and requires'
Write-Host 'your station callsign to be present in the transmitted text.'
Write-Host 'CWCopilot uses low RF power raw level 13/255, then sends CW STOP'
Write-Host 'and restores frequency, mode, filter, Break-In, speed, and power.'
Write-Host

$port = Read-WithDefault 'Enter the IC-7100 COM port' (Get-SavedValue 'port')
$savedBaud = Get-SavedValue 'baud'
if ([string]::IsNullOrWhiteSpace($savedBaud)) {
    $savedBaud = '19200'
}
$baud = Read-WithDefault 'Enter CI-V baud rate' $savedBaud
$callsign = Read-WithDefault 'Enter your station callsign' (Get-SavedValue 'station-call')
$frequency = Read-WithDefault 'Enter a clear and licensed CW frequency in Hz' (Get-SavedValue 'tx-frequency')
$wpm = Read-WithDefault 'Enter CW speed in WPM' '18'
$message = Read-Host 'Enter CW text, up to 30 characters'

$hasMissingValue = $false
foreach ($requiredValue in @($port, $baud, $callsign, $frequency, $wpm, $message)) {
    if ([string]::IsNullOrWhiteSpace($requiredValue)) {
        $hasMissingValue = $true
    }
}
if ($hasMissingValue) {
    Write-Host 'Required value was not specified.'
    [void](Read-Host 'Press Enter to close')
    exit 2
}

Write-Host
Write-Host 'FINAL CHECK: amplifier disabled, frequency clear, antenna or dummy load ready.'
Write-Host 'The exact text shown below will be transmitted once:'
Write-Host $message
$confirmation = Read-Host 'Type SEND to transmit'
if ($confirmation -cne 'SEND') {
    Write-Host 'Transmission cancelled. Nothing was sent.'
    [void](Read-Host 'Press Enter to close')
    exit 2
}

$arguments = @(
    'radio', 'send-cw', 'ic7100',
    '--port', $port,
    '--baud', $baud,
    '--frequency-hz', $frequency,
    '--station-call', $callsign,
    '--text', $message,
    '--wpm', $wpm,
    '--confirm', 'CW_SEND_AUTHORIZED'
)
& $cli @arguments
$exitCode = $LASTEXITCODE
if ($exitCode -eq 0) {
    $settingsArguments = @(
        'settings', 'ic7100', 'set',
        '--port', $port,
        '--baud', $baud,
        '--station-call', $callsign,
        '--tx-frequency', $frequency
    )
    & $cli @settingsArguments *> $null
}

Write-Host
Write-Host "Manual CW transmit exit code: $exitCode"
Write-Host 'The private report is stored in local\diagnostics.'
[void](Read-Host 'Press Enter to close')
exit $exitCode
