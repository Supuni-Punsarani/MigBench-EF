<#
  Runs the frozen MigProbe v1 once on the held-out evaluation set, with guards.
  Run it yourself, from the project folder:   powershell -File tools\run_migprobe_eval.ps1
  It stops before running if anything is wrong, and it never overwrites an earlier evaluation.
#>
$ErrorActionPreference = "Stop"
Set-Location (Split-Path -Parent $PSScriptRoot)

# 1. The frozen files must be exactly as recorded.
$bad = 0; $n = 0
Select-String -Path docs/MigProbe_v1_FREEZE.md -Pattern '^\| `(.+)` \| `([0-9a-f]{64})` \|' | ForEach-Object {
    $n++; $g = $_.Matches[0].Groups
    if ((Get-FileHash $g[1].Value).Hash.ToLower() -ne $g[2].Value) { $bad++; Write-Host "CHANGED: $($g[1].Value)" -ForegroundColor Red }
}
if ($n -eq 0 -or $bad -gt 0) { throw "Frozen files changed or unreadable ($bad of $n). Do not run the evaluation." }
Write-Host "Frozen version intact: $n files match." -ForegroundColor Green

# 2. One run only.
$out = "results/migprobe-eval"
if (Test-Path "$out/predictions.json") { throw "$out already holds an evaluation. It is run once; do not overwrite or repeat it." }

# 3. Docker databases must be up.
foreach ($port in 1433, 5432) {
    if (-not (Test-NetConnection 127.0.0.1 -Port $port -WarningAction SilentlyContinue).TcpTestSucceeded) {
        throw "Port $port is not reachable. Start Docker Desktop and wait for both containers."
    }
}

# 4. Confirm.
$answer = Read-Host "Run the held-out evaluation now, once? Type RUN ONCE"
if ($answer -ne "RUN ONCE") { Write-Host "Not run."; exit 1 }

dotnet build src/MigProbe.Eval/MigProbe.Eval.csproj -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
dotnet run --no-build --project src/MigProbe.Eval -- --set scenarios/week2/evaluation.json --out $out
if ($LASTEXITCODE -ne 0) { throw "The runner stopped with an error. Read the output above; do not edit MigProbe and re-run to improve the score." }

python tools/migprobe_report.py $out
Write-Host "`nDone. Read $out/summary.md and open $out/report.html. Report wrong and Unknown cases as they are." -ForegroundColor Green
