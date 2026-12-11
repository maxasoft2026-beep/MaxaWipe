# Прави готовите файлове на MaxaWipe в папка release\:
#   MaxaWipe_Setup_<версия>.exe    – инсталатор (Inno Setup, English пръв)
#   MaxaWipe_Portable_<версия>.zip – преносима папка (с portable.txt – настройките стоят до програмата)
# Стъпки: тестове → publish (вграден .NET, win-x64) → [подпис] → инсталатор → zip.
# -Sign: подписва MaxaWipe.exe/.dll, деинсталатора и инсталатора със сертификата Certum Open Source
#        (tools\sign.ps1; трябва SimplySign Desktop с вход).
# Старите папки publish\ и release\ не се трият автоматично – ако ги има, скриптът спира.
param([switch]$Sign)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$ver = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$pub = "$root\publish\MaxaWipe"
$rel = "$root\release"
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Няма Inno Setup 6 (ISCC.exe)." }
if (Test-Path $pub) { throw "Има стара папка $pub – изтрий я ръчно." }
if (Test-Path "$rel\MaxaWipe_Setup_$ver.exe") { throw "Вече има инсталатор за $ver." }
if ($Sign -and -not (Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object { $_.Issuer -match 'Certum' -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) })) {
  throw "Няма сертификат Certum в CurrentUser\My – влез в SimplySign Desktop или пусни без -Sign."
}

Write-Host "Версия $ver – тестове..."
dotnet test "$root\tests\MaxaWipe.Tests" --filter "Category!=DryRun&Category!=LiveRestorePoint&Category!=LiveCredential" -nologo -v q
if ($LASTEXITCODE) { throw "Тестовете не минаха" }

Write-Host "publish..."
dotnet publish "$root\src\MaxaWipe.App" -c Release -r win-x64 --self-contained -o $pub -nologo -v q
if ($LASTEXITCODE) { throw "publish не мина" }
Remove-Item "$pub\settings.json", "$pub\portable.txt", "$pub\language.txt" -ErrorAction SilentlyContinue

$signArgs = @()
if ($Sign) {
  Write-Host "Подпис (Certum)..."
  & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\tools\sign.ps1" (Get-ChildItem $pub -File | Where-Object { $_.Name -like 'MaxaWipe*' -and $_.Extension -in '.exe', '.dll' } | ForEach-Object FullName)
  if ($LASTEXITCODE) { throw "Подписът не мина" }
  $signArgs = @('/DSign', "/Smwsign=powershell.exe -NoProfile -ExecutionPolicy Bypass -File `$q$root\tools\sign.ps1`$q `$f")
}

Write-Host "Инсталатор..."
New-Item -ItemType Directory -Force $rel | Out-Null
& $iscc /Q "/DAppVer=$ver" @signArgs "$root\installer\MaxaWipe.iss"
if ($LASTEXITCODE) { throw "Inno Setup не мина" }

Write-Host "Преносим zip..."
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("mw_portable_" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory "$tmp\MaxaWipe" | Out-Null
Copy-Item "$pub\*" "$tmp\MaxaWipe" -Recurse
Set-Content "$tmp\MaxaWipe\portable.txt" -Encoding UTF8 -Value @(
  'MaxaWipe – portable mode / преносим режим.',
  'Settings are kept in this folder (settings.json); nothing is written to %APPDATA%.',
  'Настройките стоят в тази папка (settings.json); в %APPDATA% не се пише нищо.')
# Файл по файл, с „/“ в пътищата – както иска форматът ZIP (PowerShell 5.1 пише „\“).
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zipPath = "$rel\MaxaWipe_Portable_$ver.zip"
$zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
  foreach ($f in Get-ChildItem "$tmp\MaxaWipe" -Recurse -File) {
    $name = 'MaxaWipe/' + $f.FullName.Substring("$tmp\MaxaWipe\".Length).Replace('\', '/')
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.FullName, $name, 'Optimal')
  }
} finally { $zip.Dispose() }
Remove-Item $tmp -Recurse -Force

Get-ChildItem $rel | ForEach-Object { "{0}  {1:N1} МБ  SHA-256 {2}" -f $_.Name, ($_.Length / 1MB), (Get-FileHash $_.FullName).Hash }
