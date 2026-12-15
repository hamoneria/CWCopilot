[CmdletBinding()]
param([switch]$Remote)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$agentUrl = if ([string]::IsNullOrWhiteSpace($env:CWCopilot__Web__AgentUrl)) {
    'http://127.0.0.1:7310'
}
else {
    $env:CWCopilot__Web__AgentUrl.TrimEnd('/')
}
$agentHeaders = @{}
if (-not [string]::IsNullOrWhiteSpace($env:CWCopilot__Web__AgentAccessToken)) {
    $agentHeaders['X-CWCopilot-Access-Token'] = $env:CWCopilot__Web__AgentAccessToken
}
if ($Remote -and $agentHeaders.Count -eq 0) {
    throw 'Remote Web access token is missing.'
}

function Test-AgentHealth {
    try {
        $response = Invoke-WebRequest `
            -Uri "$agentUrl/api/v1/health" `
            -Headers $agentHeaders `
            -UseBasicParsing `
            -TimeoutSec $(if ($Remote) { 10 } else { 2 })
        return $response.StatusCode -eq 200
    }
    catch {
        return $false
    }
}

if (-not $Remote -and -not (Test-AgentHealth)) {
    $agentProcess = Start-Process `
        -FilePath 'powershell.exe' `
        -ArgumentList @(
            '-NoProfile',
            '-ExecutionPolicy', 'Bypass',
            '-File', ('"{0}"' -f (Join-Path $PSScriptRoot 'Invoke-CWCopilot-Agent.ps1'))
        ) `
        -WorkingDirectory $PSScriptRoot `
        -WindowStyle Minimized `
        -PassThru

    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        Start-Sleep -Seconds 1
        if (Test-AgentHealth) {
            break
        }
        if ($agentProcess.HasExited) {
            throw 'Agent stopped during startup. Check local\diagnostics.'
        }
    }
}

if (-not (Test-AgentHealth)) {
    throw 'Agent is unavailable or rejected the saved credential.'
}

$webPath = Join-Path $PSScriptRoot 'CWCopilot.Web.exe'
if (-not (Test-Path -LiteralPath $webPath)) {
    throw 'CWCopilot.Web.exe is missing from the package.'
}

$env:CWCopilot__Web__OpenBrowser = 'true'
$diagnosticsDirectory = Join-Path $PSScriptRoot 'local/diagnostics'
New-Item -ItemType Directory -Path $diagnosticsDirectory -Force | Out-Null
$timestamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')
$webLog = Join-Path $diagnosticsDirectory "cwcopilot-web-$timestamp-$PID.log"
try {
    Write-Host 'CWCopilot Web is available at http://127.0.0.1:7320/' -ForegroundColor Cyan
    Write-Host 'Keep this window open. Press Ctrl+C to stop only the Web client.'
    Write-Host "Web log: $webLog"
    & $webPath *>&1 | Tee-Object -FilePath $webLog
    exit $LASTEXITCODE
}
finally {
    Remove-Item Env:CWCopilot__Web__OpenBrowser -ErrorAction SilentlyContinue
}
