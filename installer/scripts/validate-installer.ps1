# Validates installer PowerShell parse, bash syntax, and compose fragment merges.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

$psFiles = @(
    (Join-Path $root 'scripts/guideants-launcher.ps1'),
    (Join-Path $root 'scripts/stop-guideants-launcher.ps1'),
    (Join-Path $root 'scripts/installer-wizard.ps1'),
    (Join-Path $root 'scripts/local-images.ps1'),
    (Join-Path $root 'scripts/guideants-host-mount.ps1')
)

foreach ($path in $psFiles) {
    $errs = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$errs)
    if ($errs -and $errs.Count -gt 0) {
        Write-Host "FAIL parse: $path"
        $errs | ForEach-Object { Write-Host "  $($_.Message)" }
        exit 1
    }
    Write-Host "PASS parse: $(Split-Path -Leaf $path)"
}

foreach ($rel in @('guideants.cmd', 'stop_guideants.cmd')) {
    $path = Join-Path $root $rel
    if (-not (Test-Path -LiteralPath $path)) {
        Write-Host "FAIL missing: $rel"
        exit 1
    }
    Write-Host "PASS present: $rel"
}

$bash = Get-Command bash -ErrorAction SilentlyContinue
if ($null -eq $bash) {
    Write-Host 'SKIP bash -n: bash not found on PATH'
}
else {
    Push-Location $root
    try {
        foreach ($rel in @(
            'guideants.sh',
            'stop_guideants.sh',
            'scripts/installer-wizard.sh',
            'scripts/local-images.sh',
            'scripts/guideants-host-mount.sh',
            'scripts/rocm-runtime-compose.sh',
            'scripts/rocm-probe.sh',
            'scripts/install-rocm-wsl.sh',
            'scripts/validate-installer.sh'
        )) {
            $path = Join-Path $root $rel
            if (-not (Test-Path -LiteralPath $path)) {
                Write-Host "FAIL missing: $rel"
                exit 1
            }
            & bash -n $rel
            if ($LASTEXITCODE -ne 0) {
                Write-Host "FAIL bash -n: $rel"
                exit 1
            }
            Write-Host "PASS bash -n: $rel"
        }
    }
    finally {
        Pop-Location
    }
}
# Unit tests for scripts/local-images.ps1. The child scope isolates the dot-sourced helpers; the $script: hooks and fakes live in
# script scope, so their prior values are saved here and restored in the finally block (as are the process env vars the cases set).
$savedHookNames = @('InstallerLogFn', 'InstallerWarnFn', 'InstallerStopFn', 'InstallerDockerInvokeFn', 'InstallerDockerCaptureFn',
    'FakeImages', 'FakeComposeRc', 'DockerCalls', 'LogLines', 'StopMessage')
$savedHooks = @{}
foreach ($n in $savedHookNames) {
    $existing = Get-Variable -Name $n -Scope Script -ErrorAction SilentlyContinue
    if ($null -ne $existing) { $savedHooks[$n] = $existing.Value }
}
$savedEnvVars = @{}
foreach ($n in @('GA_WEBAPI_UI_SLIM_IMAGE', 'GA_WEBAPI_UI_IMAGE', 'GA_WEBAPI_UI_MSSQL_IMAGE', 'GA_AI_CPU_IMAGE', 'GA_AI_CUDA_IMAGE', 'GA_AI_ROCM_IMAGE', 'GA_AI_VULKAN_IMAGE', 'GA_AI_SLIM_IMAGE', 'GA_SEARXNG_IMAGE', 'GA_PLANTUML_IMAGE', 'GA_MSSQL_IMAGE')) {
    $savedEnvVars[$n] = [Environment]::GetEnvironmentVariable($n)
}
& {
    . (Join-Path $root 'scripts/installer-wizard.ps1')
    . (Join-Path $root 'scripts/local-images.ps1')

    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("ga-local-images-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    $dockerTmp = Join-Path $tmp 'docker'
    New-Item -ItemType Directory -Path $dockerTmp | Out-Null
    $envFile = Join-Path $tmp '.env'
    $gen = Join-Path $dockerTmp 'docker-compose.local-images.generated.yml'
    $envVars = @('GA_WEBAPI_UI_SLIM_IMAGE', 'GA_WEBAPI_UI_IMAGE', 'GA_WEBAPI_UI_MSSQL_IMAGE', 'GA_AI_CPU_IMAGE', 'GA_AI_CUDA_IMAGE', 'GA_AI_ROCM_IMAGE', 'GA_AI_VULKAN_IMAGE', 'GA_AI_SLIM_IMAGE', 'GA_SEARXNG_IMAGE', 'GA_PLANTUML_IMAGE', 'GA_MSSQL_IMAGE')

    $script:FakeImages = @{}
    $script:FakeComposeRc = 0
    $script:DockerCalls = New-Object System.Collections.Generic.List[string]
    $script:LogLines = New-Object System.Collections.Generic.List[string]
    $script:StopMessage = $null

    $script:InstallerLogFn = { param($m) $script:LogLines.Add([string]$m) | Out-Null }
    $script:InstallerWarnFn = { param($m) $script:LogLines.Add([string]$m) | Out-Null }
    $script:InstallerStopFn = { param($m) $script:StopMessage = [string]$m }
    $script:InstallerDockerInvokeFn = { param($f, $a) $script:DockerCalls.Add(($a -join ' ')) | Out-Null }
    $script:InstallerDockerCaptureFn = {
        param($f, $a, $ignore)
        $script:DockerCalls.Add(($a -join ' ')) | Out-Null
        if ($a[0] -eq 'image') {
            $ref = $a[$a.Count - 1]
            if ($script:FakeImages.ContainsKey($ref)) {
                $img = $script:FakeImages[$ref]
                if (($a -join ' ') -match 'Created') { $out = $img.Created } else { $out = $img.Platform }
                return [pscustomobject]@{ ExitCode = 0; Output = @($out) }
            }
            return [pscustomobject]@{ ExitCode = 1; Output = @() }
        }
        if ($a[0] -eq 'compose') { return [pscustomobject]@{ ExitCode = $script:FakeComposeRc; Output = @() } }
        return [pscustomobject]@{ ExitCode = 0; Output = @() }
    }

    function Add-FakeImage([string]$Ref, [string]$Platform, [string]$Created = '2026-01-01T00:00:00Z') {
        $script:FakeImages[$Ref] = @{ Platform = $Platform; Created = $Created }
    }
    function Add-AllArm {
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/arm64'
        Add-FakeImage 'guideants-ai:cpu-latest' 'linux/arm64'
        Add-FakeImage 'guideants-searxng:latest' 'linux/arm64'
        Add-FakeImage 'plantuml-1.2025.2:latest' 'linux/arm64'
    }
    function Reset-Case {
        foreach ($v in $envVars) { Remove-Item -Path "Env:$v" -ErrorAction SilentlyContinue }
        Set-Content -LiteralPath $envFile -Value '' -Encoding ASCII
        if (Test-Path -LiteralPath $gen) { Remove-Item -LiteralPath $gen -Force }
        $script:FakeImages = @{}
        $script:FakeComposeRc = 0
        $script:DockerCalls.Clear()
        $script:LogLines.Clear()
        $script:StopMessage = $null
    }
    # Sync as a postgres + cpu + searxng/plantuml install. Returns @{ Path; Error }.
    function Invoke-Sync([string]$Mode = 'local', [string]$DbKey = 'postgres') {
        $r = @{ Path = $null; Error = $null }
        try {
            $r.Path = Sync-InstallerLocalImagesOverride -ComposeMode $Mode -DockerDir $dockerTmp -FileName 'docker-compose.local-images.generated.yml' `
                -DbKey $DbKey -AiBackend 'cpu' -Components @('searxng', 'plantuml') -EnvFile $envFile
        }
        catch { $r.Error = [string]$_ }
        return $r
    }
    function Assert-That([string]$What, [bool]$Condition) {
        if (-not $Condition) {
            Write-Host "  assertion failed: $What"
            Write-Host "  log: $($script:LogLines -join ' | ')"
            Write-Host "  stop: $($script:StopMessage)"
            if (Test-Path -LiteralPath $gen) { Write-Host (Get-Content -LiteralPath $gen -Raw) }
            throw "assertion failed: $What"
        }
    }
    function Assert-Entry([string]$Svc, [string]$Ref, [string]$Plat) {
        $text = [System.IO.File]::ReadAllText($gen)
        $block = "  ${Svc}:`n    image: `"$Ref`"`n    platform: `"$Plat`"`n    pull_policy: never`n"
        Assert-That "entry for $Svc ($Ref, $Plat)" ($text.Contains($block))
    }
    function Get-RefOf([string]$Svc) {
        $m = [regex]::Match([System.IO.File]::ReadAllText($gen), "(?m)^  ${Svc}:\n    image: `"([^`"]*)`"")
        if ($m.Success) { return $m.Groups[1].Value }
        return $null
    }

    $cases = [ordered]@{}
    $cases['test_all_present'] = {
        Add-AllArm
        $r = Invoke-Sync
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-That 'returns the path' ($r.Path -eq $gen)
        Assert-Entry 'guideants-webapi-ui' 'guideants-webapi-ui-slim:latest' 'linux/arm64'
        Assert-Entry 'guideants-ai' 'guideants-ai:cpu-latest' 'linux/arm64'
        Assert-Entry 'searxng' 'guideants-searxng:latest' 'linux/arm64'
        Assert-Entry 'plantuml' 'plantuml-1.2025.2:latest' 'linux/arm64'
        Assert-That 'log line' ($script:LogLines -contains 'Using local image guideants-ai:cpu-latest (linux/arm64) for guideants-ai')
        $bytes = [System.IO.File]::ReadAllBytes($gen)
        Assert-That 'no BOM' (-not ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF))
        Assert-That 'LF only' (-not ([System.IO.File]::ReadAllText($gen)).Contains("`r"))
        Assert-That 'header' (([System.IO.File]::ReadAllText($gen)).StartsWith("# Generated by the GuideAnts installer (--compose local). Rewritten on every local start; do not edit.`nservices:`n"))
    }
    $cases['test_newer_full_beats_older_slim'] = {
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/amd64' '2026-11-13T06:17:20.190227501Z'
        Add-FakeImage 'guideants-webapi-ui:latest' 'linux/arm64' '2026-12-01T17:36:05.83241355Z'
        Add-FakeImage 'guideants-ai:cpu-latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-Entry 'guideants-webapi-ui' 'guideants-webapi-ui:latest' 'linux/arm64'
    }
    $cases['test_slim_wins_tie'] = {
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/arm64' '2026-12-01T00:00:00Z'
        Add-FakeImage 'guideants-webapi-ui:latest' 'linux/arm64' '2026-12-01T00:00:00Z'
        Add-FakeImage 'guideants-ai:cpu-latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-That 'slim ref' ((Get-RefOf 'guideants-webapi-ui') -eq 'guideants-webapi-ui-slim:latest')
    }
    $cases['test_api_missing_stops'] = {
        $env:GA_WEBAPI_UI_SLIM_IMAGE = 'my-slim:dev'
        $env:GA_WEBAPI_UI_IMAGE = 'my-full:dev'
        Add-FakeImage 'guideants-ai:cpu-latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'stopped' ($null -ne $r.Error)
        Assert-That 'hint' ($script:StopMessage.Contains('./docker/build/build_webapi_ui.sh'))
        Assert-That 'tried list names all four' ($script:StopMessage.Contains('(tried: my-slim:dev, guideants-webapi-ui-slim:latest, my-full:dev, guideants-webapi-ui:latest)'))
        Assert-That 'footer' ($script:StopMessage.Contains('Local mode needs these images. Build them, or rerun with --compose ghcr.'))
        Assert-That 'no file' (-not (Test-Path -LiteralPath $gen))
    }
    $cases['test_shell_full_var_beats_newer_slim_default'] = {
        $env:GA_WEBAPI_UI_IMAGE = 'my-full:dev'
        Add-FakeImage 'my-full:dev' 'linux/arm64' '2026-12-01T00:00:00Z'
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/arm64' '2026-12-05T00:00:00Z'
        Add-FakeImage 'guideants-ai:cpu-latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-That 'full ref' ((Get-RefOf 'guideants-webapi-ui') -eq 'my-full:dev')
    }
    $cases['test_env_file_full_var_does_not_outrank'] = {
        Set-Content -LiteralPath $envFile -Value 'GA_WEBAPI_UI_IMAGE=guideants-webapi-ui:latest' -Encoding ASCII
        Add-FakeImage 'guideants-webapi-ui:latest' 'linux/arm64' '2026-12-01T00:00:00Z'
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/arm64' '2026-12-05T00:00:00Z'
        Add-FakeImage 'guideants-ai:cpu-latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-That 'slim ref' ((Get-RefOf 'guideants-webapi-ui') -eq 'guideants-webapi-ui-slim:latest')
    }
    $cases['test_env_file_inline_comment'] = {
        Set-Content -LiteralPath $envFile -Value 'GA_AI_CPU_IMAGE=my-ai:dev # local build' -Encoding ASCII
        Add-FakeImage 'my-ai:dev' 'linux/arm64'
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-That 'ai ref' ((Get-RefOf 'guideants-ai') -eq 'my-ai:dev')
    }
    $cases['test_duplicate_candidates_listed_once'] = {
        Set-Content -LiteralPath $envFile -Value 'GA_AI_CPU_IMAGE=guideants-ai:cpu-latest' -Encoding ASCII
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'stopped' ($null -ne $r.Error)
        Assert-That 'tried once' ($script:StopMessage.Contains('No local build for guideants-ai (tried: guideants-ai:cpu-latest). Build it with:'))
    }
    $cases['test_state_args_include_local_override_when_local'] = {
        $root2 = Join-Path $tmp 'root-local'
        New-Item -ItemType Directory -Path (Join-Path $root2 'docker/compose') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $root2 'docker/compose/base.yml') -Value '' -Encoding ASCII
        $genPath = Join-Path $root2 'docker/docker-compose.local-images.generated.yml'
        Set-Content -LiteralPath $genPath -Value '' -Encoding ASCII
        $st = Join-Path $tmp 'state-local.env'
        Set-Content -LiteralPath $st -Value @('COMPOSE_MODE=local', 'COMPOSE_FILES=base.yml') -Encoding ASCII
        $b = Build-InstallerComposeArgsFromState -RootDir $root2 -StateFile $st
        $a = @($b.ComposeArgs)
        Assert-That 'last is -f' ($a[$a.Count - 2] -eq '-f')
        Assert-That 'last is override' ($a[$a.Count - 1] -eq $genPath)
    }
    $cases['test_state_args_skip_local_override_when_ghcr'] = {
        $root2 = Join-Path $tmp 'root-ghcr'
        New-Item -ItemType Directory -Path (Join-Path $root2 'docker/compose') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $root2 'docker/compose/base.yml') -Value '' -Encoding ASCII
        Set-Content -LiteralPath (Join-Path $root2 'docker/docker-compose.local-images.generated.yml') -Value '' -Encoding ASCII
        $st = Join-Path $tmp 'state-ghcr.env'
        Set-Content -LiteralPath $st -Value @('COMPOSE_MODE=ghcr', 'COMPOSE_FILES=base.yml') -Encoding ASCII
        $b = Build-InstallerComposeArgsFromState -RootDir $root2 -StateFile $st
        Assert-That 'not included' (-not ((@($b.ComposeArgs) -join '|').Contains('local-images.generated')))
    }
    $cases['test_searxng_missing_falls_back'] = {
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/arm64'
        Add-FakeImage 'guideants-ai:cpu-latest' 'linux/arm64'
        Add-FakeImage 'plantuml-1.2025.2:latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-That 'warning' ($script:LogLines -contains 'No local build for searxng (tried: guideants-searxng:latest); using the published image.')
        Assert-That 'no searxng entry' (-not ([System.IO.File]::ReadAllText($gen)).Contains('  searxng:'))
    }
    $cases['test_env_file_value_honored'] = {
        Set-Content -LiteralPath $envFile -Value 'GA_AI_CPU_IMAGE=my-ai:dev' -Encoding ASCII
        Add-FakeImage 'my-ai:dev' 'linux/arm64'
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-That 'ai ref' ((Get-RefOf 'guideants-ai') -eq 'my-ai:dev')
    }
    $cases['test_quoted_env_value'] = {
        Set-Content -LiteralPath $envFile -Value 'GA_AI_CPU_IMAGE="my-ai:dev"' -Encoding ASCII
        Add-FakeImage 'my-ai:dev' 'linux/arm64'
        Add-FakeImage 'guideants-webapi-ui-slim:latest' 'linux/arm64'
        $r = Invoke-Sync
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-That 'ai ref' ((Get-RefOf 'guideants-ai') -eq 'my-ai:dev')
    }
    $cases['test_platform_comes_from_image'] = {
        Add-AllArm
        Add-FakeImage 'mssql2025-express-fts:latest' 'linux/amd64'
        $r = Invoke-Sync 'local' 'separate'
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-Entry 'mssql-express' 'mssql2025-express-fts:latest' 'linux/amd64'
    }
    $cases['test_ghcr_mode_deletes_stale_file'] = {
        Set-Content -LiteralPath $gen -Value 'stale' -Encoding ASCII
        $r = Invoke-Sync 'ghcr'
        Assert-That 'no error' ($null -eq $r.Error)
        Assert-That 'file gone' (-not (Test-Path -LiteralPath $gen))
        Assert-That 'returns null' ($null -eq $r.Path)
    }
    $cases['test_invalid_override_fails'] = {
        Add-AllArm
        $script:FakeComposeRc = 1
        $err = $null
        try { Assert-InstallerLocalImagesOverride -ComposeArgs @('--project-directory', $dockerTmp, '-f', $gen) -EnvFile $envFile }
        catch { $err = [string]$_ }
        Assert-That 'stopped' ($null -ne $err)
        Assert-That 'message' ($script:StopMessage.Contains('is invalid; see docker compose config.'))
    }
    $cases['test_local_mode_skips_pull'] = {
        Invoke-InstallerProgressivePull -ComposeArgs @('--project-directory', $dockerTmp) -EnvFile $envFile -AiBackend 'cpu' -ComposeMode 'local'
        Assert-That 'skip message' ($script:LogLines -contains 'Local mode: docker compose up pulls any missing published fallback images.')
        Assert-That 'no docker calls' ($script:DockerCalls.Count -eq 0)
    }

    try {
        foreach ($name in $cases.Keys) {
            Reset-Case
            try { & $cases[$name] }
            catch {
                Write-Host "FAIL $name"
                Write-Host "  $($_.Exception.Message)"
                exit 1
            }
            Write-Host "PASS $name"
        }
    }
    finally {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        foreach ($n in $savedHookNames) {
            if ($savedHooks.ContainsKey($n)) { Set-Variable -Name $n -Scope Script -Value $savedHooks[$n] }
            else { Remove-Variable -Name $n -Scope Script -ErrorAction SilentlyContinue }
        }
        foreach ($n in $savedEnvVars.Keys) { [Environment]::SetEnvironmentVariable($n, $savedEnvVars[$n]) }
    }
    Write-Host 'PASS local-images unit tests'
}

$dockerDir = Join-Path $root 'docker'
$searxngSettings = Join-Path $dockerDir 'volumes/searxng/config/settings.yml'
$searxngLimiter = Join-Path $dockerDir 'volumes/searxng/config/limiter.toml'
if (-not (Test-Path -LiteralPath $searxngSettings)) {
    Write-Host "FAIL missing SearXNG settings seed: $searxngSettings"
    exit 1
}
if (-not (Test-Path -LiteralPath $searxngLimiter)) {
    Write-Host "FAIL missing SearXNG limiter seed: $searxngLimiter"
    exit 1
}
Write-Host 'PASS searxng config seeds present'

Push-Location $dockerDir
try {
    $combos = @(
        @('compose/base.yml', 'compose/core-bundled.yml'),
        @('compose/base.yml', 'compose/core-separate.yml'),
        @('compose/base.yml', 'compose/core-bundled.yml', 'compose/ai-slim.yml'),
        @('compose/base.yml', 'compose/core-separate.yml', 'compose/ai-cuda13.yml', 'compose/docling-cuda.yml', 'compose/documentserver.yml', 'compose/plantuml.yml', 'compose/searxng.yml'),
        @('compose/base.yml', 'compose/core-separate.yml', 'compose/ai-rocm.yml'),
        @('compose/base.yml', 'compose/postgres-separate.yml', 'compose/ai-slim.yml'),
        @('compose/base.yml', 'compose/postgres-separate.yml', 'compose/ai-cpu.yml', 'compose/docling-cpu.yml', 'compose/documentserver.yml', 'compose/plantuml.yml', 'compose/searxng.yml')
    )
    foreach ($combo in $combos) {
        $composeArgs = @('--project-directory', $dockerDir)
        foreach ($f in $combo) { $composeArgs += '-f'; $composeArgs += $f }
        & docker compose @composeArgs --env-file .env config --quiet
        if ($LASTEXITCODE -ne 0) {
            Write-Host "FAIL compose: $($combo -join ', ')"
            exit 1
        }
        Write-Host "PASS compose: $($combo[-1])"
    }

    $searxngArgs = @(
        '--project-directory', $dockerDir,
        '-f', 'compose/base.yml',
        '-f', 'compose/core-bundled.yml',
        '-f', 'compose/searxng.yml',
        '--env-file', '.env',
        'config'
    )
    $rendered = & docker compose @searxngArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'FAIL searxng compose config render'
        exit 1
    }
    $expectedConfig = (Join-Path $dockerDir 'volumes\searxng\config').Replace('\', '/')
    $wrongConfig = (Join-Path $dockerDir 'compose\volumes\searxng\config').Replace('\', '/')
    $normalized = ($rendered -join "`n").Replace('\', '/')
    if ($normalized -notmatch [regex]::Escape($expectedConfig)) {
        Write-Host "FAIL searxng bind must resolve under docker/volumes/searxng/config (got wrong project root?)"
        exit 1
    }
    if ($normalized -match [regex]::Escape($wrongConfig)) {
        Write-Host 'FAIL searxng bind incorrectly resolves under compose/volumes/'
        exit 1
    }
    Write-Host 'PASS searxng bind path resolves to docker/volumes/searxng'
}
finally {
    Pop-Location
}

Write-Host 'All installer validation checks passed.'
