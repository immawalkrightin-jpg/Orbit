$ErrorActionPreference = 'Stop'

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$LogDir = Join-Path $env:TEMP 'orbit-verify-stage6-logs'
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
$WorkerProfileIds = @('worker-a-general', 'worker-b-gpu', 'worker-c-highmem')

$script:TrackedPids = New-Object System.Collections.ArrayList
$script:Results = New-Object System.Collections.ArrayList
$script:MlopsProc = $null
$script:RunStartUtc = $null
$script:Prof = $null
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

function Assert-True($Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Assert-ServicesUp {
    if (-not $script:ServicesUp) { throw 'Services were not started successfully in check 5.' }
}

function Get-Rmse($Model) {
    if ($null -ne $Model.rmse) { return [double]$Model.rmse }
    if ($null -ne $Model.metrics -and $null -ne $Model.metrics.rmse) { return [double]$Model.metrics.rmse }
    throw 'Could not read rmse from a model entry in model_manifest.json.'
}

function Get-ModelName($Model) {
    if ($null -ne $Model.name) { return [string]$Model.name }
    if ($null -ne $Model.model) { return [string]$Model.model }
    return ''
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

    Write-Host 'ORBIT Stage 6 verification (v0.6-mlops)'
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

    Invoke-Check 3 'Python MLOps unit tests and training' {
        Assert-True (Test-Path $MlPython) "Python venv not found at $MlPython."
        $code = Invoke-Logged 'test-ml' $MlPython @('-m', 'unittest', 'test_ml.py', '-v') $MlDir
        Assert-True ($code -eq 0) "Python unit tests failed with exit code $code."
        $code = Invoke-Logged 'train-ml' $MlPython @('train.py') $MlDir
        Assert-True ($code -eq 0) "train.py failed with exit code $code."
        $manifestPath = Join-Path $MlDir 'artifacts\model_manifest.json'
        Assert-True (Test-Path $manifestPath) 'model_manifest.json was not produced.'
        $manifest = Get-Content -Path $manifestPath -Raw | ConvertFrom-Json
        Assert-True ($manifest.mlflow_logged -eq $true) 'Manifest mlflow_logged is not true.'
        $mlModels = @($manifest.models)
        Assert-True ($mlModels.Count -eq 4) "Manifest has $($mlModels.Count) models, expected 4."
        $baseline = @($mlModels | Where-Object { (Get-ModelName $_) -eq 'BaselineMean' }) | Select-Object -First 1
        Assert-True ($null -ne $baseline) 'BaselineMean model not found in manifest.'
        $champion = $manifest.champion_model
        if ($champion -is [string]) {
            $champName = $champion
            $champion = @($mlModels | Where-Object { (Get-ModelName $_) -eq $champName }) | Select-Object -First 1
        }
        Assert-True ($null -ne $champion) 'Champion model not found in manifest.'
        $champRmse = Get-Rmse $champion
        $baseRmse = Get-Rmse $baseline
        Assert-True ($champRmse -lt $baseRmse) "Champion rmse $champRmse is not below BaselineMean rmse $baseRmse."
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
            $cp = Start-Tracked 'control-plane' $dotnet @('run', '--project', $ControlPlaneProj, '--no-build', '--no-launch-profile') $ControlPlaneDir
        } finally {
            $env:ASPNETCORE_URLS = $prevUrls
            $env:ASPNETCORE_ENVIRONMENT = $prevEnv
        }

        foreach ($workerId in $WorkerProfileIds) {
            [void](Start-Tracked $workerId $dotnet @('run', '--project', $WorkerProj, '--no-build', '--no-launch-profile', '--', '--profile', "deploy/worker-profiles/$workerId.json") $RepoRoot)
        }

        $script:MlopsProc = Start-Tracked 'mlops' $MlPython @('-m', 'uvicorn', 'app:app', '--host', '127.0.0.1', '--port', '8100') $MlDir

        Wait-Healthy "$ApiUrl/api/health" 90 $cp
        Wait-Healthy "$MlopsUrl/health" 60 $script:MlopsProc

        $caps = Invoke-Api 'GET' "$ApiUrl/api/system/capabilities" $null
        Assert-True ([string]$caps.stage -eq 'v0.6-mlops') "Stage is '$($caps.stage)', expected 'v0.6-mlops'."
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
            $nodes = @(Invoke-Api 'GET' "$ApiUrl/api/nodes" $null)
            $fresh = @($nodes | Where-Object {
                [string]$_.status -eq 'Online' -and
                $null -ne $_.lastRttMs -and
                $null -ne $_.latestCpuPercent -and
                -not [string]::IsNullOrEmpty([string]$_.lastSeenUtc) -and
                [DateTimeOffset]::Parse([string]$_.lastSeenUtc) -ge $script:RunStartUtc
            })
            if ($fresh.Count -ge 3) { break }
            Start-Sleep -Seconds 2
        }
        Assert-True ($fresh.Count -ge 3) "Only $($fresh.Count) of 3 workers are Online with fresh telemetry."
        $script:ServicesUp = $true
    }

    Invoke-Check 6 'Live MLOps status and models' {
        Assert-ServicesUp
        $st = Invoke-Api 'GET' "$ApiUrl/api/mlops/status" $null
        Assert-True ($st.online -eq $true) 'MLOps status online is not true.'
        Assert-True ($st.modelLoaded -eq $true) 'MLOps status modelLoaded is not true.'
        $m = Invoke-Api 'GET' "$ApiUrl/api/mlops/models" $null
        Assert-True ($m.online -eq $true) 'MLOps models online is not true.'
        Assert-True ($m.mlflowLogged -eq $true) 'MLOps models mlflowLogged is not true.'
        Assert-True (@($m.models).Count -eq 4) "Expected 4 models, got $(@($m.models).Count)."
        Assert-True (@($m.featureImportances).Count -eq 8) "Expected 8 feature importances, got $(@($m.featureImportances).Count)."
    }

    Invoke-Check 7 'Online Predictive placement' {
        Assert-ServicesUp
        $body = @{ name = 'verify-s6-pred'; minCpuCores = 1; minRamMb = 256; strategyOverride = 'Predictive' }
        $res = Invoke-Api 'POST' "$ApiUrl/api/workloads/preview-placement" $body
        Assert-True ($res.succeeded -eq $true) 'Placement preview did not succeed.'
        Assert-True ([string]$res.strategyName -eq 'Predictive') "Strategy is '$($res.strategyName)', expected 'Predictive'."
        $eval = Get-SelectedEval $res
        $fallbackFlag = $eval.scoreBreakdown.fallbackToResourceAware
        Assert-True ($null -ne $fallbackFlag) 'scoreBreakdown.fallbackToResourceAware is missing.'
        Assert-True ([double]$fallbackFlag -eq 0) 'Predictive placement fell back to ResourceAware while MLOps is online.'
        $latency = $eval.scoreBreakdown.predictedLatencyMs
        Assert-True ($null -ne $latency) 'scoreBreakdown.predictedLatencyMs is missing.'
        Assert-True ([double]$latency -gt 0) 'predictedLatencyMs is not greater than 0.'
    }

    Invoke-Check 8 'Online AI optimization advisor' {
        Assert-ServicesUp
        $script:Prof = Invoke-Api 'POST' "$ApiUrl/api/profiler/analyze" @{ sourceType = 'preset'; target = '3d-web-showcase' }
        Assert-True ($null -ne $script:Prof) 'Profiler analyze returned nothing.'
        $adv = Invoke-Api 'POST' "$ApiUrl/api/mlops/advisor/chat" @{ question = 'Why does my 3D showcase hit a scaling cliff?'; profile = $script:Prof }
        Assert-True ([string]$adv.source -eq 'mlops-service') "Advisor source is '$($adv.source)', expected 'mlops-service'."
        Assert-True ([string]$adv.suggestedWhatIf -eq 'compress-3d') "suggestedWhatIf is '$($adv.suggestedWhatIf)', expected 'compress-3d'."
        Assert-True (@($adv.projectOptimizations).Count -ge 1) 'Advisor returned no projectOptimizations.'
        Assert-True (@($adv.nodePredictions).Count -eq 3) "Expected 3 nodePredictions, got $(@($adv.nodePredictions).Count)."
    }

    Invoke-Check 9 'Offline fallback Predictive to ResourceAware' {
        Assert-ServicesUp
        Assert-True ($null -ne $script:MlopsProc) 'MLOps process was not tracked.'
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
        $body = @{ name = 'verify-s6-fb'; minCpuCores = 1; minRamMb = 256; strategyOverride = 'Predictive' }
        $res = Invoke-Api 'POST' "$ApiUrl/api/workloads/preview-placement" $body
        Assert-True ($res.succeeded -eq $true) 'Placement preview did not succeed while MLOps was offline.'
        $eval = Get-SelectedEval $res
        $fallbackFlag = $eval.scoreBreakdown.fallbackToResourceAware
        Assert-True ($null -ne $fallbackFlag) 'scoreBreakdown.fallbackToResourceAware is missing.'
        Assert-True ([double]$fallbackFlag -eq 1) 'Selected node did not report fallbackToResourceAware = 1.'
    }

    Invoke-Check 10 'Offline analytical advisor fallback' {
        Assert-ServicesUp
        Assert-True ($null -ne $script:Prof) 'No profile available from check 8.'
        $adv2 = Invoke-Api 'POST' "$ApiUrl/api/mlops/advisor/chat" @{ question = 'How do I fix 3D latency without buying more servers?'; profile = $script:Prof }
        Assert-True ([string]$adv2.source -eq 'analytical-fallback') "Advisor source is '$($adv2.source)', expected 'analytical-fallback'."
        Assert-True ([string]$adv2.suggestedWhatIf -eq 'compress-3d') "suggestedWhatIf is '$($adv2.suggestedWhatIf)', expected 'compress-3d'."
        Assert-True (@($adv2.nodePredictions).Count -eq 3) "Expected 3 nodePredictions, got $(@($adv2.nodePredictions).Count)."
        Assert-True (-not [string]::IsNullOrWhiteSpace([string]$adv2.answer)) 'Advisor answer is empty.'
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
