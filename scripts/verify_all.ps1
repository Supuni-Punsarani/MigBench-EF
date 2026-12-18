# ==============================================================================
# MigBench-EF: Comprehensive Week 1 Verification Script
# ==============================================================================

Write-Host "==============================================================" -ForegroundColor Cyan
Write-Host " MigBench-EF: Checking All Week 1 Installations & Setup       " -ForegroundColor Cyan
Write-Host "==============================================================`n" -ForegroundColor Cyan

$allPassed = $true

# ------------------------------------------------------------------------------
# 1. Check CLI Tools
# ------------------------------------------------------------------------------
Write-Host "[1/4] Checking CLI Tools..." -ForegroundColor Yellow

# EfMigrationSafety.Cli
$efms = Get-Command "ef-migration-safety" -ErrorAction SilentlyContinue
if ($efms) {
    try {
        $efmsVer = & ef-migration-safety --version
        Write-Host "  [✓] EfMigrationSafety.Cli is installed: $efmsVer" -ForegroundColor Green
    } catch {
        Write-Host "  [✓] EfMigrationSafety.Cli binary found at $($efms.Source)" -ForegroundColor Green
    }
} else {
    Write-Host "  [✗] EfMigrationSafety.Cli NOT found on PATH." -ForegroundColor Red
    Write-Host "      Fix: dotnet tool install --global EfMigrationSafety.Cli" -ForegroundColor DarkGray
    $allPassed = $false
}

# Other checkers installed as .NET tools
$dotnetTools = @(
    @{ Name = "SchemaFlow"; Command = "schemaflow"; Package = "SchemaFlow" },
    @{ Name = "MigrationGuard.Tool"; Command = "migration-check"; Package = "MigrationGuard.Tool" }
)

foreach ($tool in $dotnetTools) {
    if (Get-Command $tool.Command -ErrorAction SilentlyContinue) {
        Write-Host "  [✓] $($tool.Name) is installed" -ForegroundColor Green
    } else {
        Write-Host "  [✗] $($tool.Name) NOT found on PATH." -ForegroundColor Red
        Write-Host "      Fix: dotnet tool install --global $($tool.Package)" -ForegroundColor DarkGray
        $allPassed = $false
    }
}

# Atlas CLI
$atlas = Get-Command "atlas" -ErrorAction SilentlyContinue
if ($atlas) {
    try {
        $atlasVer = & atlas version
        Write-Host "  [✓] Atlas CLI is installed: $atlasVer" -ForegroundColor Green
    } catch {
        Write-Host "  [✓] Atlas CLI found at $($atlas.Source)" -ForegroundColor Green
    }
} else {
    Write-Host "  [✗] Atlas CLI NOT found on PATH." -ForegroundColor Red
    Write-Host "      Fix: Invoke-WebRequest https://release.ariga.io/atlas/atlas-windows-amd64-latest.exe -OutFile `"`$env:LOCALAPPDATA\Microsoft\WindowsApps\atlas.exe`"" -ForegroundColor DarkGray
    $allPassed = $false
}

Write-Host ""

# ------------------------------------------------------------------------------
# 2. Check NuGet Packages in MigBench.Adapters
# ------------------------------------------------------------------------------
Write-Host "[2/4] Checking .NET Library Checkers in MigBench.Adapters..." -ForegroundColor Yellow
$adapterProj = "D:\research\New research my\MigBench-EF\src\MigBench.Adapters\MigBench.Adapters.csproj"

if (Test-Path $adapterProj) {
    $packages = dotnet list $adapterProj package 2>&1 | Out-String

    $requiredPkgs = @(
        "MigrationGuard.Core",
        "MigrationTester",
        "Doka.EntityFrameworkCore.SafeMigrations.SqlServer"
    )

    foreach ($pkg in $requiredPkgs) {
        if ($packages -match $pkg) {
            Write-Host "  [✓] $pkg is linked and installed" -ForegroundColor Green
        } else {
            Write-Host "  [✗] $pkg is NOT linked yet." -ForegroundColor Red
            Write-Host "      Fix: cd `"D:\research\New research my\MigBench-EF\src\MigBench.Adapters`" ; dotnet add package $pkg" -ForegroundColor DarkGray
            $allPassed = $false
        }
    }
} else {
    Write-Host "  [✗] MigBench.Adapters.csproj not found at: $adapterProj" -ForegroundColor Red
    $allPassed = $false
}

Write-Host ""

# ------------------------------------------------------------------------------
# 3. Check Solution Compilation
# ------------------------------------------------------------------------------
Write-Host "[3/4] Checking .NET Solution Build (MigBench.sln)..." -ForegroundColor Yellow
$slnPath = "D:\research\New research my\MigBench-EF\src\MigBench.sln"

if (Test-Path $slnPath) {
    $buildOutput = dotnet build $slnPath 2>&1
    if ($LASTEXITCODE -eq 0) {
        Write-Host "  [✓] MigBench.sln compiled successfully with 0 errors!" -ForegroundColor Green
    } else {
        Write-Host "  [✗] MigBench.sln build failed." -ForegroundColor Red
        Write-Host "      Run: dotnet build `"$slnPath`" to see error details." -ForegroundColor DarkGray
        $allPassed = $false
    }
} else {
    Write-Host "  [✗] Solution file not found at: $slnPath" -ForegroundColor Red
    $allPassed = $false
}

Write-Host ""

# ------------------------------------------------------------------------------
# 4. Check Docker & Database Containers
# ------------------------------------------------------------------------------
Write-Host "[4/4] Checking Docker & Database Containers..." -ForegroundColor Yellow
$dockerCmd = Get-Command "docker" -ErrorAction SilentlyContinue

if ($dockerCmd) {
    $psOutput = docker ps 2>&1
    if ($LASTEXITCODE -ne 0) {
        Write-Host "  [!] Docker CLI found, but Docker Desktop daemon is not running." -ForegroundColor Yellow
        Write-Host "      Action: Launch Docker Desktop from Start Menu, then run: cd docker ; docker compose up -d" -ForegroundColor DarkGray
        $allPassed = $false
    } else {
        $psString = $psOutput | Out-String
        if ($psString -match "migbench-sqlserver") {
            Write-Host "  [✓] SQL Server 2022 container is RUNNING (Port 1433)" -ForegroundColor Green
        } else {
            Write-Host "  [!] SQL Server 2022 container is NOT running." -ForegroundColor Yellow
            Write-Host "      Action: cd `"D:\research\New research my\MigBench-EF\docker`" ; docker compose up -d" -ForegroundColor DarkGray
            $allPassed = $false
        }

        if ($psString -match "migbench-postgres") {
            Write-Host "  [✓] PostgreSQL 16 container is RUNNING (Port 5432)" -ForegroundColor Green
        } else {
            Write-Host "  [!] PostgreSQL 16 container is NOT running." -ForegroundColor Yellow
            Write-Host "      Action: cd `"D:\research\New research my\MigBench-EF\docker`" ; docker compose up -d" -ForegroundColor DarkGray
            $allPassed = $false
        }
    }
} else {
    Write-Host "  [✗] Docker command not found on PATH." -ForegroundColor Red
    Write-Host "      Action: Complete Docker Desktop setup and restart if needed." -ForegroundColor DarkGray
    $allPassed = $false
}

Write-Host "`n==============================================================" -ForegroundColor Cyan
if ($allPassed) {
    Write-Host " All installation checks passed. Checkers and migrations were not run." -ForegroundColor Green
} else {
    Write-Host " Some checks failed (see the [✗] and [!] items above)." -ForegroundColor Yellow
}
Write-Host "==============================================================`n" -ForegroundColor Cyan
