[CmdletBinding()]
param([string]$RepositoryRoot = (Split-Path -Parent $PSScriptRoot), [switch]$PassThru)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'PublicSource.psm1') -Force
$files = @(Get-PublicSourceCandidates -RepositoryRoot $RepositoryRoot)
if ($files.Count -eq 0) { throw 'Публичный список исходников пуст.' }
$findings = @(Get-PublicSourceFindings -RepositoryRoot $RepositoryRoot -Files $files)
if ($PassThru) { $findings; return }
if ($findings.Count -gt 0) {
    # В вывод попадают только место и вид проблемы, никогда найденное значение.
    foreach ($finding in $findings) { Write-Host ("{0}:{1}: {2}" -f $finding.Path, $finding.Line, $finding.Rule) }
    throw "Проверка публичного дерева обнаружила замечания: $($findings.Count)."
}
Write-Host "Проверено файлов: $($files.Count). Автоматическая проверка пройдена; двоичные ресурсы сверены по SHA256."
