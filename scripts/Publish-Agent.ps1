[CmdletBinding()]
param(
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repositoryRoot 'artifacts/agent/win-x64'
}

$resolvedOutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $resolvedOutputDirectory -Force | Out-Null

$projects = @(
    (Join-Path $repositoryRoot 'src/CWCopilot.Agent/CWCopilot.Agent.csproj'),
    (Join-Path $repositoryRoot 'src/CWCopilot.Cli/CWCopilot.Cli.csproj'),
    (Join-Path $repositoryRoot 'src/CWCopilot.Web/CWCopilot.Web.csproj')
)

foreach ($project in $projects) {
    $publishArguments = @(
        'publish',
        $project,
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
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }
}

$packageDirectory = Join-Path $repositoryRoot 'packaging/agent'
$packageFiles = @(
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
)
foreach ($name in $packageFiles) {
    Copy-Item -LiteralPath (Join-Path $packageDirectory $name) `
        -Destination $resolvedOutputDirectory -Force
}

Copy-Item -LiteralPath (Join-Path $repositoryRoot 'docs/AGENT_FIRST_RUN.md') `
    -Destination (Join-Path $resolvedOutputDirectory 'README-AGENT-FIRST-RUN.md') -Force
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'docs/REMOTE_MODE.md') `
    -Destination (Join-Path $resolvedOutputDirectory 'README-REMOTE-MODE.md') -Force

$archivePath = Join-Path (Split-Path -Parent $resolvedOutputDirectory) `
    'CWCopilot-Agent-win-x64.zip'
$publicBundleFiles = @(
    (Join-Path $resolvedOutputDirectory 'CWCopilot.Agent.exe'),
    (Join-Path $resolvedOutputDirectory 'CWCopilot.Cli.exe'),
    (Join-Path $resolvedOutputDirectory 'CWCopilot.Web.exe'),
    (Join-Path $resolvedOutputDirectory 'wwwroot'),
    (Join-Path $resolvedOutputDirectory 'README-AGENT-FIRST-RUN.md'),
    (Join-Path $resolvedOutputDirectory 'README-REMOTE-MODE.md')
)
$publicBundleFiles += $packageFiles | ForEach-Object {
    Join-Path $resolvedOutputDirectory $_
}

Compress-Archive -LiteralPath $publicBundleFiles `
    -DestinationPath $archivePath -CompressionLevel Optimal -Force

Write-Host "Agent bundle created: $resolvedOutputDirectory"
Write-Host "Transfer archive created: $archivePath"
