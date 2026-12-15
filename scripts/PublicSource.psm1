Set-StrictMode -Version Latest

function Get-PublicSourceCandidates {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$RepositoryRoot)
    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = 'git'
    $start.WorkingDirectory = $RepositoryRoot
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    foreach ($argument in @('ls-files', '-z', '--cached', '--others', '--exclude-standard')) { [void]$start.ArgumentList.Add($argument) }
    $process = [System.Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEnd()
        $null = $process.StandardError.ReadToEnd()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw 'Не удалось получить публичный список файлов Git.' }
        $output.Split([char]0, [System.StringSplitOptions]::RemoveEmptyEntries) |
            Sort-Object -Unique | Where-Object { Test-Path -LiteralPath (Join-Path $RepositoryRoot $_) -PathType Leaf }
    } finally { $process.Dispose() }
}

function Get-PublicSourceFindings {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Files)
    $root = [System.IO.Path]::GetFullPath($RepositoryRoot).TrimEnd([char[]]@('/', '\'))
    $rootPrefix = $root + [System.IO.Path]::DirectorySeparatorChar
    $allowedRoots = @('.github', 'android', 'assets', 'contracts', 'docs', 'packaging', 'scripts', 'src', 'tests')
    $allowedTopLevel = @('.editorconfig', '.gitattributes', '.gitignore', 'CONTRIBUTING.md',
        'CWCopilot.sln', 'Directory.Build.props', 'Directory.Packages.props', 'LICENSE', 'README.md', 'README.ru.md',
        'SECURITY.md', 'global.json', '.env.example')
    $binaries = @{}
    $binaryManifest = Join-Path $root 'packaging/public-binaries.json'
    if (Test-Path -LiteralPath $binaryManifest -PathType Leaf) {
        foreach ($entry in (Get-Content -LiteralPath $binaryManifest -Raw | ConvertFrom-Json)) { $binaries[$entry.Path] = $entry.Sha256 }
    }
    $checks = @(
        @{ Rule = 'абсолютный локальный путь'; Pattern = '(?<![A-Za-z0-9])[A-Za-z]:[\\/]+[^\s"''<>]*|(?<![A-Za-z0-9])/(?:home|Users)/[^/\s"'']+' },
        @{ Rule = 'закрытый ключ'; Pattern = 'BEGIN [A-Z ]*PRIVATE KEY' },
        @{ Rule = 'ключ API или access token'; Pattern = '(?<![A-Za-z0-9])(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{30,}|sk-(?:ant-)?[A-Za-z0-9_-]{20,}|AQVN[A-Za-z0-9_-]{20,}|AIza[A-Za-z0-9_-]{20,}|xox[baprs]-[A-Za-z0-9-]{20,}|AKIA[A-Z0-9]{16})' },
        @{ Rule = 'секрет в URL'; Pattern = '(?i)https?://[^/\s"'']+:[^/@\s"'']+@' },
        @{ Rule = 'непроверенная конфигурация секрета'; Pattern = '(?i)["'']?(?:api[_-]?key|access[_-]?token|client[_-]?secret|password|connection[_-]?string)["'']?\s*[:=]\s*["''](?<value>[^"''\r\n]{8,})["'']' }
    )
    foreach ($file in $Files) {
        $relative = $file.Replace('\', '/')
        $path = [System.IO.Path]::GetFullPath((Join-Path $root $relative))
        $rule = $null
        if ($relative -match '[\x00-\x1f]' -or [System.IO.Path]::IsPathRooted($relative) -or $relative.Split('/') -contains '..' -or
            -not $path.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) { $rule = 'путь вне публичного дерева' }
        elseif (($relative -notmatch '/' -and $allowedTopLevel -notcontains $relative) -or
            ($relative -match '/' -and $allowedRoots -notcontains $relative.Split('/')[0])) { $rule = 'каталог или корневой файл не разрешён для исходного архива' }
        elseif ($relative -match '(?i)(^|/)(?:\.git|\.gradle|\.idea|\.vs|\.vscode|\.kotlin|bin|obj|node_modules|local|logs|recordings|traces|crashdumps|TestResults|station-sessions)(/|$)' -or
            ($relative -match '(?i)(^|/)(?:AGENTS\.md|local\.properties|secrets\.json|appsettings\.(?:Local|Development)\.json|\.env(?:\..+)?|signing[^/]*\.(?:json|properties))$' -and $relative -ne '.env.example') -or
            $relative -match '(?i)\.(?:jks|keystore|p12|pfx|pem|key|adi|adif|wav|flac|mp3|pcap|pcapng|trace|jsonl|log|dmp|trx|exe|dll|zip|7z|tar|gz|apk|aab)$') { $rule = 'приватные данные, учётные данные или результат сборки' }
        if ($rule) { [pscustomobject]@{ Path = $relative; Line = 0; Rule = $rule }; continue }
        $part = $path
        $linked = $false
        while ($part.Length -gt $root.Length) {
            if ((Get-Item -LiteralPath $part -Force).Attributes -band [System.IO.FileAttributes]::ReparsePoint) { $linked = $true; break }
            $part = [System.IO.Path]::GetDirectoryName($part)
        }
        if ($linked) { [pscustomobject]@{ Path = $relative; Line = 0; Rule = 'символическая ссылка или junction требует отдельной проверки' }; continue }
        if ($binaries.ContainsKey($relative)) {
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $binaries[$relative]) {
                [pscustomobject]@{ Path = $relative; Line = 0; Rule = 'двоичный ресурс изменился после проверки' }
            }
            continue
        }
        try {
            if ((Get-Item -LiteralPath $path).Length -gt 5MB) { throw 'Размер требует отдельной проверки.' }
            $content = [System.IO.File]::ReadAllText($path, [System.Text.UTF8Encoding]::new($false, $true))
            if ($content.Contains([char]0)) { throw 'Двоичные данные.' }
        } catch { [pscustomobject]@{ Path = $relative; Line = 0; Rule = 'непроверенный двоичный или слишком большой файл' }; continue }
        $lineNumber = 0
        foreach ($originalLine in ($content -split '\r?\n')) {
            $lineNumber++
            # GUID и RGB — технические числа, не позывные или локаторы.
            $line = [regex]::Replace($originalLine, '\b[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\b|#[0-9a-fA-F]{6,8}\b', ' ')
            foreach ($check in $checks) {
                foreach ($match in [regex]::Matches($line, $check.Pattern)) {
                    if ($check.Rule -eq 'непроверенная конфигурация секрета' -and $match.Groups['value'].Value -match '(?i)synthetic|test|example|placeholder|dummy|\{.*\}|^none$|^X-CWCopilot-Access-Token$') { continue }
                    if ($check.Rule -eq 'секрет в URL' -and $match.Value -match '(?i)user:pass(?:word)?@') { continue }
                    [pscustomobject]@{ Path = $relative; Line = $lineNumber; Rule = $check.Rule }
                }
            }
            foreach ($match in [regex]::Matches($line, '(?<![A-Za-z0-9])(?:[A-Z]{1,2}[0-9]{1,2}[A-Z]{2,4})(?![A-Za-z0-9])')) {
                if ($match.Value -match '^XX[0-9]+[A-Z]+$|^AA0[01][A-X]{2}$' -or ($match.Value -match '^X[0-9]+TEST$' -and $match.Index -gt 0 -and $line[$match.Index - 1] -eq '?')) { continue }
                [pscustomobject]@{ Path = $relative; Line = $lineNumber; Rule = 'позывной вне синтетического пространства' }
            }
            foreach ($match in [regex]::Matches($line, '(?i)\bCOM[0-9]+\b')) {
                if ($match.Value -match '(?i)^COM(?:9[0-9]{2})$') { continue }
                [pscustomobject]@{ Path = $relative; Line = $lineNumber; Rule = 'идентификатор COM-порта вне синтетического диапазона' }
            }
            foreach ($match in [regex]::Matches($line, '(?<![A-Za-z0-9])[A-R]{2}[0-9]{2}(?:[a-x]{2})?(?![A-Za-z0-9])')) {
                if ($match.Value -match '^AA0[01](?:[a-x]{2})?$') { continue }
                [pscustomobject]@{ Path = $relative; Line = $lineNumber; Rule = 'локатор требует проверки синтетического происхождения' }
            }
            foreach ($match in [regex]::Matches($line, '(?i)\b[A-Z0-9._%+-]+@(?<domain>[A-Z0-9.-]+\.[A-Z]{2,})\b')) {
                if ($match.Groups['domain'].Value -match '(?i)(?:\.(?:invalid|test|example)|^example\.(?:com|net|org))$') { continue }
                [pscustomobject]@{ Path = $relative; Line = $lineNumber; Rule = 'адрес электронной почты вне доменов примеров' }
            }
            foreach ($match in [regex]::Matches($line, '(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])')) {
                if ($match.Value -match '^(?:127\.|0\.0\.0\.0$|255\.255\.255\.255$|192\.0\.2\.|198\.51\.100\.|203\.0\.113\.)') { continue }
                if ($line -notmatch '(?i)https?://|address|endpoint|origin|server|host|remote|vpn') { continue }
                [pscustomobject]@{ Path = $relative; Line = $lineNumber; Rule = 'сетевой адрес вне loopback и документационных сетей' }
            }
        }
    }
}

Export-ModuleMember -Function Get-PublicSourceCandidates, Get-PublicSourceFindings
