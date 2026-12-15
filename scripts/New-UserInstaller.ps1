[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][version]$Version
)
$ErrorActionPreference = 'Stop'
# Создаём базу Windows Installer без установки и без запуска содержимого.
$exe = Get-Item -LiteralPath $Executable
if ($exe.Name -cne 'CWCopilot.exe' -or $exe.Length -gt [int]::MaxValue) { throw 'Ожидается единый CWCopilot.exe.' }
if ($Version.Build -lt 0 -or $Version.Major -gt 255 -or $Version.Minor -gt 255 -or $Version.Build -gt 65535) {
    throw 'Версия MSI должна содержать три числовые части в пределах формата Windows Installer.'
}
$productVersion = $Version.ToString(3)
$destination = [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
$stage = [IO.Directory]::CreateDirectory((Join-Path $destination ('msi-' + [guid]::NewGuid().ToString('N')))).FullName
$cabinet = Join-Path $stage 'payload.cab'
$package = Join-Path $stage 'CWCopilot.msi'
& makecab.exe /D CompressionType=MSZIP $exe.FullName $cabinet | Out-Null
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $cabinet)) { throw 'Не удалось создать CAB.' }

function Invoke-InstallerMethod($obj,[string]$name,[object[]]$arguments) {
    $obj.GetType().InvokeMember($name,[Reflection.BindingFlags]::InvokeMethod,$null,$obj,$arguments)
}
function Set-InstallerProperty($obj,[string]$name,[int]$index,$value) {
    $obj.GetType().InvokeMember($name,[Reflection.BindingFlags]::SetProperty,$null,$obj,@($index,$value))
}
function Invoke-InstallerSql([string]$sql,$record=$null) {
    $view = Invoke-InstallerMethod $database OpenView @($sql)
    try { Invoke-InstallerMethod $view Execute @($record) }
    finally { Invoke-InstallerMethod $view Close @() }
}
function New-InstallerTable([string]$name,[string]$columns) {
    $definition = $columns -replace '\[([A-Za-z0-9_]+)\]', '`$1`'
    Invoke-InstallerSql ('CREATE TABLE `' + $name + '` (' + $definition + ')')
}
function Add-InstallerRow([string]$table,[string]$columns,[object[]]$values) {
    $fields = $columns.Split(',')
    if ($fields.Length -ne $values.Length) { throw "Неверное число полей в $table." }
    $quoted = '`' + ($fields -join '`,`') + '`'
    $record = Invoke-InstallerMethod $installer CreateRecord @($values.Length)
    for ($i=0; $i -lt $values.Length; $i++) {
        $value = $values[$i]
        if ($value -is [int]) { Set-InstallerProperty $record IntegerData ($i+1) $value }
        elseif ($null -ne $value) { Set-InstallerProperty $record StringData ($i+1) ([string]$value) }
    }
    $markers = (@('?') * $values.Length) -join ','
    Invoke-InstallerSql ('INSERT INTO `' + $table + '` (' + $quoted + ') VALUES (' + $markers + ')') $record
}
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = Invoke-InstallerMethod $installer OpenDatabase @([string]$package,[int]3)
$summary = $database.GetType().InvokeMember('SummaryInformation','GetProperty',$null,$database,@(12))
foreach ($entry in @{
    2='Installation Database'; 3='CWCopilot'; 4='CWCopilot'; 7='x64;1033'
    9=[guid]::NewGuid().ToString('B').ToUpperInvariant(); 14=500; 15=10; 18='CWCopilot'
}.GetEnumerator()) { Set-InstallerProperty $summary Property $entry.Key $entry.Value }
Invoke-InstallerMethod $summary Persist @()
New-InstallerTable Property '[Property] CHAR(72) NOT NULL, [Value] CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY [Property]'
New-InstallerTable Directory '[Directory] CHAR(72) NOT NULL, [Directory_Parent] CHAR(72), [DefaultDir] CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY [Directory]'
New-InstallerTable Component '[Component] CHAR(72) NOT NULL, [ComponentId] CHAR(38), [Directory_] CHAR(72) NOT NULL, [Attributes] SHORT NOT NULL, [Condition] CHAR(255), [KeyPath] CHAR(72) PRIMARY KEY [Component]'
New-InstallerTable Feature '[Feature] CHAR(38) NOT NULL, [Feature_Parent] CHAR(38), [Title] CHAR(64) LOCALIZABLE, [Description] CHAR(255) LOCALIZABLE, [Display] SHORT, [Level] SHORT NOT NULL, [Directory_] CHAR(72), [Attributes] SHORT NOT NULL PRIMARY KEY [Feature]'
New-InstallerTable FeatureComponents '[Feature_] CHAR(38) NOT NULL, [Component_] CHAR(72) NOT NULL PRIMARY KEY [Feature_], [Component_]'
New-InstallerTable File '[File] CHAR(72) NOT NULL, [Component_] CHAR(72) NOT NULL, [FileName] CHAR(255) NOT NULL LOCALIZABLE, [FileSize] LONG NOT NULL, [Version] CHAR(72), [Language] CHAR(20), [Attributes] SHORT, [Sequence] SHORT NOT NULL PRIMARY KEY [File]'
New-InstallerTable Media '[DiskId] SHORT NOT NULL, [LastSequence] SHORT NOT NULL, [DiskPrompt] CHAR(64) LOCALIZABLE, [Cabinet] CHAR(255), [VolumeLabel] CHAR(32), [Source] CHAR(72) PRIMARY KEY [DiskId]'
New-InstallerTable Registry '[Registry] CHAR(72) NOT NULL, [Root] SHORT NOT NULL, [Key] CHAR(255) NOT NULL LOCALIZABLE, [Name] CHAR(255) LOCALIZABLE, [Value] CHAR(0) LOCALIZABLE, [Component_] CHAR(72) NOT NULL PRIMARY KEY [Registry]'
New-InstallerTable Shortcut '[Shortcut] CHAR(72) NOT NULL, [Directory_] CHAR(72) NOT NULL, [Name] CHAR(128) NOT NULL LOCALIZABLE, [Component_] CHAR(72) NOT NULL, [Target] CHAR(72) NOT NULL, [Arguments] CHAR(255), [Description] CHAR(255) LOCALIZABLE, [Hotkey] SHORT, [Icon_] CHAR(72), [IconIndex] SHORT, [ShowCmd] SHORT, [WkDir] CHAR(72) PRIMARY KEY [Shortcut]'
New-InstallerTable RemoveFile '[FileKey] CHAR(72) NOT NULL, [Component_] CHAR(72) NOT NULL, [FileName] CHAR(255) LOCALIZABLE, [DirProperty] CHAR(72) NOT NULL, [InstallMode] SHORT NOT NULL PRIMARY KEY [FileKey]'
New-InstallerTable Upgrade '[UpgradeCode] CHAR(38) NOT NULL, [VersionMin] CHAR(20), [VersionMax] CHAR(20), [Language] CHAR(255), [Attributes] LONG NOT NULL, [Remove] CHAR(255), [ActionProperty] CHAR(72) NOT NULL PRIMARY KEY [UpgradeCode], [VersionMin], [VersionMax], [Language], [Attributes]'
New-InstallerTable LaunchCondition '[Condition] CHAR(255) NOT NULL, [Description] CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY [Condition]'
$upgrade = '{3AA0FADE-065F-4F72-ABD1-BE48506908BF}'
foreach ($entry in @{
    ProductCode=[guid]::NewGuid().ToString('B').ToUpperInvariant(); ProductVersion=$productVersion; ProductName='CWCopilot'
    ProductLanguage='1033'; Manufacturer='CWCopilot'; UpgradeCode=$upgrade; INSTALLLEVEL='1'
    SecureCustomProperties='PREVIOUSPRODUCTS;NEWERPRODUCTS'; ARPNOMODIFY='1'
}.GetEnumerator()) { Add-InstallerRow Property 'Property,Value' @($entry.Key,$entry.Value) }
Add-InstallerRow Upgrade 'UpgradeCode,VersionMax,Attributes,ActionProperty' @($upgrade,$productVersion,0,'PREVIOUSPRODUCTS')
Add-InstallerRow Upgrade 'UpgradeCode,VersionMin,Attributes,ActionProperty' @($upgrade,$productVersion,258,'NEWERPRODUCTS')
Add-InstallerRow LaunchCondition 'Condition,Description' @('Installed OR NOT NEWERPRODUCTS','The same or a newer version is already installed.')
Add-InstallerRow LaunchCondition 'Condition,Description' @('Installed OR (VersionNT64 AND NOT ALLUSERS)','CWCopilot requires a per-user installation on 64-bit Windows.')
Add-InstallerRow Directory 'Directory,DefaultDir' @('TARGETDIR','SourceDir')
Add-InstallerRow Directory 'Directory,Directory_Parent,DefaultDir' @('LocalAppDataFolder','TARGETDIR','.')
Add-InstallerRow Directory 'Directory,Directory_Parent,DefaultDir' @('ProgramMenuFolder','TARGETDIR','.')
Add-InstallerRow Directory 'Directory,Directory_Parent,DefaultDir' @('UserPrograms','LocalAppDataFolder','Programs')
Add-InstallerRow Directory 'Directory,Directory_Parent,DefaultDir' @('INSTALLDIR','UserPrograms','CWCOPI~1|CWCopilot')
Add-InstallerRow Component 'Component,ComponentId,Directory_,Attributes,KeyPath' @('Application','{CD128962-015F-4349-B04D-304425674E4B}','INSTALLDIR',260,'UserMarker')
Add-InstallerRow Registry 'Registry,Root,Key,Name,Value,Component_' @('UserMarker',1,'Software\CWCopilot\Setup','Version',$productVersion,'Application')
Add-InstallerRow Feature 'Feature,Title,Display,Level,Attributes' @('Main','CWCopilot',1,1,0)
Add-InstallerRow FeatureComponents 'Feature_,Component_' @('Main','Application')
Add-InstallerRow File 'File,Component_,FileName,FileSize,Version,Attributes,Sequence' @('CWCopilot.exe','Application','CWCOPI~1.EXE|CWCopilot.exe',[int]$exe.Length,$productVersion,16384,1)
Add-InstallerRow Media 'DiskId,LastSequence,Cabinet' @(1,1,'#payload.cab')
Add-InstallerRow Shortcut 'Shortcut,Directory_,Name,Component_,Target,WkDir' @('StartApp','ProgramMenuFolder','CWCOPI~1|CWCopilot','Application','[#CWCopilot.exe]','INSTALLDIR')
Add-InstallerRow RemoveFile 'FileKey,Component_,DirProperty,InstallMode' @('EmptyAppDir','Application','INSTALLDIR',2)
$stream = Invoke-InstallerMethod $installer CreateRecord @(1)
Invoke-InstallerMethod $stream SetStream @(1,[string]$cabinet)
Invoke-InstallerSql "INSERT INTO ``_Streams`` (``Name``, ``Data``) VALUES ('payload.cab', ?)" $stream
$actions = [ordered]@{
    FindRelatedProducts=25; LaunchConditions=100; CostInitialize=800; FileCost=900; CostFinalize=1000
    InstallValidate=1400; InstallInitialize=1500; RemoveExistingProducts=1510; ProcessComponents=1600
    UnpublishFeatures=1800; RemoveShortcuts=3200; RemoveRegistryValues=3300; RemoveFiles=3500
    InstallFiles=4000; CreateShortcuts=4500; WriteRegistryValues=5000; RegisterUser=6000; RegisterProduct=6100
    PublishFeatures=6300; PublishProduct=6400; InstallFinalize=6600
}
foreach ($table in @('InstallExecuteSequence','InstallUISequence')) {
    New-InstallerTable $table '[Action] CHAR(72) NOT NULL, [Condition] CHAR(255), [Sequence] SHORT PRIMARY KEY [Action]'
    foreach ($entry in $actions.GetEnumerator()) {
        if ($table -eq 'InstallUISequence' -and $entry.Value -gt 1000) { continue }
        Add-InstallerRow $table 'Action,Sequence' @($entry.Key,$entry.Value)
    }
    if ($table -eq 'InstallUISequence') { Add-InstallerRow $table 'Action,Sequence' @('ExecuteAction',1300) }
}
Invoke-InstallerMethod $database Commit @()
# Проверяем каждый байт встроенного CAB и извлекаем только известный файл в новый каталог.
$view = Invoke-InstallerMethod $database OpenView @("SELECT ``Data`` FROM ``_Streams`` WHERE ``Name`` = 'payload.cab'")
Invoke-InstallerMethod $view Execute @($null)
$embedded = Invoke-InstallerMethod $view Fetch @()
$size = $embedded.GetType().InvokeMember('DataSize','GetProperty',$null,$embedded,@(1))
if ($size -ne (Get-Item -LiteralPath $cabinet).Length) { throw 'Размер встроенного CAB не совпал.' }
$digest = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
try {
    for ($remaining = $size; $remaining -gt 0; $remaining -= $count) {
        $count = [Math]::Min([int]$remaining, [int]1048576)
        $chunk = Invoke-InstallerMethod $embedded ReadStream @(1,$count,1)
        if ($chunk.Length -ne $count) { throw 'CAB прочитан не полностью.' }
        $digest.AppendData([Text.Encoding]::Latin1.GetBytes($chunk))
    }
    if ([Convert]::ToHexString($digest.GetHashAndReset()) -ne (Get-FileHash -LiteralPath $cabinet).Hash) {
        throw 'Содержимое встроенного CAB отличается от исходного.'
    }
}
finally { $digest.Dispose(); Invoke-InstallerMethod $view Close @() }
$extracted = [IO.Directory]::CreateDirectory((Join-Path $stage 'verify')).FullName
& expand.exe -R $cabinet $extracted | Out-Null
if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath (Join-Path $extracted 'CWCopilot.exe')).Hash -ne
    (Get-FileHash -LiteralPath $exe.FullName).Hash) { throw 'Контрольная сумма программы в MSI не совпала.' }
foreach ($object in @($embedded,$view,$stream,$summary,$database,$installer)) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($object) }
[GC]::Collect()
[GC]::WaitForPendingFinalizers()
$target = Join-Path $destination 'CWCopilot-win-x64.msi'
Copy-Item -LiteralPath $package -Destination $target -Force
Write-Host 'MSI создан без запуска установщика.'
