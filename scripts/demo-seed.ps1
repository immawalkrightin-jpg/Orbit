$ErrorActionPreference = 'Stop'

$BaseUrl = 'http://localhost:5080'
$CandidateTarget = 'samples/orbit-showcase-app'

function Invoke-Api([string]$Method, [string]$Url, $Body) {
    $params = @{
        Method     = $Method
        Uri        = $Url
        TimeoutSec = 60
    }
    if ($null -ne $Body) {
        $params.Body = (ConvertTo-Json -InputObject $Body -Depth 20)
        $params.ContentType = 'application/json'
    }
    $res = Invoke-RestMethod @params
    if ($res -is [array]) {
        foreach ($item in $res) { $item }
        return
    }
    return $res
}

function Find-Field($Obj, [string]$Name) {
    if ($null -eq $Obj) { return $null }
    $direct = $Obj.PSObject.Properties[$Name]
    if ($null -ne $direct) { return $direct.Value }
    foreach ($prop in $Obj.PSObject.Properties) {
        if ($prop.Value -is [System.Management.Automation.PSCustomObject]) {
            $nested = $prop.Value.PSObject.Properties[$Name]
            if ($null -ne $nested) { return $nested.Value }
        }
    }
    return $null
}

function Get-DeploymentCount([string]$WorkloadId, [string[]]$Statuses) {
    $rows = @(Invoke-Api 'GET' "$BaseUrl/api/deployments" $null)
    $hits = @($rows | Where-Object { [string]$_.workloadId -eq $WorkloadId -and $Statuses -contains [string]$_.status })
    return $hits.Count
}

function Ensure-Workload($Spec) {
    $existing = @(Invoke-Api 'GET' "$BaseUrl/api/workloads" $null | Where-Object { [string]$_.name -eq $Spec.name })
    if ($existing.Count -gt 0) {
        Write-Host ("      workload '{0}' already registered" -f $Spec.name)
        return $existing[0]
    }
    $created = Invoke-Api 'POST' "$BaseUrl/api/workloads" $Spec
    if ($null -ne (Find-Field $created 'id')) {
        Write-Host ("      registered workload '{0}'" -f $Spec.name)
        return $created
    }
    $again = @(Invoke-Api 'GET' "$BaseUrl/api/workloads" $null | Where-Object { [string]$_.name -eq $Spec.name })
    if ($again.Count -eq 0) { throw "Could not register workload '$($Spec.name)'." }
    Write-Host ("      registered workload '{0}'" -f $Spec.name)
    return $again[0]
}

function Ensure-Instances([string]$WorkloadId, [string]$Name, [int]$Replicas) {
    $live = @('Pending', 'Starting', 'Running')
    $attempts = 0
    while ((Get-DeploymentCount $WorkloadId $live) -lt $Replicas -and $attempts -lt ($Replicas + 2)) {
        $attempts++
        $before = Get-DeploymentCount $WorkloadId $live
        try {
            [void](Invoke-Api 'POST' "$BaseUrl/api/workloads/$WorkloadId/deploy" @{})
        } catch {
            Write-Host ("      WARN deploy of '{0}' failed: {1}" -f $Name, $_.Exception.Message) -ForegroundColor Yellow
            return
        }
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        while ($sw.Elapsed.TotalSeconds -lt 15) {
            if ((Get-DeploymentCount $WorkloadId $live) -gt $before) { break }
            Start-Sleep -Milliseconds 500
        }
    }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt 15) {
        if ((Get-DeploymentCount $WorkloadId @('Running')) -ge $Replicas) { break }
        Start-Sleep -Milliseconds 500
    }
    $running = Get-DeploymentCount $WorkloadId @('Running')
    Write-Host ("      '{0}': {1}/{2} instance(s) Running" -f $Name, $running, $Replicas)
}

function Invoke-Experiment([string]$WorkloadId, [string]$Name, [string]$Strategy) {
    $body = @{
        name                = $Name
        workloadId          = $WorkloadId
        routingStrategy     = $Strategy
        targetRps           = 20
        concurrency         = 4
        durationSeconds     = 5
        rampUpSeconds       = 1
        requestPath         = '/work?cpuMs=12&memMb=2&delayMs=5'
        injectFaultAtSecond = $null
    }
    $started = Invoke-Api 'POST' "$BaseUrl/api/loadout/experiments" $body
    $experimentId = Find-Field $started 'id'
    if ($null -eq $experimentId) { $experimentId = Find-Field $started 'experimentId' }
    if ($null -eq $experimentId) { throw "Experiment '$Name' did not return an id." }

    $done = $null
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt 30) {
        $run = Invoke-Api 'GET' "$BaseUrl/api/loadout/experiments/$experimentId" $null
        if ([string](Find-Field $run 'status') -eq 'Completed') { $done = $run; break }
        Start-Sleep -Seconds 1
    }
    if ($null -eq $done) { throw "Experiment '$Name' did not complete within 30s." }

    Write-Host ("      {0}: achievedRps={1} p95LatencyMs={2} errorRatePercent={3}" -f $Name,
        (Find-Field $done 'achievedRps'), (Find-Field $done 'p95LatencyMs'), (Find-Field $done 'errorRatePercent'))
}

try {
    Write-Host '[1/5] Checking the running ORBIT stack ...'
    $reachable = $true
    $healthStatus = ''
    $nodes = @()
    try {
        $health = Invoke-Api 'GET' "$BaseUrl/api/health" $null
        $healthStatus = [string]$health.status
        $nodes = @(Invoke-Api 'GET' "$BaseUrl/api/nodes" $null)
    } catch {
        $reachable = $false
    }
    if (-not $reachable) { throw 'Start scripts/dev-up.ps1 first.' }
    if ($healthStatus -ne 'Healthy') { throw "Control plane is $healthStatus. Start scripts/dev-up.ps1 first." }
    $onlineNodes = @($nodes | Where-Object { [string]$_.status -eq 'Online' })
    if ($onlineNodes.Count -lt 3) { throw "Only $($onlineNodes.Count) of 3 workers are Online. Start scripts/dev-up.ps1 first." }
    Write-Host ("      healthy, {0} workers online" -f $onlineNodes.Count)

    Write-Host "[2/5] Profiling the Candidate Repository ($CandidateTarget) ..."
    $candidate = Invoke-Api 'POST' "$BaseUrl/api/profiler/analyze" @{ sourceType = 'local'; target = $CandidateTarget }
    $factors = @($candidate.optimizationFactors)
    Write-Host ("      project: {0}, requiresGpu: {1}" -f $candidate.projectName, $candidate.requiresGpu)
    if ($factors.Count -gt 0) {
        Write-Host ("      top factor: {0} ({1}%)" -f $factors[0].factor, $factors[0].impactPercent)
    }

    Write-Host '[3/5] Ensuring demo workloads are registered and deployed ...'
    $apiSpec = @{
        name                 = 'orbit-showcase-api'
        runtime              = 'process'
        artifact             = 'orbit-demo-workload'
        healthPath           = '/health'
        replicas             = 2
        minCpuCores          = 1
        minRamMb             = 256
        requiredCapabilities = @()
        exclusiveGpu         = $false
        preferLowLoad        = $true
        preferLowRtt         = $true
        schedulingStrategy   = 'ResourceAware'
    }
    $gpuSpec = @{
        name                 = 'showcase-gpu-render'
        runtime              = 'process'
        artifact             = 'orbit-demo-workload'
        healthPath           = '/health'
        replicas             = 1
        minCpuCores          = 1
        minRamMb             = 512
        requiredCapabilities = @('gpu.cuda')
        exclusiveGpu         = $true
        preferLowLoad        = $true
        preferLowRtt         = $true
        schedulingStrategy   = 'Predictive'
    }
    $apiWorkload = Ensure-Workload $apiSpec
    $apiWorkloadId = [string](Find-Field $apiWorkload 'id')
    Ensure-Instances $apiWorkloadId 'orbit-showcase-api' 2

    $gpuWorkload = Ensure-Workload $gpuSpec
    $gpuWorkloadId = [string](Find-Field $gpuWorkload 'id')
    Ensure-Instances $gpuWorkloadId 'showcase-gpu-render' 1

    Write-Host '[4/5] Running two 5-second LOADOUT A/B experiments ...'
    Invoke-Experiment $apiWorkloadId 'Demo A - RoundRobin' 'RoundRobin'
    Invoke-Experiment $apiWorkloadId 'Demo B - InfrastructureAware' 'InfrastructureAware'

    Write-Host '[5/5] Checking MLOps and retraining on real LOADOUT samples ...'
    $mlStatus = Invoke-Api 'GET' "$BaseUrl/api/mlops/status" $null
    if ($mlStatus.online -eq $true) {
        $retrain = Invoke-Api 'POST' "$BaseUrl/api/mlops/retrain" @{}
        Write-Host ("      championModel: {0}, dataSource: {1}, sampleCount: {2}" -f
            (Find-Field $retrain 'championModel'), (Find-Field $retrain 'dataSource'), (Find-Field $retrain 'sampleCount'))
    } else {
        Write-Host '      MLOps service offline - analytical fallback active'
    }

    Write-Host ''
    Write-Host 'ORBIT demo stack seeded. Open http://localhost:5173'
    exit 0
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
