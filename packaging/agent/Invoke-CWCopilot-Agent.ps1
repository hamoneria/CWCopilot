[CmdletBinding()]
param(
    [switch]$EnableQsoRobotTest,
    [switch]$DisableAutomaticTx,
    [string]$AgentUrl = 'http://127.0.0.1:7310',
    [switch]$RemoteAccess
)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

if ($EnableQsoRobotTest -and $DisableAutomaticTx) {
    throw 'EnableQsoRobotTest and DisableAutomaticTx cannot be used together.'
}

# The packaged Agent exposes the capability, but TX stays disarmed until a
# separate short-lived arm from GUI/CLI. Starting the executable without this
# orchestration script still uses default-off AgentOptions.
$env:CWCopilot__Agent__AutomaticTxCapabilityEnabled = if ($DisableAutomaticTx) {
    'false'
}
else {
    'true'
}
$env:CWCopilot__Agent__Url = $AgentUrl
$env:CWCopilot__Agent__RemoteAccessEnabled = if ($RemoteAccess) { 'true' } else { 'false' }
if ($RemoteAccess -and
    [string]::IsNullOrWhiteSpace($env:CWCopilot__Agent__AccessToken) -and
    [string]::IsNullOrWhiteSpace($env:CWCopilot__Agent__ViewerAccessToken) -and
    [string]::IsNullOrWhiteSpace($env:CWCopilot__Agent__OperatorAccessToken) -and
    [string]::IsNullOrWhiteSpace($env:CWCopilot__Agent__RobotAccessToken)) {
    throw 'Remote Agent access token is missing.'
}

$diagnosticsDirectory = Join-Path $PSScriptRoot 'local/diagnostics'
New-Item -ItemType Directory -Path $diagnosticsDirectory -Force | Out-Null
$timestamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')
$logPath = Join-Path $diagnosticsDirectory "cwcopilot-agent-$timestamp.log"

"CWCopilot Agent startup UTC: $([DateTime]::UtcNow.ToString('O'))" |
    Tee-Object -FilePath $logPath
"Working directory: private runtime folder" | Tee-Object -FilePath $logPath -Append

"Checking and completing the saved IC-7100 profile from private logs." |
    Tee-Object -FilePath $logPath -Append
& (Join-Path $PSScriptRoot 'CWCopilot.Cli.exe') settings ic7100 migrate 2>&1 |
    Tee-Object -FilePath $logPath -Append

"Running local component diagnostics..." | Tee-Object -FilePath $logPath -Append
& (Join-Path $PSScriptRoot 'CWCopilot.Cli.exe') doctor 2>&1 |
    Tee-Object -FilePath $logPath -Append
$doctorExitCode = $LASTEXITCODE
if ($doctorExitCode -ne 0) {
    "Diagnostics reported a blocking failure. Agent was not started." |
        Tee-Object -FilePath $logPath -Append
    exit $doctorExitCode
}

"Starting Agent transport: $(if ($RemoteAccess) { 'remote network' } else { 'loopback-only' }); endpoint details are private." |
    Tee-Object -FilePath $logPath -Append
if ($DisableAutomaticTx) {
    "Automatic TX capability is disabled." |
        Tee-Object -FilePath $logPath -Append
}
else {
    "Automatic TX capability is available but DISARMED; every session requires an explicit bounded arm." |
        Tee-Object -FilePath $logPath -Append
}
"Keep this window open. Press Ctrl+C here to stop Agent." |
    Tee-Object -FilePath $logPath -Append

& (Join-Path $PSScriptRoot 'CWCopilot.Agent.exe') 2>&1 |
    Tee-Object -FilePath $logPath -Append
exit $LASTEXITCODE
