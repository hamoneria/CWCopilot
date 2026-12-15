[CmdletBinding()]
param([string]$OutputDirectory, [switch]$SkipDelivery, [string]$ReleaseVersion = '1.0.0',
    [string]$PreviousExecutable, [string]$SigningKeyPath, [switch]$UsePackageCache,
    [switch]$BuildInstaller, [version]$InstallerVersion,
    [ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$AuthenticodeThumbprint, [uri]$TimestampServer)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repositoryRoot 'artifacts/product-unified/win-x64'
}
$resolvedOutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $resolvedOutputDirectory -Force | Out-Null
# Чистый staging исключает попадание настроек и старых программ в архив.
$stagingDirectory = Join-Path $resolvedOutputDirectory ('release-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stagingDirectory | Out-Null
$project = Join-Path $repositoryRoot 'src/CWCopilot/CWCopilot.csproj'
$publishOptions = @('-m:1', '-p:UseSharedCompilation=false')
if ($UsePackageCache) {
    $packageCache = (dotnet nuget locals global-packages --list | Select-Object -Last 1) -replace '^[^:]+:\s*',''
    if (!(Test-Path -LiteralPath $packageCache -PathType Container)) { throw 'Локальный кэш пакетов не найден.' }
    $publishOptions += @('--source', $packageCache, '-p:NuGetAudit=false')
}
if ($BuildInstaller -and !$InstallerVersion) {
    if ($ReleaseVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'Для предварительного выпуска задайте InstallerVersion.' }
    $InstallerVersion = [version]$ReleaseVersion
}
function Set-ProductSignature([string]$Path) {
    if (!$AuthenticodeThumbprint) { return }
    $certificate = Get-Item -LiteralPath ("Cert:\CurrentUser\My\" + $AuthenticodeThumbprint)
    if (!$certificate.HasPrivateKey) { throw 'Нет доступа к ключу подписи программы.' }
    $sign = @{FilePath=$Path; Certificate=$certificate; HashAlgorithm='SHA256'}
    if ($TimestampServer) { $sign.TimestampServer = $TimestampServer.AbsoluteUri }
    $signature = Set-AuthenticodeSignature @sign
    if ($signature.Status -ne 'Valid' -or (Get-AuthenticodeSignature -LiteralPath $Path).Status -ne 'Valid') {
        throw 'Подпись программы не прошла проверку.'
    }
}
& dotnet publish $project @publishOptions --configuration Release --runtime win-x64 --self-contained true `
    "-p:Version=$ReleaseVersion" `
    "-p:PathMap=$repositoryRoot=/_/" `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
    --nologo --output $stagingDirectory
if ($LASTEXITCODE -ne 0) { throw "Product publish failed with exit code $LASTEXITCODE." }
$executables = @(Get-ChildItem -LiteralPath $stagingDirectory -Filter '*.exe' -File -Recurse)
if ($executables.Count -ne 1 -or $executables[0].Name -ne 'CWCopilot.exe') {
    throw 'The product must contain exactly one executable: CWCopilot.exe.'
}
Set-ProductSignature $executables[0].FullName
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'packaging/release/README-LOCAL-PORTABLE.md') -Destination $stagingDirectory
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'LICENSE') -Destination $stagingDirectory
$docsDirectory = Join-Path $stagingDirectory 'docs'
New-Item -ItemType Directory -Path $docsDirectory | Out-Null
foreach ($document in @('FIRST_RUN.md', 'PRODUCT_PROFILES.md', 'SIMULATION.md', 'XIEGU_X6100.md', 'REMOTE_MODE.md', 'ADIF.md', 'AI_ROBOT.md', 'NOTIFICATIONS.md', 'LOCALIZATION.md', 'RELEASE_CHECKS.md', 'IMPLEMENTATION_AUDIT.md', 'UPDATES.md')) {
    Copy-Item -LiteralPath (Join-Path $repositoryRoot "docs/$document") -Destination $docsDirectory
}
$androidDocs = Join-Path $stagingDirectory 'android'
New-Item -ItemType Directory -Path $androidDocs | Out-Null
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'android/README.md') -Destination $androidDocs
$archivePath = Join-Path $resolvedOutputDirectory 'CWCopilot-Product-win-x64.zip'
$packageFiles = @($executables[0].FullName, (Join-Path $stagingDirectory 'README-LOCAL-PORTABLE.md'),
    (Join-Path $stagingDirectory 'LICENSE'), $docsDirectory, $androidDocs)
Compress-Archive -LiteralPath $packageFiles `
    -DestinationPath $archivePath -CompressionLevel Optimal -Force
Write-Host "Product executable: $(Join-Path $stagingDirectory 'CWCopilot.exe')"
Write-Host "Product archive: $archivePath"

if (-not [string]::IsNullOrWhiteSpace($PreviousExecutable)) {
    if ([string]::IsNullOrWhiteSpace($SigningKeyPath)) { $SigningKeyPath = Join-Path $repositoryRoot 'local/keys/release-signing.p8' }
    if (-not (Test-Path -LiteralPath $SigningKeyPath -PathType Leaf)) { throw 'Локальный ключ подписи выпуска отсутствует.' }
    $currentExecutable = Join-Path $stagingDirectory 'CWCopilot.exe'
    $releaseHash = (Get-FileHash -LiteralPath $currentExecutable -Algorithm SHA256).Hash.ToLowerInvariant()
    $previousHash = (Get-FileHash -LiteralPath $PreviousExecutable -Algorithm SHA256).Hash.ToLowerInvariant()
    $packagePath = Join-Path $resolvedOutputDirectory ("CWCopilot-update-" + $previousHash.Substring(0, 12) + '-to-' + $releaseHash.Substring(0, 12) + '.cwupdate')
    $baseVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo([IO.Path]::GetFullPath($PreviousExecutable)).ProductVersion
    if ([string]::IsNullOrWhiteSpace($baseVersion)) { $baseVersion = '1.0.0' }
    $start = [Diagnostics.ProcessStartInfo]::new($currentExecutable)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    foreach ($argument in @('--make-update', [IO.Path]::GetFullPath($PreviousExecutable), $currentExecutable,
        $packagePath, $baseVersion, $ReleaseVersion, [IO.Path]::GetFullPath($SigningKeyPath))) { [void]$start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try { $process.WaitForExit(); if ($process.ExitCode -ne 0) { throw 'Подписанный пакет обновления не создан.' } }
    finally { $process.Dispose() }
    Write-Host "Проверенный пакет обновления: $([IO.Path]::GetFileName($packagePath))"
}

$releaseFiles = @($executables[0].FullName, $archivePath)
if ($BuildInstaller) {
    & (Join-Path $PSScriptRoot 'New-UserInstaller.ps1') -Executable $executables[0].FullName -OutputDirectory $resolvedOutputDirectory -Version $InstallerVersion
    $msi = Join-Path $resolvedOutputDirectory 'CWCopilot-win-x64.msi'
    Set-ProductSignature $msi
    $releaseFiles += $msi
}
if ($PreviousExecutable) { $releaseFiles += $packagePath }
$releaseFiles | ForEach-Object {
    (Get-FileHash -Algorithm SHA256 -LiteralPath $_).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($_)
} | Set-Content -LiteralPath (Join-Path $resolvedOutputDirectory 'SHA256SUMS.txt') -Encoding ascii

# Персональный каталог доставки хранится только в игнорируемых локальных настройках.
$deliverySettingsPath = Join-Path $repositoryRoot 'local/settings/release-delivery.json'
if (-not $SkipDelivery -and (Test-Path -LiteralPath $deliverySettingsPath)) {
    $deliverySettings = Get-Content -LiteralPath $deliverySettingsPath -Raw | ConvertFrom-Json
    if (-not [string]::IsNullOrWhiteSpace($deliverySettings.Directory)) {
        $deliveryDirectory = [System.IO.Path]::GetFullPath($deliverySettings.Directory)
        New-Item -ItemType Directory -Path $deliveryDirectory -Force | Out-Null
        $deliveryTarget = Join-Path $deliveryDirectory 'CWCopilot.exe'
        $deliverySource = Join-Path $stagingDirectory 'CWCopilot.exe'
        $pendingDirectory = Join-Path $deliveryDirectory 'update'
        New-Item -ItemType Directory -Path $pendingDirectory -Force | Out-Null
        $pendingExecutable = Join-Path $pendingDirectory 'CWCopilot.exe'
        Copy-Item -LiteralPath $deliverySource -Destination $pendingExecutable -Force
        if ((Get-FileHash -LiteralPath $pendingExecutable).Hash -ne
            (Get-FileHash -LiteralPath $deliverySource).Hash) {
            throw 'Проверка копии релиза не пройдена.'
        }
        try {
            # Замена в пределах одного диска не оставляет частично записанный exe.
            [System.IO.File]::Move($pendingExecutable, $deliveryTarget, $true)
            Write-Host "Релиз доставлен: $deliveryTarget"
        } catch [System.IO.IOException], [System.UnauthorizedAccessException] {
            Write-Warning "Не удалось заменить exe (возможно, он запущен). Готовое обновление: $pendingExecutable. Закройте приложение и серверы, затем замените основной exe этим файлом."
        }
    }
}
