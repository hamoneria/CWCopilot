[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$ArchivePath
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repositoryRoot 'artifacts/web/win-x64'
}
if ([string]::IsNullOrWhiteSpace($ArchivePath)) {
    $ArchivePath = Join-Path (Split-Path -Parent $OutputDirectory) 'CWCopilot-Web-update.zip'
}

$resolvedOutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
$resolvedArchivePath = [System.IO.Path]::GetFullPath($ArchivePath)
New-Item -ItemType Directory -Path $resolvedOutputDirectory -Force | Out-Null
New-Item -ItemType Directory -Path (Split-Path -Parent $resolvedArchivePath) -Force |
    Out-Null

$webProject = Join-Path $repositoryRoot 'src/CWCopilot.Web/CWCopilot.Web.csproj'
& dotnet publish $webProject `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    --output $resolvedOutputDirectory `
    --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Web publish failed with exit code $LASTEXITCODE."
}

$packageFiles = @(
    'Start-CWCopilot-Web.cmd',
    'Start-CWCopilot-Web-Remote.cmd',
    'Reconfigure-CWCopilot-Web-Remote.cmd',
    'Invoke-CWCopilot-Web.ps1',
    'Invoke-CWCopilot-Web-Remote.ps1',
    'README-WEB.md'
)
foreach ($name in $packageFiles) {
    Copy-Item -LiteralPath (Join-Path $repositoryRoot "packaging/web/$name") `
        -Destination $resolvedOutputDirectory -Force
}
Copy-Item -LiteralPath (
    Join-Path $repositoryRoot 'packaging/desktop/Invoke-CWCopilot-RustDesk-Relay.ps1') `
    -Destination $resolvedOutputDirectory -Force

$bundleNames = @(
    'CWCopilot.Web.exe',
    'wwwroot',
    'Invoke-CWCopilot-RustDesk-Relay.ps1'
) + $packageFiles
$bundleFiles = $bundleNames | ForEach-Object {
    Join-Path $resolvedOutputDirectory $_
}
Compress-Archive -LiteralPath $bundleFiles `
    -DestinationPath $resolvedArchivePath -CompressionLevel Optimal -Force

Write-Host "Web update created: $resolvedArchivePath"
