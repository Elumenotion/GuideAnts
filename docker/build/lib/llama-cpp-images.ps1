# Single source of truth for upstream llama.cpp server base images:
# lib/llama-cpp-images.ini. Shared by build_guideants_ai.ps1,
# push-ghcr-guideants-ai.ps1 (and build_guideants_ai.sh via its own reader).

function Get-LlamaCppImage {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Backend,

        [Parameter(Mandatory = $true)]
        [string]$IniPath
    )

    if (-not (Test-Path $IniPath)) {
        throw "llama.cpp image registry not found at $IniPath"
    }
    $images = @{}
    $section = $null
    foreach ($line in Get-Content -Path $IniPath) {
        $trimmed = $line.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed) -or $trimmed.StartsWith(';') -or $trimmed.StartsWith('#')) {
            continue
        }
        if ($trimmed -match '^\[(.+)\]$') {
            $section = $Matches[1]
            continue
        }
        if ($section -ne 'llama-cpp-images') {
            continue
        }
        $idx = $trimmed.IndexOf('=')
        if ($idx -lt 1) {
            continue
        }
        $key = $trimmed.Substring(0, $idx).Trim()
        $value = $trimmed.Substring($idx + 1).Trim()
        if ($value) {
            $images[$key] = $value
        }
    }
    if (-not $images.ContainsKey($Backend)) {
        throw "No llama.cpp image defined for backend '$Backend' in $IniPath"
    }
    return $images[$Backend]
}
