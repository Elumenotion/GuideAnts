#!/usr/bin/env bash
# Local-mode image resolution: writes docker-compose.local-images.generated.yml (sourced by guideants.sh).
# shellcheck disable=SC2034
# Requires installer-wizard.sh to be sourced first, and the caller to define log, warn and fail.

LOCAL_IMAGES_OVERRIDE_FILE="${LOCAL_IMAGES_OVERRIDE_FILE:-docker-compose.local-images.generated.yml}"
LOCAL_IMAGE_SERVICES=()
LOCAL_IMAGE_REFS=()
LOCAL_IMAGE_PLATFORMS=()

# Value of NAME from the shell environment, else ENV_FILE, with one pair of matching quotes stripped.
installer_local_image_value() {
  local name="$1" v
  v="${!name:-}"
  [[ -n "$v" ]] || v="$(installer_state_get "$name" "${ENV_FILE:-}")"
  if [[ ${#v} -ge 2 ]]; then
    case "$v" in
      \"*\") v="${v#\"}"; v="${v%\"}" ;;
      \'*\') v="${v#\'}"; v="${v%\'}" ;;
    esac
  fi
  printf '%s' "$v"
}

installer_local_image_ai_key() {
  case "$1" in
    cpu) echo GA_AI_CPU_IMAGE ;;
    cuda13) echo GA_AI_CUDA_IMAGE ;;
    rocm) echo GA_AI_ROCM_IMAGE ;;
    slim) echo GA_AI_SLIM_IMAGE ;;
    vulkan) echo GA_AI_VULKAN_IMAGE ;;
  esac
}

# Candidate refs for SERVICE, one per line, in priority order. Nothing for unmanaged services.
# Optional FLAVOR (slim|full) limits guideants-webapi-ui (non-bundled) to that flavor's candidates.
installer_local_image_candidates() {
  local service="$1" db_key="$2" ai_backend="$3" flavor="${4:-}" v key
  local -a names=() defaults=()
  case "$service" in
    guideants-webapi-ui)
      if [[ "$db_key" == "bundled" ]]; then
        names=(GA_WEBAPI_UI_MSSQL_IMAGE ""); defaults=("" guideants-webapi-ui-mssql:latest)
      else
        names=(GA_WEBAPI_UI_SLIM_IMAGE "" GA_WEBAPI_UI_IMAGE "")
        defaults=("" guideants-webapi-ui-slim:latest "" guideants-webapi-ui:latest)
        if [[ "$flavor" == "slim" ]]; then names=("${names[@]:0:2}"); defaults=("${defaults[@]:0:2}")
        elif [[ "$flavor" == "full" ]]; then names=("${names[@]:2:2}"); defaults=("${defaults[@]:2:2}"); fi
      fi ;;
    guideants-ai)
      key="$(installer_local_image_ai_key "$ai_backend")"
      names=("$key" ""); defaults=("" "guideants-ai:${ai_backend}-latest") ;;
    searxng) names=(GA_SEARXNG_IMAGE ""); defaults=("" guideants-searxng:latest) ;;
    plantuml) names=(GA_PLANTUML_IMAGE ""); defaults=("" plantuml-1.2025.2:latest) ;;
    mssql-express) names=(GA_MSSQL_IMAGE ""); defaults=("" mssql2025-express-fts:latest) ;;
    *) return 0 ;;
  esac
  local i seen=$'\n'
  for i in "${!names[@]}"; do
    if [[ -n "${names[$i]}" ]]; then v="$(installer_local_image_value "${names[$i]}")"; else v="${defaults[$i]}"; fi
    [[ -n "$v" ]] || continue
    # Keep the first occurrence only (the shipped .env repeats the default names).
    [[ "$seen" == *$'\n'"$v"$'\n'* ]] && continue
    seen+="$v"$'\n'
    printf '%s\n' "$v"
  done
  return 0
}

installer_local_image_build_hint() {
  local service="$1" db_key="$2" ai_backend="$3"
  case "$service" in
    guideants-webapi-ui)
      if [[ "$db_key" == "bundled" ]]; then echo "./docker/build/build_webapi_ui.sh --flavor Mssql"
      else echo "./docker/build/build_webapi_ui.sh"; fi ;;
    guideants-ai) echo "./docker/build/build_guideants_ai.sh --backend $ai_backend" ;;
  esac
}

# Prints <os>/<arch> and returns 0, or returns 1 when the image is absent locally.
installer_local_image_platform() {
  local out
  out="$(installer_docker image inspect --format '{{.Os}}/{{.Architecture}}' "$1" 2>/dev/null)" || return 1
  [[ -n "$out" ]] || return 1
  printf '%s\n' "$out"
}

# Prints Docker's .Created for REF and returns 0, or returns 1 when the image is absent locally.
installer_local_image_created() {
  local out
  out="$(installer_docker image inspect --format '{{.Created}}' "$1" 2>/dev/null)" || return 1
  [[ -n "$out" ]] || return 1
  printf '%s\n' "$out"
}

# 0 when REF is the value of the shell environment variable VARNAME (one pair of matching quotes stripped).
installer_local_image_from_shell() {
  local v="${!1:-}" ref="$2"
  [[ -n "$v" ]] || return 1
  if [[ ${#v} -ge 2 ]]; then
    case "$v" in
      \"*\") v="${v#\"}"; v="${v%\"}" ;;
      \'*\') v="${v#\'}"; v="${v%\'}" ;;
    esac
  fi
  [[ "$v" == "$ref" ]]
}

# First existing ref among the arguments: sets FIRST_REF and FIRST_PLAT; returns 1 when none exists.
installer_local_image_first_existing() {
  local ref plat
  for ref in "$@"; do
    if plat="$(installer_local_image_platform "$ref")"; then FIRST_REF="$ref"; FIRST_PLAT="$plat"; return 0; fi
  done
  return 1
}

installer_resolve_local_images() {
  LOCAL_IMAGE_SERVICES=(); LOCAL_IMAGE_REFS=(); LOCAL_IMAGE_PLATFORMS=()
  installer_active_services
  local db_key ai="${SELECTED_AI_BACKEND:-none}"
  db_key="$(installer_db_key "$SELECTED_DB_LAYOUT" "${SELECTED_DB_PROVIDER:-sqlserver}")"
  local -a misses=()
  local svc ref plat found tried hint
  local -a cands
  for svc in "${ACTIVE_SERVICES[@]}"; do
    mapfile -t cands < <(installer_local_image_candidates "$svc" "$db_key" "$ai")
    [[ ${#cands[@]} -gt 0 ]] || continue
    found=0
    if [[ "$svc" == "guideants-webapi-ui" && "$db_key" != "bundled" ]]; then
      # Slim and Full are separate flavors: pick each one's image, then the more recently built flavor wins (tie: Slim).
      local s_ref="" s_plat="" f_ref="" f_plat="" s_cr f_cr
      local -a s_c f_c
      mapfile -t s_c < <(installer_local_image_candidates "$svc" "$db_key" "$ai" slim)
      mapfile -t f_c < <(installer_local_image_candidates "$svc" "$db_key" "$ai" full)
      if [[ ${#s_c[@]} -gt 0 ]] && installer_local_image_first_existing "${s_c[@]}"; then s_ref="$FIRST_REF"; s_plat="$FIRST_PLAT"; fi
      if [[ ${#f_c[@]} -gt 0 ]] && installer_local_image_first_existing "${f_c[@]}"; then f_ref="$FIRST_REF"; f_plat="$FIRST_PLAT"; fi
      ref=""
      if [[ -n "$s_ref" && -n "$f_ref" ]]; then
        # A flavor whose image came from a shell variable outranks one from ENV_FILE or a default name; equal rank: newer wins.
        local s_rank=0 f_rank=0
        installer_local_image_from_shell GA_WEBAPI_UI_SLIM_IMAGE "$s_ref" && s_rank=1
        installer_local_image_from_shell GA_WEBAPI_UI_IMAGE "$f_ref" && f_rank=1
        if [[ "$f_rank" -gt "$s_rank" ]]; then ref="$f_ref"; plat="$f_plat"
        elif [[ "$s_rank" -gt "$f_rank" ]]; then ref="$s_ref"; plat="$s_plat"
        else
          s_cr="$(installer_local_image_created "$s_ref" || true)"; f_cr="$(installer_local_image_created "$f_ref" || true)"
          if [[ "${f_cr:0:19}" > "${s_cr:0:19}" ]]; then ref="$f_ref"; plat="$f_plat"; else ref="$s_ref"; plat="$s_plat"; fi
        fi
      elif [[ -n "$s_ref" ]]; then ref="$s_ref"; plat="$s_plat"
      elif [[ -n "$f_ref" ]]; then ref="$f_ref"; plat="$f_plat"
      fi
    elif installer_local_image_first_existing "${cands[@]}"; then
      ref="$FIRST_REF"; plat="$FIRST_PLAT"
    else
      ref=""
    fi
    if [[ -n "$ref" ]]; then
      LOCAL_IMAGE_SERVICES+=("$svc"); LOCAL_IMAGE_REFS+=("$ref"); LOCAL_IMAGE_PLATFORMS+=("$plat")
      installer_log "Using local image $ref ($plat) for $svc"
      found=1
    fi
    [[ "$found" -eq 1 ]] && continue
    tried="$(printf '%s, ' "${cands[@]}")"; tried="${tried%, }"
    hint="$(installer_local_image_build_hint "$svc" "$db_key" "$ai")"
    if [[ -n "$hint" ]]; then
      misses+=("No local build for $svc (tried: $tried). Build it with: $hint")
    else
      installer_warn "No local build for $svc (tried: $tried); using the published image."
    fi
  done
  if [[ ${#misses[@]} -gt 0 ]]; then
    local nl=$'\n' msg=""
    for hint in "${misses[@]}"; do msg+="$hint$nl"; done
    fail "${msg}Local mode needs these images. Build them, or rerun with --compose ghcr."
  fi
}

installer_write_local_images_override() {
  local path="$1" i
  {
    echo "# Generated by the GuideAnts installer (--compose local). Rewritten on every local start; do not edit."
    echo "services:"
    for i in "${!LOCAL_IMAGE_SERVICES[@]}"; do
      printf '  %s:\n    image: "%s"\n    platform: "%s"\n    pull_policy: never\n' \
        "${LOCAL_IMAGE_SERVICES[$i]}" "${LOCAL_IMAGE_REFS[$i]}" "${LOCAL_IMAGE_PLATFORMS[$i]}"
    done
  } > "$path"
}

installer_sync_local_images_override() {
  local file="$DOCKER_DIR/$LOCAL_IMAGES_OVERRIDE_FILE"
  if [[ "${COMPOSE_MODE:-ghcr}" != "local" ]]; then
    rm -f "$file"
    return 0
  fi
  installer_resolve_local_images
  installer_write_local_images_override "$file"
  if ! installer_docker compose "${COMPOSE_ARGS[@]}" -f "$file" "${COMPOSE_ENV_ARGS[@]}" config --quiet >/dev/null 2>&1; then
    fail "The local images override docker/$LOCAL_IMAGES_OVERRIDE_FILE is invalid; see docker compose config."
  fi
  COMPOSE_ARGS+=(-f "$file")
  installer_log "Including local images override: $file"
}
