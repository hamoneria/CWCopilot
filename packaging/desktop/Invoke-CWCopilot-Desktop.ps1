[CmdletBinding()]
param(
    [switch]$Remote,
    [switch]$WaitForDesktop
)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$agentUrl = if ([string]::IsNullOrWhiteSpace($env:CWCopilot__Desktop__AgentUrl)) {
    'http://127.0.0.1:7310'
}
else {
    $env:CWCopilot__Desktop__AgentUrl.TrimEnd('/')
}
$agentHeaders = @{}
$script:agentHealthFailure = $null
$agentProbeTimeoutSeconds = if ($Remote) { 10 } else { 2 }
if (-not [string]::IsNullOrWhiteSpace($env:CWCopilot__Desktop__AgentAccessToken)) {
    $agentHeaders['X-CWCopilot-Access-Token'] = $env:CWCopilot__Desktop__AgentAccessToken
}
if ($Remote -and $agentHeaders.Count -eq 0) {
    throw 'Remote Desktop access token is missing.'
}

function Test-AgentHealth {
    try {
        $response = Invoke-WebRequest `
            -Uri "$agentUrl/api/v1/health" `
            -Headers $agentHeaders `
            -UseBasicParsing `
            -TimeoutSec $agentProbeTimeoutSeconds
        return $response.StatusCode -eq 200
    }
    catch {
        $statusCode = $null
        if ($null -ne $_.Exception.Response -and
            $null -ne $_.Exception.Response.StatusCode) {
            $statusCode = [int]$_.Exception.Response.StatusCode
        }

        $script:agentHealthFailure = if ($null -ne $statusCode) {
            "HTTP $statusCode"
        }
        else {
            $_.Exception.Message
        }
        return $false
    }
}

function Test-AgentAutomaticTxCapability {
    try {
        $status = Invoke-RestMethod `
            -Uri "$agentUrl/api/v1/robot/arm" `
            -Headers $agentHeaders `
            -TimeoutSec $agentProbeTimeoutSeconds
        return $status.capabilityEnabled -eq $true
    }
    catch {
        return $false
    }
}

function Stop-PackageAgent {
    if (Test-AgentHealth) {
        try {
            Invoke-RestMethod `
                -Method Post `
                -Uri "$agentUrl/api/v1/control/stop" `
                -Headers $agentHeaders `
                -TimeoutSec 5 | Out-Null
        }
        catch {
            # Only Agent.exe from this distribution is terminated below.
        }
    }

    $agentPath = [System.IO.Path]::GetFullPath(
        (Join-Path $PSScriptRoot 'CWCopilot.Agent.exe'))
    Get-CimInstance Win32_Process -Filter "Name = 'CWCopilot.Agent.exe'" |
        Where-Object {
            -not [string]::IsNullOrWhiteSpace($_.ExecutablePath) -and
            [System.IO.Path]::GetFullPath($_.ExecutablePath) -eq $agentPath
        } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}

if (-not $Remote -and (Test-AgentHealth) -and -not (Test-AgentAutomaticTxCapability)) {
    Stop-PackageAgent
    Start-Sleep -Seconds 2
}

if (-not $Remote -and -not (Test-AgentHealth)) {
    $agentScript = Join-Path $PSScriptRoot 'Invoke-CWCopilot-Agent.ps1'
    $agentProcess = Start-Process `
        -FilePath 'powershell.exe' `
        -ArgumentList @(
            '-NoProfile',
            '-ExecutionPolicy', 'Bypass',
            '-File', ('"{0}"' -f $agentScript)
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
    throw $(if ($Remote) {
        if ($script:agentHealthFailure -eq 'HTTP 401') {
            'Remote Agent rejected the saved access token (HTTP 401). Reset the Agent token, then reconfigure Remote Desktop.'
        }
        else {
            "Remote Agent health check failed: $script:agentHealthFailure. Check local\diagnostics\rustdesk-relay*.log."
        }
    } else {
        'Agent did not become ready within 60 seconds. Check local\diagnostics.'
    })
}

if (-not (Test-AgentAutomaticTxCapability)) {
    throw 'Agent started without the normal bounded robot capability. Check local\diagnostics.'
}

$desktopProcess = Start-Process `
    -FilePath (Join-Path $PSScriptRoot 'CWCopilot.Desktop.exe') `
    -WorkingDirectory $PSScriptRoot `
    -PassThru

if ($WaitForDesktop) {
    $desktopProcess.WaitForExit()
}
