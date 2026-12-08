# Local-mode image resolution: writes docker-compose.local-images.generated.yml (dot-sourced by guideants-launcher.ps1).
# Requires installer-wizard.ps1 to be dot-sourced first. Compatible with Windows PowerShell 5.1.

# Value of Name from the process environment, else EnvFile, with one pair of matching quotes stripped.
function Get-InstallerLocalImageValue {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [string]$EnvFile = ''
    )
    $v = [Environment]::GetEnvironmentVariable($Name)
    if ([string]::IsNullOrEmpty($v) -and -not [string]::IsNullOrWhiteSpace($EnvFile)) {
        $v = Get-InstallerStateValue -StateFile $EnvFile -Key $Name
        # Match bash installer_state_get and compose: drop an inline comment, then trim.
        if ($null -ne $v) {
            $v = [string]$v
            $hash = $v.IndexOf('#')
            if ($hash -ge 0) { $v = $v.Substring(0, $hash) }
            $v = $v.Trim()
        }
    }
    if ($null -eq $v) { return '' }
    $v = [string]$v
    if ($v.Length -ge 2) {
        $first = $v[0]
        $last = $v[$v.Length - 1]
        if (($first -eq '"' -and $last -eq '"') -or ($first -eq "'" -and $last -eq "'")) {
            $v = $v.Substring(1, $v.Length - 2)
        }
    }
    return $v
}

# True when Ref is the value of the process environment variable Name (one pair of matching quotes stripped).
function Test-InstallerLocalImageFromShell {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][string]$Ref
    )
    $v = [Environment]::GetEnvironmentVariable($Name)
    if ([string]::IsNullOrEmpty($v)) { return $false }
    if ($v.Length -ge 2) {
        $first = $v[0]
        $last = $v[$v.Length - 1]
        if (($first -eq '"' -and $last -eq '"') -or ($first -eq "'" -and $last -eq "'")) {
            $v = $v.Substring(1, $v.Length - 2)
        }
    }
    return ($v -eq $Ref)
}

function Get-InstallerLocalImageAiKey {
    param([Parameter(Mandatory = $true)][string]$AiBackend)
    switch ($AiBackend) {
        'cpu' { return 'GA_AI_CPU_IMAGE' }
        'cuda13' { return 'GA_AI_CUDA_IMAGE' }
        'rocm' { return 'GA_AI_ROCM_IMAGE' }
        'slim' { return 'GA_AI_SLIM_IMAGE' }
        'vulkan' { return 'GA_AI_VULKAN_IMAGE' }
    }
    return ''
}

# Candidate refs for Service in priority order. Nothing for unmanaged services.
# Optional Flavor (slim|full) limits guideants-webapi-ui (non-bundled) to that flavor's candidates.
function Get-InstallerLocalImageCandidates {
    param(
        [Parameter(Mandatory = $true)][string]$Service,
        [Parameter(Mandatory = $true)][string]$DbKey,
        [string]$AiBackend = 'none',
        [string]$EnvFile = '',
        [string]$Flavor = ''
    )

    # Each entry is a variable name and a default ref; the variable wins when set.
    $entries = @()
    switch ($Service) {
        'guideants-webapi-ui' {
            if ($DbKey -eq 'bundled') {
                $entries = @(@('GA_WEBAPI_UI_MSSQL_IMAGE', ''), @('', 'guideants-webapi-ui-mssql:latest'))
            }
            else {
                $slim = @(@('GA_WEBAPI_UI_SLIM_IMAGE', ''), @('', 'guideants-webapi-ui-slim:latest'))
                $full = @(@('GA_WEBAPI_UI_IMAGE', ''), @('', 'guideants-webapi-ui:latest'))
                if ($Flavor -eq 'slim') { $entries = $slim }
                elseif ($Flavor -eq 'full') { $entries = $full }
                else { $entries = @($slim + $full) }
            }
        }
        'guideants-ai' {
            $entries = @(@((Get-InstallerLocalImageAiKey -AiBackend $AiBackend), ''), @('', "guideants-ai:$AiBackend-latest"))
        }
        'searxng' { $entries = @(@('GA_SEARXNG_IMAGE', ''), @('', 'guideants-searxng:latest')) }
        'plantuml' { $entries = @(@('GA_PLANTUML_IMAGE', ''), @('', 'plantuml-1.2025.2:latest')) }
        'mssql-express' { $entries = @(@('GA_MSSQL_IMAGE', ''), @('', 'mssql2025-express-fts:latest')) }
        default { return @() }
    }

    $result = New-Object System.Collections.Generic.List[string]
    foreach ($entry in $entries) {
        $name = [string]$entry[0]
        $default = [string]$entry[1]
        if ($name -ne '') { $v = Get-InstallerLocalImageValue -Name $name -EnvFile $EnvFile } else { $v = $default }
        # Keep the first occurrence only (the shipped .env repeats the default names).
        if (-not [string]::IsNullOrEmpty($v) -and -not $result.Contains($v)) { $result.Add($v) | Out-Null }
    }
    return $result.ToArray()
}

function Get-InstallerLocalImageBuildHint {
    param(
        [Parameter(Mandatory = $true)][string]$Service,
        [Parameter(Mandatory = $true)][string]$DbKey,
        [string]$AiBackend = 'none'
    )
    switch ($Service) {
        'guideants-webapi-ui' {
            if ($DbKey -eq 'bundled') { return './docker/build/build_webapi_ui.sh --flavor Mssql' }
            return './docker/build/build_webapi_ui.sh'
        }
        'guideants-ai' { return "./docker/build/build_guideants_ai.sh --backend $AiBackend" }
    }
    return ''
}

# First non-empty line of `docker image inspect --format <Format> <Image>`, or $null when the image is absent.
function Get-InstallerLocalImageInspect {
    param(
        [Parameter(Mandatory = $true)][string]$Image,
        [Parameter(Mandatory = $true)][string]$Format
    )
    $r = Invoke-InstallerDockerCapture -FilePath 'docker' -ArgumentList @('image', 'inspect', '--format', $Format, $Image) -IgnoreErrors
    if ($null -eq $r -or $r.ExitCode -ne 0) { return $null }
    foreach ($line in @($r.Output)) {
        $s = ([string]$line).Trim()
        if ($s -ne '') { return $s }
    }
    return $null
}

function Get-InstallerLocalImagePlatform {
    param([Parameter(Mandatory = $true)][string]$Image)
    return (Get-InstallerLocalImageInspect -Image $Image -Format '{{.Os}}/{{.Architecture}}')
}

function Get-InstallerLocalImageCreated {
    param([Parameter(Mandatory = $true)][string]$Image)
    return (Get-InstallerLocalImageInspect -Image $Image -Format '{{.Created}}')
}

# First existing ref among Candidates: @{ Image; Platform }, or $null when none exists.
function Find-InstallerFirstLocalImage {
    param([string[]]$Candidates = @())
    foreach ($ref in $Candidates) {
        $plat = Get-InstallerLocalImagePlatform -Image $ref
        if (-not [string]::IsNullOrEmpty($plat)) {
            return [pscustomobject]@{ Image = $ref; Platform = $plat }
        }
    }
    return $null
}

function Get-InstallerLocalImageCreatedKey {
    param([string]$Created)
    if ([string]::IsNullOrEmpty($Created)) { return '' }
    if ($Created.Length -gt 19) { return $Created.Substring(0, 19) }
    return $Created
}

# Resolves every active managed service to a local image. Writes nothing; returns objects with Service, Image, Platform.
# Strict misses are collected and reported together through Invoke-InstallerStop.
function Resolve-InstallerLocalImages {
    param(
        [Parameter(Mandatory = $true)][string]$DbKey,
        [string]$AiBackend = 'none',
        [string[]]$Components = @(),
        [string]$EnvFile = ''
    )

    $resolved = New-Object System.Collections.Generic.List[object]
    $misses = New-Object System.Collections.Generic.List[string]
    $active = @(Get-InstallerActiveServices -DbLayout $DbKey -AiBackend $AiBackend -Components $Components)

    foreach ($svc in $active) {
        $cands = @(Get-InstallerLocalImageCandidates -Service $svc -DbKey $DbKey -AiBackend $AiBackend -EnvFile $EnvFile)
        if ($cands.Count -eq 0) { continue }

        $pick = $null
        if ($svc -eq 'guideants-webapi-ui' -and $DbKey -ne 'bundled') {
            # Slim and Full are separate flavors: pick each one's image, then the more recently built flavor wins (tie: Slim).
            $slimCands = @(Get-InstallerLocalImageCandidates -Service $svc -DbKey $DbKey -AiBackend $AiBackend -EnvFile $EnvFile -Flavor 'slim')
            $fullCands = @(Get-InstallerLocalImageCandidates -Service $svc -DbKey $DbKey -AiBackend $AiBackend -EnvFile $EnvFile -Flavor 'full')
            $slim = Find-InstallerFirstLocalImage -Candidates $slimCands
            $full = Find-InstallerFirstLocalImage -Candidates $fullCands
            if ($null -ne $slim -and $null -ne $full) {
                # A flavor whose image came from a shell variable outranks one from the env file or a default name; equal rank: newer wins.
                $slimRank = 0
                $fullRank = 0
                if (Test-InstallerLocalImageFromShell -Name 'GA_WEBAPI_UI_SLIM_IMAGE' -Ref $slim.Image) { $slimRank = 1 }
                if (Test-InstallerLocalImageFromShell -Name 'GA_WEBAPI_UI_IMAGE' -Ref $full.Image) { $fullRank = 1 }
                if ($fullRank -gt $slimRank) { $pick = $full }
                elseif ($slimRank -gt $fullRank) { $pick = $slim }
                else {
                    $slimKey = Get-InstallerLocalImageCreatedKey -Created (Get-InstallerLocalImageCreated -Image $slim.Image)
                    $fullKey = Get-InstallerLocalImageCreatedKey -Created (Get-InstallerLocalImageCreated -Image $full.Image)
                    if ([string]::CompareOrdinal($fullKey, $slimKey) -gt 0) { $pick = $full } else { $pick = $slim }
                }
            }
            elseif ($null -ne $slim) { $pick = $slim }
            elseif ($null -ne $full) { $pick = $full }
        }
        else {
            $pick = Find-InstallerFirstLocalImage -Candidates $cands
        }

        if ($null -ne $pick) {
            $resolved.Add([pscustomobject]@{ Service = $svc; Image = $pick.Image; Platform = $pick.Platform }) | Out-Null
            Write-InstallerLog "Using local image $($pick.Image) ($($pick.Platform)) for $svc"
            continue
        }

        $tried = $cands -join ', '
        $hint = Get-InstallerLocalImageBuildHint -Service $svc -DbKey $DbKey -AiBackend $AiBackend
        if (-not [string]::IsNullOrEmpty($hint)) {
            $misses.Add("No local build for $svc (tried: $tried). Build it with: $hint") | Out-Null
        }
        else {
            Write-InstallerWarn "No local build for $svc (tried: $tried); using the published image."
        }
    }

    if ($misses.Count -gt 0) {
        $msg = ($misses.ToArray() -join "`n") + "`nLocal mode needs these images. Build them, or rerun with --compose ghcr."
        Invoke-InstallerStop $msg
    }
    return $resolved.ToArray()
}

# UTF-8 without a BOM, LF line endings (Set-Content -Encoding UTF8 writes a BOM on Windows PowerShell 5.1).
function Write-InstallerLocalImagesOverride {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [object[]]$Resolved = @()
    )
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('# Generated by the GuideAnts installer (--compose local). Rewritten on every local start; do not edit.') | Out-Null
    $lines.Add('services:') | Out-Null
    foreach ($r in $Resolved) {
        $lines.Add("  $($r.Service):") | Out-Null
        $lines.Add("    image: `"$($r.Image)`"") | Out-Null
        $lines.Add("    platform: `"$($r.Platform)`"") | Out-Null
        $lines.Add('    pull_policy: never') | Out-Null
    }
    $text = ($lines.ToArray() -join "`n") + "`n"
    [System.IO.File]::WriteAllText($Path, $text, (New-Object System.Text.UTF8Encoding $false))
}

# Local mode: resolves, writes the override and returns its path. Other modes: deletes a stale file, returns $null.
function Sync-InstallerLocalImagesOverride {
    param(
        [Parameter(Mandatory = $true)][string]$ComposeMode,
        [Parameter(Mandatory = $true)][string]$DockerDir,
        [string]$FileName = 'docker-compose.local-images.generated.yml',
        [string]$DbKey = 'bundled',
        [string]$AiBackend = 'none',
        [string[]]$Components = @(),
        [string]$EnvFile = ''
    )
    $path = Join-Path $DockerDir $FileName
    if ($ComposeMode -ne 'local') {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
        return $null
    }
    $resolved = @(Resolve-InstallerLocalImages -DbKey $DbKey -AiBackend $AiBackend -Components $Components -EnvFile $EnvFile)
    Write-InstallerLocalImagesOverride -Path $path -Resolved $resolved
    return $path
}

# ComposeArgs must already include the generated override.
function Assert-InstallerLocalImagesOverride {
    param(
        [Parameter(Mandatory = $true)][string[]]$ComposeArgs,
        [Parameter(Mandatory = $true)][string]$EnvFile,
        [string]$FileName = 'docker-compose.local-images.generated.yml'
    )
    $envArgs = @(Get-InstallerComposeEnvArgs -EnvFile $EnvFile)
    $r = Invoke-InstallerDockerCapture -FilePath 'docker' -ArgumentList (@('compose') + $ComposeArgs + $envArgs + @('config', '--quiet')) -IgnoreErrors
    if ($r.ExitCode -ne 0) {
        Invoke-InstallerStop "The local images override docker/$FileName is invalid; see docker compose config."
    }
    Write-InstallerLog "Including local images override: $FileName"
}
