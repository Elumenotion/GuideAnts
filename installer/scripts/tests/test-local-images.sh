#!/usr/bin/env bash
# Unit tests for installer/scripts/local-images.sh (local-mode image resolution).
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SCRIPTS="$(dirname "$HERE")"

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

# shellcheck disable=SC1091
source "$SCRIPTS/installer-wizard.sh"
# shellcheck disable=SC1091
source "$SCRIPTS/local-images.sh"

log() { printf '[info] %s\n' "$*"; }
warn() { printf '[warn] %s\n' "$*" >&2; }
fail() { printf '[error] %s\n' "$*" >&2; exit 1; }

ENV_FILE="$tmp/.env"
DOCKER_DIR="$tmp/docker"
DOCKER_CALLS="$tmp/docker-calls.log"
mkdir -p "$DOCKER_DIR"
GEN="$DOCKER_DIR/docker-compose.local-images.generated.yml"

# FAKE_IMAGES: space-separated "ref|os/arch[|created]" entries. FAKE_COMPOSE_RC: exit code for `compose ...`.
installer_docker_fn() {
  printf '%s\n' "$*" >> "$DOCKER_CALLS"
  case "$1" in
    image) local ref="${!#}" e rest plat created
           for e in $FAKE_IMAGES; do
             if [[ "${e%%|*}" == "$ref" ]]; then
               rest="${e#*|}"; plat="${rest%%|*}"; created="2026-01-01T00:00:00Z"
               [[ "$rest" == *"|"* ]] && created="${rest#*|}"
               case "$*" in *.Created*) printf '%s\n' "$created" ;; *) printf '%s\n' "$plat" ;; esac
               return 0
             fi
           done
           return 1 ;;
    compose) return "${FAKE_COMPOSE_RC:-0}" ;;
  esac
  return 0
}

reset_case() {
  unset GA_WEBAPI_UI_SLIM_IMAGE GA_WEBAPI_UI_IMAGE GA_WEBAPI_UI_MSSQL_IMAGE GA_AI_CPU_IMAGE \
    GA_AI_SLIM_IMAGE GA_AI_CUDA_IMAGE GA_AI_ROCM_IMAGE GA_AI_VULKAN_IMAGE GA_SEARXNG_IMAGE GA_PLANTUML_IMAGE GA_MSSQL_IMAGE
  ENV_FILE="$tmp/.env"
  : > "$ENV_FILE"
  : > "$DOCKER_CALLS"
  rm -f "$GEN"
  COMPOSE_MODE=local
  SELECTED_DB_LAYOUT=separate
  SELECTED_DB_PROVIDER=postgres
  SELECTED_AI_BACKEND=cpu
  SELECTED_COMPONENTS=(searxng plantuml)
  COMPOSE_ARGS=(--project-directory "$DOCKER_DIR")
  COMPOSE_ENV_ARGS=(--env-file "$ENV_FILE")
  FAKE_IMAGES=""
  FAKE_COMPOSE_RC=0
  LOCAL_IMAGE_SERVICES=(); LOCAL_IMAGE_REFS=(); LOCAL_IMAGE_PLATFORMS=()
}

# assert_entry SVC REF PLATFORM: the generated file holds the exact four-line block.
assert_entry() {
  local expected
  expected="$(printf '  %s:\n    image: "%s"\n    platform: "%s"\n    pull_policy: never' "$1" "$2" "$3")"
  if ! grep -qxF -- "  $1:" "$GEN" 2>/dev/null \
     || [[ "$(grep -A3 -xF -- "  $1:" "$GEN")" != "$expected" ]]; then
    echo "missing entry for $1 ($2, $3); file:"; cat "$GEN" 2>/dev/null || echo "(no file)"
    echo "--- OUT ---"; echo "$OUT"
    exit 1
  fi
}

ALL_ARM="guideants-webapi-ui-slim:latest|linux/arm64 guideants-ai:cpu-latest|linux/arm64 guideants-searxng:latest|linux/arm64 plantuml-1.2025.2:latest|linux/arm64"
AI_ARM="guideants-ai:cpu-latest|linux/arm64"

OUT=""; RC=0
run_sync() {
  set +e
  OUT="$( (installer_sync_local_images_override; printf '%s\n' "ARGS:${COMPOSE_ARGS[*]}") 2>&1 )"
  RC=$?
  set -e
}
run_case() { # name
  local name="$1"
  if ( reset_case; "$name" ); then
    echo "PASS $name"
  else
    echo "FAIL $name"; exit 1
  fi
}

expect() { # description, command...
  local d="$1"; shift
  if ! "$@"; then echo "assertion failed: $d"; echo "--- OUT ---"; echo "$OUT"; exit 1; fi
}
out_has() { [[ "$OUT" == *"$1"* ]]; }
ref_of() { grep -A1 -xF -- "  $1:" "$GEN" | sed -n 's/^    image: "\(.*\)"$/\1/p'; }

test_all_present() {
  FAKE_IMAGES="$ALL_ARM"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  assert_entry guideants-webapi-ui guideants-webapi-ui-slim:latest linux/arm64
  assert_entry guideants-ai guideants-ai:cpu-latest linux/arm64
  assert_entry searxng guideants-searxng:latest linux/arm64
  assert_entry plantuml plantuml-1.2025.2:latest linux/arm64
  expect "log line" out_has "Using local image guideants-ai:cpu-latest (linux/arm64) for guideants-ai"
  # COMPOSE_ARGS, inspected in this shell rather than the capture subshell.
  reset_case; FAKE_IMAGES="$ALL_ARM"
  installer_sync_local_images_override >/dev/null
  local n=${#COMPOSE_ARGS[@]}
  expect "-f flag" [ "${COMPOSE_ARGS[n-2]}" = "-f" ]
  expect "-f path" [ "${COMPOSE_ARGS[n-1]}" = "$DOCKER_DIR/docker-compose.local-images.generated.yml" ]
}

test_newer_full_beats_older_slim() {
  FAKE_IMAGES="guideants-webapi-ui-slim:latest|linux/amd64|2026-11-13T06:17:20.190227501Z guideants-webapi-ui:latest|linux/arm64|2026-12-01T17:36:05.83241355Z $AI_ARM"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  assert_entry guideants-webapi-ui guideants-webapi-ui:latest linux/arm64
}

test_newer_slim_beats_older_full() {
  FAKE_IMAGES="guideants-webapi-ui-slim:latest|linux/arm64|2026-12-02T00:00:00Z guideants-webapi-ui:latest|linux/arm64|2026-12-01T00:00:00Z $AI_ARM"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "slim ref" [ "$(ref_of guideants-webapi-ui)" = "guideants-webapi-ui-slim:latest" ]
}

test_slim_wins_tie() {
  FAKE_IMAGES="guideants-webapi-ui-slim:latest|linux/arm64|2026-12-01T00:00:00Z guideants-webapi-ui:latest|linux/arm64|2026-12-01T00:00:00Z $AI_ARM"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "slim ref" [ "$(ref_of guideants-webapi-ui)" = "guideants-webapi-ui-slim:latest" ]
}

test_explicit_slim_var_within_flavor() {
  export GA_WEBAPI_UI_SLIM_IMAGE=my-slim:dev
  FAKE_IMAGES="my-slim:dev|linux/arm64|2026-12-03T00:00:00Z guideants-webapi-ui-slim:latest|linux/arm64|2026-12-04T00:00:00Z guideants-webapi-ui:latest|linux/arm64|2026-12-01T00:00:00Z $AI_ARM"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "explicit slim ref" [ "$(ref_of guideants-webapi-ui)" = "my-slim:dev" ]
}

test_full_when_no_slim() {
  FAKE_IMAGES="guideants-webapi-ui:latest|linux/arm64 $AI_ARM"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "full ref" [ "$(ref_of guideants-webapi-ui)" = "guideants-webapi-ui:latest" ]
}

test_bundled_needs_mssql_flavor() {
  SELECTED_DB_LAYOUT=bundled; SELECTED_DB_PROVIDER=sqlserver
  FAKE_IMAGES="guideants-webapi-ui-slim:latest|linux/arm64 guideants-webapi-ui:latest|linux/arm64 $AI_ARM"
  run_sync
  expect "rc nonzero" [ "$RC" -ne 0 ]
  expect "tried" out_has "No local build for guideants-webapi-ui (tried: guideants-webapi-ui-mssql:latest)"
  expect "hint" out_has "./docker/build/build_webapi_ui.sh --flavor Mssql"
}

test_api_missing_stops() {
  FAKE_IMAGES="$AI_ARM"
  run_sync
  expect "rc nonzero" [ "$RC" -ne 0 ]
  expect "hint" out_has "./docker/build/build_webapi_ui.sh"
  expect "footer" out_has "Local mode needs these images"
  expect "no file" [ ! -e "$GEN" ]
}

test_ai_missing_stops() {
  FAKE_IMAGES="guideants-webapi-ui-slim:latest|linux/arm64"
  run_sync
  expect "rc nonzero" [ "$RC" -ne 0 ]
  expect "hint" out_has "./docker/build/build_guideants_ai.sh --backend cpu"
}

test_both_missing_reported() {
  run_sync
  expect "rc nonzero" [ "$RC" -ne 0 ]
  expect "api hint" out_has "./docker/build/build_webapi_ui.sh"
  expect "ai hint" out_has "./docker/build/build_guideants_ai.sh --backend cpu"
}

test_searxng_missing_falls_back() {
  FAKE_IMAGES="guideants-webapi-ui-slim:latest|linux/arm64 $AI_ARM plantuml-1.2025.2:latest|linux/arm64"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "warning" out_has "No local build for searxng (tried: guideants-searxng:latest); using the published image."
  expect "no searxng entry" [ -z "$(grep -x '  searxng:' "$GEN" || true)" ]
}

test_env_file_value_honored() {
  echo "GA_AI_CPU_IMAGE=my-ai:dev" > "$ENV_FILE"
  FAKE_IMAGES="my-ai:dev|linux/arm64 guideants-webapi-ui-slim:latest|linux/arm64"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "ai ref" [ "$(ref_of guideants-ai)" = "my-ai:dev" ]
}

test_shell_beats_env_file() {
  echo "GA_AI_CPU_IMAGE=my-ai:dev" > "$ENV_FILE"
  export GA_AI_CPU_IMAGE=shell-ai:dev
  FAKE_IMAGES="my-ai:dev|linux/arm64 shell-ai:dev|linux/arm64 guideants-webapi-ui-slim:latest|linux/arm64"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "ai ref" [ "$(ref_of guideants-ai)" = "shell-ai:dev" ]
}

test_ghcr_mode_deletes_stale_file() {
  COMPOSE_MODE=ghcr
  echo stale > "$GEN"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "file gone" [ ! -e "$GEN" ]
  expect "args unchanged" [ "$OUT" = "ARGS:--project-directory $DOCKER_DIR" ]
}

test_invalid_override_fails() {
  FAKE_IMAGES="$ALL_ARM"; FAKE_COMPOSE_RC=1
  run_sync
  expect "rc nonzero" [ "$RC" -ne 0 ]
  expect "message" out_has "is invalid; see docker compose config."
}

test_quoted_env_value() {
  echo 'GA_AI_CPU_IMAGE="my-ai:dev"' > "$ENV_FILE"
  FAKE_IMAGES="my-ai:dev|linux/arm64 guideants-webapi-ui-slim:latest|linux/arm64"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "ai ref" [ "$(ref_of guideants-ai)" = "my-ai:dev" ]
}

test_platform_comes_from_image() {
  SELECTED_DB_LAYOUT=separate; SELECTED_DB_PROVIDER=sqlserver
  FAKE_IMAGES="${ALL_ARM} mssql2025-express-fts:latest|linux/amd64"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  assert_entry mssql-express mssql2025-express-fts:latest linux/amd64
}

test_rerun_rewrites_file() {
  FAKE_IMAGES="$ALL_ARM guideants-ai:slim-latest|linux/arm64"
  run_sync
  expect "first rc 0" [ "$RC" -eq 0 ]
  SELECTED_AI_BACKEND=slim
  run_sync
  expect "second rc 0" [ "$RC" -eq 0 ]
  expect "slim ref" grep -qF 'guideants-ai:slim-latest' "$GEN"
  expect "no cpu ref" [ -z "$(grep -F 'guideants-ai:cpu-latest' "$GEN" || true)" ]
  expect "one ai entry" [ "$(grep -cx '  guideants-ai:' "$GEN")" -eq 1 ]
}

test_missing_env_file() {
  ENV_FILE="$tmp/nope.env"
  FAKE_IMAGES="guideants-webapi-ui-slim:latest|linux/arm64 $AI_ARM"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  assert_entry guideants-webapi-ui guideants-webapi-ui-slim:latest linux/arm64
  assert_entry guideants-ai guideants-ai:cpu-latest linux/arm64
}

test_registry_port_ref() {
  export GA_AI_CPU_IMAGE=localhost:5000/guideants-ai:cpu
  FAKE_IMAGES="localhost:5000/guideants-ai:cpu|linux/arm64 guideants-webapi-ui-slim:latest|linux/arm64"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  assert_entry guideants-ai localhost:5000/guideants-ai:cpu linux/arm64
}

test_local_mode_skips_pull() {
  COMPOSE_MODE=local
  set +e
  OUT="$(installer_progressive_pull 2>&1)"
  RC=$?
  set -e
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "skip message" out_has "Local mode: docker compose up pulls any missing published fallback images."
  expect "no pull call" [ -z "$(grep -E '^pull' "$DOCKER_CALLS" || true)" ]
}

test_shell_full_var_beats_newer_slim_default() {
  export GA_WEBAPI_UI_IMAGE=my-full:dev
  FAKE_IMAGES="my-full:dev|linux/arm64|2026-12-01T00:00:00Z guideants-webapi-ui-slim:latest|linux/arm64|2026-12-05T00:00:00Z $AI_ARM"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "full ref" [ "$(ref_of guideants-webapi-ui)" = "my-full:dev" ]
}

test_env_file_full_var_does_not_outrank() {
  echo "GA_WEBAPI_UI_IMAGE=guideants-webapi-ui:latest" > "$ENV_FILE"
  FAKE_IMAGES="guideants-webapi-ui:latest|linux/arm64|2026-12-01T00:00:00Z guideants-webapi-ui-slim:latest|linux/arm64|2026-12-05T00:00:00Z $AI_ARM"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "slim ref" [ "$(ref_of guideants-webapi-ui)" = "guideants-webapi-ui-slim:latest" ]
}

test_env_file_inline_comment() {
  echo "GA_AI_CPU_IMAGE=my-ai:dev # local build" > "$ENV_FILE"
  FAKE_IMAGES="my-ai:dev|linux/arm64 guideants-webapi-ui-slim:latest|linux/arm64"
  run_sync
  expect "rc 0" [ "$RC" -eq 0 ]
  expect "ai ref" [ "$(ref_of guideants-ai)" = "my-ai:dev" ]
}

test_duplicate_candidates_listed_once() {
  echo "GA_AI_CPU_IMAGE=guideants-ai:cpu-latest" > "$ENV_FILE"
  FAKE_IMAGES="guideants-webapi-ui-slim:latest|linux/arm64"
  run_sync
  expect "rc nonzero" [ "$RC" -ne 0 ]
  expect "tried once" out_has "No local build for guideants-ai (tried: guideants-ai:cpu-latest). Build it with:"
}

test_state_args_include_local_override_when_local() {
  local root="$tmp/root-local" state="$tmp/state-local.env"
  mkdir -p "$root/docker/compose"; : > "$root/docker/compose/base.yml"; : > "$root/docker/docker-compose.local-images.generated.yml"
  printf 'COMPOSE_MODE=local\nCOMPOSE_FILES=base.yml\n' > "$state"
  installer_build_compose_args_from_state "$root" "$state" >/dev/null
  local n=${#COMPOSE_ARGS[@]}
  expect "-f flag" [ "${COMPOSE_ARGS[n-2]}" = "-f" ]
  expect "-f path" [ "${COMPOSE_ARGS[n-1]}" = "$root/docker/docker-compose.local-images.generated.yml" ]
}

test_state_args_skip_local_override_when_ghcr() {
  local root="$tmp/root-ghcr" state="$tmp/state-ghcr.env"
  mkdir -p "$root/docker/compose"; : > "$root/docker/compose/base.yml"; : > "$root/docker/docker-compose.local-images.generated.yml"
  printf 'COMPOSE_MODE=ghcr\nCOMPOSE_FILES=base.yml\n' > "$state"
  installer_build_compose_args_from_state "$root" "$state" >/dev/null
  expect "not included" [ -z "$(printf '%s\n' "${COMPOSE_ARGS[@]}" | grep -F local-images.generated || true)" ]
}

for t in test_all_present test_newer_full_beats_older_slim test_newer_slim_beats_older_full test_slim_wins_tie test_explicit_slim_var_within_flavor test_full_when_no_slim \
  test_bundled_needs_mssql_flavor test_api_missing_stops test_ai_missing_stops \
  test_both_missing_reported test_searxng_missing_falls_back test_env_file_value_honored \
  test_shell_beats_env_file test_ghcr_mode_deletes_stale_file test_invalid_override_fails \
  test_quoted_env_value test_platform_comes_from_image test_rerun_rewrites_file \
  test_missing_env_file test_registry_port_ref test_local_mode_skips_pull \
  test_shell_full_var_beats_newer_slim_default test_env_file_full_var_does_not_outrank \
  test_env_file_inline_comment test_duplicate_candidates_listed_once \
  test_state_args_include_local_override_when_local test_state_args_skip_local_override_when_ghcr; do
  run_case "$t"
done

echo "All local-images tests passed."
