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

    $secureToken = Read-Host 'VIEWER, OPERATOR or ROBOT token shown by Remote Agent' -AsSecureString
    if ([System.Net.NetworkCredential]::new('', $secureToken).Password.Length -lt 32) {
        throw 'The access token is too short.'
    }

    $secureToken | ConvertFrom-SecureString |
        Set-Content -LiteralPath $secretPath -Encoding utf8 -NoNewline
    @{ AgentUrl = $agentUrl } |
        ConvertTo-Json | Set-Content -LiteralPath $settingsPath -Encoding utf8
}

$settings = Get-Content -Raw -LiteralPath $settingsPath | ConvertFrom-Json
$protectedToken = (Get-Content -Raw -LiteralPath $secretPath).Trim()
$secureToken = ConvertTo-SecureString -String $protectedToken
$credential = [System.Net.NetworkCredential]::new('', $secureToken)
$env:CWCopilot__Web__AgentUrl = $settings.AgentUrl
$env:CWCopilot__Web__AgentAccessToken = $credential.Password
$relayProcess = $null
try {
    $configuredUri = [Uri]$settings.AgentUrl
    if ($configuredUri.IsLoopback) {
        $diagnosticsDirectory = Join-Path $PSScriptRoot 'local/diagnostics'
        New-Item -ItemType Directory -Path $diagnosticsDirectory -Force | Out-Null
        $relayLog = Join-Path $diagnosticsDirectory "rustdesk-web-relay-$PID.log"
        $relayErrorLog = Join-Path $diagnosticsDirectory "rustdesk-web-relay-$PID-error.log"

        $temporaryListener = New-Object System.Net.Sockets.TcpListener `
            -ArgumentList ([System.Net.IPAddress]::Loopback, 0)
        try {
            $temporaryListener.Start()
            $relayPort = ([System.Net.IPEndPoint]$temporaryListener.LocalEndpoint).Port
        }
        finally {
            $temporaryListener.Stop()
        }

        $relayProcess = Start-Process `
            -FilePath 'powershell.exe' `
            -ArgumentList @(
                '-NoProfile',
                '-ExecutionPolicy', 'Bypass',
                '-File', ('"{0}"' -f (Join-Path $PSScriptRoot 'Invoke-CWCopilot-RustDesk-Relay.ps1')),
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
            if ((Get-Content -Raw -LiteralPath $relayLog -ErrorAction SilentlyContinue) -like
                '*compatibility relay is ready*') {
                $relayReady = $true
                break
            }
        }
        if (-not $relayReady) {
            throw 'RustDesk compatibility relay did not become ready.'
        }

        $env:CWCopilot__Web__AgentUrl = "http://127.0.0.1:$relayPort"
        Write-Host 'RustDesk TCP tunnel detected; Web compatibility relay is active.' -ForegroundColor Cyan
    }

    & (Join-Path $PSScriptRoot 'Invoke-CWCopilot-Web.ps1') -Remote
    exit $LASTEXITCODE
}
finally {
    if ($null -ne $relayProcess -and -not $relayProcess.HasExited) {
        Stop-Process -Id $relayProcess.Id -Force -ErrorAction SilentlyContinue
    }
    Remove-Item Env:CWCopilot__Web__AgentUrl -ErrorAction SilentlyContinue
    Remove-Item Env:CWCopilot__Web__AgentAccessToken -ErrorAction SilentlyContinue
}
