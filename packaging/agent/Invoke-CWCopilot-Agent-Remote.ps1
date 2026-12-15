[CmdletBinding()]
param([switch]$Reconfigure)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$settingsDirectory = Join-Path $PSScriptRoot 'local/settings'
$legacySecretPath = Join-Path $settingsDirectory 'remote-agent-token.txt'
$viewerSecretPath = Join-Path $settingsDirectory 'remote-agent-viewer-token.txt'
$operatorSecretPath = Join-Path $settingsDirectory 'remote-agent-operator-token.txt'
$robotSecretPath = Join-Path $settingsDirectory 'remote-agent-robot-token.txt'
New-Item -ItemType Directory -Path $settingsDirectory -Force | Out-Null

function New-ProtectedAccessToken([string]$Path) {
    $bytes = [byte[]]::new(32)
    $random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $random.GetBytes($bytes)
        $plainToken = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    }
    finally {
        $random.Dispose()
        [Array]::Clear($bytes, 0, $bytes.Length)
    }

    $secureToken = ConvertTo-SecureString -String $plainToken -AsPlainText -Force
    $protectedToken = $secureToken | ConvertFrom-SecureString
    Set-Content -LiteralPath $Path -Value $protectedToken -Encoding utf8 -NoNewline
    return $plainToken
}

function Read-ProtectedAccessToken([string]$Path) {
    $protectedToken = (Get-Content -Raw -LiteralPath $Path).Trim()
    $secureToken = ConvertTo-SecureString -String $protectedToken
    return [System.Net.NetworkCredential]::new('', $secureToken).Password
}

$firstRoleSetup = -not (Test-Path -LiteralPath $robotSecretPath)
if ($firstRoleSetup -and (Test-Path -LiteralPath $legacySecretPath) -and -not $Reconfigure) {
    Copy-Item -LiteralPath $legacySecretPath -Destination $robotSecretPath -Force
}

$showNewTokens = $Reconfigure -or
    (-not (Test-Path -LiteralPath $robotSecretPath) -and
        -not (Test-Path -LiteralPath $legacySecretPath))

$viewerToken = $null
$operatorToken = $null
$robotToken = $null
if ($Reconfigure -or -not (Test-Path -LiteralPath $viewerSecretPath)) {
    $viewerToken = New-ProtectedAccessToken $viewerSecretPath
}
if ($Reconfigure -or -not (Test-Path -LiteralPath $operatorSecretPath)) {
    $operatorToken = New-ProtectedAccessToken $operatorSecretPath
}
if ($Reconfigure -or -not (Test-Path -LiteralPath $robotSecretPath)) {
    $robotToken = New-ProtectedAccessToken $robotSecretPath
}

if ($Reconfigure) {
    Copy-Item -LiteralPath $robotSecretPath -Destination $legacySecretPath -Force
}

if ($showNewTokens) {
    Write-Host ''
    Write-Host 'Copy only the access token required by each Desktop:' -ForegroundColor Yellow
    Write-Host "VIEWER   (read-only + STOP): $viewerToken" -ForegroundColor Cyan
    Write-Host "OPERATOR (manual control):   $operatorToken" -ForegroundColor Cyan
    Write-Host "ROBOT    (automatic TX):     $robotToken" -ForegroundColor Cyan
    Write-Host 'Tokens will not be shown again and are encrypted for this Windows user.'
    Read-Host 'Press Enter after copying the required token or tokens' | Out-Null
}
elseif ($firstRoleSetup) {
    Write-Host 'Role credentials initialized; the existing Desktop token retains ROBOT access.' -ForegroundColor Cyan
    Write-Host 'Run Reset-CWCopilot-Agent-Remote-Token.cmd only when new role tokens are required.'
}

$viewerToken = $null
$operatorToken = $null
$robotToken = $null
$env:CWCopilot__Agent__ViewerAccessToken = Read-ProtectedAccessToken $viewerSecretPath
$env:CWCopilot__Agent__OperatorAccessToken = Read-ProtectedAccessToken $operatorSecretPath
$env:CWCopilot__Agent__RobotAccessToken = Read-ProtectedAccessToken $robotSecretPath
try {
    & (Join-Path $PSScriptRoot 'Invoke-CWCopilot-Agent.ps1') `
        -AgentUrl 'http://0.0.0.0:7310' `
        -RemoteAccess
    exit $LASTEXITCODE
}
finally {
    Remove-Item Env:CWCopilot__Agent__ViewerAccessToken -ErrorAction SilentlyContinue
    Remove-Item Env:CWCopilot__Agent__OperatorAccessToken -ErrorAction SilentlyContinue
    Remove-Item Env:CWCopilot__Agent__RobotAccessToken -ErrorAction SilentlyContinue
}
