# Elevated UI test runner. Must run as Administrator (app is requireAdministrator).
# Usage: Start-Process powershell -Verb RunAs -WindowStyle Minimized -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','<this file>'
param([switch]$NoBuild)

$ErrorActionPreference = 'Continue'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$log = Join-Path $env:TEMP 'em-uitest-run.log'
"=== UI test run started $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') ===" | Out-File $log -Encoding utf8

# 1) close running instances (single-instance mutex would block test launch)
Get-Process | Where-Object { $_.ProcessName -like 'EnvManager*' } | ForEach-Object {
    try { Stop-Process -Id $_.Id -Force -ErrorAction Stop; "killed pid $($_.Id)" | Out-File $log -Append -Encoding utf8 } catch { "kill $($_.Id) failed: $_" | Out-File $log -Append -Encoding utf8 }
}
Start-Sleep -Seconds 2

# 2) build (skip with -NoBuild)
if (-not $NoBuild) {
    & dotnet build (Join-Path $root 'EnvManager.sln') --nologo -v q 2>&1 | Out-File $log -Append -Encoding utf8
    if ($LASTEXITCODE -ne 0) { "BUILD FAILED exit=$LASTEXITCODE" | Out-File $log -Append -Encoding utf8; "DONE exit=$LASTEXITCODE" | Out-File $log -Append -Encoding utf8; exit 1 }
}

# 3) run UI smoke tests; blame-hang kills + dumps a hung host after 150s so the run always finishes
$proj = Join-Path $root 'tests\EnvManager.UITests\EnvManager.UITests.csproj'
$results = Join-Path $PSScriptRoot 'TestResults'
& dotnet test $proj --no-build -v n --logger "console;verbosity=normal" --results-directory $results --blame-hang --blame-hang-timeout 150s 2>&1 | Out-File $log -Append -Encoding utf8
"DONE exit=$LASTEXITCODE" | Out-File $log -Append -Encoding utf8
