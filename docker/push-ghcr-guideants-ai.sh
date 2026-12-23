#!/usr/bin/env bash
set -euo pipefail

OWNER="elumenotion"
REGISTRY="ghcr.io"
COMPOSE_TAG="main"
RELEASE_TAG=""
USERNAME="${GHCR_USERNAME:-}"
TOKEN="${CR_PAT:-${GHCR_PAT:-${GITHUB_TOKEN:-}}}"
SKIP_LOGIN=false
DRY_RUN=false

usage() {
  cat <<'EOF'
Usage: push-ghcr-guideants-ai.sh [options]

Options:
  --owner <owner>          GHCR owner (default: elumenotion)
  --registry <registry>    Registry hostname (default: ghcr.io)
  --compose-tag <tag>      Compose tag (default: main)
  --release-tag <tag>      Optional immutable release tag (for example: v1.2.3)
  --username <username>    GHCR username (default: GHCR_USERNAME | GITHUB_ACTOR | git credential | token login)
  --token <token>          GHCR token (default: CR_PAT | GHCR_PAT | GITHUB_TOKEN | git credential)
  --skip-login             Skip docker login
  --dry-run                Print docker commands only
  -h, --help               Show help
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --owner)
      OWNER="${2:-}"
      shift 2
      ;;
    --registry)
      REGISTRY="${2:-}"
      shift 2
      ;;
    --compose-tag)
      COMPOSE_TAG="${2:-}"
      shift 2
      ;;
    --release-tag)
      RELEASE_TAG="${2:-}"
      shift 2
      ;;
    --username)
      USERNAME="${2:-}"
      shift 2
      ;;
    --token)
      TOKEN="${2:-}"
      shift 2
      ;;
    --skip-login)
      SKIP_LOGIN=true
      shift
      ;;
    --dry-run)
      DRY_RUN=true
      shift
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "Invalid argument: $1" >&2
      usage
      exit 1
      ;;
  esac
done

docker_cmd() {
  if [[ "$DRY_RUN" == "true" ]]; then
    echo "[dry-run] docker $*"
    return 0
  fi

  local max_attempts=1
  if [[ "${1:-}" == "push" || "${1:-}" == "buildx" ]]; then
    max_attempts=3
  fi

  local attempt
  for ((attempt = 1; attempt <= max_attempts; attempt++)); do
    if docker "$@"; then
      return 0
    fi

    if (( attempt < max_attempts )); then
      echo "Warning: docker command failed (attempt $attempt of $max_attempts): docker $*. Retrying in 15 seconds..." >&2
      sleep 15
    fi
  done

  echo "docker command failed: docker $*" >&2
  return 1
}

get_github_login_from_token() {
  local token="$1"
  [[ -n "$token" ]] || return 1

  if command -v curl >/dev/null 2>&1; then
    local login response
    response="$(
      curl -fsS \
        -H "Authorization: Bearer $token" \
        -H "Accept: application/vnd.github+json" \
        -H "User-Agent: GuideAnts-GHCR-Push" \
        https://api.github.com/user 2>/dev/null || true
    )"
    login="$(printf '%s\n' "$response" | sed -n 's/.*"login"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | head -n 1)"
    [[ -n "$login" ]] && { echo "$login"; return 0; }
  fi

  return 1
}

load_github_credential() {
  local credential line key value
  credential="$(printf 'protocol=https\nhost=github.com\n\n' | git credential fill 2>/dev/null || true)"
  [[ -n "$credential" ]] || return 1

  while IFS= read -r line; do
    key="${line%%=*}"
    value="${line#*=}"
    case "$key" in
      username) GIT_CREDENTIAL_USERNAME="$value" ;;
      password) GIT_CREDENTIAL_PASSWORD="$value" ;;
    esac
  done <<< "$credential"

  [[ -n "${GIT_CREDENTIAL_USERNAME:-}" || -n "${GIT_CREDENTIAL_PASSWORD:-}" ]]
}

get_default_ghcr_username() {
  if [[ -n "${GHCR_USERNAME:-}" ]]; then
    echo "$GHCR_USERNAME"
    return 0
  fi

  if [[ -n "${GITHUB_ACTOR:-}" ]]; then
    echo "$GITHUB_ACTOR"
    return 0
  fi

  if [[ -n "${GIT_CREDENTIAL_USERNAME:-}" ]]; then
    echo "$GIT_CREDENTIAL_USERNAME"
    return 0
  fi

  get_github_login_from_token "$TOKEN"
}

get_latest_variant_image() {
  local variant="$1"
  local pattern
  case "$variant" in
    cpu) pattern='^cpu-([0-9]{5}\.[0-9]{4})$' ;;
    cuda13) pattern='^cuda13-([0-9]{5}\.[0-9]{4})$' ;;
    rocm) pattern='^rocm-([0-9]{5}\.[0-9]{4})$' ;;
    slim) pattern='^slim-([0-9]{5}\.[0-9]{4})$' ;;
    vulkan) pattern='^vulkan-([0-9]{5}\.[0-9]{4})$' ;;
    spark) pattern='^spark-([0-9]{5}\.[0-9]{4})$' ;;
    *) echo "Unsupported variant: $variant" >&2; return 1 ;;
  esac

  local rows
  rows="$(docker image ls guideants-ai --format '{{.Repository}}|{{.Tag}}' || true)"
  [[ -n "$rows" ]] || { echo "Unable to enumerate local guideants-ai images." >&2; return 1; }

  local best_sort=-1
  local best_source=""
  local best_build=""
  local row repo tag build sort_key

  while IFS= read -r row; do
    [[ -z "$row" ]] && continue
    repo="${row%%|*}"
    tag="${row#*|}"
    [[ -n "$tag" && "$tag" != "<none>" ]] || continue
    if [[ "$tag" =~ $pattern ]]; then
      build="${BASH_REMATCH[1]}"
      sort_key="${build/./}"
      if (( 10#$sort_key > best_sort )); then
        best_sort=$((10#$sort_key))
        best_source="${repo}:${tag}"
        best_build="$build"
      fi
    fi
  done <<< "$rows"

  if [[ -z "$best_source" ]]; then
    echo "No local guideants-ai:${variant}-* image found. Build that variant first with docker/build/build_guideants_ai.sh." >&2
    return 1
  fi

  echo "${best_source}|${best_build}"
}

get_image_arch() {
  docker image inspect "$1" --format '{{.Architecture}}' 2>/dev/null || true
}

get_local_image_ref() {
  local repository="$1"
  local tag="${2:-latest}"
  local missing_message="$3"
  local rows row repo row_tag

  rows="$(docker image ls "$repository" --format '{{.Repository}}|{{.Tag}}' || true)"
  [[ -n "$rows" ]] || { echo "Unable to enumerate local image '$repository'." >&2; return 1; }

  while IFS= read -r row; do
    [[ -z "$row" ]] && continue
    repo="${row%%|*}"
    row_tag="${row#*|}"
    if [[ "${repo,,}" == "${repository,,}" && "${row_tag,,}" == "${tag,,}" ]]; then
      echo "${repo}:${row_tag}"
      return 0
    fi
  done <<< "$rows"

  echo "$missing_message" >&2
  return 1
}

[[ -n "$OWNER" ]] || { echo "Unable to determine GHCR owner. Pass --owner (for example: --owner elumenotion)." >&2; exit 1; }
OWNER="${OWNER,,}"

if [[ "$SKIP_LOGIN" != "true" ]]; then
  GIT_CREDENTIAL_USERNAME=""
  GIT_CREDENTIAL_PASSWORD=""
  if [[ -z "$USERNAME" || -z "$TOKEN" ]]; then
    load_github_credential || true
  fi

  if [[ -z "$USERNAME" ]]; then
    USERNAME="$(get_default_ghcr_username || true)"
  fi

  if [[ -z "$TOKEN" && -n "$GIT_CREDENTIAL_PASSWORD" ]]; then
    TOKEN="$GIT_CREDENTIAL_PASSWORD"
  fi

  [[ -n "$USERNAME" ]] || { echo "GHCR username is required. Pass --username, set GHCR_USERNAME / GITHUB_ACTOR, or sign in through git credential manager." >&2; exit 1; }
  [[ -n "$TOKEN" ]] || { echo "GHCR token is required. Pass --token, set CR_PAT / GHCR_PAT / GITHUB_TOKEN, or sign in through git credential manager." >&2; exit 1; }

  if [[ "$DRY_RUN" == "true" ]]; then
    echo "[dry-run] docker login $REGISTRY -u $USERNAME --password-stdin"
  else
    printf "%s" "$TOKEN" | docker login "$REGISTRY" -u "$USERNAME" --password-stdin
  fi
fi

# Credential gate: verify the registry credentials actually work before
# pushing anything. A dead credential helper (e.g. docker-credential-desktop
# in a session without a logon) must fail here with its real error, not
# silently after expensive builds. Probe uses `docker manifest inspect`,
# which works headless/over SSH where buildx imagetools inspect fails on
# credential helpers.
if [[ "$DRY_RUN" != "true" ]]; then
  if ! cred_probe="$(docker manifest inspect "$REGISTRY/$OWNER/guideants-ai-cpu:latest" 2>&1)"; then
    echo "Registry credential check failed for $REGISTRY (cannot inspect an existing tag):" >&2
    printf '%s\n' "$cred_probe" >&2
    exit 1
  fi
fi

# Every AI backend is required: a missing local image fails the run
# immediately with the build instruction, instead of silently skipping
# a variant (parity with push-ghcr-guideants-ai.ps1, which fails at the
# end and never prints Done. for a partial push).
declare -A variant_info
for variant in cpu cuda13 rocm slim vulkan spark; do
  variant_info[$variant]="$(get_latest_variant_image "$variant")" || exit 1
done

targets=()
for variant in cpu cuda13 rocm slim vulkan spark; do
  IFS='|' read -r source_ref build_tag <<< "${variant_info[$variant]}"
  case "$variant" in
    cpu)    package=guideants-ai-cpu ;;
    cuda13) package=guideants-ai-cuda13 ;;
    rocm)   package=guideants-ai-rocm ;;
    slim)   package=guideants-ai-slim ;;
    vulkan) package=guideants-ai-vulkan ;;
    spark)  package=guideants-ai-spark ;;
  esac
  targets+=("$variant|$package|$source_ref|$build_tag")
done

# Support-image tags are derived from the cpu build tag.
CPU_BUILD="${variant_info[cpu]#*|}"

# Multi-arch variant policy: the cpu/cuda13/slim/vulkan Dockerfiles are arch-aware
# (pwsh tarball via TARGETPLATFORM) and publish multi-arch manifests, matching
# publish-guideants-ai-images.yml. rocm stays amd64-only (upstream ROCm sources are
# amd64-only) and spark is arm64-only (DGX Spark / GB10). Retagging a local
# single-arch image onto the shared tags would clobber the multi-arch index, so
# these variants are BUILT multi-arch here (buildx --push, same as CI) instead of
# retagged from the local image.
multi_arch_variants=(cpu cuda13 slim vulkan)

variant_platforms() {
  case "$1" in
    cpu|cuda13|slim|vulkan) echo "linux/amd64,linux/arm64" ;;
    rocm) echo "linux/amd64" ;;
    spark) echo "linux/arm64" ;;
    *) return 1 ;;
  esac
}

variant_dockerfile() {
  case "$1" in
    cpu) echo Dockerfile.cpu ;;
    cuda13) echo Dockerfile.cuda ;;
    slim) echo Dockerfile.slim ;;
    vulkan) echo Dockerfile.vulkan ;;
    rocm) echo Dockerfile.rocm ;;
    spark) echo Dockerfile.cuda-spark ;;
    *) return 1 ;;
  esac
}

variant_target() {
  case "$1" in
    cpu) echo final-cpu ;;
    cuda13) echo final-cuda13 ;;
    slim) echo final-slim ;;
    vulkan) echo final-vulkan ;;
    rocm) echo final-rocm ;;
    spark) echo final-cuda-spark ;;
    *) return 1 ;;
  esac
}

variant_deps_target() {
  case "$1" in
    cpu) echo deps-cpu ;;
    cuda13) echo deps-cuda13 ;;
    slim) echo deps-slim ;;
    vulkan) echo deps-vulkan ;;
    rocm) echo deps-rocm ;;
    spark) echo deps-cuda-spark ;;
    *) return 1 ;;
  esac
}

variant_deps_image_arg() {
  case "$1" in
    cpu) echo GA_DEPS_CPU_IMAGE ;;
    cuda13) echo GA_DEPS_CUDA13_IMAGE ;;
    slim) echo GA_DEPS_SLIM_IMAGE ;;
    vulkan) echo GA_DEPS_VULKAN_IMAGE ;;
    rocm) echo GA_DEPS_ROCM_IMAGE ;;
    spark) echo GA_DEPS_CUDA_SPARK_IMAGE ;;
    *) return 1 ;;
  esac
}

variant_requirements() {
  case "$1" in
    cpu) echo "build/Sandboxes/python311TorchCPU/requirements.txt" ;;
    cuda13) echo "build/Sandboxes/python311TorchCUDA/requirements.txt" ;;
    slim) echo "build/Sandboxes/python311Slim/requirements.txt" ;;
    vulkan) echo "build/Sandboxes/python311TorchVulkan/requirements.txt" ;;
    rocm) echo "build/Sandboxes/python311TorchROCM/requirements.txt" ;;
    spark) echo "build/Sandboxes/python311TorchCUDA/requirements.spark.txt" ;;
    *) return 1 ;;
  esac
}

# Upstream llama.cpp server images: single source of truth is
# build/lib/llama-cpp-images.ini (shared with build_guideants_ai.sh and
# push-ghcr-guideants-ai.ps1).
get_llama_cpp_image() {
  local backend="$1"
  local ini="$SCRIPT_DIR/build/lib/llama-cpp-images.ini"
  [[ -f "$ini" ]] || { echo "llama.cpp image registry not found at $ini" >&2; exit 1; }
  local line key value in_section=0
  while IFS= read -r line || [[ -n "$line" ]]; do
    line="${line#"${line%%[![:space:]]*}"}"   # ltrim
    line="${line%"${line##*[![:space:]]}"}"   # rtrim
    [[ -z "$line" || "$line" == ';'* || "$line" == '#'* ]] && continue
    if [[ "$line" == \[*\] ]]; then
      if [[ "$line" == "[llama-cpp-images]" ]]; then in_section=1; else in_section=0; fi
      continue
    fi
    (( in_section )) || continue
    [[ "$line" == *=* ]] || continue
    key="${line%%=*}"
    value="${line#*=}"
    key="${key%"${key##*[![:space:]]}"}"
    value="${value#"${value%%[![:space:]]*}"}"
    value="${value%"${value##*[![:space:]]}"}"
    if [[ "$key" == "$backend" && -n "$value" ]]; then
      printf '%s' "$value"
      return 0
    fi
  done < "$ini"
  echo "No llama.cpp image defined for backend '$backend' in $ini" >&2
  return 1
}

# Stage the build context the same way build_guideants_ai.sh does: host-published
# ScriptExecutionAgent (IL, arch-neutral) + the variant's sandbox requirements.txt
# copied in as requirements.txt.
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
GUIDEANTS_AI_CONTEXT="$SCRIPT_DIR/build/guideants-ai"
SCRIPT_AGENT_PROJECT="$REPO_ROOT/src/server/ScriptExecutionAgent"
[[ -d "$SCRIPT_AGENT_PROJECT" ]] || { echo "ScriptExecutionAgent directory not found at $SCRIPT_AGENT_PROJECT" >&2; exit 1; }

echo "Publishing ScriptExecutionAgent (host publish, IL is arch-neutral)..."
PUBLISH_OUTPUT="$REPO_ROOT/docker/.build-state/scriptexecutionagent-push-ghcr-publish"
rm -rf "$PUBLISH_OUTPUT"
(
  cd "$SCRIPT_AGENT_PROJECT"
  dotnet restore
  dotnet publish -c Release -o "$PUBLISH_OUTPUT"
)

AGENT_DEST="$GUIDEANTS_AI_CONTEXT/ScriptExecutionAgent"
rm -rf "$AGENT_DEST"
cp -R "$PUBLISH_OUTPUT/." "$AGENT_DEST/"

cleanup_push_staging() {
  rm -rf "$AGENT_DEST"
  rm -f "$GUIDEANTS_AI_CONTEXT/requirements.txt"
}
trap cleanup_push_staging EXIT

invoke_variant_multi_arch_build() {
  local variant="$1"; shift
  local tags=("$@")
  local platforms dockerfile requirements_src req_dest deps_tag llama_cpp_image

  platforms="$(variant_platforms "$variant")" || { echo "Unknown variant: $variant" >&2; exit 1; }
  dockerfile="$GUIDEANTS_AI_CONTEXT/$(variant_dockerfile "$variant")"
  [[ -f "$dockerfile" ]] || { echo "Dockerfile not found at $dockerfile" >&2; exit 1; }

  requirements_src="$SCRIPT_DIR/$(variant_requirements "$variant")"
  [[ -f "$requirements_src" ]] || { echo "Requirements file not found at $requirements_src" >&2; exit 1; }
  req_dest="$GUIDEANTS_AI_CONTEXT/requirements.txt"
  cp "$requirements_src" "$req_dest"

  local cache_dir="$REPO_ROOT/docker/.build-state/push-buildx-cache-$variant"
  mkdir -p "$cache_dir"

  llama_cpp_image="$(get_llama_cpp_image "$variant")"

  deps_tag="$REGISTRY/$OWNER/guideants-ai-deps:$(variant_deps_target "$variant")-push"
  docker_cmd buildx build --platform "$platforms" --push \
    --cache-from "type=local,src=$cache_dir" \
    --cache-to "type=local,dest=$cache_dir,mode=max" \
    --build-arg "GA_LLAMA_CPP_IMAGE=$llama_cpp_image" \
    --target "$(variant_deps_target "$variant")" \
    -t "$deps_tag" \
    -f "$dockerfile" \
    "$GUIDEANTS_AI_CONTEXT"

  local build_args=(buildx build --platform "$platforms" --push
    --cache-from "type=local,src=$cache_dir"
    --cache-to "type=local,dest=$cache_dir,mode=max"
    --build-arg "GA_LLAMA_CPP_IMAGE=$llama_cpp_image"
    --build-arg "$(variant_deps_image_arg "$variant")=$deps_tag"
    --target "$(variant_target "$variant")")
  local tag
  for tag in "${tags[@]}"; do
    build_args+=(-t "$tag")
  done
  build_args+=(-f "$dockerfile" "$GUIDEANTS_AI_CONTEXT")
  docker_cmd "${build_args[@]}"
}

# Checkpoint: true when the tag resolves in the registry. The caller checks
# only the release tag - a previous release of identical content does not
# satisfy this one. Uses `docker manifest inspect` (not buildx imagetools
# inspect), which works headless/over SSH where the credential helper has
# no logon session.
test_remote_tag_exists() {
  local image_ref="$1"
  [[ "$DRY_RUN" == "true" ]] && return 1
  docker manifest inspect "$image_ref" >/dev/null 2>&1
}

failed_backends=()

for target in "${targets[@]}"; do
  IFS='|' read -r variant package source_ref build_tag <<< "$target"
  build_ref="$REGISTRY/$OWNER/$package:$build_tag"
  latest_ref="$REGISTRY/$OWNER/$package:latest"
  compose_ref="$REGISTRY/$OWNER/$package:$COMPOSE_TAG"

  echo
  echo "Pushing $variant image"
  echo "  Source:      $source_ref"
  echo "  Build tag:   $build_ref"
  echo "  Compose tag: $compose_ref"
  if [[ -n "$RELEASE_TAG" ]]; then
    release_ref="$REGISTRY/$OWNER/$package:$RELEASE_TAG"
    echo "  Release tag: $release_ref"
  fi
  echo "  Latest tag:  $latest_ref"

  # Checkpoint: the release tag is the only thing that matters. If it already
  # resolves, this release was pushed - skip. Any other tag being present is
  # irrelevant.
  if [[ -n "${release_ref:-}" ]]; then checkpoint_ref="$release_ref"; else checkpoint_ref="$build_ref"; fi
  if test_remote_tag_exists "$checkpoint_ref"; then
    echo "  Already pushed; skipping $variant."
    continue
  fi

  is_multi_arch=false
  for v in "${multi_arch_variants[@]}"; do
    [[ "$variant" == "$v" ]] && is_multi_arch=true
  done

  if ! (
    if [[ "$is_multi_arch" == "true" ]]; then
      # Build multi-arch directly (buildx --push); retagging a local
      # single-arch image here would clobber the multi-arch index.
      tags=("$build_ref" "$compose_ref" "$latest_ref")
      [[ -n "$RELEASE_TAG" ]] && tags+=("$release_ref")
      invoke_variant_multi_arch_build "$variant" "${tags[@]}"
    else
      docker_cmd tag "$source_ref" "$build_ref"
      docker_cmd push "$build_ref"
      docker_cmd tag "$source_ref" "$compose_ref"
      docker_cmd push "$compose_ref"
      if [[ -n "$RELEASE_TAG" ]]; then
        docker_cmd tag "$source_ref" "$release_ref"
        docker_cmd push "$release_ref"
      fi
      docker_cmd tag "$source_ref" "$latest_ref"
      docker_cmd push "$latest_ref"
    fi
  ); then
    echo "Failed to push $variant." >&2
    exit 1
  fi
done

# --- Architecture-aware support-image push -------------------------------------
# Support images are still single-arch builds, so shared mutable tags must stay
# arch-consistent: amd64 stacks consume them with pull_policy: always, and arm64
# (spark) builds get arch-suffixed tags only, so neither stack can clobber the
# other's tags. The arch check is a hard guard: it refuses to push an image under
# tags owned by the other arch.
push_support_image() {
  local name="$1" local_repo="$2" package="$3" amd64_tags="$4" arm64_tags="$5" missing_message="$6"
  local amd64_ref arm64_ref
  amd64_ref="$(get_local_image_ref "$local_repo" 'latest' 'not-found' 2>/dev/null || true)"
  arm64_ref="$(get_local_image_ref "$local_repo" 'arm64'  'not-found' 2>/dev/null || true)"

  if [[ -z "$amd64_ref" && -z "$arm64_ref" ]]; then
    echo "$missing_message" >&2
    exit 1
  fi

  local pair_arch pair_tags source_ref
  for pair in "amd64|$amd64_tags|$amd64_ref" "arm64|$arm64_tags|$arm64_ref"; do
    IFS='|' read -r pair_arch pair_tags source_ref <<< "$pair"
    [[ -z "$source_ref" || -z "$pair_tags" ]] && continue
    local arch
    arch="$(get_image_arch "$source_ref")"
    if [[ "$arch" != "$pair_arch" ]]; then
      echo "Local '$source_ref' is '$arch' but was selected as the $pair_arch source for $package." >&2
      echo "Refusing to push: this would publish a $arch image under $pair_arch-owned tags." >&2
      exit 1
    fi
    echo
    echo "Pushing $name image ($arch)"
    echo "  Source:      $source_ref"
    IFS=',' read -ra tags_arr <<< "$pair_tags"
    for tag in "${tags_arr[@]}"; do
      local target_ref="$REGISTRY/$OWNER/$package:$tag"
      echo "  Target tag:  $target_ref"
      docker_cmd tag "$source_ref" "$target_ref"
      docker_cmd push "$target_ref"
    done
  done
}

plantuml_amd64_tags="$CPU_BUILD,1.2025.2,$COMPOSE_TAG,latest${RELEASE_TAG:+,$RELEASE_TAG}"
mssql_amd64_tags="$CPU_BUILD,$COMPOSE_TAG,latest${RELEASE_TAG:+,$RELEASE_TAG}"
searxng_amd64_tags="$CPU_BUILD,$COMPOSE_TAG,latest${RELEASE_TAG:+,$RELEASE_TAG}"
webapi_slim_amd64_tags="$CPU_BUILD,$COMPOSE_TAG,latest${RELEASE_TAG:+,$RELEASE_TAG}"
webapi_mssql_amd64_tags="$CPU_BUILD,$COMPOSE_TAG,latest${RELEASE_TAG:+,$RELEASE_TAG}"
plantuml_arm64_tags="1.2025.2-arm64,$COMPOSE_TAG-arm64,latest-arm64${RELEASE_TAG:+,$RELEASE_TAG-arm64}"
searxng_arm64_tags="$COMPOSE_TAG-arm64,latest-arm64${RELEASE_TAG:+,$RELEASE_TAG-arm64}"

# Support pushes are fatal: a failed support push ends the run with the
# real error (set -e), never warn-and-continue.
push_support_image 'plantuml' 'plantuml-1.2025.2' 'guideants-plantuml' \
  "$plantuml_amd64_tags" \
  "$plantuml_arm64_tags" \
  "No local guideants-plantuml image found. Build it first with docker/build/build_support_images.sh."

push_support_image 'mssql' 'mssql2025-express-fts' 'mssql2025-express-fts' \
  "$mssql_amd64_tags" \
  "" \
  "No local mssql2025-express-fts:latest image found. Build it first with docker/build/build_support_images.sh."

push_support_image 'searxng' 'guideants-searxng' 'guideants-searxng' \
  "$searxng_amd64_tags" \
  "$searxng_arm64_tags" \
  "No local guideants-searxng image found. Build it first with docker/build/build_support_images.sh."

push_support_image 'webapi-ui-slim' 'guideants-webapi-ui-slim' 'guideants-webapi-ui-slim' \
  "$webapi_slim_amd64_tags" \
  "" \
  "No local guideants-webapi-ui-slim image found. Build it first with docker/build/build_webapi_ui.sh --flavor Slim --no-recreate."

push_support_image 'webapi-ui-mssql' 'guideants-webapi-ui-mssql' 'guideants-webapi-ui-mssql' \
  "$webapi_mssql_amd64_tags" \
  "" \
  "No local guideants-webapi-ui-mssql image found. Build it first with docker/build/build_webapi_ui.sh --flavor Mssql --no-recreate."

echo
echo
if [[ "${#failed_backends[@]}" -gt 0 ]]; then
  echo "Push completed with failures: ${failed_backends[*]}. Re-running only retries the failed ones (already-pushed build tags are skipped)." >&2
  exit 1
fi
echo "Done. Pushed AI images (cpu, cuda13, rocm, slim, vulkan, spark) plus PlantUML, MSSQL FTS, SearXNG, and Web API UI (slim, mssql) images to GHCR owner '$OWNER'."
