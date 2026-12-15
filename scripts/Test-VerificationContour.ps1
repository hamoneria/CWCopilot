[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot

& (Join-Path $PSScriptRoot 'Test-PublicRepository.ps1')
Import-Module (Join-Path $PSScriptRoot 'PublicSource.psm1') -Force
$files = @(Get-PublicSourceCandidates -RepositoryRoot $repositoryRoot)
# Русские комментарии и сообщения инструментов разрешены правилами проекта.
# Языковая проверка относится только к английским/немецким каталогам и wire-fixtures;
# персональные данные во ВСЕХ исходниках уже проверены общим privacy gate выше.
$cyrillicForbidden = @(
    '^contracts/fixtures/',
    '^src/CWCopilot\.Desktop/Resources/Strings\.resx$',
    '^src/CWCopilot\.Desktop/Resources/Strings\.(en|de)\.resx$',
    '^android/app/src/main/res/values(?:-en|-de)?/strings\.xml$'
)
$findings = [System.Collections.Generic.List[string]]::new()

foreach ($relativePath in $files) {
    $normalized = $relativePath.Replace('\', '/')
    $forbiddenCatalog = @($cyrillicForbidden | Where-Object { $normalized -match $_ }).Count -gt 0
    $combinedWebCatalog = $normalized -match '^src/.+/(?:locales|translations)\.(?:js|json)$'
    if (-not $forbiddenCatalog -and -not $combinedWebCatalog) { continue }
    $fullPath = Join-Path $repositoryRoot $relativePath
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        continue
    }
    $content = Get-Content -Raw -Encoding UTF8 -LiteralPath $fullPath
    if ($null -eq $content -or $content -notmatch '\p{IsCyrillic}') {
        continue
    }

    if ($forbiddenCatalog) {
        $findings.Add("$relativePath`: Cyrillic is forbidden in this public contract/resource")
        continue
    }
    foreach ($language in @('en', 'de')) {
        $pattern = '(?ms)^\s*["'']?' + $language + '["'']?\s*:\s*\{(?<body>.*?)(?=^\s*["'']?(?:de|ru)["'']?\s*:\s*\{|\z)'
        $catalog = [regex]::Match($content, $pattern)
        if ($catalog.Success -and $catalog.Groups['body'].Value -match '\p{IsCyrillic}') {
            $findings.Add("$relativePath`: Cyrillic is forbidden in the $language catalog")
        }
    }
}

$forbiddenProjects = @(
    'CWCopilot.Agent',
    'CWCopilot.Radio',
    'CWCopilot.Audio',
    'CWCopilot.Runtime',
    'CWCopilot.Storage',
    'CWCopilot.Desktop',
    'CWCopilot.Cli'
)
foreach ($safeProjectRelativePath in @(
    'src/CWCopilot.SimulatorHost/CWCopilot.SimulatorHost.csproj',
    'src/CWCopilot.VirtualAgent/CWCopilot.VirtualAgent.csproj'
)) {
    $safeProject = Join-Path $repositoryRoot $safeProjectRelativePath
    [xml]$safeProjectXml = Get-Content -Raw -Encoding UTF8 -LiteralPath $safeProject
    foreach ($reference in @($safeProjectXml.Project.ItemGroup.ProjectReference)) {
        $include = [string]$reference.Include
        foreach ($forbidden in $forbiddenProjects) {
            if ($include.IndexOf(
                    $forbidden,
                    [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $findings.Add(
                    "$safeProjectRelativePath`: forbidden hardware/runtime reference $include")
            }
        }
    }
}

if ($findings.Count -gt 0) {
    $findings | Sort-Object -Unique | ForEach-Object { Write-Error $_ }
    throw 'The independent verification contour found acceptance failures.'
}

Write-Host (
    "Verification contour static gates passed. Files checked: {0}." -f
    $files.Count)
