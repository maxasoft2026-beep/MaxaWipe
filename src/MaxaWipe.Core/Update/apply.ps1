# Обновяване на MaxaWipe без прозорци. Пуска се от самата програма при затварянето й (Updater.ApplyOnExit).
# Копие на сегашната версия -> тихо инсталиране -> проба на новата -> при неуспех се връща старата.
param([string]$App, [string]$Setup, [string]$Version, [int]$WaitFor, [string]$Key)
$ErrorActionPreference = 'Stop'
$upd = Join-Path $App 'update'
$old = Join-Path $upd 'previous'
$reg = Join-Path $upd 'previous.reg'
$exe = Join-Path $App 'MaxaWipe.exe'
$reopen = Join-Path $upd 'reopen.txt'
$robo = Join-Path $env:SystemRoot 'System32\robocopy.exe'
$regexe = Join-Path $env:SystemRoot 'System32\reg.exe'
function Drop($p) { Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue }
function Running { @(Get-Process MaxaWipe -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }).Count -gt 0 }
$done = $false
try {
  for ($i = 0; $i -lt 240 -and ((Get-Process -Id $WaitFor -ErrorAction SilentlyContinue) -or (Running)); $i++) { Start-Sleep -Milliseconds 500 }
  if (Running) { return }                       # още се ползва - остава за следващия път

  Drop $old
  & $robo $App $old /E /XD $upd /R:1 /W:1 | Out-Null
  if ($LASTEXITCODE -ge 8) { return }           # няма пълно копие (напр. няма място) - нищо не се пипа
  & $regexe export $Key $reg /y | Out-Null

  $ok = $false
  try {
    $p = Start-Process -FilePath $Setup -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOCANCEL','/SP-' -Wait -PassThru
    if ($p.ExitCode -eq 0) {
      $t = Start-Process -FilePath $exe -ArgumentList '--self-check',$Version -PassThru
      $null = $t.Handle                          # иначе ExitCode остава празен
      if ($t.WaitForExit(60000)) { $ok = $t.ExitCode -eq 0 } else { $t.Kill() }
    }
  } catch { $ok = $false }

  if (-not $ok) {
    & $robo $old $App /MIR /XD $upd /R:10 /W:1 | Out-Null
    if (Test-Path -LiteralPath $reg) { try { & $regexe import $reg 2>$null | Out-Null } catch { } }
    Set-Content -LiteralPath (Join-Path $upd 'failed.txt') -Value $Version -Encoding ASCII
  } else { Drop (Join-Path $upd 'failed.txt') }
  $done = $true
} finally {
  if ($done) { Drop $old; Drop $reg; Drop $Setup }
  Drop (Join-Path $upd 'installing.txt')
  if (Test-Path -LiteralPath $reopen) { Drop $reopen; Start-Process -FilePath $exe }
  Drop $PSCommandPath
}
