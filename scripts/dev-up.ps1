# Starts the full ORBIT dev stack: Control Plane, 3 worker agents, Vite.
# Compatible with Windows PowerShell 5.1.
#
# Usage: powershell -ExecutionPolicy Bypass -File scripts/dev-up.ps1

$ErrorActionPreference = 'Stop'

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$LogDir = Join-Path $env:TEMP 'orbit-dev-logs'
$ControlPlaneUrl = 'http://localhost:5080'
$MlopsUrl = 'http://127.0.0.1:8100'
$ViteUrl = 'http://localhost:5173'
$WorkerProfiles = @(
    'deploy/worker-profiles/worker-a-general.json',
    'deploy/worker-profiles/worker-b-gpu.json',
    'deploy/worker-profiles/worker-c-highmem.json'
)

$script:Spawned = New-Object System.Collections.ArrayList

function Resolve-BuildExe([string]$ProjectDir, [string]$ExeName) {
    $expected = Join-Path $ProjectDir "bin\Debug\net8.0\$ExeName"
    if (Test-Path $expected) { return $expected }
    $found = Get-ChildItem -Path (Join-Path $ProjectDir 'bin') -Filter $ExeName -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $found) { throw "Could not find $ExeName under $ProjectDir\bin. Did the build succeed?" }
    return $found.FullName
}

function Start-Tracked([string]$Name, [string]$FilePath, [string[]]$Arguments, [string]$WorkingDir) {
    $safe = $Name -replace '[^A-Za-z0-9_-]', '_'
    $params = @{
        FilePath               = $FilePath
        WorkingDirectory       = $WorkingDir
        PassThru               = $true
        WindowStyle            = 'Hidden'
        RedirectStandardOutput = (Join-Path $LogDir "$safe.out.log")
        RedirectStandardError  = (Join-Path $LogDir "$safe.err.log")
    }
    if ($Arguments -and $Arguments.Count -gt 0) { $params.ArgumentList = $Arguments }
    $proc = Start-Process @params
    [void]$script:Spawned.Add([pscustomobject]@{ Name = $Name; Process = $proc })
    Write-Host ("  started {0} (PID {1})" -f $Name, $proc.Id)
    return $proc
}

function Stop-Tracked($Entry) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $p = $Entry.Process
        if ($null -ne $p -and -not $p.HasExited) {
            # /T kills the child tree (Vite spawns esbuild).
            & taskkill.exe /PID $p.Id /T /F *> $null
            Write-Host ("  stopped {0} (PID {1})" -f $Entry.Name, $p.Id)
        }
    } catch {
        Write-Host ("  could not stop {0}: {1}" -f $Entry.Name, $_.Exception.Message)
    } finally {
        $ErrorActionPreference = $prev
    }
}

function Stop-StrayWorkloads {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        foreach ($stray in @(Get-Process -Name 'Orbit.DemoWorkload' -ErrorAction SilentlyContinue)) {
            & taskkill.exe /PID $stray.Id /T /F *> $null
            Write-Host ("  stopped stray Orbit.DemoWorkload (PID {0})" -f $stray.Id)
        }
    } catch {
        Write-Host ("  could not stop stray workloads: {0}" -f $_.Exception.Message)
    } finally {
        $ErrorActionPreference = $prev
    }
}

function Test-HttpOk([string]$Url) {
    try {
        $r = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 2
        return ($r.StatusCode -eq 200)
    } catch {
        return $false
    }
}

function Wait-HttpOk([string]$Url, [int]$TimeoutSec, $Process) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        if (Test-HttpOk $Url) { return }
        if ($null -ne $Process -and $Process.HasExited) {
            throw "Process exited (code $($Process.ExitCode)) before $Url became ready. Logs: $LogDir"
        }
        Start-Sleep -Milliseconds 500
    }
    throw "Timed out after ${TimeoutSec}s waiting for $Url. Logs: $LogDir"
}

$exitCode = 0
try {
    Set-Location $RepoRoot
    if (-not (Test-Path $LogDir)) { New-Item -ItemType Directory -Path $LogDir | Out-Null }

    if (Test-HttpOk "$ControlPlaneUrl/api/health") {
        throw "Something is already serving $ControlPlaneUrl. Stop the existing ORBIT instance first."
    }

    if (Get-Command fnm -ErrorAction SilentlyContinue) {
        fnm env --use-on-cd | Out-String | Invoke-Expression
    }
    $node = Get-Command node -ErrorAction SilentlyContinue
    if ($null -eq $node) { throw 'node was not found on PATH (install Node.js or fnm).' }

    Write-Host 'Building src/backend/Orbit.sln ...'
    & dotnet build src/backend/Orbit.sln --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

    Write-Host 'Building workloads/orbit-demo-workload ...'
    & dotnet build workloads/orbit-demo-workload/Orbit.DemoWorkload.csproj --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "demo workload build failed with exit code $LASTEXITCODE" }

    $cpDir = Join-Path $RepoRoot 'src\backend\Orbit.ControlPlane'
    $cpExe = Resolve-BuildExe $cpDir 'Orbit.ControlPlane.exe'
    $workerExe = Resolve-BuildExe (Join-Path $RepoRoot 'src\backend\Orbit.WorkerAgent') 'Orbit.WorkerAgent.exe'
    $frontendDir = Join-Path $RepoRoot 'src\frontend'

    Write-Host 'Starting processes ...'

    # Set env only for the Control Plane child, then restore.
    $prevUrls = $env:ASPNETCORE_URLS
    $prevEnv = $env:ASPNETCORE_ENVIRONMENT
    $env:ASPNETCORE_URLS = $ControlPlaneUrl
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    try {
        $cp = Start-Tracked 'control-plane' $cpExe @() $cpDir
    } finally {
        $env:ASPNETCORE_URLS = $prevUrls
        $env:ASPNETCORE_ENVIRONMENT = $prevEnv
    }
    Wait-HttpOk "$ControlPlaneUrl/api/health" 60 $cp

    foreach ($workerProfile in $WorkerProfiles) {
        $name = [System.IO.Path]::GetFileNameWithoutExtension($workerProfile)
        [void](Start-Tracked $name $workerExe @('--profile', $workerProfile) $RepoRoot)
    }

    $mlopsPython = Join-Path $RepoRoot 'src\ml\.venv\Scripts\python.exe'
    if (Test-Path $mlopsPython) {
        $mlops = Start-Tracked 'mlops' $mlopsPython @('-m', 'uvicorn', 'app:app', '--host', '127.0.0.1', '--port', '8100') (Join-Path $RepoRoot 'src\ml')
        Wait-HttpOk "$MlopsUrl/health" 45 $mlops
        $mlopsRunning = $true
    } else {
        $mlopsRunning = $false
    }

    $vite = Start-Tracked 'vite' $node.Source @('node_modules/vite/bin/vite.js') $frontendDir
    Wait-HttpOk "$ViteUrl/" 60 $vite

    Write-Host ''
    Write-Host 'ORBIT is running.'
    Write-Host "  Dashboard:     $ViteUrl"
    Write-Host "  API / Swagger: $ControlPlaneUrl/swagger"
    Write-Host '  TCP Gateway:   127.0.0.1:7100'
    if ($mlopsRunning) {
        Write-Host "  MLOps API:     $MlopsUrl/docs"
    } else {
        Write-Host '  MLOps API:     not started (analytical fallback active)'
    }
    Write-Host "  Logs:          $LogDir"
    Write-Host ''
    [void](Read-Host 'Press Enter to stop all ORBIT processes')
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
} finally {
    if ($script:Spawned.Count -gt 0) {
        Write-Host 'Stopping ORBIT processes ...'
        for ($i = $script:Spawned.Count - 1; $i -ge 0; $i--) {
            Stop-Tracked $script:Spawned[$i]
        }
    }
}
Stop-StrayWorkloads
exit $exitCode
