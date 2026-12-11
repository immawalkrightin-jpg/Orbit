$ErrorActionPreference = 'Stop'

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$LogDir = Join-Path $env:TEMP 'orbit-verify-stage5-logs'
$ControlPlaneUrl = 'http://localhost:5080'
$ViteUrl = 'http://localhost:5173'
$NodeIds = @('worker-a-general', 'worker-b-gpu', 'worker-c-highmem')
$ExpectedStage = 'v0.5-twin3d'
$GpuWorkloadName = 'verify-gpu-s5'
$RouteWorkloadName = 'verify-route-s5'
$RouteQuery = 'work?cpuMs=10&memMb=2&delayMs=5'
$LoadoutRequestPath = '/work?cpuMs=10&memMb=2&delayMs=5'
$CsvHeader = 'experiment_id,workload_name,scheduling_strategy,routing_strategy,captured_at_utc,node_id,instance_id,node_cpu_percent,node_used_ram_mb,node_rtt_ms,target_rps,concurrency,latency_ms,upstream_ms,http_status_code,retries,succeeded'

$script:Spawned = New-Object System.Collections.ArrayList
$script:ExperimentIds = New-Object System.Collections.ArrayList
$script:LastState = ''
$script:Dropped = $null
$script:Exe = @{}
$script:GpuWorkloadId = $null
$script:GpuInstanceId = $null
$script:RouteWorkloadId = $null
$script:RouteInstances = @()
$script:FailReason = ''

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

function Stop-StrayWorkloads {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        foreach ($stray in @(Get-Process -Name 'Orbit.DemoWorkload' -ErrorAction SilentlyContinue)) {
            & taskkill.exe /PID $stray.Id /T /F *> $null
            Write-Host ("       stopped stray Orbit.DemoWorkload (PID {0})" -f $stray.Id)
        }
    } catch {
        Write-Host ("       could not stop stray workloads: {0}" -f $_.Exception.Message)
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

function Invoke-Api([string]$Method, [string]$Url, [string]$Body) {
    $params = @{
        Uri             = $Url
        Method          = $Method
        UseBasicParsing = $true
        TimeoutSec      = 20
    }
    if ($PSBoundParameters.ContainsKey('Body') -and $Body) {
        $params.Body = $Body
        $params.ContentType = 'application/json'
    }
    $code = 0
    $text = ''
    $contentType = ''
    try {
        $r = Invoke-WebRequest @params
        $code = [int]$r.StatusCode
        $text = [string]$r.Content
        $contentType = Get-HeaderValue $r.Headers 'Content-Type'
    } catch {
        $resp = $_.Exception.Response
        if ($null -eq $resp) { throw }
        $code = [int]$resp.StatusCode
        $reader = New-Object System.IO.StreamReader($resp.GetResponseStream())
        try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
    }
    $json = $null
    if ($text) {
        try { $json = $text | ConvertFrom-Json } catch { $json = $null }
    }
    return [pscustomobject]@{ Status = $code; Text = $text; Json = $json; ContentType = $contentType }
}

function Get-Items($Data) {
    if ($null -eq $Data) { return @() }
    if ($Data -isnot [array]) {
        foreach ($p in @('items', 'nodes', 'events', 'deployments', 'instances', 'workloads', 'value', 'data')) {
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

function Get-AnyId($Obj) {
    if ($null -eq $Obj) { return $null }
    foreach ($p in @('id', 'instanceId', 'workloadId', 'deploymentId')) {
        if ($Obj.PSObject.Properties[$p] -and $Obj.$p) { return [string]$Obj.$p }
    }
    return $null
}

function Find-Node($Nodes, [string]$NodeKey) {
    foreach ($n in @($Nodes)) { if ((Get-NodeId $n) -eq $NodeKey) { return $n } }
    return $null
}

function Get-Status($Node) {
    if ($null -eq $Node) { return 'missing' }
    return [string]$Node.status
}

function Test-SimFlag($Obj) {
    return ($null -ne $Obj -and $Obj.PSObject.Properties['isSimulated'] -and $Obj.isSimulated -eq $true)
}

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

function Test-HasRuntimeProcess($Obj, [int]$Depth = 0) {
    if ($null -eq $Obj -or $Depth -gt 8) { return $false }
    if ($Obj -is [string]) { return ($Obj -eq 'runtime.process') }
    if ($Obj.GetType().IsValueType) { return $false }
    if ($Obj -is [System.Collections.IEnumerable]) {
        foreach ($x in $Obj) { if (Test-HasRuntimeProcess $x ($Depth + 1)) { return $true } }
        return $false
    }
    foreach ($p in @($Obj.PSObject.Properties)) {
        if ($p.Name -eq 'runtime.process') { return $true }
        if ($p.Name -eq 'runtime' -and $null -ne $p.Value -and $p.Value -isnot [string] -and $p.Value.PSObject.Properties['process']) { return $true }
        if (Test-HasRuntimeProcess $p.Value ($Depth + 1)) { return $true }
    }
    return $false
}

function Test-NodesOnline([string]$BaseUrl, [string[]]$Ids, [switch]$RequireRtt) {
    $nodeList = Get-NodeList $BaseUrl
    $ok = $true
    $parts = @()
    foreach ($nodeKey in $Ids) {
        $n = Find-Node $nodeList $nodeKey
        $status = Get-Status $n
        $rtt = $null
        if ($null -ne $n) { $rtt = $n.lastRttMs }
        $parts += "$nodeKey=$status (rtt=$rtt)"
        if ($status -ne 'Online') { $ok = $false }
        if ($RequireRtt -and $null -eq $rtt) { $ok = $false }
    }
    $script:LastState = $parts -join ', '
    return $ok
}

function Get-Instances([string]$WorkloadId) {
    return @(Get-Items (Get-Json "$ControlPlaneUrl/api/deployments?workloadId=$WorkloadId"))
}

function Get-DeploymentCount {
    return @(Get-Items (Get-Json "$ControlPlaneUrl/api/deployments")).Count
}

function Find-Instance($Instances, [string]$InstanceKey) {
    foreach ($i in @($Instances)) { if ((Get-AnyId $i) -eq $InstanceKey) { return $i } }
    return $null
}

# Running with host, port, processId and an active lease (exclusive-GPU workloads).
function Test-InstanceLive($Instance) {
    if ($null -eq $Instance) {
        $script:LastState = 'no instance yet'
        return $false
    }
    $leaseActive = $null
    if ($Instance.PSObject.Properties['lease'] -and $null -ne $Instance.lease) { $leaseActive = $Instance.lease.isActive }
    $script:LastState = "status=$($Instance.status) host=$($Instance.host) port=$($Instance.port) processId=$($Instance.processId) lease.isActive=$leaseActive"
    if ([string]$Instance.status -ne 'Running') { return $false }
    if ($null -eq $Instance.host -or $null -eq $Instance.port -or $null -eq $Instance.processId) { return $false }
    return ($leaseActive -eq $true)
}

# Running with a valid processId and port (non-exclusive workloads, no lease requirement).
function Test-InstanceRunning($Instance) {
    if ($null -eq $Instance) { return $false }
    if ([string]$Instance.status -ne 'Running') { return $false }
    if ($null -eq $Instance.processId -or $null -eq $Instance.port) { return $false }
    if ([int]$Instance.processId -le 0 -or [int]$Instance.port -le 0) { return $false }
    return $true
}

function Find-Evaluation($Evaluations, [string]$NodeKey) {
    foreach ($ev in @($Evaluations)) { if ((Get-NodeId $ev) -eq $NodeKey) { return $ev } }
    return $null
}

function New-Workload([string]$Body) {
    $created = Invoke-Api 'POST' "$ControlPlaneUrl/api/workloads" $Body
    Assert ($created.Status -eq 200 -or $created.Status -eq 201) "POST /api/workloads returned HTTP $($created.Status): $($created.Text)"
    $newId = Get-AnyId $created.Json
    if ($null -eq $newId -and $null -ne $created.Json -and $created.Json.PSObject.Properties['workload']) {
        $newId = Get-AnyId $created.Json.workload
    }
    Assert ($null -ne $newId) "Could not read the workload id from: $($created.Text)"
    return $newId
}

function Get-HeaderValue($Headers, [string]$Name) {
    if ($null -eq $Headers) { return '' }
    $v = $null
    try { $v = $Headers[$Name] } catch { return '' }
    if ($null -eq $v) { return '' }
    return [string](@($v) -join ',')
}

# One request through the Vite /route proxy. Never throws on HTTP errors; a transport failure is status 0.
function Invoke-Route([string]$Url) {
    $code = 0
    $headers = $null
    try {
        $r = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 15
        $code = [int]$r.StatusCode
        $headers = $r.Headers
    } catch {
        $resp = $_.Exception.Response
        if ($null -ne $resp) {
            $code = [int]$resp.StatusCode
            $headers = $resp.Headers
        }
    }
    return [pscustomobject]@{
        Status     = $code
        Node       = (Get-HeaderValue $headers 'X-Orbit-Target-Node')
        InstanceId = (Get-HeaderValue $headers 'X-Orbit-Instance-Id')
        Strategy   = (Get-HeaderValue $headers 'X-Orbit-Strategy')
        UpstreamMs = (Get-HeaderValue $headers 'X-Orbit-Upstream-Ms')
    }
}

function Get-PolicyStrategy($Json) {
    if ($null -eq $Json) { return $null }
    if ($Json.PSObject.Properties['strategy']) { return [string]$Json.strategy }
    foreach ($p in @('routingPolicy', 'policy')) {
        if ($Json.PSObject.Properties[$p] -and $null -ne $Json.$p -and $Json.$p.PSObject.Properties['strategy']) {
            return [string]$Json.$p.strategy
        }
    }
    return $null
}

function New-ExperimentBody([string]$Name, [string]$Strategy) {
    $payload = [ordered]@{
        name                = $Name
        workloadId          = $script:RouteWorkloadId
        routingStrategy     = $Strategy
        targetRps           = 20
        concurrency         = 4
        durationSeconds     = 4
        rampUpSeconds       = 0
        requestPath         = $LoadoutRequestPath
        injectFaultAtSecond = $null
    }
    return (ConvertTo-Json -InputObject $payload -Compress)
}

# Starts an experiment through the Vite proxy, tracks its id, and returns the new experiment id.
function Start-Experiment([string]$Name, [string]$Strategy) {
    $started = Invoke-Api 'POST' "$ViteUrl/api/loadout/experiments" (New-ExperimentBody $Name $Strategy)
    Assert ($started.Status -eq 202) "POST /api/loadout/experiments ($Name) returned HTTP $($started.Status), expected 202: $($started.Text)"
    Assert ($null -ne $started.Json -and $started.Json.experimentId) "POST /api/loadout/experiments ($Name) did not return an experimentId: $($started.Text)"
    $newId = [string]$started.Json.experimentId
    [void]$script:ExperimentIds.Add($newId)
    Assert ([string]$started.Json.routingStrategy -eq $Strategy) "experiment $Name reports routingStrategy '$($started.Json.routingStrategy)', expected $Strategy"
    return $newId
}

# Polls the experiment until Completed. Fails immediately on Failed or Cancelled.
function Wait-ExperimentCompleted([string]$ExperimentId, [int]$TimeoutSec) {
    $last = 'no response'
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        $r = Invoke-Api 'GET' "$ControlPlaneUrl/api/loadout/experiments/$ExperimentId"
        if ($r.Status -eq 200 -and $null -ne $r.Json) {
            $st = [string]$r.Json.status
            $last = "status=$st"
            if ($st -eq 'Completed') { return $r.Json }
            if ($st -eq 'Failed' -or $st -eq 'Cancelled') { throw "experiment $ExperimentId ended as ${st}: $($r.Text)" }
        } else {
            $last = "HTTP $($r.Status)"
        }
        Start-Sleep -Milliseconds 500
    }
    throw "Timed out after ${TimeoutSec}s waiting for experiment $ExperimentId to complete. Last state: $last"
}

function Assert-RunMetrics($Run, [string]$Label) {
    Assert ($null -ne $Run.metrics) "$Label has no metrics object"
    Assert ($Run.metrics.totalRequests -ge 20) "$Label totalRequests is $($Run.metrics.totalRequests), expected >= 20"
    Assert ($Run.metrics.failedRequests -eq 0) "$Label failedRequests is $($Run.metrics.failedRequests), expected 0"
    Assert ($Run.metrics.errorRatePercent -eq 0) "$Label errorRatePercent is $($Run.metrics.errorRatePercent), expected 0"
    Assert ($Run.metrics.p95LatencyMs -gt 0) "$Label p95LatencyMs is $($Run.metrics.p95LatencyMs), expected > 0"
    Assert (@($Run.metrics.nodeBreakdown).Count -ge 1) "$Label nodeBreakdown is empty"
}

function Write-RunSummary($Run, [string]$Label) {
    $m = $Run.metrics
    Write-Host ("       {0}: strategy={1} total={2} rps={3} P50/P95/P99={4}/{5}/{6} ms imbalance={7}" -f `
        $Label, $Run.routingStrategy, $m.totalRequests, ([math]::Round([double]$m.achievedRps, 1)), `
        ([math]::Round([double]$m.p50LatencyMs, 1)), ([math]::Round([double]$m.p95LatencyMs, 1)), `
        ([math]::Round([double]$m.p99LatencyMs, 1)), ([math]::Round([double]$m.nodeImbalanceStdDev, 2)))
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

$failed = $false
try {
    Set-Location $RepoRoot
    if (-not (Test-Path $LogDir)) { New-Item -ItemType Directory -Path $LogDir | Out-Null }
    Get-ChildItem -Path $LogDir -Filter '*.log' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

    foreach ($url in @("$ControlPlaneUrl/api/health", "$ViteUrl/")) {
        if (Test-HttpOk $url) { throw "Something is already serving $url. Stop running ORBIT processes first." }
    }

    Invoke-Step '1. dotnet test src/backend/Orbit.sln' {
        & dotnet test src/backend/Orbit.sln --verbosity minimal
        Assert ($LASTEXITCODE -eq 0) "dotnet test exited with code $LASTEXITCODE"
    }

    Invoke-Step '2. npm run build (src/frontend) + Stage 5 code-splitting check' {
        if (Get-Command fnm -ErrorAction SilentlyContinue) {
            fnm env --use-on-cd | Out-String | Invoke-Expression
        }
        $nodeCmd = Get-Command node -ErrorAction SilentlyContinue
        Assert ($null -ne $nodeCmd) 'node was not found on PATH (install Node.js or fnm)'
        $script:Exe.Node = $nodeCmd.Source
        Push-Location (Join-Path $RepoRoot 'src\frontend')
        try {
            & npm.cmd run build
            Assert ($LASTEXITCODE -eq 0) "npm run build exited with code $LASTEXITCODE"
        } finally {
            Pop-Location
        }

        $assetsDir = Join-Path $RepoRoot 'src\frontend\dist\assets'
        Assert (Test-Path $assetsDir) "build output folder not found: $assetsDir"

        $twinChunks = @(Get-ChildItem -Path $assetsDir -Filter 'DigitalTwinPage-*.js' -ErrorAction SilentlyContinue)
        Assert ($twinChunks.Count -ge 1) "no DigitalTwinPage-*.js chunk in $assetsDir (the 3D Twin tab is not code-split)"

        $mainChunks = @(Get-ChildItem -Path $assetsDir -Filter 'index-*.js' -ErrorAction SilentlyContinue)
        Assert ($mainChunks.Count -ge 1) "no index-*.js main chunk in $assetsDir"

        $twinChunk = $twinChunks | Sort-Object -Property Length -Descending | Select-Object -First 1
        $mainChunk = $mainChunks | Sort-Object -Property Length -Descending | Select-Object -First 1
        Write-Host ("       {0}: {1} kB (3D Twin chunk, includes three)" -f $twinChunk.Name, [math]::Round($twinChunk.Length / 1024, 1))
        Write-Host ("       {0}: {1} kB (main bundle)" -f $mainChunk.Name, [math]::Round($mainChunk.Length / 1024, 1))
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
        $env:ASPNETCORE_URLS = $ControlPlaneUrl
        $env:ASPNETCORE_ENVIRONMENT = 'Development'
        try {
            $cpProc = Start-Tracked 'control-plane' $script:Exe.ControlPlane @() $cpDir
        } finally {
            $env:ASPNETCORE_URLS = $prevUrls
            $env:ASPNETCORE_ENVIRONMENT = $prevEnv
        }
        Wait-HttpOk "$ControlPlaneUrl/api/health" 60 $cpProc

        foreach ($nodeKey in $NodeIds) {
            [void](Start-Tracked $nodeKey $script:Exe.Worker @('--profile', "deploy/worker-profiles/$nodeKey.json") $RepoRoot)
        }

        $viteProc = Start-Tracked 'vite' $script:Exe.Node @('node_modules/vite/bin/vite.js') (Join-Path $RepoRoot 'src\frontend')
        Wait-HttpOk "$ViteUrl/" 60 $viteProc
    }

    Invoke-Step '5. Health, capabilities (v0.5-twin3d; infrastructure, workloads, routing, loadout & digitalTwin), 3/3 workers Online' {
        $health = Get-Text "$ControlPlaneUrl/api/health"
        Assert ($health -match 'Healthy') "/api/health does not report Healthy: $health"
        Assert ($health -match 'Connected') "/api/health does not report Connected: $health"
        Assert ($health -match [regex]::Escape($ExpectedStage)) "/api/health does not report stage ${ExpectedStage}: $health"

        $caps = Get-Json "$ControlPlaneUrl/api/system/capabilities"
        Assert ([string]$caps.stage -eq $ExpectedStage) "capabilities stage is '$($caps.stage)', expected '$ExpectedStage'"
        Assert ($null -ne $caps.features -and $caps.features.infrastructure -eq $true) 'capabilities features.infrastructure is not true'
        Assert ($null -ne $caps.features -and $caps.features.workloads -eq $true) 'capabilities features.workloads is not true'
        Assert ($null -ne $caps.features -and $caps.features.routing -eq $true) 'capabilities features.routing is not true'
        Assert ($null -ne $caps.features -and $caps.features.loadout -eq $true) 'capabilities features.loadout is not true'
        Assert ($null -ne $caps.features -and $caps.features.digitalTwin -eq $true) 'capabilities features.digitalTwin is not true'

        Wait-Until {
            if (-not (Test-NodesOnline $ControlPlaneUrl $NodeIds -RequireRtt)) { return $false }
            $nodeList = Get-NodeList $ControlPlaneUrl
            foreach ($nodeKey in $NodeIds) {
                if (-not (Test-HasRuntimeProcess (Find-Node $nodeList $nodeKey))) {
                    $script:LastState = "$nodeKey is Online but has no runtime.process capability"
                    return $false
                }
            }
            $gpuNode = Find-Node $nodeList 'worker-b-gpu'
            if (-not (Test-SimulatedCuda $gpuNode)) {
                $script:LastState = 'worker-b-gpu is Online but has no gpu.cuda capability with isSimulated == true'
                return $false
            }
            return $true
        } 15 'all 3 workers Online with RTT, runtime.process on all, simulated gpu.cuda on worker-b-gpu'
    }

    Invoke-Step '6. Vite proxy check' {
        Assert (Test-HttpOk "$ViteUrl/") "GET $ViteUrl/ did not return 200"
        Wait-Until { Test-NodesOnline $ViteUrl $NodeIds } 5 "3/3 Online through $ViteUrl/api/nodes"
        Assert (Test-HttpOk "$ViteUrl/api/workloads") "GET $ViteUrl/api/workloads did not return 200"
        Assert (Test-HttpOk "$ViteUrl/api/routing/stats") "GET $ViteUrl/api/routing/stats did not return 200"
        Assert (Test-HttpOk "$ViteUrl/api/loadout/experiments") "GET $ViteUrl/api/loadout/experiments did not return 200"

        $neg = Invoke-WebRequest -Uri "$ViteUrl/hubs/orbit/negotiate?negotiateVersion=1" -Method Post -UseBasicParsing -TimeoutSec 5
        Assert ($neg.StatusCode -eq 200) "negotiate returned HTTP $($neg.StatusCode)"
        Assert ($neg.Content -match 'WebSockets') "negotiate response does not offer WebSockets: $($neg.Content)"
    }

    Invoke-Step '7. Stage 5 dry-run placement preview + Stage 2 GPU scheduling, contention (409), stop & lease release' {
        # ---- Dry-run preview with an ad-hoc GPU payload: must not mutate any deployment rows ----
        $countBefore = Get-DeploymentCount

        $adHocBody = '{"runtime":"process","minCpuCores":1,"minRamMb":256,"requiredCapabilities":["gpu.cuda"],"exclusiveGpu":true,"preferLowLoad":true,"preferLowRtt":true}'
        $preview = Invoke-Api 'POST' "$ViteUrl/api/workloads/preview-placement" $adHocBody
        Assert ($preview.Status -eq 200) "preview-placement (ad-hoc GPU) returned HTTP $($preview.Status): $($preview.Text)"
        Assert ($null -ne $preview.Json) "preview-placement response is not JSON: $($preview.Text)"
        Assert ($preview.Json.succeeded -eq $true) "preview-placement did not report succeeded == true: $($preview.Text)"
        Assert ([string]$preview.Json.selectedNodeId -eq 'worker-b-gpu') "preview-placement selectedNodeId is '$($preview.Json.selectedNodeId)', expected worker-b-gpu"

        $countAfter = Get-DeploymentCount
        Assert ($countAfter -eq $countBefore) "deployment count changed from $countBefore to $countAfter; the dry-run must not write any rows"
        Write-Host ("       dry-run: worker-b-gpu selected, deployments unchanged ({0})" -f $countBefore)

        # ---- Real GPU deployment ----
        $registerBody = @'
{
  "name": "verify-gpu-s5",
  "runtime": "process",
  "artifact": "orbit-demo-workload",
  "healthPath": "/health",
  "replicas": 1,
  "minCpuCores": 1,
  "minRamMb": 256,
  "requiredCapabilities": ["gpu.cuda"],
  "exclusiveGpu": true,
  "preferLowLoad": true,
  "preferLowRtt": true,
  "schedulingStrategy": "ResourceAware"
}
'@
        $script:GpuWorkloadId = New-Workload $registerBody

        $deploy = Invoke-Api 'POST' "$ControlPlaneUrl/api/workloads/$($script:GpuWorkloadId)/deploy" '{}'
        Assert ($deploy.Status -eq 200) "deploy #1 returned HTTP $($deploy.Status): $($deploy.Text)"
        Assert ($deploy.Json.succeeded -eq $true) "deploy #1 did not report succeeded == true: $($deploy.Text)"
        Assert ([string]$deploy.Json.decision.selectedNodeId -eq 'worker-b-gpu') "selectedNodeId is '$($deploy.Json.decision.selectedNodeId)', expected worker-b-gpu"

        Wait-Until {
            $running = @(Get-Instances $script:GpuWorkloadId | Where-Object { Test-InstanceLive $_ })
            return ($running.Count -gt 0)
        } 15 'GPU instance to reach Running with host, port, processId and an active lease'

        $live = @(Get-Instances $script:GpuWorkloadId | Where-Object { Test-InstanceLive $_ })
        $instance = $live[0]
        $script:GpuInstanceId = Get-AnyId $instance
        Assert ($null -ne $script:GpuInstanceId) 'Could not read the GPU instance id from /api/deployments'

        $callHost = [string]$instance.host
        if (@('0.0.0.0', '::', '[::]', '*', '+') -contains $callHost) { $callHost = 'localhost' }
        $work = Invoke-WebRequest -Uri "http://${callHost}:$($instance.port)/work?cpuMs=20&memMb=4&delayMs=10" -UseBasicParsing -TimeoutSec 10
        Assert ($work.StatusCode -eq 200) "GPU instance /work returned HTTP $($work.StatusCode)"

        # ---- Dry-run while the exclusive GPU lease is active: must now be rejected ----
        $leasedBody = '{"workloadId":"' + $script:GpuWorkloadId + '"}'
        $leasedPreview = Invoke-Api 'POST' "$ViteUrl/api/workloads/preview-placement" $leasedBody
        Assert ($leasedPreview.Status -eq 200) "preview-placement (leased) returned HTTP $($leasedPreview.Status): $($leasedPreview.Text)"
        Assert ($null -ne $leasedPreview.Json) "preview-placement (leased) response is not JSON: $($leasedPreview.Text)"
        Assert ($leasedPreview.Json.succeeded -eq $false) "preview-placement (leased) did not report succeeded == false: $($leasedPreview.Text)"
        $leasedEval = Find-Evaluation $leasedPreview.Json.evaluations 'worker-b-gpu'
        Assert ($null -ne $leasedEval) 'No worker-b-gpu evaluation in the leased preview response'
        $leasedReasons = ConvertTo-Json -InputObject $leasedEval.rejectionReasons -Depth 10 -Compress
        Assert ($leasedReasons -match 'Exclusive GPU is already leased') "preview worker-b-gpu rejectionReasons does not mention 'Exclusive GPU is already leased': $leasedReasons"

        # ---- Real second deploy: 409 ----
        $second = Invoke-Api 'POST' "$ControlPlaneUrl/api/workloads/$($script:GpuWorkloadId)/deploy" '{}'
        Assert ($second.Status -eq 409) "deploy #2 returned HTTP $($second.Status), expected 409: $($second.Text)"
        Assert ($second.Json.succeeded -eq $false) "deploy #2 did not report succeeded == false: $($second.Text)"
        $gpuEval = Find-Evaluation $second.Json.decision.evaluations 'worker-b-gpu'
        Assert ($null -ne $gpuEval) 'No worker-b-gpu evaluation in the 409 response'
        $reasons = ConvertTo-Json -InputObject $gpuEval.rejectionReasons -Depth 10 -Compress
        Assert ($reasons -match 'Exclusive GPU is already leased') "worker-b-gpu rejectionReasons does not mention 'Exclusive GPU is already leased': $reasons"

        $stop = Invoke-Api 'POST' "$ControlPlaneUrl/api/deployments/$($script:GpuInstanceId)/stop" '{}'
        Assert ($stop.Status -ge 200 -and $stop.Status -lt 300) "stop returned HTTP $($stop.Status): $($stop.Text)"

        Wait-Until {
            $inst = Find-Instance (Get-Instances $script:GpuWorkloadId) $script:GpuInstanceId
            if ($null -eq $inst) {
                $script:LastState = 'instance not found'
                return $false
            }
            $leaseActive = $null
            if ($inst.PSObject.Properties['lease'] -and $null -ne $inst.lease) { $leaseActive = $inst.lease.isActive }
            $script:LastState = "status=$($inst.status) lease.isActive=$leaseActive"
            return ([string]$inst.status -eq 'Stopped' -and $leaseActive -eq $false)
        } 10 'GPU instance to reach Stopped with lease.isActive == false'

        $deleted = Invoke-Api 'DELETE' "$ControlPlaneUrl/api/workloads/$($script:GpuWorkloadId)"
        Assert ($deleted.Status -eq 204) "DELETE $GpuWorkloadName returned HTTP $($deleted.Status), expected 204: $($deleted.Text)"
        $script:GpuWorkloadId = $null
    }

    Invoke-Step '8. Stage 3 L7 Reverse Proxy: 2-instance RoundRobin distribution via Vite /route' {
        $registerBody = @'
{
  "name": "verify-route-s5",
  "runtime": "process",
  "artifact": "orbit-demo-workload",
  "healthPath": "/health",
  "replicas": 2,
  "minCpuCores": 1,
  "minRamMb": 256,
  "requiredCapabilities": [],
  "exclusiveGpu": false,
  "preferLowLoad": true,
  "preferLowRtt": true,
  "schedulingStrategy": "ResourceAware"
}
'@
        $script:RouteWorkloadId = New-Workload $registerBody

        for ($n = 1; $n -le 2; $n++) {
            $dep = Invoke-Api 'POST' "$ControlPlaneUrl/api/workloads/$($script:RouteWorkloadId)/deploy" '{}'
            Assert ($dep.Status -eq 200) "route deploy #$n returned HTTP $($dep.Status): $($dep.Text)"
            Assert ($dep.Json.succeeded -eq $true) "route deploy #$n did not report succeeded == true: $($dep.Text)"
        }

        Wait-Until {
            $running = @(Get-Instances $script:RouteWorkloadId | Where-Object { Test-InstanceRunning $_ })
            $script:LastState = "$($running.Count) of 2 instances Running with processId and port"
            return ($running.Count -ge 2)
        } 15 '2 instances to reach Running with processId and port'

        $running = @(Get-Instances $script:RouteWorkloadId | Where-Object { Test-InstanceRunning $_ })
        $script:RouteInstances = @()
        foreach ($inst in $running) {
            $script:RouteInstances += [pscustomobject]@{ Id = (Get-AnyId $inst); ProcessId = [int]$inst.processId; Port = [int]$inst.port }
        }
        Assert ($script:RouteInstances.Count -eq 2) "expected 2 running instances, found $($script:RouteInstances.Count)"
        Assert (@($script:RouteInstances | Select-Object -ExpandProperty Id -Unique).Count -eq 2) 'the 2 running instances do not have distinct ids'

        $routeUrl = "$ViteUrl/route/$RouteWorkloadName/$RouteQuery"

        # The router may need a moment to see the new instances; warm up until one request succeeds.
        Wait-Until {
            $probe = Invoke-Route $routeUrl
            $script:LastState = "warm-up status=$($probe.Status)"
            return ($probe.Status -eq 200)
        } 10 "first successful request through $ViteUrl/route/$RouteWorkloadName"

        $results = New-Object System.Collections.ArrayList
        for ($n = 1; $n -le 20; $n++) { [void]$results.Add((Invoke-Route $routeUrl)) }

        $okCount = @($results | Where-Object { $_.Status -eq 200 }).Count
        Assert ($okCount -eq 20) "$okCount/20 requests returned HTTP 200"

        $knownIds = @($script:RouteInstances | Select-Object -ExpandProperty Id)
        $counts = @{}
        $i = 0
        foreach ($r in $results) {
            $i++
            Assert ($r.Node -ne '') "request $i is missing X-Orbit-Target-Node"
            Assert ($NodeIds -contains $r.Node) "request $i has unknown X-Orbit-Target-Node '$($r.Node)'"
            Assert ($r.InstanceId -ne '') "request $i is missing X-Orbit-Instance-Id"
            Assert ($knownIds -contains $r.InstanceId) "request $i routed to unknown instance '$($r.InstanceId)'"
            Assert ($r.Strategy -eq 'RoundRobin') "request $i has X-Orbit-Strategy '$($r.Strategy)', expected RoundRobin"
            Assert ($r.UpstreamMs -ne '') "request $i is missing X-Orbit-Upstream-Ms"
            if ($counts.ContainsKey($r.InstanceId)) { $counts[$r.InstanceId] = $counts[$r.InstanceId] + 1 } else { $counts[$r.InstanceId] = 1 }
        }
        Assert ($counts.Count -eq 2) "requests reached $($counts.Count) distinct instance(s), expected 2"
        foreach ($key in @($counts.Keys)) {
            Assert ($counts[$key] -ge 8) "instance $key handled only $($counts[$key]) of 20 requests, expected at least 8"
        }
        $dist = (@($counts.Keys) | ForEach-Object { "$_=$($counts[$_])" }) -join ', '
        Write-Host "       distribution: $dist"
    }

    Invoke-Step '9. Stage 4 LOADOUT A/B benchmark, Compare API & ML-ready CSV export' {
        # ---- Run A: RoundRobin ----
        $idA = Start-Experiment 'verify-s5-rr' 'RoundRobin'
        $runA = Wait-ExperimentCompleted $idA 25
        Assert-RunMetrics $runA 'run A (RoundRobin)'

        # ---- Run B: InfrastructureAware ----
        $idB = Start-Experiment 'verify-s5-infra' 'InfrastructureAware'
        $runB = Wait-ExperimentCompleted $idB 25
        Assert-RunMetrics $runB 'run B (InfrastructureAware)'

        Write-RunSummary $runA 'A'
        Write-RunSummary $runB 'B'

        # ---- Compare API ----
        $cmp = Invoke-Api 'GET' "$ViteUrl/api/loadout/compare?ids=$idA,$idB"
        Assert ($cmp.Status -eq 200) "GET /api/loadout/compare returned HTTP $($cmp.Status): $($cmp.Text)"
        Assert ($null -ne $cmp.Json) "compare response is not JSON: $($cmp.Text)"
        $cmpRuns = @($cmp.Json.runs)
        Assert ($cmpRuns.Count -eq 2) "compare returned $($cmpRuns.Count) runs, expected 2"
        Assert ([string]$cmpRuns[0].experimentId -eq $idA) "compare runs[0] is '$($cmpRuns[0].experimentId)', expected $idA"
        Assert ([string]$cmpRuns[1].experimentId -eq $idB) "compare runs[1] is '$($cmpRuns[1].experimentId)', expected $idB"

        # ---- CSV export ----
        $csv = Invoke-Api 'GET' "$ViteUrl/api/loadout/experiments/$idA/export.csv"
        Assert ($csv.Status -eq 200) "GET export.csv returned HTTP $($csv.Status): $($csv.Text)"
        Assert ($csv.ContentType -match 'text/csv') "export.csv Content-Type is '$($csv.ContentType)', expected text/csv"
        $csvText = ([string]$csv.Text).TrimStart([char]0xFEFF)
        $lines = @(($csvText -split "`r?`n") | Where-Object { $_.Trim() -ne '' })
        Assert ($lines.Count -ge 1) 'export.csv is empty'
        Assert ($lines[0].Trim() -eq $CsvHeader) "export.csv header mismatch. Got: $($lines[0])"
        Assert (($lines.Count - 1) -ge 20) "export.csv has $($lines.Count - 1) data rows, expected >= 20"
        $cols = $lines[1] -split ','
        Assert ($cols.Count -ge 17) "export.csv first data row has $($cols.Count) columns, expected 17: $($lines[1])"
        Assert ($cols[10].Trim() -eq '20') "export.csv target_rps is '$($cols[10])', expected 20"
        Assert ($cols[11].Trim() -eq '4') "export.csv concurrency is '$($cols[11])', expected 4"
        Write-Host ("       csv: {0} data rows, header OK" -f ($lines.Count - 1))

        # ---- Cleanup the two benchmark runs ----
        foreach ($expId in @($idA, $idB)) {
            $del = Invoke-Api 'DELETE' "$ControlPlaneUrl/api/loadout/experiments/$expId"
            Assert ($del.Status -eq 204) "DELETE experiment $expId returned HTTP $($del.Status), expected 204: $($del.Text)"
        }
        $script:ExperimentIds.Clear()
    }

    Invoke-Step '10. Live routing policy switch & mid-traffic kill-by-PID failover (0% errors)' {
        $policy = Invoke-Api 'PUT' "$ViteUrl/api/workloads/$($script:RouteWorkloadId)/routing-policy" '{"strategy":"InfrastructureAware"}'
        Assert ($policy.Status -eq 200) "PUT routing-policy returned HTTP $($policy.Status): $($policy.Text)"
        $applied = Get-PolicyStrategy $policy.Json
        Assert ($applied -eq 'InfrastructureAware') "routing-policy response strategy is '$applied', expected InfrastructureAware: $($policy.Text)"

        $victim = $script:RouteInstances[0]
        $survivor = $script:RouteInstances[1]
        $victimPid = [int]$victim.ProcessId
        $survivorId = [string]$survivor.Id
        Write-Host ("       killing instance {0} (PID {1}); survivor is {2}" -f $victim.Id, $victimPid, $survivorId)

        $prevKill = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            & taskkill.exe /PID $victimPid /T /F *> $null
        } finally {
            $ErrorActionPreference = $prevKill
        }

        $routeUrl = "$ViteUrl/route/$RouteWorkloadName/$RouteQuery"
        $results = New-Object System.Collections.ArrayList
        for ($n = 1; $n -le 15; $n++) { [void]$results.Add((Invoke-Route $routeUrl)) }

        $failures = @($results | Where-Object { $_.Status -ne 200 })
        Assert ($failures.Count -eq 0) "$($failures.Count)/15 requests failed after the kill (first status: $($failures[0].Status)); expected 0% client errors"

        $i = 0
        foreach ($r in $results) {
            $i++
            Assert ($r.InstanceId -eq $survivorId) "request $i was routed to '$($r.InstanceId)', expected survivor $survivorId"
            Assert ($r.Strategy -eq 'InfrastructureAware') "request $i has X-Orbit-Strategy '$($r.Strategy)', expected InfrastructureAware"
        }

        $stats = Invoke-Api 'GET' "$ViteUrl/api/routing/stats?workloadId=$($script:RouteWorkloadId)"
        Assert ($stats.Status -eq 200) "GET /api/routing/stats?workloadId returned HTTP $($stats.Status): $($stats.Text)"
        Assert ($stats.Text -match '(?i)request') "routing stats do not contain request metrics: $($stats.Text)"
        Assert ($stats.Text -match '(?i)latenc|ms') "routing stats do not contain latency metrics: $($stats.Text)"

        $deleted = Invoke-Api 'DELETE' "$ControlPlaneUrl/api/workloads/$($script:RouteWorkloadId)"
        Assert ($deleted.Status -eq 204) "DELETE $RouteWorkloadName returned HTTP $($deleted.Status), expected 204: $($deleted.Text)"
        $script:RouteWorkloadId = $null
    }

    Invoke-Step '11. Stage 1 failover check (worker-b-gpu offline -> reconnect)' {
        Stop-Tracked (Get-TrackedEntry 'worker-b-gpu')
        $script:Dropped = $null

        Wait-Until {
            $nodeList = Get-NodeList $ControlPlaneUrl
            foreach ($nodeKey in @('worker-a-general', 'worker-c-highmem')) {
                $s = Get-Status (Find-Node $nodeList $nodeKey)
                if ($s -ne 'Online' -and $null -eq $script:Dropped) { $script:Dropped = "$nodeKey became $s" }
            }
            $gpuStatus = Get-Status (Find-Node $nodeList 'worker-b-gpu')
            $script:LastState = "worker-b-gpu=$gpuStatus"
            return ($gpuStatus -eq 'Offline')
        } 22 'worker-b-gpu to go Offline'

        Assert ($null -eq $script:Dropped) "Healthy worker affected while worker-b-gpu was down: $($script:Dropped)"
        Assert (Test-NodesOnline $ControlPlaneUrl @('worker-a-general', 'worker-c-highmem')) "worker A/C not Online: $($script:LastState)"

        [void](Start-Tracked 'worker-b-gpu-restart' $script:Exe.Worker @('--profile', 'deploy/worker-profiles/worker-b-gpu.json') $RepoRoot)
        Wait-Until { Test-NodesOnline $ControlPlaneUrl @('worker-b-gpu') } 12 'worker-b-gpu to return Online'
    }
} catch {
    $failed = $true
    $script:FailReason = $_.Exception.Message
} finally {
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    foreach ($leftoverExp in @($script:ExperimentIds.ToArray())) {
        try {
            [void](Invoke-Api 'DELETE' "$ControlPlaneUrl/api/loadout/experiments/$leftoverExp")
        } catch {
            Write-Host "       could not delete experiment ${leftoverExp}: $($_.Exception.Message)"
        }
    }
    $script:ExperimentIds.Clear()
    foreach ($leftoverId in @($script:GpuWorkloadId, $script:RouteWorkloadId)) {
        if ($null -ne $leftoverId) {
            try {
                [void](Invoke-Api 'DELETE' "$ControlPlaneUrl/api/workloads/$leftoverId")
            } catch {
                Write-Host "       could not delete workload ${leftoverId}: $($_.Exception.Message)"
            }
        }
    }
    if ($script:Spawned.Count -gt 0) {
        Write-Host 'Stopping spawned processes ...'
        for ($i = $script:Spawned.Count - 1; $i -ge 0; $i--) {
            Stop-Tracked $script:Spawned[$i]
        }
    }
    Stop-StrayWorkloads
    $ErrorActionPreference = $prevPref
}

if ($failed) {
    Write-Host ''
    Write-Host 'STAGE 5 VERIFICATION FAILED' -ForegroundColor Red
    Write-Host "Reason: $($script:FailReason)"
    Write-Host "Process logs: $LogDir"
    exit 1
}

Write-Host ''
Write-Host 'STAGE 5 VERIFICATION PASSED' -ForegroundColor Green
Write-Host '  tests, frontend build (3D Twin code-split chunk present), demo workload build'
Write-Host "  capabilities: stage $ExpectedStage, infrastructure, workloads, routing, loadout and digitalTwin enabled"
Write-Host '  discovery: 3/3 workers Online with RTT, runtime.process on all, simulated gpu.cuda on worker-b-gpu'
Write-Host '  Vite proxy: HTTP, /api/nodes, /api/workloads, /api/routing/stats, /api/loadout/experiments, SignalR negotiate (WebSockets)'
Write-Host '  what-if: preview-placement picked worker-b-gpu with zero DB writes, then rejected it while the exclusive GPU lease was held'
Write-Host '  scheduling: exclusive-GPU workload on worker-b-gpu, second deploy 409, stop released the lease'
Write-Host '  routing: 20/20 requests via /route/verify-route-s5, RoundRobin split across 2 instances, Orbit headers present'
Write-Host '  loadout: RoundRobin vs InfrastructureAware runs completed with 0% errors, compare API and CSV export verified'
Write-Host '  failover: policy switched to InfrastructureAware, instance killed by PID, 15/15 requests OK on the survivor'
Write-Host '  failover: worker-b-gpu Offline -> Online, A and C unaffected'
exit 0
