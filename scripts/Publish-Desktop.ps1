[CmdletBinding()]
param(
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repositoryRoot 'artifacts/desktop/win-x64'
}

$resolvedOutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $resolvedOutputDirectory -Force | Out-Null

& (Join-Path $PSScriptRoot 'Publish-Agent.ps1') `
    -OutputDirectory $resolvedOutputDirectory
if ($LASTEXITCODE -ne 0) {
    throw "Agent publish failed with exit code $LASTEXITCODE."
}

$desktopProject = Join-Path `
    $repositoryRoot `
    'src/CWCopilot.Desktop/CWCopilot.Desktop.csproj'
$publishArguments = @(
    'publish',
    $desktopProject,
    '--configuration', 'Release',
    '--runtime', 'win-x64',
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '--output', $resolvedOutputDirectory,
    '--nologo'
)

& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "Desktop publish failed with exit code $LASTEXITCODE."
}

$webProject = Join-Path $repositoryRoot 'src/CWCopilot.Web/CWCopilot.Web.csproj'
$webPublishArguments = @(
    'publish',
    $webProject,
    '--configuration', 'Release',
    '--runtime', 'win-x64',
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '--output', $resolvedOutputDirectory,
    '--nologo'
)

& dotnet @webPublishArguments
if ($LASTEXITCODE -ne 0) {
    throw "Web publish failed with exit code $LASTEXITCODE."
}

$desktopPackageDirectory = Join-Path $repositoryRoot 'packaging/desktop'
$desktopPackageFiles = @(
    'Start-CWCopilot.cmd',
    'Start-CWCopilot-Remote.cmd',
    'Reconfigure-CWCopilot-Remote.cmd',
    'Invoke-CWCopilot-Desktop.ps1',
    'Invoke-CWCopilot-Desktop-Remote.ps1',
    'Invoke-CWCopilot-RustDesk-Relay.ps1',
    'Start-CWCopilot-CqRobot-Test.cmd',
    'Invoke-CWCopilot-CqRobot-Desktop.ps1',
    'README-DESKTOP-FIRST-RUN.md'
)
foreach ($name in $desktopPackageFiles) {
    Copy-Item -LiteralPath (Join-Path $desktopPackageDirectory $name) `
        -Destination $resolvedOutputDirectory -Force
}

$webPackageDirectory = Join-Path $repositoryRoot 'packaging/web'
$webPackageFiles = @(
    'Start-CWCopilot-Web.cmd',
    'Start-CWCopilot-Web-Remote.cmd',
    'Reconfigure-CWCopilot-Web-Remote.cmd',
    'Invoke-CWCopilot-Web.ps1',
    'Invoke-CWCopilot-Web-Remote.ps1',
    'README-WEB.md'
)
foreach ($name in $webPackageFiles) {
    Copy-Item -LiteralPath (Join-Path $webPackageDirectory $name) `
        -Destination $resolvedOutputDirectory -Force
}

$archivePath = Join-Path `
    (Split-Path -Parent $resolvedOutputDirectory) `
    'CWCopilot-Desktop-win-x64.zip'
$publicBundleNames = @(
    'CWCopilot.Agent.exe',
    'CWCopilot.Cli.exe',
    'CWCopilot.Desktop.exe',
    'README-AGENT-FIRST-RUN.md',
    'README-REMOTE-MODE.md',
    'Start-CWCopilot-Agent.cmd',
    'Start-CWCopilot-Agent-Remote.cmd',
    'Reset-CWCopilot-Agent-Remote-Token.cmd',
    'Start-CWCopilot-Agent-QsoRobot-Test.cmd',
    'Run-QsoRobot-Tx-Test.cmd',
    'Invoke-QsoRobot-Tx-Test.ps1',
    'Run-QsoRobot-Live-Test.cmd',
    'Invoke-QsoRobot-Live-Test.ps1',
    'Run-CqRobot-Live-Test.cmd',
    'Invoke-CqRobot-Live-Test.ps1',
    'Invoke-CWCopilot-Agent.ps1',
    'Invoke-CWCopilot-Agent-Remote.ps1',
    'Connect-Icom7100.cmd',
    'Refresh-Agent-Status.cmd',
    'Disconnect-Icom7100.cmd',
    'Emergency-Stop.cmd',
    'Start-Icom7100-Beacon-Monitor.cmd',
    'Stop-Icom7100-Beacon-Monitor.cmd'
) + $desktopPackageFiles + $webPackageFiles + @(
    'CWCopilot.Web.exe',
    'wwwroot'
)
$publicBundleFiles = $publicBundleNames | ForEach-Object {
    Join-Path $resolvedOutputDirectory $_
}

Compress-Archive -LiteralPath $publicBundleFiles `
    -DestinationPath $archivePath -CompressionLevel Optimal -Force

Write-Host "Desktop bundle created: $resolvedOutputDirectory"
Write-Host "Transfer archive created: $archivePath"
