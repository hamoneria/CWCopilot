param([switch]$InitializeSigning, [switch]$Offline)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot -Parent
$keyDirectory = Join-Path $repository 'local/keys/android'
$keyFile = Join-Path $keyDirectory 'cwcopilot-release.p12'
$protectedFile = Join-Path $keyDirectory 'password.dpapi'
if (-not $env:JAVA_HOME) { throw 'Set JAVA_HOME to an installed JDK before building.' }
$keytool = Join-Path $env:JAVA_HOME 'bin/keytool.exe'
if (-not (Test-Path -LiteralPath $keytool)) { throw 'The selected JDK does not contain keytool.' }
if ((Test-Path -LiteralPath $keyFile) -ne (Test-Path -LiteralPath $protectedFile)) {
    throw 'Signing files are incomplete. Restore the existing key and its protected password; they will not be regenerated.'
}
if (-not (Test-Path -LiteralPath $keyFile)) {
    if (-not $InitializeSigning) { throw 'No signing key exists. Use -InitializeSigning only for the first local release.' }
    New-Item -ItemType Directory -Force -Path $keyDirectory | Out-Null
    $passwordBytes = New-Object byte[] 32
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($passwordBytes) } finally { $random.Dispose() }
    $passwordText = [Convert]::ToBase64String($passwordBytes)
    $securePassword = ConvertTo-SecureString $passwordText -AsPlainText -Force
    [IO.File]::WriteAllText($protectedFile, (ConvertFrom-SecureString $securePassword))
    $previousInitialPassword = $env:CWCOPILOT_ANDROID_INITIAL_PASSWORD
    try {
        $env:CWCOPILOT_ANDROID_INITIAL_PASSWORD = $passwordText
        & $keytool -genkeypair -storetype PKCS12 -keystore $keyFile -alias cwcopilot-release -keyalg RSA -keysize 3072 -validity 10000 -dname 'CN=CWCopilot Android Release' '-storepass:env' CWCOPILOT_ANDROID_INITIAL_PASSWORD '-keypass:env' CWCOPILOT_ANDROID_INITIAL_PASSWORD
        if ($LASTEXITCODE -ne 0) { throw 'Android signing key generation failed. Existing files were retained for recovery.' }
    } finally {
        $env:CWCOPILOT_ANDROID_INITIAL_PASSWORD = $previousInitialPassword
        $passwordText = $null; [Array]::Clear($passwordBytes, 0, $passwordBytes.Length)
    }
}
$securePassword = ConvertTo-SecureString ([IO.File]::ReadAllText($protectedFile))
$pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePassword)
$previousPath = $env:CWCOPILOT_ANDROID_KEYSTORE
$previousPassword = $env:CWCOPILOT_ANDROID_KEY_PASSWORD
try {
    $env:CWCOPILOT_ANDROID_KEYSTORE = $keyFile
    $env:CWCOPILOT_ANDROID_KEY_PASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    Push-Location (Join-Path $repository 'android')
    try {
        $options = @('--no-daemon', '--no-configuration-cache', '--max-workers=1', '-Pkotlin.compiler.execution.strategy=in-process')
        if ($Offline) { $options += '--offline' }
        if (-not $env:GRADLE_OPTS) { $options += '-Dorg.gradle.jvmargs=-Xmx1024m -Dfile.encoding=UTF-8' }
        & .\gradlew.bat :app:assembleRelease @options
        if ($LASTEXITCODE -ne 0) { throw 'Android release build failed.' }
    } finally { Pop-Location }
} finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    $env:CWCOPILOT_ANDROID_KEYSTORE = $previousPath
    $env:CWCOPILOT_ANDROID_KEY_PASSWORD = $previousPassword
}
Write-Output 'Signed Android APK: android/app/build/outputs/apk/release/app-release.apk'
