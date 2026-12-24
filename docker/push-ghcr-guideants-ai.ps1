param(
    [string]$Owner = 'elumenotion',
    [string]$Registry = 'ghcr.io',
    [string]$ComposeTag = 'main',
    [string]$ReleaseTag = '',
    [string]$Username = $env:GHCR_USERNAME,
    [string]$Token = $(if ($env:CR_PAT) { $env:CR_PAT } elseif ($env:GHCR_PAT) { $env:GHCR_PAT } elseif ($env:GITHUB_TOKEN) { $env:GITHUB_TOKEN } else { $null }),
    [switch]$SkipLogin,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

function Invoke-DockerCommand {
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    if ($DryRun) {
        Write-Host "[dry-run] docker $($Arguments -join ' ')" -ForegroundColor Yellow
        return
    }

    $maxAttempts = if ($Arguments.Count -gt 0 -and $Arguments[0] -in @('push', 'buildx')) { 3 } else { 1 }
    for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
        & docker @Arguments
        if ($LASTEXITCODE -eq 0) {
            return
        }

        if ($attempt -lt $maxAttempts) {
            Write-Warning "docker command failed (attempt $attempt of $maxAttempts): docker $($Arguments -join ' '). Retrying in 15 seconds..."
            Start-Sleep -Seconds 15
            continue
        }

        throw "docker command failed: docker $($Arguments -join ' ')"
    }
}

function Get-GitHubLoginFromToken {
    param(
        [string]$Token
    )

    if ([string]::IsNullOrWhiteSpace($Token)) {
        return $null
    }

    try {
        $headers = @{
            Authorization = "Bearer $Token"
            Accept        = 'application/vnd.github+json'
            'User-Agent'  = 'GuideAnts-GHCR-Push'
        }

        $user = Invoke-RestMethod -Uri 'https://api.github.com/user' -Headers $headers -Method Get
        if ($null -ne $user -and -not [string]::IsNullOrWhiteSpace($user.login)) {
            return $user.login
        }
    }
    catch {
        return $null
    }

    return $null
}

function Get-GitHubCredential {
    $inputText = "protocol=https`nhost=github.com`n`n"
    $output = $inputText | git credential fill 2>$null
    if ($LASTEXITCODE -ne 0 -or $null -eq $output) {
        return $null
    }

    $credential = @{}
    foreach ($line in $output) {
        $parts = $line -split '=', 2
        if ($parts.Count -eq 2) {
            $credential[$parts[0]] = $parts[1]
        }
    }

    if ([string]::IsNullOrWhiteSpace($credential['username']) -and [string]::IsNullOrWhiteSpace($credential['password'])) {
        return $null
    }

    return [pscustomobject]@{
        Username = $credential['username']
        Password = $credential['password']
    }
}

function Get-ConfiguredToken {
    if (-not [string]::IsNullOrWhiteSpace($env:CR_PAT)) { return $env:CR_PAT }
    if (-not [string]::IsNullOrWhiteSpace($env:GHCR_PAT)) { return $env:GHCR_PAT }
    if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) { return $env:GITHUB_TOKEN }

    foreach ($name in @('CR_PAT', 'GHCR_PAT', 'GITHUB_TOKEN')) {
        $value = [Environment]::GetEnvironmentVariable($name, 'User')
        if (-not [string]::IsNullOrWhiteSpace($value)) {
            return $value
        }
    }

    return $null
}

function Get-DefaultGhcrUsername {
    param(
        [string]$Token,
        [object]$GitHubCredential
    )

    if (-not [string]::IsNullOrWhiteSpace($env:GHCR_USERNAME)) { return $env:GHCR_USERNAME }
    if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_ACTOR)) { return $env:GITHUB_ACTOR }
    if ($null -ne $GitHubCredential -and -not [string]::IsNullOrWhiteSpace($GitHubCredential.Username)) { return $GitHubCredential.Username }

    return Get-GitHubLoginFromToken -Token $Token
}

function Get-LatestVariantImage {
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('cpu', 'cuda13', 'rocm', 'slim', 'vulkan', 'spark')]
        [string]$Variant
    )

    $variantPattern = switch ($Variant) {
        'cpu' { '^cpu-(?<build>\d{5}\.\d{4})$' }
        'cuda13' { '^cuda13-(?<build>\d{5}\.\d{4})$' }
        'rocm' { '^rocm-(?<build>\d{5}\.\d{4})$' }
        'slim' { '^slim-(?<build>\d{5}\.\d{4})$' }
        'vulkan' { '^vulkan-(?<build>\d{5}\.\d{4})$' }
        'spark'  { '^spark-(?<build>\d{5}\.\d{4})$' }
    }

    $rows = docker image ls guideants-ai --format "{{.Repository}}|{{.Tag}}"
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to enumerate local guideants-ai images."
    }

    $candidates = foreach ($row in $rows) {
        if ([string]::IsNullOrWhiteSpace($row)) { continue }
        $parts = $row -split '\|', 2
        if ($parts.Count -ne 2) { continue }

        $repository = $parts[0].Trim()
        $tag = $parts[1].Trim()
        if ([string]::IsNullOrWhiteSpace($tag) -or $tag -eq '<none>') { continue }

        $tagMatch = [regex]::Match($tag, $variantPattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
        if (-not $tagMatch.Success) { continue }

        $buildTag = $tagMatch.Groups['build'].Value
        [pscustomobject]@{
            SourceRef = "${repository}:$tag"
            BuildTag  = $buildTag
            SortKey   = [int64]($buildTag -replace '\.', '')
        }
    }

    if (-not $candidates) {
        throw "No local guideants-ai:$Variant-* image found. Build that variant first with docker/build/build_guideants_ai.ps1."
    }

    return $candidates | Sort-Object -Property SortKey -Descending | Select-Object -First 1
}

function Get-VariantPackageName {
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('cpu', 'cuda13', 'rocm', 'slim', 'vulkan', 'spark')]
        [string]$Variant
    )

    switch ($Variant) {
        'cpu' { return 'guideants-ai-cpu' }
        'cuda13' { return 'guideants-ai-cuda13' }
        'rocm' { return 'guideants-ai-rocm' }
        'slim' { return 'guideants-ai-slim' }
        'vulkan' { return 'guideants-ai-vulkan' }
        'spark'  { return 'guideants-ai-spark' }
    }
}

function New-VariantTarget {
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('cpu', 'cuda13', 'rocm', 'slim', 'vulkan', 'spark')]
        [string]$Variant,
        [switch]$Required
    )

    try {
        $image = Get-LatestVariantImage -Variant $Variant
    }
    catch {
        if ($Required) {
            throw
        }

        Write-Warning "No local $Variant image found; skipping $Variant push. Build it first with docker/build/build_guideants_ai.ps1 -Backend $Variant."
        return $null
    }

    return [pscustomobject]@{
        Variant     = $Variant
        PackageName = Get-VariantPackageName -Variant $Variant
        SourceRef   = $image.SourceRef
        BuildTag    = $image.BuildTag
    }
}

function Get-ImageArch {
    param([Parameter(Mandatory = $true)][string]$ImageRef)
    $arch = docker image inspect $ImageRef --format '{{.Architecture}}'
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($arch)) {
        throw "Unable to determine architecture of '$ImageRef'."
    }
    return $arch.Trim()
}

function Get-LocalImageRef {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Repository,
        [string]$Tag = 'latest',
        [Parameter(Mandatory = $true)]
        [string]$MissingMessage
    )

    $rows = docker image ls $Repository --format "{{.Repository}}|{{.Tag}}"
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to enumerate local image '$Repository'."
    }

    foreach ($row in $rows) {
        if ([string]::IsNullOrWhiteSpace($row)) { continue }
        $parts = $row -split '\|', 2
        if ($parts.Count -ne 2) { continue }

        $repo = $parts[0].Trim()
        $rowTag = $parts[1].Trim()
        if ([string]::IsNullOrWhiteSpace($repo) -or [string]::IsNullOrWhiteSpace($rowTag)) { continue }

        if ($repo -ieq $Repository -and $rowTag -ieq $Tag) {
            return "${repo}:$rowTag"
        }
    }

    throw $MissingMessage
}

# Checkpoint: returns true when the tag already resolves in the registry.
# Tag exists -> it was pushed -> skip. Tag does not exist -> build.
# Uses `docker manifest inspect` (not `docker buildx imagetools inspect`):
# the latter fails headless/over SSH when the credential helper has no
# logon session, while manifest inspect works in both.
function Test-RemoteTagExists {
    param(
        [Parameter(Mandatory = $true)][string]$ImageRef
    )

    if ($DryRun) { return $false }
    docker manifest inspect $ImageRef *>$null
    return ($LASTEXITCODE -eq 0)
}

if ([string]::IsNullOrWhiteSpace($Owner)) {
    throw "Unable to determine GHCR owner. Pass -Owner (for example: -Owner elumenotion)."
}

$Owner = $Owner.ToLowerInvariant()

if (-not $SkipLogin) {
    if ([string]::IsNullOrWhiteSpace($Token)) {
        $Token = Get-ConfiguredToken
    }

    $gitHubCredential = $null
    if ([string]::IsNullOrWhiteSpace($Username) -or [string]::IsNullOrWhiteSpace($Token)) {
        $gitHubCredential = Get-GitHubCredential
    }

    if ([string]::IsNullOrWhiteSpace($Username)) {
        $Username = Get-DefaultGhcrUsername -Token $Token -GitHubCredential $gitHubCredential
    }

    if ([string]::IsNullOrWhiteSpace($Token) -and $null -ne $gitHubCredential -and -not [string]::IsNullOrWhiteSpace($gitHubCredential.Password)) {
        $Token = $gitHubCredential.Password
    }

    if ([string]::IsNullOrWhiteSpace($Username)) {
        throw "GHCR username is required. Pass -Username, set GHCR_USERNAME / GITHUB_ACTOR, or sign in through git credential manager."
    }

    if ([string]::IsNullOrWhiteSpace($Token)) {
        throw "GHCR token is required. Pass -Token, set CR_PAT / GHCR_PAT / GITHUB_TOKEN, or sign in through git credential manager."
    }

    if ($DryRun) {
        Write-Host "[dry-run] docker login $Registry -u $Username --password-stdin" -ForegroundColor Yellow
    }
    else {
        $Token | docker login $Registry -u $Username --password-stdin
        if ($LASTEXITCODE -ne 0) {
            throw "docker login failed for $Registry."
        }
    }
}

# Credential gate: verify the registry credentials actually work before pushing
# anything. A dead credential helper (e.g. docker-credential-desktop in a
# session without a logon) must fail here with its real error, not silently
# after expensive builds. The probe uses `docker manifest inspect`, which
# works headless/over SSH where buildx imagetools inspect fails.
if (-not $DryRun) {
    $credProbe = docker manifest inspect "$Registry/$Owner/guideants-ai-cpu:latest" 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Registry credential check failed for $Registry (cannot inspect an existing tag):`n$($credProbe | Out-String)"
    }
}

# Runbook alignment: this script always pushes every AI backend plus the support
# images. There is no filter. A missing local image is recorded as a failure for
# that backend and the run continues; the summary at the end names what failed.
$allBackends = @('cpu', 'cuda13', 'rocm', 'slim', 'vulkan', 'spark')
$targets = @()
$failedBackends = @()
foreach ($backendName in $allBackends) {
    $target = New-VariantTarget -Variant $backendName -Required:$false
    if ($null -eq $target) {
        $failedBackends += $backendName
    }
    else {
        $targets += $target
    }
}

$cpuImage = $targets | Where-Object { $_.Variant -eq 'cpu' } | Select-Object -First 1

# Multi-arch variant policy: the cpu/cuda13/slim/vulkan Dockerfiles are arch-aware
# (pwsh tarball via TARGETPLATFORM) and publish multi-arch manifests, matching
# publish-guideants-ai-images.yml. rocm stays amd64-only (upstream ROCm sources are
# amd64-only) and spark is arm64-only (DGX Spark / GB10). Retagging a local
# single-arch image onto the shared tags would clobber the multi-arch index, so
# these variants are BUILT multi-arch here (buildx --push, same as CI) instead of
# retagged from the local image.
$multiArchVariants = @('cpu', 'cuda13', 'slim', 'vulkan')
$variantPlatforms = @{
    cpu    = 'linux/amd64,linux/arm64'
    cuda13 = 'linux/amd64,linux/arm64'
    slim   = 'linux/amd64,linux/arm64'
    vulkan = 'linux/amd64,linux/arm64'
    rocm   = 'linux/amd64'
    spark  = 'linux/arm64'
}
$variantDockerfiles = @{
    cpu    = 'Dockerfile.cpu'
    cuda13 = 'Dockerfile.cuda'
    slim   = 'Dockerfile.slim'
    vulkan = 'Dockerfile.vulkan'
    rocm   = 'Dockerfile.rocm'
    spark  = 'Dockerfile.cuda-spark'
}
$variantTargets = @{
    cpu    = 'final-cpu'
    cuda13 = 'final-cuda13'
    slim   = 'final-slim'
    vulkan = 'final-vulkan'
    rocm   = 'final-rocm'
    spark  = 'final-cuda-spark'
}
$variantDepsTargets = @{
    cpu    = 'deps-cpu'
    cuda13 = 'deps-cuda13'
    slim   = 'deps-slim'
    vulkan = 'deps-vulkan'
    rocm   = 'deps-rocm'
    spark  = 'deps-cuda-spark'
}
$variantDepsImageArgs = @{
    cpu    = 'GA_DEPS_CPU_IMAGE'
    cuda13 = 'GA_DEPS_CUDA13_IMAGE'
    slim   = 'GA_DEPS_SLIM_IMAGE'
    vulkan = 'GA_DEPS_VULKAN_IMAGE'
    rocm   = 'GA_DEPS_ROCM_IMAGE'
    spark  = 'GA_DEPS_CUDA_SPARK_IMAGE'
}
$variantRequirements = @{
    cpu    = 'build\Sandboxes\python311TorchCPU\requirements.txt'
    cuda13 = 'build\Sandboxes\python311TorchCUDA\requirements.txt'
    slim   = 'build\Sandboxes\python311Slim\requirements.txt'
    vulkan = 'build\Sandboxes\python311TorchVulkan\requirements.txt'
    rocm   = 'build\Sandboxes\python311TorchROCM\requirements.txt'
    spark  = 'build\Sandboxes\python311TorchCUDA\requirements.spark.txt'
}

# Stage the build context the same way build_guideants_ai.ps1 does: host-published
# ScriptExecutionAgent (IL, arch-neutral) + the variant's sandbox requirements.txt
# copied in as requirements.txt.
$repoRoot = Split-Path $PSScriptRoot -Parent
$guideantsAiContext = Join-Path $PSScriptRoot 'build\guideants-ai'
$scriptAgentProject = Join-Path $repoRoot 'src\server\ScriptExecutionAgent'
if (-not (Test-Path $scriptAgentProject)) {
    throw "ScriptExecutionAgent directory not found at $scriptAgentProject"
}

Write-Host "Publishing ScriptExecutionAgent (host publish, IL is arch-neutral)..." -ForegroundColor Cyan
$publishOutput = Join-Path $repoRoot 'docker\.build-state\scriptexecutionagent-push-ghcr-publish'
if (Test-Path $publishOutput) {
    Remove-Item -Path $publishOutput -Recurse -Force
}
Push-Location $scriptAgentProject
try {
    dotnet restore
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE" }
    dotnet publish -c Release -o $publishOutput
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
}
finally {
    Pop-Location
}

$agentDest = Join-Path $guideantsAiContext 'ScriptExecutionAgent'
if (Test-Path $agentDest) {
    Remove-Item -Path $agentDest -Recurse -Force
}
Copy-Item -Path $publishOutput -Destination $agentDest -Recurse -Force

# Upstream llama.cpp server images: single source of truth is
# build/lib/llama-cpp-images.ini + build/lib/llama-cpp-images.ps1
# (shared with build_guideants_ai.ps1 and the GHCR publish workflow).
. (Join-Path $PSScriptRoot 'build\lib\llama-cpp-images.ps1')
$llamaCppImagesIni = Join-Path $PSScriptRoot 'build\lib\llama-cpp-images.ini'

function Invoke-VariantMultiArchBuild {
    param(
        [Parameter(Mandatory = $true)][string]$Variant,
        [Parameter(Mandatory = $true)][string[]]$Tags
    )

    $platforms = $variantPlatforms[$Variant]
    $dockerfilePath = Join-Path $guideantsAiContext $variantDockerfiles[$Variant]
    if (-not (Test-Path $dockerfilePath)) {
        throw "Dockerfile not found at $dockerfilePath"
    }

    $requirementsSrc = Join-Path $PSScriptRoot $variantRequirements[$Variant]
    if (-not (Test-Path $requirementsSrc)) {
        throw "Requirements file not found at $requirementsSrc"
    }
    $reqDest = Join-Path $guideantsAiContext 'requirements.txt'
    Copy-Item -Path $requirementsSrc -Destination $reqDest -Force

    $cacheDir = Join-Path (Join-Path $repoRoot 'docker\.build-state') "push-buildx-cache-$Variant"
    if (-not (Test-Path $cacheDir)) {
        New-Item -ItemType Directory -Path $cacheDir -Force | Out-Null
    }

    $depsTag = "$Registry/$Owner/guideants-ai-deps:$($variantDepsTargets[$Variant])-push"
    $depsBuildArgs = @('buildx', 'build', '--platform', $platforms, '--push',
        '--cache-from', "type=local,src=$cacheDir",
        '--cache-to', "type=local,dest=$cacheDir,mode=max",
        '--build-arg', "GA_LLAMA_CPP_IMAGE=$(Get-LlamaCppImage -Backend $Variant -IniPath $llamaCppImagesIni)",
        '--target', $variantDepsTargets[$Variant],
        '-t', $depsTag,
        '-f', $dockerfilePath,
        $guideantsAiContext)
    Invoke-DockerCommand -Arguments $depsBuildArgs

    $finalBuildArgs = @('buildx', 'build', '--platform', $platforms, '--push',
        '--cache-from', "type=local,src=$cacheDir",
        '--cache-to', "type=local,dest=$cacheDir,mode=max",
        '--build-arg', "GA_LLAMA_CPP_IMAGE=$(Get-LlamaCppImage -Backend $Variant -IniPath $llamaCppImagesIni)",
        '--build-arg', "$($variantDepsImageArgs[$Variant])=$depsTag",
        '--target', $variantTargets[$Variant])
    foreach ($tag in $Tags) {
        $finalBuildArgs += @('-t', $tag)
    }
    $finalBuildArgs += @('-f', $dockerfilePath, $guideantsAiContext)
    Invoke-DockerCommand -Arguments $finalBuildArgs
}

try {
    foreach ($target in $targets) {
        $buildRef = "$Registry/$Owner/$($target.PackageName):$($target.BuildTag)"
        $latestRef = "$Registry/$Owner/$($target.PackageName):latest"
        $composeRef = "$Registry/$Owner/$($target.PackageName):$ComposeTag"
        $releaseRef = if (-not [string]::IsNullOrWhiteSpace($ReleaseTag)) {
            "$Registry/$Owner/$($target.PackageName):$ReleaseTag"
        } else {
            $null
        }

        Write-Host ""
        Write-Host "Pushing $($target.Variant) image" -ForegroundColor Cyan
        Write-Host "  Source:      $($target.SourceRef)"
        Write-Host "  Build tag:   $buildRef"
        Write-Host "  Compose tag: $composeRef"
        if ($null -ne $releaseRef) {
            Write-Host "  Release tag: $releaseRef"
        }
        Write-Host "  Latest tag:  $latestRef"

        # Checkpoint: the release tag is the only thing that matters. If it
        # already resolves in the registry, this release was already pushed -
        # skip. Any other tag (build, main, latest) being present is irrelevant:
        # a previous release of identical content does not satisfy this one.
        $checkpointRef = if ($null -ne $releaseRef) { $releaseRef } else { $buildRef }
        if (Test-RemoteTagExists -ImageRef $checkpointRef) {
            Write-Host "  Already pushed; skipping $($target.Variant)." -ForegroundColor Green
            continue
        }

        try {
            if ($target.Variant -in $multiArchVariants) {
                # Build multi-arch directly (buildx --push); retagging a local
                # single-arch image here would clobber the multi-arch index.
                $tags = @($buildRef, $composeRef, $latestRef)
                if ($null -ne $releaseRef) { $tags += $releaseRef }
                Invoke-VariantMultiArchBuild -Variant $target.Variant -Tags $tags
            }
            else {
                Invoke-DockerCommand -Arguments @('tag', $target.SourceRef, $buildRef)
                Invoke-DockerCommand -Arguments @('push', $buildRef)

                Invoke-DockerCommand -Arguments @('tag', $target.SourceRef, $composeRef)
                Invoke-DockerCommand -Arguments @('push', $composeRef)

                if ($null -ne $releaseRef) {
                    Invoke-DockerCommand -Arguments @('tag', $target.SourceRef, $releaseRef)
                    Invoke-DockerCommand -Arguments @('push', $releaseRef)
                }

                Invoke-DockerCommand -Arguments @('tag', $target.SourceRef, $latestRef)
                Invoke-DockerCommand -Arguments @('push', $latestRef)
            }
        }
        catch {
            $failedBackends += $target.Variant
            throw "Failed to push $($target.Variant): $($_.Exception.Message)"
        }
    }
}
finally {
    if (Test-Path $agentDest) {
        Remove-Item -Path $agentDest -Recurse -Force
    }
    $reqDestPush = Join-Path $guideantsAiContext 'requirements.txt'
    if (Test-Path $reqDestPush) {
        Remove-Item -Path $reqDestPush -Force
    }
}

# Support images always run (runbook: the push script pushes AI + support images).
& {
    # --- Architecture-aware support-image push -----------------------------------
    # Support images are still single-arch builds, so shared mutable tags must
    # stay arch-consistent: amd64 stacks consume them with pull_policy: always,
    # and arm64 (spark) builds get arch-suffixed tags only, so neither stack can
    # clobber the other's tags. The arch check is a hard guard: it refuses to push
    # an image under tags owned by the other arch.
    function Push-SupportImage {
        param(
            [Parameter(Mandatory = $true)][string]$Name,
            [Parameter(Mandatory = $true)][string]$LocalRepository,
            [Parameter(Mandatory = $true)][string]$PackageName,
            [Parameter(Mandatory = $true)][string[]]$Amd64Tags,
            [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Arm64Tags,
            [Parameter(Mandatory = $true)][string]$MissingMessage
        )
        $amd64Ref = $null; $arm64Ref = $null
        try { $amd64Ref = Get-LocalImageRef -Repository $LocalRepository -Tag 'latest' -MissingMessage 'not-found' } catch { }
        try { $arm64Ref = Get-LocalImageRef -Repository $LocalRepository -Tag 'arm64'  -MissingMessage 'not-found' } catch { }
        if (-not $amd64Ref -and -not $arm64Ref) { throw $MissingMessage }

        foreach ($pair in @(
            @{ Arch = 'amd64'; Tags = $Amd64Tags;   SourceRef = $amd64Ref },
            @{ Arch = 'arm64'; Tags = $Arm64Tags;   SourceRef = $arm64Ref }
        )) {
            if (-not $pair.SourceRef) { continue }
            $arch = Get-ImageArch -ImageRef $pair.SourceRef
            if ($arch -ne $pair.Arch) {
                $msg = ("Local '{0}' is '{1}' but was selected as the {2} source for {3}. Refusing to push: this would publish a {1} image under {2}-owned tags." -f $pair.SourceRef, $arch, $pair.Arch, $PackageName)
                throw $msg
            }
            Write-Host ""
            Write-Host "Pushing $Name image ($arch)" -ForegroundColor Cyan
            Write-Host "  Source:      $($pair.SourceRef)"
            foreach ($tag in $pair.Tags) {
                $targetRef = "$Registry/$Owner/${PackageName}:$tag"
                Write-Host "  Target tag:  $targetRef"
                Invoke-DockerCommand -Arguments @('tag', $pair.SourceRef, $targetRef)
                Invoke-DockerCommand -Arguments @('push', $targetRef)
            }
        }
    }

    if ($null -eq $cpuImage) {
        throw "No local cpu image found; cannot determine the build tag used for support-image tags. Build it first with docker/build/build_guideants_ai.ps1 -Backend cpu."
    }

    $plantUmlAmd64Tags = @($cpuImage.BuildTag, '1.2025.2', $ComposeTag, 'latest')
    $mssqlAmd64Tags    = @($cpuImage.BuildTag, $ComposeTag, 'latest')
    $searxngAmd64Tags  = @($cpuImage.BuildTag, $ComposeTag, 'latest')
    $webapiSlimAmd64Tags = @($cpuImage.BuildTag, $ComposeTag, 'latest')
    $webapiMssqlAmd64Tags = @($cpuImage.BuildTag, $ComposeTag, 'latest')
    $plantUmlArm64Tags = @('1.2025.2-arm64', "$ComposeTag-arm64", 'latest-arm64')
    $searxngArm64Tags  = @("$ComposeTag-arm64", 'latest-arm64')
    if (-not [string]::IsNullOrWhiteSpace($ReleaseTag)) {
        $plantUmlAmd64Tags = @($plantUmlAmd64Tags + $ReleaseTag | Select-Object -Unique)
        $mssqlAmd64Tags    = @($mssqlAmd64Tags + $ReleaseTag | Select-Object -Unique)
        $searxngAmd64Tags  = @($searxngAmd64Tags + $ReleaseTag | Select-Object -Unique)
        $webapiSlimAmd64Tags = @($webapiSlimAmd64Tags + $ReleaseTag | Select-Object -Unique)
        $webapiMssqlAmd64Tags = @($webapiMssqlAmd64Tags + $ReleaseTag | Select-Object -Unique)
        $plantUmlArm64Tags = @($plantUmlArm64Tags + "$ReleaseTag-arm64" | Select-Object -Unique)
        $searxngArm64Tags  = @($searxngArm64Tags + "$ReleaseTag-arm64" | Select-Object -Unique)
    }

    foreach ($supportCall in @(
        @{ Name = 'plantuml'; Repo = 'plantuml-1.2025.2'; Package = 'guideants-plantuml'; Amd64 = $plantUmlAmd64Tags; Arm64 = $plantUmlArm64Tags; Missing = "No local guideants-plantuml image found. Build it first with docker/build/build_support_images.ps1." },
        @{ Name = 'mssql'; Repo = 'mssql2025-express-fts'; Package = 'mssql2025-express-fts'; Amd64 = $mssqlAmd64Tags; Arm64 = @(); Missing = "No local mssql2025-express-fts:latest image found. Build it first with docker/build/build_support_images.ps1." },
        @{ Name = 'searxng'; Repo = 'guideants-searxng'; Package = 'guideants-searxng'; Amd64 = $searxngAmd64Tags; Arm64 = $searxngArm64Tags; Missing = "No local guideants-searxng image found. Build it first with docker/build/build_support_images.ps1." },
        @{ Name = 'webapi-ui-slim'; Repo = 'guideants-webapi-ui-slim'; Package = 'guideants-webapi-ui-slim'; Amd64 = $webapiSlimAmd64Tags; Arm64 = @(); Missing = "No local guideants-webapi-ui-slim image found. Build it first with docker/build/build_webapi_ui.ps1 -Flavor Slim -NoRecreate." },
        @{ Name = 'webapi-ui-mssql'; Repo = 'guideants-webapi-ui-mssql'; Package = 'guideants-webapi-ui-mssql'; Amd64 = $webapiMssqlAmd64Tags; Arm64 = @(); Missing = "No local guideants-webapi-ui-mssql image found. Build it first with docker/build/build_webapi_ui.ps1 -Flavor Mssql -NoRecreate." }
    )) {
        try {
            Push-SupportImage -Name $supportCall.Name -LocalRepository $supportCall.Repo -PackageName $supportCall.Package `
                -Amd64Tags $supportCall.Amd64 -Arm64Tags $supportCall.Arm64 -MissingMessage $supportCall.Missing
        }
        catch {
            $failedBackends += "support:$($supportCall.Name)"
            throw "Failed to push support image $($supportCall.Name): $($_.Exception.Message)"
        }
    }
}

Write-Host ""
if ($failedBackends.Count -gt 0) {
    Write-Warning "Push completed with failures: $($failedBackends -join ', '). Re-running only retries the failed ones (already-pushed build tags are skipped)."
    exit 1
}
Write-Host "Done. Pushed AI images ($($allBackends -join ', ')) plus PlantUML, MSSQL FTS, SearXNG, and Web API UI (slim, mssql) images to GHCR owner '$Owner'." -ForegroundColor Green
