# Stage 1 (v0.1-discovery) verification gate.
# Builds and tests everything, starts the full stack, checks discovery, failover,
# reconnect, the Vite proxy and the demo workload, then stops everything it started.
# Compatible with Windows PowerShell 5.1.
#
# Usage: powershell -ExecutionPolicy Bypass -File scripts/verify-stage-1.ps1

$ErrorActionPreference = 'Stop'

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$LogDir = Join-Path $env:TEMP 'orbit-verify-logs'
$Cp = 'http://localhost:5080'
$Vite = 'http://localhost:5173'
$Workload = 'http://localhost:5099'
$NodeIds = @('worker-a-general', 'worker-b-gpu', 'worker-c-highmem')

$script:Spawned = New-Object System.Collections.ArrayList
$script:LastState = ''
$script:Dropped = $null
$script:Exe = @{}

# ---------------------------------------------------------------- helpers

function Resolve-BuildExe([string]$ProjectDir, [string]$ExeName) {
    $expected = Join-Path $ProjectDir "bin\Debug\net8.0\$ExeName"
    if (Test-Path $expected) { return $expected }
    $found = Get-ChildItem -Path (Join-Path $ProjectDir 'bin') -Filter $ExeName -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $found) { throw "Could not find $ExeName under $ProjectDir\bin" }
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
    Write-Host ("       started {0} (PID {1})" -f $Name, $proc.Id)
    return $proc
}

function Stop-Tracked($Entry) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $p = $Entry.Process
        if ($null -ne $p -and -not $p.HasExited) {
            & taskkill.exe /PID $p.Id /T /F *> $null
            [void]$p.WaitForExit(5000)
        }
    } catch {
        Write-Host ("       could not stop {0}: {1}" -f $Entry.Name, $_.Exception.Message)
    } finally {
        $ErrorActionPreference = $prev
    }
}

function Get-TrackedEntry([string]$Name) {
    foreach ($e in $script:Spawned) { if ($e.Name -eq $Name) { return $e } }
    return $null
}

function Test-HttpOk([string]$Url) {
    try {
        $r = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 2
        return ($r.StatusCode -eq 200)
    } catch {
        return $false
    }
}

function Wait-Until([scriptblock]$Condition, [int]$TimeoutSec, [string]$What) {
    $script:LastState = ''
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        try {
            if ([bool](& $Condition)) { return }
        } catch {
            $script:LastState = $_.Exception.Message
        }
        Start-Sleep -Milliseconds 500
    }
    throw "Timed out after ${TimeoutSec}s waiting for $What. Last state: $($script:LastState)"
}

function Wait-HttpOk([string]$Url, [int]$TimeoutSec, $Process) {
    Wait-Until {
        if ($null -ne $Process -and $Process.HasExited) {
            throw "process exited with code $($Process.ExitCode)"
        }
        Test-HttpOk $Url
    } $TimeoutSec $Url
}

function Get-Text([string]$Url) {
    return (Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 5).Content
}

function Get-Json([string]$Url) {
    return (Get-Text $Url | ConvertFrom-Json)
}

# Unwraps { items: [...] } style envelopes; returns plain arrays unchanged.
function Get-Items($Data) {
    if ($null -eq $Data) { return @() }
    if ($Data -isnot [array]) {
        foreach ($p in @('items', 'nodes', 'events', 'value', 'data')) {
            if ($Data.PSObject.Properties[$p]) { return $Data.$p }
        }
    }
    return $Data
}

function Get-NodeList([string]$BaseUrl) {
    return @(Get-Items (Get-Json "$BaseUrl/api/nodes"))
}

function Get-NodeId($Node) {
    foreach ($p in @('nodeId', 'id', 'name')) {
        if ($Node.PSObject.Properties[$p] -and $Node.$p) { return [string]$Node.$p }
    }
    return $null
}

function Find-Node($Nodes, [string]$Id) {
    foreach ($n in @($Nodes)) { if ((Get-NodeId $n) -eq $Id) { return $n } }
    return $null
}

function Get-Status($Node) {
    if ($null -eq $Node) { return 'missing' }
    return [string]$Node.status
}

function Test-SimFlag($Obj) {
    return ($null -ne $Obj -and $Obj.PSObject.Properties['isSimulated'] -and $Obj.isSimulated -eq $true)
}

# Looks anywhere in a node for a simulated gpu.cuda capability. Accepts
# { "gpu.cuda": { isSimulated } }, { gpu: { cuda: { isSimulated } } } or
# { name/key/id: "gpu.cuda", isSimulated } shapes.
function Test-SimulatedCuda($Obj, [int]$Depth = 0) {
    if ($null -eq $Obj -or $Depth -gt 8) { return $false }
    if ($Obj -is [string] -or $Obj.GetType().IsValueType) { return $false }
    if ($Obj -is [System.Collections.IEnumerable]) {
        foreach ($x in $Obj) { if (Test-SimulatedCuda $x ($Depth + 1)) { return $true } }
        return $false
    }
    $props = @($Obj.PSObject.Properties)
    foreach ($p in $props) {
        if ($p.Name -eq 'gpu.cuda' -and (Test-SimFlag $p.Value)) { return $true }
        if ($p.Name -eq 'gpu' -and $null -ne $p.Value -and $p.Value.PSObject.Properties['cuda'] -and (Test-SimFlag $p.Value.cuda)) { return $true }
        if ($p.Value -is [string] -and $p.Value -eq 'gpu.cuda' -and (Test-SimFlag $Obj)) { return $true }
    }
    foreach ($p in $props) {
        if (Test-SimulatedCuda $p.Value ($Depth + 1)) { return $true }
    }
    return $false
}

function Test-NodesOnline([string]$BaseUrl, [string[]]$Ids, [switch]$RequireRtt) {
    $nodes = Get-NodeList $BaseUrl
    $ok = $true
    $parts = @()
    foreach ($id in $Ids) {
        $n = Find-Node $nodes $id
        $status = Get-Status $n
        $rtt = $null
        if ($null -ne $n) { $rtt = $n.lastRttMs }
        $parts += "$id=$status (rtt=$rtt)"
        if ($status -ne 'Online') { $ok = $false }
        if ($RequireRtt -and $null -eq $rtt) { $ok = $false }
    }
    $script:LastState = $parts -join ', '
    return $ok
}

function Invoke-Step([string]$Name, [scriptblock]$Body) {
    Write-Host "[....] $Name"
    try {
        & $Body
    } catch {
        Write-Host "[FAIL] $($Name): $($_.Exception.Message)" -ForegroundColor Red
        throw
    }
    Write-Host "[PASS] $Name" -ForegroundColor Green
}

function Assert([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

# ---------------------------------------------------------------- steps

$failed = $false
try {
    Set-Location $RepoRoot
    if (-not (Test-Path $LogDir)) { New-Item -ItemType Directory -Path $LogDir | Out-Null }
    Get-ChildItem -Path $LogDir -Filter '*.log' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

    foreach ($url in @("$Cp/api/health", "$Vite/", "$Workload/health")) {
        if (Test-HttpOk $url) { throw "Something is already serving $url. Stop running ORBIT processes first." }
    }

    Invoke-Step '1. dotnet test src/backend/Orbit.sln' {
        & dotnet test src/backend/Orbit.sln --verbosity minimal
        Assert ($LASTEXITCODE -eq 0) "dotnet test exited with code $LASTEXITCODE"
    }

    Invoke-Step '2. npm run build (src/frontend)' {
        if (Get-Command fnm -ErrorAction SilentlyContinue) {
            fnm env --use-on-cd | Out-String | Invoke-Expression
        }
        $node = Get-Command node -ErrorAction SilentlyContinue
        Assert ($null -ne $node) 'node was not found on PATH (install Node.js or fnm)'
        $script:Exe.Node = $node.Source
        Push-Location (Join-Path $RepoRoot 'src\frontend')
        try {
            & npm.cmd run build
            Assert ($LASTEXITCODE -eq 0) "npm run build exited with code $LASTEXITCODE"
        } finally {
            Pop-Location
        }
    }

    Invoke-Step '3. dotnet build Orbit.DemoWorkload' {
        & dotnet build workloads/orbit-demo-workload/Orbit.DemoWorkload.csproj --verbosity minimal
        Assert ($LASTEXITCODE -eq 0) "dotnet build exited with code $LASTEXITCODE"
    }

    Invoke-Step '4. Start Control Plane, 3 workers, Vite' {
        $cpDir = Join-Path $RepoRoot 'src\backend\Orbit.ControlPlane'
        $script:Exe.ControlPlane = Resolve-BuildExe $cpDir 'Orbit.ControlPlane.exe'
        $script:Exe.Worker = Resolve-BuildExe (Join-Path $RepoRoot 'src\backend\Orbit.WorkerAgent') 'Orbit.WorkerAgent.exe'

        $prevUrls = $env:ASPNETCORE_URLS
        $prevEnv = $env:ASPNETCORE_ENVIRONMENT
        $env:ASPNETCORE_URLS = $Cp
        $env:ASPNETCORE_ENVIRONMENT = 'Development'
        try {
            $cpProc = Start-Tracked 'control-plane' $script:Exe.ControlPlane @() $cpDir
        } finally {
            $env:ASPNETCORE_URLS = $prevUrls
            $env:ASPNETCORE_ENVIRONMENT = $prevEnv
        }
        Wait-HttpOk "$Cp/api/health" 60 $cpProc

        foreach ($id in $NodeIds) {
            [void](Start-Tracked $id $script:Exe.Worker @('--profile', "deploy/worker-profiles/$id.json") $RepoRoot)
        }

        $viteProc = Start-Tracked 'vite' $script:Exe.Node @('node_modules/vite/bin/vite.js') (Join-Path $RepoRoot 'src\frontend')
        Wait-HttpOk "$Vite/" 60 $viteProc
    }

    Invoke-Step '5. Health, capabilities, discovery of 3 workers' {
        $health = Get-Text "$Cp/api/health"
        Assert ($health -match 'Healthy') "/api/health does not report Healthy: $health"
        Assert ($health -match 'Connected') "/api/health does not report Connected: $health"

        $caps = Get-Text "$Cp/api/system/capabilities"
        Assert ($caps -match '"infrastructure"\s*:\s*true') "/api/system/capabilities does not have infrastructure == true: $caps"

        Wait-Until {
            if (-not (Test-NodesOnline $Cp $NodeIds -RequireRtt)) { return $false }
            $b = Find-Node (Get-NodeList $Cp) 'worker-b-gpu'
            if (-not (Test-SimulatedCuda $b)) {
                $script:LastState = 'worker-b-gpu is Online but has no gpu.cuda capability with isSimulated == true'
                return $false
            }
            return $true
        } 15 'all 3 workers Online with RTT and simulated gpu.cuda on worker-b-gpu'
    }

    Invoke-Step '6. worker-b-gpu offline, failover isolation, reconnect' {
        Stop-Tracked (Get-TrackedEntry 'worker-b-gpu')
        $script:Dropped = $null

        Wait-Until {
            $nodes = Get-NodeList $Cp
            foreach ($id in @('worker-a-general', 'worker-c-highmem')) {
                $s = Get-Status (Find-Node $nodes $id)
                if ($s -ne 'Online' -and $null -eq $script:Dropped) { $script:Dropped = "$id became $s" }
            }
            $bs = Get-Status (Find-Node $nodes 'worker-b-gpu')
            $script:LastState = "worker-b-gpu=$bs"
            return ($bs -eq 'Offline')
        } 22 'worker-b-gpu to go Offline'

        Assert ($null -eq $script:Dropped) "Healthy worker affected while worker-b-gpu was down: $($script:Dropped)"
        Assert (Test-NodesOnline $Cp @('worker-a-general', 'worker-c-highmem')) "worker A/C not Online: $($script:LastState)"

        [void](Start-Tracked 'worker-b-gpu-restart' $script:Exe.Worker @('--profile', 'deploy/worker-profiles/worker-b-gpu.json') $RepoRoot)
        Wait-Until { Test-NodesOnline $Cp @('worker-b-gpu') } 12 'worker-b-gpu to return Online'

        $events = @(Get-Items (Get-Json "$Cp/api/nodes/events"))
        $bEvents = @($events | ForEach-Object { ConvertTo-Json -InputObject $_ -Depth 10 -Compress } | Where-Object { $_ -match 'worker-b-gpu' })
        Assert (@($bEvents | Where-Object { $_ -match 'Offline' }).Count -gt 0) 'No Offline event for worker-b-gpu in /api/nodes/events'
        Assert (@($bEvents | Where-Object { $_ -match 'Reconnected' }).Count -gt 0) 'No Reconnected event for worker-b-gpu in /api/nodes/events'
    }

    Invoke-Step '7. Vite proxy (HTTP + SignalR negotiate)' {
        Assert (Test-HttpOk "$Vite/") "GET $Vite/ did not return 200"
        Wait-Until { Test-NodesOnline $Vite $NodeIds } 5 "3/3 Online through $Vite/api/nodes"

        $neg = Invoke-WebRequest -Uri "$Vite/hubs/orbit/negotiate?negotiateVersion=1" -Method Post -UseBasicParsing -TimeoutSec 5
        Assert ($neg.StatusCode -eq 200) "negotiate returned HTTP $($neg.StatusCode)"
        Assert ($neg.Content -match 'WebSockets') "negotiate response does not offer WebSockets: $($neg.Content)"
    }

    Invoke-Step '8. Demo workload /health and /work' {
        $wlDir = Join-Path $RepoRoot 'workloads\orbit-demo-workload'
        $wlExe = Resolve-BuildExe $wlDir 'Orbit.DemoWorkload.exe'
        $wl = Start-Tracked 'demo-workload' $wlExe @('--urls', $Workload) $wlDir
        try {
            Wait-HttpOk "$Workload/health" 30 $wl
            $work = Invoke-WebRequest -Uri "$Workload/work?cpuMs=25&memMb=4&delayMs=10" -UseBasicParsing -TimeoutSec 10
            Assert ($work.StatusCode -eq 200) "/work returned HTTP $($work.StatusCode)"
        } finally {
            Stop-Tracked (Get-TrackedEntry 'demo-workload')
        }
    }
} catch {
    $failed = $true
    $script:FailReason = $_.Exception.Message
} finally {
    if ($script:Spawned.Count -gt 0) {
        Write-Host 'Stopping spawned processes ...'
        for ($i = $script:Spawned.Count - 1; $i -ge 0; $i--) {
            Stop-Tracked $script:Spawned[$i]
        }
    }
}

if ($failed) {
    Write-Host ''
    Write-Host 'STAGE 1 VERIFICATION FAILED' -ForegroundColor Red
    Write-Host "Reason: $($script:FailReason)"
    Write-Host "Process logs: $LogDir"
    exit 1
}

Write-Host ''
Write-Host 'STAGE 1 VERIFICATION PASSED' -ForegroundColor Green
Write-Host '  tests, frontend build, demo workload build'
Write-Host '  discovery: 3/3 workers Online with RTT, simulated gpu.cuda on worker-b-gpu'
Write-Host '  failover: worker-b-gpu Offline -> Reconnected, A and C unaffected'
Write-Host '  Vite proxy: HTTP + SignalR negotiate (WebSockets)'
Write-Host '  demo workload: /health and /work OK'
exit 0
