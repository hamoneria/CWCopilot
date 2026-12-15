[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$run = Join-Path $repository ('local/diagnostics/source-roundtrip/' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $run -Force
$first = & (Join-Path $PSScriptRoot 'Export-PublicSource.ps1') -OutputDirectory (Join-Path $run 'first') -PassThru
$clean = Join-Path $run 'clean'
[IO.Compression.ZipFile]::ExtractToDirectory($first.Archive, $clean)
# Git нужен только для отбора исходников; индекс остаётся пустым, коммитов и remotes нет.
$start = [Diagnostics.ProcessStartInfo]::new('git')
$start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.WorkingDirectory = $clean
$start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
foreach ($argument in @('init', '--quiet')) { [void]$start.ArgumentList.Add($argument) }
$process = [Diagnostics.Process]::Start($start)
try {
    $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
    $process.WaitForExit(); $null = $stdout.GetAwaiter().GetResult(); $null = $stderr.GetAwaiter().GetResult()
    if ($process.ExitCode -ne 0) { throw 'Не удалось создать пустой проверочный Git-репозиторий.' }
} finally { $process.Dispose() }
& (Join-Path $clean 'scripts/Test-PublicRepository.ps1')
$second = & (Join-Path $clean 'scripts/Export-PublicSource.ps1') -OutputDirectory (Join-Path $run 'second') -PassThru
if ($first.FileCount -ne $second.FileCount -or $first.Sha256 -ne $second.Sha256) {
    throw 'Повторный исходный архив отличается от первого.'
}
if (@(Compare-Object (Get-Content -LiteralPath $first.Manifest) (Get-Content -LiteralPath $second.Manifest)).Count -gt 0) {
    throw 'Набор файлов или контрольные суммы повторной упаковки изменились.'
}
@{ FileCount = $first.FileCount; IdenticalArchive = $true; PrivacyPassed = $true; Sha256 = $first.Sha256 } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'result.json')
Write-Host "Круг исходного архива пройден: $($first.FileCount) файлов, одинаковый SHA256 ZIP, повторная проверка приватности успешна."
