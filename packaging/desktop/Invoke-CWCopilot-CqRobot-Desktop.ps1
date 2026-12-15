[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

function Test-AgentHealth {
    try {
        $response = Invoke-WebRequest `
            -Uri 'http://127.0.0.1:7310/api/v1/health' `
            -UseBasicParsing `
            -TimeoutSec 2
        return $response.StatusCode -eq 200
    }
    catch {
        return $false
    }
}

function Test-AgentAutomaticTxCapability {
    try {
        $status = Invoke-RestMethod `
            -Uri 'http://127.0.0.1:7310/api/v1/robot/arm' `
            -TimeoutSec 2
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
                -Uri 'http://127.0.0.1:7310/api/v1/control/stop' `
                -TimeoutSec 5 | Out-Null
        }
        catch {
            # Only Agent.exe from this unpacked distribution is terminated below.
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

$agentProcess = $null
try {
    if (Test-AgentHealth -and -not (Test-AgentAutomaticTxCapability)) {
        Stop-PackageAgent
        Start-Sleep -Seconds 2
    }

    if (-not (Test-AgentHealth)) {
        $agentScript = Join-Path $PSScriptRoot 'Invoke-CWCopilot-Agent.ps1'
        $agentProcess = Start-Process `
            -FilePath 'powershell.exe' `
            -ArgumentList @(
                '-NoProfile',
                '-ExecutionPolicy', 'Bypass',
                '-File', ('"{0}"' -f $agentScript),
                '-EnableQsoRobotTest'
            ) `
            -WorkingDirectory $PSScriptRoot `
            -WindowStyle Minimized `
            -PassThru

        for ($attempt = 0; $attempt -lt 60; $attempt++) {
            Start-Sleep -Seconds 1
            if (Test-AgentHealth) { break }
            if ($agentProcess.HasExited) {
                throw 'Test-Agent stopped during startup. Check local\diagnostics.'
            }
        }
    }

    if (-not (Test-AgentHealth) -or -not (Test-AgentAutomaticTxCapability)) {
        throw 'CQ-robot test Agent did not become ready. Check local\diagnostics.'
    }

    $desktop = Start-Process `
        -FilePath (Join-Path $PSScriptRoot 'CWCopilot.Desktop.exe') `
        -WorkingDirectory $PSScriptRoot `
        -PassThru
    $desktop.WaitForExit()
}
catch {
    Add-Type -AssemblyName PresentationFramework
    [System.Windows.MessageBox]::Show(
        "The CQ robot GUI did not start.`n`n$($_.Exception.Message)`n`n" +
        'Details are available under local\diagnostics.',
        'CWCopilot CQ-robot',
        [System.Windows.MessageBoxButton]::OK,
        [System.Windows.MessageBoxImage]::Error) | Out-Null
    exit 5
}
finally {
    Stop-PackageAgent
    if ($null -ne $agentProcess -and -not $agentProcess.HasExited) {
        Stop-Process -Id $agentProcess.Id -Force -ErrorAction SilentlyContinue
    }
}
