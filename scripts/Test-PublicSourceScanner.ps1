[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'PublicSource.psm1') -Force
$root = Join-Path (Split-Path -Parent $PSScriptRoot) ('local/diagnostics/privacy-checks/' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path (Join-Path $root 'src'), (Join-Path $root 'assets'), (Join-Path $root 'packaging') -Force
$count = 0
function Assert-Finding([string]$Path, [string]$Content, [bool]$Expected) {
    [IO.File]::WriteAllText((Join-Path $root $Path), $Content)
    $found = @(Get-PublicSourceFindings -RepositoryRoot $root -Files @($Path))
    if (($found.Count -gt 0) -ne $Expected) { throw "Неверный результат проверки: $Path" }
    foreach ($entry in $found) {
        if ($entry.PSObject.Properties.Name -contains 'Value' -or $entry.PSObject.Properties.Name -contains 'Content') {
            throw 'Отчёт не должен содержать найденное значение.'
        }
    }
    $script:count++
}

$generatedKey = 'sk-' + ('z' * 30)
foreach ($extension in @('resx', 'js', 'mjs', 'html', 'css', 'kt', 'config', 'sh', 'unlisted-extension')) {
    Assert-Finding "src/example.$extension" ("line one`n" + $generatedKey) $true
}
Assert-Finding 'src/example.txt' ('C' + ':' + [char]92 + 'synthetic' + [char]92 + 'private.json') $true
Assert-Finding 'src/example.txt' ('ZZ' + '9' + 'ABC') $true
Assert-Finding 'src/example.txt' ('COM' + '42') $true
Assert-Finding 'src/example.txt' ('author' + '@' + 'station-domain.org') $true
Assert-Finding 'src/example.txt' ('https://station.invalid/?password="' + ('q' * 20) + '"') $true
Assert-Finding 'src/example.txt' 'XX0TEST XX1TEST/P XX3AAA AA00AA AA01aa COM999 http://127.0.0.1:7310/ user@example.invalid' $false
Assert-Finding 'src/example.txt' 'RustDesk-Kompatibilitaetsverbindung UTF8 SHA256 #A1B2C3 12345678-1234-5678-abcd-123456789abc' $false
Assert-Finding 'src/example.txt' 'const val ACCESS_TOKEN = "X-CWCopilot-Access-Token"' $false
Assert-Finding 'src/example.txt' 'password = "synthetic-пароль-123"' $false
[IO.File]::WriteAllBytes((Join-Path $root 'assets/unreviewed.bin'), [byte[]]@(0, 255, 254))
if (@(Get-PublicSourceFindings -RepositoryRoot $root -Files @('assets/unreviewed.bin')).Count -ne 1) { throw 'Неизвестный binary должен быть запрещён.' }
$count++
$null = New-Item -ItemType Directory -Path (Join-Path $root 'src/local') -Force
Assert-Finding 'src/local/settings.json' '{}' $true
Assert-Finding 'src/secrets.json' '{}' $true
Assert-Finding 'src/export.adi' '<eor>' $true
[IO.File]::WriteAllText((Join-Path $root 'packaging/public-binaries.json'),
    (@{ Path = 'assets/unreviewed.bin'; Sha256 = (Get-FileHash -LiteralPath (Join-Path $root 'assets/unreviewed.bin')).Hash } | ConvertTo-Json))
if (@(Get-PublicSourceFindings -RepositoryRoot $root -Files @('assets/unreviewed.bin')).Count -ne 0) { throw 'Проверенный binary должен проходить.' }
[IO.File]::AppendAllText((Join-Path $root 'assets/unreviewed.bin'), 'changed')
if (@(Get-PublicSourceFindings -RepositoryRoot $root -Files @('assets/unreviewed.bin')).Count -ne 1) { throw 'Изменённый binary должен быть запрещён.' }
$count += 2
Write-Host "Проверки сканера: $count успешно. Синтетические отрицательные fixtures остались только в игнорируемом каталоге."
