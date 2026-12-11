$ErrorActionPreference = 'Stop'

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$LogDir = Join-Path $env:TEMP 'orbit-verify-stage2-logs'
$ControlPlaneUrl = 'http://localhost:5080'
$ViteUrl = 'http://localhost:5173'
$NodeIds = @('worker-a-general', 'worker-b-gpu', 'worker-c-highmem')
$ExpectedStage = 'v0.2-deploy'

$script:Spawned = New-Object System.Collections.ArrayList
$script:LastState = ''
$script:Dropped = $null
$script:Exe = @{}
$script:WorkloadId = $null
$script:FirstInstanceId = $null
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
    try {
        $r = Invoke-WebRequest @params
        $code = [int]$r.StatusCode
        $text = [string]$r.Content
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
    return [pscustomobject]@{ Status = $code; Text = $text; Json = $json }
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

function Find-Instance($Instances, [string]$InstanceKey) {
    foreach ($i in @($Instances)) { if ((Get-AnyId $i) -eq $InstanceKey) { return $i } }
    return $null
}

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

function Find-Evaluation($Evaluations, [string]$NodeKey) {
    foreach ($ev in @($Evaluations)) { if ((Get-NodeId $ev) -eq $NodeKey) { return $ev } }
    return $null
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

    Invoke-Step '2. npm run build (src/frontend)' {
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

    Invoke-Step '5. Health, capabilities (infrastructure & workloads), 3/3 workers Online' {
        $health = Get-Text "$ControlPlaneUrl/api/health"
        Assert ($health -match 'Healthy') "/api/health does not report Healthy: $health"
        Assert ($health -match 'Connected') "/api/health does not report Connected: $health"

        $caps = Get-Json "$ControlPlaneUrl/api/system/capabilities"
        Assert ([string]$caps.stage -eq $ExpectedStage) "capabilities stage is '$($caps.stage)', expected '$ExpectedStage'"
        Assert ($null -ne $caps.features -and $caps.features.infrastructure -eq $true) 'capabilities features.infrastructure is not true'
        Assert ($null -ne $caps.features -and $caps.features.workloads -eq $true) 'capabilities features.workloads is not true'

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

        $neg = Invoke-WebRequest -Uri "$ViteUrl/hubs/orbit/negotiate?negotiateVersion=1" -Method Post -UseBasicParsing -TimeoutSec 5
        Assert ($neg.StatusCode -eq 200) "negotiate returned HTTP $($neg.StatusCode)"
        Assert ($neg.Content -match 'WebSockets') "negotiate response does not offer WebSockets: $($neg.Content)"
    }

    Invoke-Step '7. GPU-exclusive workload registration, hard-constraint scheduling & live HTTP check' {
        $registerBody = @'
{
  "name": "verify-gpu-e2e",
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
        $created = Invoke-Api 'POST' "$ControlPlaneUrl/api/workloads" $registerBody
        Assert ($created.Status -eq 200 -or $created.Status -eq 201) "POST /api/workloads returned HTTP $($created.Status): $($created.Text)"
        $newId = Get-AnyId $created.Json
        if ($null -eq $newId -and $null -ne $created.Json -and $created.Json.PSObject.Properties['workload']) {
            $newId = Get-AnyId $created.Json.workload
        }
        Assert ($null -ne $newId) "Could not read the workload id from: $($created.Text)"
        $script:WorkloadId = $newId

        $deploy = Invoke-Api 'POST' "$ControlPlaneUrl/api/workloads/$($script:WorkloadId)/deploy" '{}'
        Assert ($deploy.Status -eq 200) "deploy returned HTTP $($deploy.Status): $($deploy.Text)"
        Assert ($deploy.Json.succeeded -eq $true) "deploy did not report succeeded == true: $($deploy.Text)"
        Assert ([string]$deploy.Json.decision.selectedNodeId -eq 'worker-b-gpu') "selectedNodeId is '$($deploy.Json.decision.selectedNodeId)', expected worker-b-gpu"
        foreach ($rejectedNode in @('worker-a-general', 'worker-c-highmem')) {
            $ev = Find-Evaluation $deploy.Json.decision.evaluations $rejectedNode
            Assert ($null -ne $ev) "No evaluation for $rejectedNode in decision.evaluations"
            Assert ($ev.eligible -eq $false) "$rejectedNode should be eligible == false but is '$($ev.eligible)'"
        }

        Wait-Until {
            $running = @(Get-Instances $script:WorkloadId | Where-Object { Test-InstanceLive $_ })
            return ($running.Count -gt 0)
        } 15 'deployed instance to reach Running with host, port, processId and an active lease'

        $live = @(Get-Instances $script:WorkloadId | Where-Object { Test-InstanceLive $_ })
        $instance = $live[0]
        $script:FirstInstanceId = Get-AnyId $instance
        Assert ($null -ne $script:FirstInstanceId) 'Could not read the instance id from /api/deployments'

        $callHost = [string]$instance.host
        if (@('0.0.0.0', '::', '[::]', '*', '+') -contains $callHost) { $callHost = 'localhost' }
        $work = Invoke-WebRequest -Uri "http://${callHost}:$($instance.port)/work?cpuMs=20&memMb=4&delayMs=10" -UseBasicParsing -TimeoutSec 10
        Assert ($work.StatusCode -eq 200) "deployed instance /work returned HTTP $($work.StatusCode)"
    }

    Invoke-Step '8. Exclusive GPU contention rejection (HTTP 409)' {
        $second = Invoke-Api 'POST' "$ControlPlaneUrl/api/workloads/$($script:WorkloadId)/deploy" '{}'
        Assert ($second.Status -eq 409) "second deploy returned HTTP $($second.Status), expected 409: $($second.Text)"
        Assert ($second.Json.succeeded -eq $false) "second deploy did not report succeeded == false: $($second.Text)"
        $gpuEval = Find-Evaluation $second.Json.decision.evaluations 'worker-b-gpu'
        Assert ($null -ne $gpuEval) 'No worker-b-gpu evaluation in the 409 response'
        $reasons = ConvertTo-Json -InputObject $gpuEval.rejectionReasons -Depth 10 -Compress
        Assert ($reasons -match 'Exclusive GPU is already leased') "worker-b-gpu rejectionReasons does not mention 'Exclusive GPU is already leased': $reasons"
    }

    Invoke-Step '9. Stop instance, lease release & re-deploy' {
        $stop = Invoke-Api 'POST' "$ControlPlaneUrl/api/deployments/$($script:FirstInstanceId)/stop" '{}'
        Assert ($stop.Status -ge 200 -and $stop.Status -lt 300) "stop returned HTTP $($stop.Status): $($stop.Text)"

        Wait-Until {
            $inst = Find-Instance (Get-Instances $script:WorkloadId) $script:FirstInstanceId
            if ($null -eq $inst) {
                $script:LastState = 'instance not found'
                return $false
            }
            $leaseActive = $null
            if ($inst.PSObject.Properties['lease'] -and $null -ne $inst.lease) { $leaseActive = $inst.lease.isActive }
            $script:LastState = "status=$($inst.status) lease.isActive=$leaseActive"
            return ([string]$inst.status -eq 'Stopped' -and $leaseActive -eq $false)
        } 10 'instance to reach Stopped with the lease released'

        $third = Invoke-Api 'POST' "$ControlPlaneUrl/api/workloads/$($script:WorkloadId)/deploy" '{}'
        Assert ($third.Status -eq 200) "third deploy returned HTTP $($third.Status): $($third.Text)"
        Assert ([string]$third.Json.decision.selectedNodeId -eq 'worker-b-gpu') "third deploy selectedNodeId is '$($third.Json.decision.selectedNodeId)', expected worker-b-gpu"

        Wait-Until {
            $fresh = @(Get-Instances $script:WorkloadId | Where-Object { (Get-AnyId $_) -ne $script:FirstInstanceId -and (Test-InstanceLive $_) })
            return ($fresh.Count -gt 0)
        } 15 'the re-deployed instance to reach Running'

        $deleted = Invoke-Api 'DELETE' "$ControlPlaneUrl/api/workloads/$($script:WorkloadId)"
        Assert ($deleted.Status -eq 204) "DELETE /api/workloads returned HTTP $($deleted.Status), expected 204: $($deleted.Text)"
        $script:WorkloadId = $null
    }

    Invoke-Step '10. Stage 1 failover check (worker-b-gpu offline -> reconnect)' {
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
    if ($null -ne $script:WorkloadId) {
        try {
            [void](Invoke-Api 'DELETE' "$ControlPlaneUrl/api/workloads/$($script:WorkloadId)")
        } catch {
            Write-Host "       could not delete workload $($script:WorkloadId): $($_.Exception.Message)"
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
    Write-Host 'STAGE 2 VERIFICATION FAILED' -ForegroundColor Red
    Write-Host "Reason: $($script:FailReason)"
    Write-Host "Process logs: $LogDir"
    exit 1
}

Write-Host ''
Write-Host 'STAGE 2 VERIFICATION PASSED' -ForegroundColor Green
Write-Host '  tests, frontend build, demo workload build'
Write-Host "  capabilities: stage $ExpectedStage, infrastructure and workloads enabled"
Write-Host '  discovery: 3/3 workers Online with RTT, runtime.process on all, simulated gpu.cuda on worker-b-gpu'
Write-Host '  Vite proxy: HTTP, /api/nodes, /api/workloads, SignalR negotiate (WebSockets)'
Write-Host '  scheduling: exclusive-GPU workload placed on worker-b-gpu, A and C ineligible, live /work OK'
Write-Host '  contention: second deploy rejected with HTTP 409 (Exclusive GPU is already leased)'
Write-Host '  lifecycle: stop released the lease, re-deploy placed on worker-b-gpu, workload deleted (204)'
Write-Host '  failover: worker-b-gpu Offline -> Online, A and C unaffected'
exit 0
