[CmdletBinding()]
param(
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repositoryRoot 'artifacts/diagnostics/win-x64'
}

$resolvedOutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
$outputPrefix = $resolvedOutputDirectory.TrimEnd(
    [System.IO.Path]::DirectorySeparatorChar,
    [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
$localRuntimeDirectory = [System.IO.Path]::GetFullPath(
    (Join-Path $resolvedOutputDirectory 'local'))

if (-not $localRuntimeDirectory.StartsWith($outputPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'The computed local directory is outside the output directory.'
}

if (Test-Path -LiteralPath $localRuntimeDirectory) {
    Remove-Item -LiteralPath $localRuntimeDirectory -Recurse -Force
}

$projectPath = Join-Path $repositoryRoot 'src/CWCopilot.Cli/CWCopilot.Cli.csproj'
$launcherPath = Join-Path $repositoryRoot 'packaging/diagnostics/Start-Doctor.cmd'
$probeLauncherPath = Join-Path $repositoryRoot 'packaging/diagnostics/Start-Icom7100-Probe.cmd'
$audioProbeLauncherPath = Join-Path $repositoryRoot 'packaging/diagnostics/Start-Icom7100-Audio-Probe.cmd'
$monitorLauncherPath = Join-Path $repositoryRoot 'packaging/diagnostics/Start-Icom7100-Cw-Monitor.cmd'
$cwPreflightLauncherPath = Join-Path $repositoryRoot 'packaging/diagnostics/Start-Icom7100-Cw-Preflight.cmd'
$cwTransmitTestLauncherPath = Join-Path $repositoryRoot 'packaging/diagnostics/Start-Icom7100-Cw-Transmit-Test.cmd'
$cwSendLauncherPath = Join-Path $repositoryRoot 'packaging/diagnostics/Start-Icom7100-Cw-Send.cmd'
$cwSendScriptPath = Join-Path $repositoryRoot 'packaging/diagnostics/Invoke-Icom7100-Cw-Send.ps1'
$defaultsLoaderPath = Join-Path $repositoryRoot 'packaging/diagnostics/Load-Icom7100-Defaults.cmd'
$instructionsPath = Join-Path $repositoryRoot 'docs/FIRST_RUN.md'

$publishArguments = @(
    'publish',
    $projectPath,
    '--configuration', 'Release',
    '--runtime', 'win-x64',
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '--output', $OutputDirectory,
    '--nologo'
)

& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

Copy-Item -LiteralPath $launcherPath -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $probeLauncherPath -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $audioProbeLauncherPath -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $monitorLauncherPath -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $cwPreflightLauncherPath -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $cwTransmitTestLauncherPath -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $cwSendLauncherPath -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $cwSendScriptPath -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $defaultsLoaderPath -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $instructionsPath -Destination (Join-Path $OutputDirectory 'README-FIRST-RUN.md') -Force

$archivePath = Join-Path (Split-Path -Parent $resolvedOutputDirectory) 'CWCopilot-Diagnostics-win-x64.zip'
$publicBundleFiles = @(
    (Join-Path $resolvedOutputDirectory 'CWCopilot.Cli.exe'),
    (Join-Path $resolvedOutputDirectory 'README-FIRST-RUN.md'),
    (Join-Path $resolvedOutputDirectory 'Start-Doctor.cmd'),
    (Join-Path $resolvedOutputDirectory 'Start-Icom7100-Probe.cmd'),
    (Join-Path $resolvedOutputDirectory 'Start-Icom7100-Audio-Probe.cmd')
    (Join-Path $resolvedOutputDirectory 'Start-Icom7100-Cw-Monitor.cmd')
    (Join-Path $resolvedOutputDirectory 'Start-Icom7100-Cw-Preflight.cmd')
    (Join-Path $resolvedOutputDirectory 'Start-Icom7100-Cw-Transmit-Test.cmd')
    (Join-Path $resolvedOutputDirectory 'Start-Icom7100-Cw-Send.cmd')
    (Join-Path $resolvedOutputDirectory 'Invoke-Icom7100-Cw-Send.ps1')
    (Join-Path $resolvedOutputDirectory 'Load-Icom7100-Defaults.cmd')
)
Compress-Archive -LiteralPath $publicBundleFiles -DestinationPath $archivePath -CompressionLevel Optimal -Force

Write-Host "Diagnostic bundle created: $resolvedOutputDirectory"
Write-Host "Transfer archive created: $archivePath"
