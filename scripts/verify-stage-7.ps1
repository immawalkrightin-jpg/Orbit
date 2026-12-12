$ErrorActionPreference = 'Stop'

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$LogDir = Join-Path $env:TEMP 'orbit-verify-stage7-logs'
$ApiUrl = 'http://localhost:5080'
$MlopsUrl = 'http://127.0.0.1:8100'
$MlDir = Join-Path $RepoRoot 'src\ml'
$MlPython = Join-Path $MlDir '.venv\Scripts\python.exe'
$BackendSln = Join-Path $RepoRoot 'src\backend\Orbit.sln'
$WorkloadProj = Join-Path $RepoRoot 'workloads\orbit-demo-workload\Orbit.DemoWorkload.csproj'
$ControlPlaneProj = Join-Path $RepoRoot 'src\backend\Orbit.ControlPlane\Orbit.ControlPlane.csproj'
$ControlPlaneDir = Join-Path $RepoRoot 'src\backend\Orbit.ControlPlane'
$WorkerProj = Join-Path $RepoRoot 'src\backend\Orbit.WorkerAgent\Orbit.WorkerAgent.csproj'
$FrontendDir = Join-Path $RepoRoot 'src\frontend'
$ModelsDir = Join-Path $FrontendDir 'public\models'
$HeroGlb = Join-Path $RepoRoot 'samples\orbit-showcase-app\public\models\showroom_hero.glb'
$WorkerProfileIds = @('worker-a-general', 'worker-b-gpu', 'worker-c-highmem')
$CandidateTarget = 'samples/orbit-showcase-app'
$AuthToken = 'verify-s7-token'

$script:TrackedPids = New-Object System.Collections.ArrayList
$script:Results = New-Object System.Collections.ArrayList
$script:MlopsProc = $null
$script:CpProc = $null
$script:WorkerProcs = New-Object System.Collections.ArrayList
$script:RunStartUtc = $null
$script:Candidate = $null
$script:ServicesUp = $false

function ConvertTo-ArgString([string[]]$Arguments) {
    $parts = New-Object System.Collections.ArrayList
    foreach ($a in $Arguments) {
        if ($a -match '\s') {
            [void]$parts.Add('"' + $a + '"')
        } else {
            [void]$parts.Add($a)
        }
    }
    return ($parts.ToArray() -join ' ')
}

function Invoke-Logged([string]$Name, [string]$FilePath, [string[]]$Arguments, [string]$WorkDir) {
    $params = @{
        FilePath               = $FilePath
        WorkingDirectory       = $WorkDir
        NoNewWindow            = $true
        PassThru               = $true
        RedirectStandardOutput = (Join-Path $LogDir "$Name.out.log")
        RedirectStandardError  = (Join-Path $LogDir "$Name.err.log")
    }
    if ($Arguments -and $Arguments.Count -gt 0) { $params.ArgumentList = (ConvertTo-ArgString $Arguments) }
    $proc = Start-Process @params
    $null = $proc.Handle
    $proc.WaitForExit()
    return [int]$proc.ExitCode
}

function Start-Tracked([string]$Name, [string]$FilePath, [string[]]$Arguments, [string]$WorkDir) {
    $params = @{
        FilePath               = $FilePath
        WorkingDirectory       = $WorkDir
        PassThru               = $true
        WindowStyle            = 'Hidden'
        RedirectStandardOutput = (Join-Path $LogDir "$Name.out.log")
        RedirectStandardError  = (Join-Path $LogDir "$Name.err.log")
    }
    if ($Arguments -and $Arguments.Count -gt 0) { $params.ArgumentList = (ConvertTo-ArgString $Arguments) }
    $proc = Start-Process @params
    [void]$script:TrackedPids.Add($proc.Id)
    return $proc
}

function Stop-Pid([int]$ProcId) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & taskkill.exe /PID $ProcId /T /F *> $null
    } catch {
    } finally {
        $ErrorActionPreference = $prev
    }
}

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

function Wait-Healthy([string]$Url, [int]$TimeoutSec, $Process) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        try {
            $h = Invoke-RestMethod -Uri $Url -TimeoutSec 3
            if ([string]$h.status -eq 'Healthy') { return }
        } catch {
        }
        if ($null -ne $Process -and $Process.HasExited) {
            throw "Process exited (code $($Process.ExitCode)) before $Url became healthy. Logs: $LogDir"
        }
        Start-Sleep -Milliseconds 700
    }
    throw "Timed out after ${TimeoutSec}s waiting for $Url. Logs: $LogDir"
}

function Test-Port([string]$Url) {
    try {
        $null = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 2
        return $true
    } catch {
        if ($null -ne $_.Exception.Response) { return $true }
        return $false
    }
}

function Read-LogText([string]$Path) {
    if (-not (Test-Path $Path)) { return '' }
    try {
        $stream = [System.IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
        try {
            $reader = New-Object System.IO.StreamReader($stream)
            return $reader.ReadToEnd()
        } finally {
            $stream.Dispose()
        }
    } catch {
        return ''
    }
}

function Test-GlbHeader([string]$Path) {
    if (-not (Test-Path $Path)) { return 'missing' }
    $stream = [System.IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
    try {
        $buffer = New-Object byte[] 4
        $read = $stream.Read($buffer, 0, 4)
        if ($read -lt 4) { return 'too short' }
        $magic = [System.Text.Encoding]::ASCII.GetString($buffer)
        if ($magic -ne 'glTF') { return "bad header '$magic'" }
        return ''
    } finally {
        $stream.Dispose()
    }
}

function Assert-True($Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Assert-ServicesUp {
    if (-not $script:ServicesUp) { throw 'Services were not started successfully in check 5.' }
}

function Get-SelectedEval($Placement) {
    $selectedId = $null
    foreach ($field in @('selectedNodeId', 'nodeId', 'selectedNode', 'chosenNodeId')) {
        $value = $Placement.$field
        if ($null -ne $value -and [string]$value -ne '') {
            if ($value -is [string]) {
                $selectedId = $value
            } elseif ($null -ne $value.nodeId) {
                $selectedId = [string]$value.nodeId
            } elseif ($null -ne $value.id) {
                $selectedId = [string]$value.id
            }
            if ($null -ne $selectedId) { break }
        }
    }
    $evals = @($Placement.evaluations)
    $hit = $null
    if ($null -ne $selectedId) {
        $hit = @($evals | Where-Object { [string]$_.nodeId -eq $selectedId }) | Select-Object -First 1
    }
    if ($null -eq $hit) {
        $hit = @($evals | Where-Object { $_.selected -eq $true -or $_.isSelected -eq $true }) | Select-Object -First 1
    }
    if ($null -eq $hit) { throw 'Could not find the selected node in the placement evaluations.' }
    return $hit
}

function Get-FreshOnline([string]$NodeFilter, $SinceUtc) {
    $nodes = @(Invoke-Api 'GET' "$ApiUrl/api/nodes" $null)
    return @($nodes | Where-Object {
        [string]$_.status -eq 'Online' -and
        [string]$_.nodeId -like $NodeFilter -and
        $null -ne $_.lastRttMs -and
        $null -ne $_.latestCpuPercent -and
        -not [string]::IsNullOrEmpty([string]$_.lastSeenUtc) -and
        [DateTimeOffset]::Parse([string]$_.lastSeenUtc) -ge $SinceUtc
    })
}

function Invoke-Check([int]$Number, [string]$Title, [scriptblock]$Body) {
    $ok = $false
    $detail = ''
    try {
        [void](& $Body)
        $ok = $true
    } catch {
        $detail = $_.Exception.Message
    }
    [void]$script:Results.Add([pscustomobject]@{ Number = $Number; Title = $Title; Ok = $ok })
    if ($ok) {
        Write-Host ("[PASS] {0}. {1}" -f $Number, $Title) -ForegroundColor Green
    } else {
        Write-Host ("[FAIL] {0}. {1} - {2}" -f $Number, $Title, $detail) -ForegroundColor Red
    }
}

$exitCode = 0
try {
    Set-Location $RepoRoot
    if (-not (Test-Path $LogDir)) { New-Item -ItemType Directory -Path $LogDir | Out-Null }
    Get-ChildItem -Path $LogDir -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

    Write-Host 'ORBIT Stage 7 verification (v1.0-polish)'
    Write-Host "Logs: $LogDir"
    Write-Host ''

    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source

    Invoke-Check 1 'Backend and demo workload build' {
        $code = Invoke-Logged 'build-backend' $dotnet @('build', $BackendSln, '--nologo', '--verbosity', 'minimal', '--disable-build-servers') $RepoRoot
        Assert-True ($code -eq 0) "Backend build failed with exit code $code."
        $code = Invoke-Logged 'build-workload' $dotnet @('build', $WorkloadProj, '--nologo', '--verbosity', 'minimal', '--disable-build-servers') $RepoRoot
        Assert-True ($code -eq 0) "Demo workload build failed with exit code $code."
    }

    Invoke-Check 2 'Backend unit tests' {
        $code = Invoke-Logged 'test-backend' $dotnet @('test', $BackendSln, '--no-build', '--nologo') $RepoRoot
        Assert-True ($code -eq 0) "Backend tests failed with exit code $code."
    }

    Invoke-Check 3 'GLB assets and Python ML tests' {
        $targets = @(
            (Join-Path $ModelsDir 'control-hub.glb'),
            (Join-Path $ModelsDir 'server-general.glb'),
            (Join-Path $ModelsDir 'server-gpu.glb'),
            (Join-Path $ModelsDir 'server-highmem.glb'),
            (Join-Path $ModelsDir 'workload-pod.glb'),
            $HeroGlb
        )
        foreach ($target in $targets) {
            $problem = Test-GlbHeader $target
            Assert-True ($problem -eq '') "$target : $problem (run python tools\generate_server_glbs.py)."
        }
        Assert-True (Test-Path $MlPython) "Python venv not found at $MlPython."
        $code = Invoke-Logged 'test-ml' $MlPython @('-m', 'unittest', 'test_ml.py', '-v') $MlDir
        Assert-True ($code -eq 0) "Python unit tests failed with exit code $code."
    }

    Invoke-Check 4 'Frontend build' {
        if (Get-Command fnm -ErrorAction SilentlyContinue) {
            fnm env --use-on-cd | Out-String | Invoke-Expression
        }
        $npm = Get-Command npm.cmd -ErrorAction SilentlyContinue
        Assert-True ($null -ne $npm) 'npm was not found on PATH (install Node.js or fnm).'
        $code = Invoke-Logged 'build-frontend' $npm.Source @('run', 'build') $FrontendDir
        Assert-True ($code -eq 0) "npm run build failed with exit code $code."
        $twin = @(Get-ChildItem -Path (Join-Path $FrontendDir 'dist\assets') -Filter 'DigitalTwinPage-*.js' -ErrorAction SilentlyContinue)
        Assert-True ($twin.Count -ge 1) 'dist\assets\DigitalTwinPage-*.js was not found.'
    }

    Invoke-Check 5 'Start stack and verify capabilities' {
        Assert-True (-not (Test-Port "$ApiUrl/api/health")) "Something is already serving $ApiUrl. Stop the existing ORBIT instance first."
        Assert-True (-not (Test-Port "$MlopsUrl/health")) "Something is already serving $MlopsUrl. Stop the existing MLOps service first."
        Assert-True (Test-Path $MlPython) "Python venv not found at $MlPython."

        $script:RunStartUtc = [DateTimeOffset]::UtcNow

        $prevUrls = $env:ASPNETCORE_URLS
        $prevEnv = $env:ASPNETCORE_ENVIRONMENT
        $env:ASPNETCORE_URLS = $ApiUrl
        $env:ASPNETCORE_ENVIRONMENT = 'Development'
        try {
            $script:CpProc = Start-Tracked 'control-plane' $dotnet @('run', '--project', $ControlPlaneProj, '--no-build', '--no-launch-profile') $ControlPlaneDir
        } finally {
            $env:ASPNETCORE_URLS = $prevUrls
            $env:ASPNETCORE_ENVIRONMENT = $prevEnv
        }

        foreach ($workerId in $WorkerProfileIds) {
            $workerProc = Start-Tracked $workerId $dotnet @('run', '--project', $WorkerProj, '--no-build', '--no-launch-profile', '--', '--profile', "deploy/worker-profiles/$workerId.json") $RepoRoot
            [void]$script:WorkerProcs.Add($workerProc)
        }

        $script:MlopsProc = Start-Tracked 'mlops' $MlPython @('-m', 'uvicorn', 'app:app', '--host', '127.0.0.1', '--port', '8100') $MlDir

        Wait-Healthy "$ApiUrl/api/health" 90 $script:CpProc
        Wait-Healthy "$MlopsUrl/health" 60 $script:MlopsProc

        $caps = Invoke-Api 'GET' "$ApiUrl/api/system/capabilities" $null
        Assert-True ([string]$caps.stage -eq 'v1.0-polish') "Stage is '$($caps.stage)', expected 'v1.0-polish'."
        $flags = $caps
        foreach ($prop in $caps.PSObject.Properties) {
            if ($null -ne $prop.Value -and $prop.Value -is [System.Management.Automation.PSCustomObject] -and $null -ne $prop.Value.PSObject.Properties['infrastructure']) {
                $flags = $prop.Value
            }
        }
        foreach ($flag in @('infrastructure', 'workloads', 'routing', 'loadout', 'digitalTwin', 'mlops')) {
            Assert-True ($flags.$flag -eq $true) "Capability '$flag' is not true."
        }

        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $fresh = @()
        while ($sw.Elapsed.TotalSeconds -lt 120) {
            $fresh = @(Get-FreshOnline '*' $script:RunStartUtc)
            if ($fresh.Count -ge 3) { break }
            Start-Sleep -Seconds 2
        }
        Assert-True ($fresh.Count -ge 3) "Only $($fresh.Count) of 3 workers are Online with fresh telemetry."

        $signatures = @($fresh | ForEach-Object { "$($_.totalCpuCores)/$($_.totalRamMb)/$($_.latestCpuPercent)" } | Select-Object -Unique)
        Assert-True ($signatures.Count -ge 2) 'Workers do not report distinct virtual CPU values.'
        $script:ServicesUp = $true
    }

    Invoke-Check 6 'Local Candidate Repo profiling' {
        Assert-ServicesUp
        $script:Candidate = Invoke-Api 'POST' "$ApiUrl/api/profiler/analyze" @{ sourceType = 'local'; target = $CandidateTarget }
        Assert-True ($null -ne $script:Candidate) 'Profiler analyze returned nothing.'
        Assert-True ($script:Candidate.requiresGpu -eq $true) 'Candidate profile does not require a GPU.'
        $factors = @($script:Candidate.optimizationFactors)
        Assert-True ($factors.Count -ge 1) 'Candidate profile has no optimization factors.'
        Assert-True ([string]$factors[0].category -eq 'gpu_graphics') "Top factor category is '$($factors[0].category)', expected 'gpu_graphics'."
        Assert-True ([string]$factors[0].evidence -match 'showroom_hero\.glb') 'Top factor evidence does not mention showroom_hero.glb.'
    }

    Invoke-Check 7 'Candidate escalation before and after compress-3d' {
        Assert-ServicesUp
        Assert-True ($null -ne $script:Candidate) 'No candidate profile available from check 6.'
        $base = Invoke-Api 'POST' "$ApiUrl/api/profiler/escalate" @{ profile = $script:Candidate; optimizationSimulation = 'none' }
        $opt = Invoke-Api 'POST' "$ApiUrl/api/profiler/escalate" @{ profile = $script:Candidate; optimizationSimulation = 'compress-3d' }
        Assert-True ([int]$base.eligibleNodeCount -ge 1) 'Baseline escalation has no eligible nodes.'
        Assert-True ([int]$opt.eligibleNodeCount -ge 1) 'Optimized escalation has no eligible nodes.'
        $baseTiers = @($base.tiers)
        $optTiers = @($opt.tiers)
        Assert-True ($baseTiers.Count -ge 1) 'Baseline escalation has no tiers.'
        Assert-True ($optTiers.Count -eq $baseTiers.Count) 'Baseline and optimized tier counts differ.'
        $idx = -1
        for ($i = 0; $i -lt $baseTiers.Count; $i++) {
            if ([int]$baseTiers[$i].targetRps -eq 200) { $idx = $i }
        }
        if ($idx -lt 0) {
            $maxRps = -1
            for ($i = 0; $i -lt $baseTiers.Count; $i++) {
                if ([int]$baseTiers[$i].targetRps -gt $maxRps) {
                    $maxRps = [int]$baseTiers[$i].targetRps
                    $idx = $i
                }
            }
        }
        $baseP95 = [double]$baseTiers[$idx].predictedP95Ms
        $optP95 = [double]$optTiers[$idx].predictedP95Ms
        Assert-True ($optP95 -lt $baseP95) "compress-3d P95 $optP95 ms is not below baseline $baseP95 ms at $($baseTiers[$idx].targetRps) RPS."
    }

    Invoke-Check 8 'Online Predictive placement and AI advisor' {
        Assert-ServicesUp
        Assert-True ($null -ne $script:Candidate) 'No candidate profile available from check 6.'
        $body = @{ name = 'verify-s7-pred'; minCpuCores = 1; minRamMb = 256; strategyOverride = 'Predictive' }
        $res = Invoke-Api 'POST' "$ApiUrl/api/workloads/preview-placement" $body
        Assert-True ($res.succeeded -eq $true) 'Placement preview did not succeed.'
        $eval = Get-SelectedEval $res
        $fallbackFlag = $eval.scoreBreakdown.fallbackToResourceAware
        Assert-True ($null -ne $fallbackFlag) 'scoreBreakdown.fallbackToResourceAware is missing.'
        Assert-True ([double]$fallbackFlag -eq 0) 'Predictive placement fell back to ResourceAware while MLOps is online.'

        $adv = Invoke-Api 'POST' "$ApiUrl/api/mlops/advisor/chat" @{ question = 'How do I fix the candidate repo 3D bottleneck?'; profile = $script:Candidate }
        Assert-True ([string]$adv.source -eq 'mlops-service') "Advisor source is '$($adv.source)', expected 'mlops-service'."
        Assert-True ([string]$adv.suggestedWhatIf -eq 'compress-3d') "suggestedWhatIf is '$($adv.suggestedWhatIf)', expected 'compress-3d'."
        Assert-True (@($adv.nodePredictions).Count -ge 3) "Expected at least 3 nodePredictions, got $(@($adv.nodePredictions).Count)."
    }

    Invoke-Check 9 'Offline MLOps fallback' {
        Assert-ServicesUp
        Assert-True ($null -ne $script:MlopsProc) 'MLOps process was not tracked.'
        Assert-True ($null -ne $script:Candidate) 'No candidate profile available from check 6.'
        Stop-Pid $script:MlopsProc.Id
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $offline = $false
        while ($sw.Elapsed.TotalSeconds -lt 30) {
            try {
                $st = Invoke-Api 'GET' "$ApiUrl/api/mlops/status" $null
                if ($st.online -eq $false) { $offline = $true; break }
            } catch {
            }
            Start-Sleep -Milliseconds 700
        }
        Assert-True $offline 'MLOps status never reported online = false after stopping the service.'

        $body = @{ name = 'verify-s7-fb'; minCpuCores = 1; minRamMb = 256; strategyOverride = 'Predictive' }
        $res = Invoke-Api 'POST' "$ApiUrl/api/workloads/preview-placement" $body
        Assert-True ($res.succeeded -eq $true) 'Placement preview did not succeed while MLOps was offline.'
        $eval = Get-SelectedEval $res
        $fallbackFlag = $eval.scoreBreakdown.fallbackToResourceAware
        Assert-True ($null -ne $fallbackFlag) 'scoreBreakdown.fallbackToResourceAware is missing.'
        Assert-True ([double]$fallbackFlag -eq 1) 'Selected node did not report fallbackToResourceAware = 1.'

        $adv = Invoke-Api 'POST' "$ApiUrl/api/mlops/advisor/chat" @{ question = 'How do I fix the candidate repo 3D bottleneck?'; profile = $script:Candidate }
        Assert-True ([string]$adv.source -eq 'analytical-fallback') "Advisor source is '$($adv.source)', expected 'analytical-fallback'."
    }

    Invoke-Check 10 'Live TCP :7100 shared auth token enforcement' {
        Assert-ServicesUp
        Stop-Pid $script:CpProc.Id
        foreach ($workerProc in $script:WorkerProcs) { Stop-Pid $workerProc.Id }

        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        while ($sw.Elapsed.TotalSeconds -lt 30) {
            if (-not (Test-Port "$ApiUrl/api/health")) { break }
            Start-Sleep -Milliseconds 700
        }
        Assert-True (-not (Test-Port "$ApiUrl/api/health")) 'The first Control Plane is still responding on port 5080.'

        $script:AuthStartUtc = [DateTimeOffset]::UtcNow

        $prevUrls = $env:ASPNETCORE_URLS
        $prevEnv = $env:ASPNETCORE_ENVIRONMENT
        $prevToken = $env:Orbit__TcpGateway__SharedToken
        $env:ASPNETCORE_URLS = $ApiUrl
        $env:ASPNETCORE_ENVIRONMENT = 'Development'
        $env:Orbit__TcpGateway__SharedToken = $AuthToken
        try {
            $authCp = Start-Tracked 'auth-control-plane' $dotnet @('run', '--project', $ControlPlaneProj, '--no-build', '--no-launch-profile') $ControlPlaneDir
        } finally {
            $env:ASPNETCORE_URLS = $prevUrls
            $env:ASPNETCORE_ENVIRONMENT = $prevEnv
            $env:Orbit__TcpGateway__SharedToken = $prevToken
        }
        Wait-Healthy "$ApiUrl/api/health" 90 $authCp

        $profilePath = 'deploy/worker-profiles/worker-a-general.json'
        $badLog = Join-Path $LogDir 'auth-bad-worker.out.log'
        $badWorker = Start-Tracked 'auth-bad-worker' $dotnet @('run', '--project', $WorkerProj, '--no-build', '--no-launch-profile', '--', '--profile', $profilePath, '--auth-token', 'wrong-token') $RepoRoot

        $rejected = $false
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        while ($sw.Elapsed.TotalSeconds -lt 10) {
            $text = Read-LogText $badLog
            if ($text -match 'rejected' -or $text -match 'Invalid') { $rejected = $true; break }
            Start-Sleep -Milliseconds 500
        }
        Stop-Pid $badWorker.Id
        Assert-True $rejected 'The wrong-token worker was not rejected (no rejected/Invalid in its log).'

        $leaked = @(Get-FreshOnline 'worker-a*' $script:AuthStartUtc)
        Assert-True ($leaked.Count -eq 0) 'A worker with the wrong token appears Online.'

        $goodWorker = Start-Tracked 'auth-good-worker' $dotnet @('run', '--project', $WorkerProj, '--no-build', '--no-launch-profile', '--', '--profile', $profilePath, '--auth-token', $AuthToken) $RepoRoot
        $accepted = $false
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        while ($sw.Elapsed.TotalSeconds -lt 25) {
            $good = @(Get-FreshOnline 'worker-a*' $script:AuthStartUtc)
            if ($good.Count -ge 1) { $accepted = $true; break }
            if ($goodWorker.HasExited) { break }
            Start-Sleep -Seconds 1
        }
        Assert-True $accepted 'worker-a-general with the correct token did not become Online.'
    }
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
} finally {
    Write-Host ''
    Write-Host 'Cleaning up ...'
    for ($i = $script:TrackedPids.Count - 1; $i -ge 0; $i--) {
        Stop-Pid ([int]$script:TrackedPids[$i])
    }
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        foreach ($stray in @(Get-Process -Name 'Orbit.DemoWorkload' -ErrorAction SilentlyContinue)) {
            & taskkill.exe /PID $stray.Id /T /F *> $null
        }
    } catch {
    } finally {
        $ErrorActionPreference = $prevPref
    }
}

$failed = @($script:Results | Where-Object { -not $_.Ok })
$passed = @($script:Results | Where-Object { $_.Ok })
Write-Host ''
Write-Host ("Result: {0} passed, {1} failed of {2} checks." -f $passed.Count, $failed.Count, $script:Results.Count)
if ($failed.Count -gt 0 -or $script:Results.Count -lt 10) { $exitCode = 1 }
exit $exitCode
