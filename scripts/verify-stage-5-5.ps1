$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$BaseUrl = 'http://localhost:5080'
$ExpectedStage = 'v0.5.5-profiler'
$LogDir = Join-Path $env:TEMP 'orbit-verify-stage55-logs'

$BackendSln = Join-Path $RepoRoot 'src\backend\Orbit.sln'
$WorkloadProj = Join-Path $RepoRoot 'workloads\orbit-demo-workload\Orbit.DemoWorkload.csproj'
$FrontendDir = Join-Path $RepoRoot 'src\frontend'
$ControlPlaneProj = Join-Path $RepoRoot 'src\backend\Orbit.ControlPlane\Orbit.ControlPlane.csproj'
$ControlPlaneDir = Join-Path $RepoRoot 'src\backend\Orbit.ControlPlane'
$WorkerProj = Join-Path $RepoRoot 'src\backend\Orbit.WorkerAgent\Orbit.WorkerAgent.csproj'
$WorkerIds = @('worker-a-general', 'worker-b-gpu', 'worker-c-highmem')

$script:TrackedPids = New-Object System.Collections.ArrayList
$script:Results = New-Object System.Collections.ArrayList
$script:ServicesUp = $false
$script:RunStartUtc = [DateTimeOffset]::UtcNow

function Get-LogTail {
    param([string]$LogName, [int]$Lines = 15)
    $logPaths = @((Join-Path $LogDir ($LogName + '.out.log')), (Join-Path $LogDir ($LogName + '.err.log')))
    $collected = @()
    foreach ($logPath in $logPaths) {
        if (Test-Path -Path $logPath) {
            $collected += @(Get-Content -Path $logPath -Tail $Lines)
        }
    }
    return ($collected -join [Environment]::NewLine)
}

function Invoke-Logged {
    param([string]$File, [string]$Arguments, [string]$WorkDir, [string]$LogName)
    $outLog = Join-Path $LogDir ($LogName + '.out.log')
    $errLog = Join-Path $LogDir ($LogName + '.err.log')
    $proc = Start-Process -FilePath $File -ArgumentList $Arguments -WorkingDirectory $WorkDir -RedirectStandardOutput $outLog -RedirectStandardError $errLog -NoNewWindow -PassThru
    $proc.WaitForExit()
    return [int]$proc.ExitCode
}

function Start-Tracked {
    param([string]$Name, [string]$ProjectPath, [string]$WorkDir = $RepoRoot, [string]$ExtraArgs = '')
    $outLog = Join-Path $LogDir ($Name + '.out.log')
    $errLog = Join-Path $LogDir ($Name + '.err.log')
    $runArgs = 'run --project "' + $ProjectPath + '" --no-build --no-launch-profile'
    if ($ExtraArgs.Length -gt 0) {
        $runArgs = $runArgs + ' -- ' + $ExtraArgs
    }
    $proc = Start-Process -FilePath 'dotnet' -ArgumentList $runArgs -WorkingDirectory $WorkDir -RedirectStandardOutput $outLog -RedirectStandardError $errLog -WindowStyle Hidden -PassThru
    [void]$script:TrackedPids.Add($proc.Id)
    return $proc
}

function Stop-Everything {
    foreach ($procId in @($script:TrackedPids)) {
        try {
            Start-Process -FilePath 'taskkill.exe' -ArgumentList ('/PID ' + $procId + ' /T /F') -NoNewWindow -Wait | Out-Null
        } catch {
            Write-Host ('cleanup: could not kill PID ' + $procId)
        }
    }
    $strays = @(Get-Process -Name 'Orbit.DemoWorkload' -ErrorAction SilentlyContinue)
    foreach ($stray in $strays) {
        try {
            Start-Process -FilePath 'taskkill.exe' -ArgumentList ('/PID ' + $stray.Id + ' /T /F') -NoNewWindow -Wait | Out-Null
        } catch {
            Write-Host ('cleanup: could not kill stray PID ' + $stray.Id)
        }
    }
}

function Wait-Until {
    param([scriptblock]$Condition, [int]$TimeoutSec, [int]$IntervalMs = 1000)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        $satisfied = $false
        try {
            $satisfied = [bool](& $Condition)
        } catch {
            $satisfied = $false
        }
        if ($satisfied) { return $true }
        Start-Sleep -Milliseconds $IntervalMs
    }
    return $false
}

function Invoke-Api {
    param([string]$Method, [string]$Path, $Body = $null)
    $uri = $BaseUrl + $Path
    if ($null -ne $Body) {
        $json = ConvertTo-Json -InputObject $Body -Depth 10
        $res = Invoke-RestMethod -Method $Method -Uri $uri -ContentType 'application/json' -Body $json -TimeoutSec 30
    } else {
        $res = Invoke-RestMethod -Method $Method -Uri $uri -TimeoutSec 30
    }
    if ($res -is [array]) {
        foreach ($item in $res) { $item }
        return
    }
    return $res
}

function Get-CountSafe {
    param([string]$Path)
    try {
        return @(Invoke-Api -Method 'GET' -Path $Path).Count
    } catch {
        return -1
    }
}

function Get-Tier200 {
    param($Tiers)
    foreach ($tier in @($Tiers)) {
        foreach ($prop in $tier.PSObject.Properties) {
            if ($prop.Name -match 'p9|ms$|latency|count|percent|util') { continue }
            $isNumber = ($prop.Value -is [int]) -or ($prop.Value -is [long]) -or ($prop.Value -is [double]) -or ($prop.Value -is [decimal])
            if ($isNumber -and ([double]$prop.Value -eq 200)) { return $tier }
        }
    }
    return $null
}

function Get-TierP95 {
    param($Tier)
    foreach ($prop in $Tier.PSObject.Properties) {
        if ($prop.Name -match '^predictedP95') { return [double]$prop.Value }
    }
    throw 'Tier has no predictedP95Ms property.'
}

function Invoke-Check {
    param([int]$Number, [string]$Name, [scriptblock]$Body, [switch]$NeedsServices)
    $passed = $false
    $detail = ''
    try {
        if ($NeedsServices -and (-not $script:ServicesUp)) {
            throw 'Control Plane is not running; see check 4.'
        }
        $emitted = @(& $Body)
        $passed = $true
        if ($emitted.Count -gt 0) { $detail = [string]$emitted[$emitted.Count - 1] }
    } catch {
        $passed = $false
        $detail = $_.Exception.Message
    }
    $label = 'Check ' + $Number + ': ' + $Name
    if ($passed) {
        Write-Host ('[PASS] ' + $label) -ForegroundColor Green
    } else {
        Write-Host ('[FAIL] ' + $label) -ForegroundColor Red
    }
    if ($detail.Length -gt 0) {
        foreach ($detailLine in ($detail -split "`r?`n")) {
            Write-Host ('       ' + $detailLine)
        }
    }
    [void]$script:Results.Add([pscustomobject]@{ Number = $Number; Name = $Name; Ok = $passed })
}

function Initialize-Fnm {
    $fnmCmd = Get-Command -Name 'fnm' -ErrorAction SilentlyContinue
    if ($null -ne $fnmCmd) {
        try {
            fnm env --use-on-cd | Out-String | Invoke-Expression
        } catch {
            Write-Host 'fnm init failed; continuing with current PATH'
        }
    }
}

New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
Get-ChildItem -Path $LogDir -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host ('Stage 5.5 verification. Logs: ' + $LogDir)

try {
    Invoke-Check -Number 1 -Name 'Backend + Orbit.DemoWorkload build' -Body {
        $backendCode = Invoke-Logged -File 'dotnet' -Arguments ('build "' + $BackendSln + '" --disable-build-servers --nologo -v minimal') -WorkDir $RepoRoot -LogName 'backend-build'
        if ($backendCode -ne 0) {
            throw ('Backend build failed (exit ' + $backendCode + ')' + [Environment]::NewLine + (Get-LogTail -LogName 'backend-build'))
        }
        $workloadCode = Invoke-Logged -File 'dotnet' -Arguments ('build "' + $WorkloadProj + '" --disable-build-servers --nologo -v minimal') -WorkDir $RepoRoot -LogName 'workload-build'
        if ($workloadCode -ne 0) {
            throw ('Orbit.DemoWorkload build failed (exit ' + $workloadCode + ')' + [Environment]::NewLine + (Get-LogTail -LogName 'workload-build'))
        }
        'Orbit.sln and Orbit.DemoWorkload built'
    }

    Invoke-Check -Number 2 -Name 'Backend unit tests' -Body {
        $testCode = Invoke-Logged -File 'dotnet' -Arguments ('test "' + $BackendSln + '" --no-build --nologo') -WorkDir $RepoRoot -LogName 'backend-test'
        if ($testCode -ne 0) {
            throw ('Unit tests failed (exit ' + $testCode + ')' + [Environment]::NewLine + (Get-LogTail -LogName 'backend-test' -Lines 25))
        }
        'All unit tests passed'
    }

    Invoke-Check -Number 3 -Name 'Frontend build + lazy DigitalTwinPage chunk' -Body {
        Initialize-Fnm
        $npmCode = Invoke-Logged -File 'cmd.exe' -Arguments '/c npm run build' -WorkDir $FrontendDir -LogName 'frontend-build'
        if ($npmCode -ne 0) {
            throw ('Frontend build failed (exit ' + $npmCode + ')' + [Environment]::NewLine + (Get-LogTail -LogName 'frontend-build'))
        }
        $assetsDir = Join-Path $FrontendDir 'dist\assets'
        $chunks = @(Get-ChildItem -Path $assetsDir -Filter 'DigitalTwinPage-*.js' -ErrorAction SilentlyContinue)
        if ($chunks.Count -lt 1) {
            throw ('No DigitalTwinPage-*.js chunk found in ' + $assetsDir)
        }
        'Lazy chunk: ' + $chunks[0].Name
    }

    Invoke-Check -Number 4 -Name 'Control Plane + 3 workers, health, stage and capabilities' -Body {
        $script:RunStartUtc = [DateTimeOffset]::UtcNow
        $env:ASPNETCORE_ENVIRONMENT = 'Development'
        $env:ASPNETCORE_URLS = $BaseUrl
        [void](Start-Tracked -Name 'control-plane' -ProjectPath $ControlPlaneProj -WorkDir $ControlPlaneDir)
        Remove-Item -Path 'Env:ASPNETCORE_URLS' -ErrorAction SilentlyContinue

        $healthy = Wait-Until -TimeoutSec 90 -Condition {
            $health = Invoke-Api -Method 'GET' -Path '/api/health'
            "$($health.status)" -eq 'Healthy'
        }
        if (-not $healthy) {
            throw ('Control Plane did not become healthy within 90s' + [Environment]::NewLine + (Get-LogTail -LogName 'control-plane'))
        }

        foreach ($workerId in $WorkerIds) {
            $profileArg = '--profile deploy/worker-profiles/' + $workerId + '.json'
            [void](Start-Tracked -Name $workerId -ProjectPath $WorkerProj -WorkDir $RepoRoot -ExtraArgs $profileArg)
        }

        $caps = Invoke-Api -Method 'GET' -Path '/api/system/capabilities'
        if ("$($caps.stage)" -ne $ExpectedStage) {
            throw ('Expected stage ' + $ExpectedStage + ' but got ' + $caps.stage)
        }
        $flags = $null
        foreach ($capProp in $caps.PSObject.Properties) {
            if (($capProp.Name -ne 'stage') -and ($capProp.Value -is [System.Management.Automation.PSCustomObject])) {
                $flags = $capProp.Value
            }
        }
        if ($null -eq $flags) { throw 'Capabilities payload has no flag map.' }
        foreach ($flagName in @('infrastructure', 'workloads', 'routing', 'loadout', 'digitalTwin')) {
            $flagProp = $flags.PSObject.Properties[$flagName]
            if (($null -eq $flagProp) -or ($flagProp.Value -ne $true)) {
                throw ('Capability flag ' + $flagName + ' is not true')
            }
        }
        $script:ServicesUp = $true
        'stage=' + $caps.stage + ', all 5 flags true'
    }

    Invoke-Check -Number 5 -Name 'Virtual telemetry isolation (per-node CPU values differ)' -NeedsServices -Body {
        $online = Wait-Until -TimeoutSec 90 -Condition {
            $nodeList = @(Invoke-Api -Method 'GET' -Path '/api/nodes')
            $ready = @($nodeList | Where-Object {
                $seenFresh = ($null -ne $_.lastSeenUtc) -and ([DateTimeOffset]::Parse([string]$_.lastSeenUtc) -ge $script:RunStartUtc)
                ($WorkerIds -contains $_.nodeId) -and ("$($_.status)" -eq 'Online') -and ($null -ne $_.lastRttMs) -and ($null -ne $_.latestCpuPercent) -and $seenFresh
            })
            $ready.Count -eq 3
        }
        if (-not $online) {
            $snapshot = @(Invoke-Api -Method 'GET' -Path '/api/nodes') | ForEach-Object { $_.nodeId + ' status=' + $_.status + ' rtt=' + $_.lastRttMs + ' cpu=' + $_.latestCpuPercent }
            throw ('Workers not all Online with telemetry within 90s' + [Environment]::NewLine + ($snapshot -join [Environment]::NewLine))
        }
        $distinct = Wait-Until -TimeoutSec 30 -Condition {
            $nodeList = @(Invoke-Api -Method 'GET' -Path '/api/nodes')
            $cpuValues = @($nodeList | Where-Object { $WorkerIds -contains $_.nodeId } | ForEach-Object { [double]$_.latestCpuPercent })
            @($cpuValues | Select-Object -Unique).Count -ge 2
        }
        $finalList = @(Invoke-Api -Method 'GET' -Path '/api/nodes')
        $report = @($finalList | Where-Object { $WorkerIds -contains $_.nodeId } | ForEach-Object { $_.nodeId + '=' + $_.latestCpuPercent }) -join ', '
        if (-not $distinct) {
            throw ('latestCpuPercent identical across all workers: ' + $report)
        }
        'cpu: ' + $report
    }

    Invoke-Check -Number 6 -Name 'Live capabilities update on worker-a-general' -NeedsServices -Body {
        $targetId = 'worker-a-general'
        $allNodes = @(Invoke-Api -Method 'GET' -Path '/api/nodes')
        $targetNodes = @($allNodes | Where-Object { $_.nodeId -eq $targetId })
        if ($targetNodes.Count -ne 1) { throw ($targetId + ' not found in /api/nodes') }

        $originalCaps = New-Object System.Collections.ArrayList
        if ($null -ne $targetNodes[0].capabilities) {
            foreach ($existing in @($targetNodes[0].capabilities)) {
                [void]$originalCaps.Add(@{ key = [string]$existing.key; value = [string]$existing.value; isSimulated = [bool]$existing.isSimulated })
            }
        }
        $updatedCaps = New-Object System.Collections.ArrayList
        foreach ($kept in $originalCaps) { [void]$updatedCaps.Add($kept) }
        [void]$updatedCaps.Add(@{ key = 'verify.tag'; value = 'ok'; isSimulated = $true })

        $eventsBefore = @(Invoke-Api -Method 'GET' -Path '/api/nodes/events?limit=200' | Where-Object { ("$($_.eventType)" -eq 'CapabilitiesUpdated') -and ("$($_.message)" -like '*verify.tag*') })
        $beforeCount = $eventsBefore.Count

        try {
            [void](Invoke-Api -Method 'PUT' -Path ('/api/nodes/' + $targetId + '/capabilities') -Body @{ capabilities = @($updatedCaps) })

            $afterNodes = @(Invoke-Api -Method 'GET' -Path '/api/nodes')
            $afterTarget = @($afterNodes | Where-Object { $_.nodeId -eq $targetId })
            $tagged = @(@($afterTarget[0].capabilities) | Where-Object { ($_.key -eq 'verify.tag') -and ("$($_.value)" -eq 'ok') })
            if ($tagged.Count -lt 1) { throw '/api/nodes does not reflect verify.tag after the PUT' }

            $eventsAfter = @(Invoke-Api -Method 'GET' -Path '/api/nodes/events?limit=200' | Where-Object { ("$($_.eventType)" -eq 'CapabilitiesUpdated') -and ("$($_.message)" -like '*verify.tag*') })
            if ($eventsAfter.Count -le $beforeCount) { throw '/api/nodes/events has no new CapabilitiesUpdated event' }
        } finally {
            [void](Invoke-Api -Method 'PUT' -Path ('/api/nodes/' + $targetId + '/capabilities') -Body @{ capabilities = @($originalCaps) })
        }

        $restoredNodes = @(Invoke-Api -Method 'GET' -Path '/api/nodes')
        $restoredTarget = @($restoredNodes | Where-Object { $_.nodeId -eq $targetId })
        $leftover = @(@($restoredTarget[0].capabilities) | Where-Object { $_.key -eq 'verify.tag' })
        if ($leftover.Count -gt 0) { throw 'verify.tag still present after restoring original capabilities' }
        'verify.tag applied, event logged, original capabilities restored'
    }

    Invoke-Check -Number 7 -Name 'Automatic profiler + escalation before/after' -NeedsServices -Body {
        $presetResponse = Invoke-Api -Method 'GET' -Path '/api/profiler/presets'
        $presetList = @($presetResponse)
        if (($presetList.Count -eq 1) -and ($null -ne $presetList[0].PSObject.Properties['presets'])) {
            $presetList = @($presetList[0].presets)
        }
        if ($presetList.Count -lt 4) { throw ('Expected >= 4 presets, got ' + $presetList.Count) }
        $presetJson = ConvertTo-Json -InputObject $presetList -Depth 6
        if ($presetJson -notmatch '3d-web-showcase') { throw 'Preset 3d-web-showcase not found' }

        $prof = Invoke-Api -Method 'POST' -Path '/api/profiler/analyze' -Body @{ sourceType = 'preset'; target = '3d-web-showcase' }
        if ($prof.requiresGpu -ne $true) { throw 'analyze: requiresGpu is not true' }
        $factors = @($prof.optimizationFactors)
        if ($factors.Count -lt 1) { throw 'analyze: optimizationFactors is empty' }
        if ($factors[0].category -ne 'gpu_graphics') { throw ('analyze: first factor category is ' + $factors[0].category) }
        if ($null -eq $prof.suggestedWorkload) { throw 'analyze: suggestedWorkload is missing' }

        $baseline = Invoke-Api -Method 'POST' -Path '/api/profiler/escalate' -Body @{ profile = $prof; optimizationSimulation = 'none' }
        $optimized = Invoke-Api -Method 'POST' -Path '/api/profiler/escalate' -Body @{ profile = $prof; optimizationSimulation = 'compress-3d' }

        if ([int]$baseline.eligibleNodeCount -lt 1) { throw 'escalate: baseline eligibleNodeCount < 1' }
        if (@($baseline.tiers).Count -lt 4) { throw ('escalate: expected >= 4 tiers, got ' + @($baseline.tiers).Count) }

        $baselineTier = Get-Tier200 -Tiers $baseline.tiers
        $optimizedTier = Get-Tier200 -Tiers $optimized.tiers
        if (($null -eq $baselineTier) -or ($null -eq $optimizedTier)) { throw 'escalate: 200 RPS tier not found' }
        $baselineP95 = Get-TierP95 -Tier $baselineTier
        $optimizedP95 = Get-TierP95 -Tier $optimizedTier
        if (-not ($optimizedP95 -lt $baselineP95)) {
            throw ('compress-3d P95 ' + $optimizedP95 + ' ms is not lower than baseline ' + $baselineP95 + ' ms')
        }
        '200 RPS P95: baseline ' + $baselineP95 + ' ms -> compress-3d ' + $optimizedP95 + ' ms'
    }

    Invoke-Check -Number 8 -Name 'Dry-run preview-placement selects worker-b-gpu without persisting' -NeedsServices -Body {
        $workloadsBefore = Get-CountSafe -Path '/api/workloads'
        $deploymentsBefore = Get-CountSafe -Path '/api/deployments'

        $placement = Invoke-Api -Method 'POST' -Path '/api/workloads/preview-placement' -Body @{
            name = 'verify-s55-gpu'
            minCpuCores = 1
            minRamMb = 512
            requiredCapabilities = @('gpu.cuda')
            exclusiveGpu = $true
        }
        if ($placement.succeeded -ne $true) { throw 'preview-placement: succeeded is not true' }

        $selectedText = ''
        foreach ($placementProp in $placement.PSObject.Properties) {
            if ($placementProp.Name -match '^(selectedNodeId|selectedNode|chosenNodeId|chosenNode|nodeId)$') {
                $selectedText = ConvertTo-Json -InputObject $placementProp.Value -Depth 4 -Compress
                break
            }
        }
        if ($selectedText.Length -eq 0) {
            $selectedText = ConvertTo-Json -InputObject $placement -Depth 6 -Compress
        }
        if ($selectedText -notmatch 'worker-b-gpu') { throw ('preview-placement did not select worker-b-gpu: ' + $selectedText) }

        $workloadsAfter = Get-CountSafe -Path '/api/workloads'
        $deploymentsAfter = Get-CountSafe -Path '/api/deployments'
        if ($workloadsAfter -ne $workloadsBefore) {
            throw ('Workload count changed: ' + $workloadsBefore + ' -> ' + $workloadsAfter)
        }
        if ($deploymentsAfter -ne $deploymentsBefore) {
            throw ('Deployment count changed: ' + $deploymentsBefore + ' -> ' + $deploymentsAfter)
        }
        'selected worker-b-gpu; workloads=' + $workloadsAfter + ', deployments=' + $deploymentsAfter + ' unchanged'
    }
} finally {
    Stop-Everything
}

$failed = @($script:Results | Where-Object { -not $_.Ok })
$total = $script:Results.Count
Write-Host ''
if ($failed.Count -eq 0) {
    Write-Host ('Stage 5.5 verification: ' + $total + '/' + $total + ' checks passed') -ForegroundColor Green
    exit 0
}
Write-Host ('Stage 5.5 verification: ' + $failed.Count + ' of ' + $total + ' checks failed') -ForegroundColor Red
exit 1
