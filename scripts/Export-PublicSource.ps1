[CmdletBinding()]
param([string]$OutputDirectory, [switch]$PassThru)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'PublicSource.psm1') -Force
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $root 'local/diagnostics/public-source' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$null = New-Item -ItemType Directory -Path $output -Force
$files = @(Get-PublicSourceCandidates -RepositoryRoot $root)
if ($files.Count -eq 0) { throw 'Нельзя упаковать пустой набор исходников.' }
$findings = @(Get-PublicSourceFindings -RepositoryRoot $root -Files $files)
if ($findings.Count -gt 0) { throw 'Публичная проверка не пройдена. Выполните Test-PublicRepository.ps1; архив не создан.' }

# Снимок не зависит от последующих правок рабочего дерева. Ничего не добавляется в Git.
$id = [guid]::NewGuid().ToString('N')
$stage = Join-Path $output "source-$id"
$null = New-Item -ItemType Directory -Path $stage
$manifest = [System.Collections.Generic.List[string]]::new()
foreach ($relative in $files) {
    $source = Join-Path $root $relative
    $target = Join-Path $stage $relative
    $before = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
    $null = New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force
    [IO.File]::Copy($source, $target)
    $after = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($before -ne $after) { throw "Файл изменился при копировании: $relative. Повторите упаковку после завершения правок." }
    $manifest.Add("$after  $relative")
}
if (@(Get-PublicSourceFindings -RepositoryRoot $stage -Files $files).Count -gt 0) {
    throw 'Проверка скопированных исходников не пройдена; архив не создан.'
}
$manifestPath = Join-Path $output "CWCopilot-source-$id.manifest.sha256"
[IO.File]::WriteAllLines($manifestPath, $manifest, [Text.UTF8Encoding]::new($false))
$archivePath = Join-Path $output "CWCopilot-source-$id.zip"
$archive = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($relative in $files) {
        $entry = $archive.CreateEntry($relative.Replace('\', '/'), [IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        # Gradle wrapper сохраняет executable bit при распаковке на Unix.
        $mode = if ($relative -eq 'android/gradlew') { 33261 } else { 33188 }
        $entry.ExternalAttributes = [int]([long]$mode * 65536 - 4294967296)
        $inputFile = [IO.File]::OpenRead((Join-Path $stage $relative))
        $destination = $entry.Open()
        try { $inputFile.CopyTo($destination) } finally { $destination.Dispose(); $inputFile.Dispose() }
    }
} finally { $archive.Dispose() }

$archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    $expected = @($files)
    if ($archive.Entries.Count -ne $expected.Count) { throw 'Число файлов архива не соответствует манифесту.' }
    foreach ($entry in $archive.Entries) {
        if ($expected -notcontains $entry.FullName) { throw 'В архив попал файл вне публичного набора.' }
        $stream = $entry.Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
        finally { $stream.Dispose() }
        if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $stage $entry.FullName) -Algorithm SHA256).Hash.ToLowerInvariant()) {
            throw "Контрольная сумма архива не совпала: $($entry.FullName)"
        }
    }
} finally { $archive.Dispose() }
$result = [pscustomobject]@{ Archive = $archivePath; Manifest = $manifestPath; SourceDirectory = $stage; FileCount = $files.Count;
    Sha256 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant() }
if ($PassThru) { $result } else { Write-Host "Подготовлен локальный исходный архив: $($files.Count) файлов; отдельный манифест SHA256 рядом с ZIP. Публикация не выполнялась." }
