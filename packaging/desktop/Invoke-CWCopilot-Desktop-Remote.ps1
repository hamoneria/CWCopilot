[CmdletBinding()]
param([switch]$Reconfigure)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$settingsDirectory = Join-Path $PSScriptRoot 'local/settings'
$settingsPath = Join-Path $settingsDirectory 'remote-desktop.json'
$secretPath = Join-Path $settingsDirectory 'remote-desktop-token.txt'
New-Item -ItemType Directory -Path $settingsDirectory -Force | Out-Null

if ($Reconfigure -or -not (Test-Path -LiteralPath $settingsPath) -or
    -not (Test-Path -LiteralPath $secretPath)) {
    $agentUrl = (Read-Host 'Remote Agent URL (example: http://VPN-IP-or-name:7310)').Trim().TrimEnd('/')
    $uri = $null
    if (-not [Uri]::TryCreate($agentUrl, [UriKind]::Absolute, [ref]$uri) -or
        $uri.Scheme -ne 'http' -or $uri.AbsolutePath -ne '/' -or
        -not [string]::IsNullOrEmpty($uri.Query) -or
        -not [string]::IsNullOrEmpty($uri.UserInfo)) {
        throw 'Enter an HTTP origin without a path, query or credentials.'
    }
    $secureToken = Read-Host 'One-time access token shown by Remote Agent' -AsSecureString
    if ([System.Net.NetworkCredential]::new('', $secureToken).Password.Length -lt 32) {
        throw 'The access token is too short.'
    }

    $protectedToken = $secureToken | ConvertFrom-SecureString
    Set-Content -LiteralPath $secretPath -Value $protectedToken -Encoding utf8 -NoNewline
    @{ AgentUrl = $agentUrl } |
        ConvertTo-Json | Set-Content -LiteralPath $settingsPath -Encoding utf8
}

$settings = Get-Content -Raw -LiteralPath $settingsPath | ConvertFrom-Json
$protectedToken = (Get-Content -Raw -LiteralPath $secretPath).Trim()
$secureToken = ConvertTo-SecureString -String $protectedToken
$credential = [System.Net.NetworkCredential]::new('', $secureToken)
$env:CWCopilot__Desktop__AgentUrl = $settings.AgentUrl
$env:CWCopilot__Desktop__AgentAccessToken = $credential.Password
$env:CWCopilot__Desktop__RemoteAgent = 'true'
$relayProcess = $null
try {
    $configuredUri = [Uri]$settings.AgentUrl
    $waitForDesktop = $false
    if ($configuredUri.IsLoopback) {
        $diagnosticsDirectory = Join-Path $PSScriptRoot 'local/diagnostics'
        New-Item -ItemType Directory -Path $diagnosticsDirectory -Force | Out-Null
        $relayLog = Join-Path $diagnosticsDirectory "rustdesk-relay-$PID.log"
        $relayErrorLog = Join-Path $diagnosticsDirectory "rustdesk-relay-$PID-error.log"

        $temporaryListener = New-Object System.Net.Sockets.TcpListener `
            -ArgumentList ([System.Net.IPAddress]::Loopback, 0)
        try {
            $temporaryListener.Start()
            $relayPort = ([System.Net.IPEndPoint]$temporaryListener.LocalEndpoint).Port
        }
        finally {
            $temporaryListener.Stop()
        }

        $relayScript = Join-Path $PSScriptRoot 'Invoke-CWCopilot-RustDesk-Relay.ps1'
        $relayProcess = Start-Process `
            -FilePath 'powershell.exe' `
            -ArgumentList @(
                '-NoProfile',
                '-ExecutionPolicy', 'Bypass',
                '-File', ('"{0}"' -f $relayScript),
                '-ListenPort', $relayPort,
                '-UpstreamHost', $configuredUri.Host,
                '-UpstreamPort', $configuredUri.Port
            ) `
            -WorkingDirectory $PSScriptRoot `
            -WindowStyle Hidden `
            -RedirectStandardOutput $relayLog `
            -RedirectStandardError $relayErrorLog `
            -PassThru

        $relayReady = $false
        for ($attempt = 0; $attempt -lt 100; $attempt++) {
            Start-Sleep -Milliseconds 100
            if ($relayProcess.HasExited) {
                throw 'RustDesk compatibility relay stopped during startup.'
            }

            $relayOutput = Get-Content -Raw -LiteralPath $relayLog `
                -ErrorAction SilentlyContinue
            if ($relayOutput -like '*compatibility relay is ready*') {
                $relayReady = $true
                break
            }
        }

        if (-not $relayReady) {
            throw 'RustDesk compatibility relay did not become ready.'
        }

        $env:CWCopilot__Desktop__AgentUrl = "http://127.0.0.1:$relayPort"
        $waitForDesktop = $true
        Write-Host 'RustDesk TCP tunnel detected; compatibility relay is active.' -ForegroundColor Cyan
    }

    & (Join-Path $PSScriptRoot 'Invoke-CWCopilot-Desktop.ps1') `
        -Remote `
        -WaitForDesktop:$waitForDesktop
    exit 0
}
finally {
    if ($null -ne $relayProcess -and -not $relayProcess.HasExited) {
        Stop-Process -Id $relayProcess.Id -Force -ErrorAction SilentlyContinue
    }
    Remove-Item Env:CWCopilot__Desktop__AgentUrl -ErrorAction SilentlyContinue
    Remove-Item Env:CWCopilot__Desktop__AgentAccessToken -ErrorAction SilentlyContinue
    Remove-Item Env:CWCopilot__Desktop__RemoteAgent -ErrorAction SilentlyContinue
}
