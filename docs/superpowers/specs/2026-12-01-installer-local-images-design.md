# Installer `--compose local` uses local builds — design

**Status:** approved approach (A), pending design sign-off · **Branch:** `feature/sqlserver-to-postgres-copy` · **Date:** 2026-12-01

## Intent

`./installer/guideants.sh --compose local` (and the PowerShell launcher's `-Compose local`) should start the stack on the developer's own builds, so work on a branch can be tested end to end through the real installer. Today local mode quietly runs the published GHCR `:main` images instead. On a Postgres install the published API only speaks SQL Server, so it crash-loops with `Keyword not supported: 'host'` and the UI hangs on "GuideAnts is starting up. Waiting for the database and settings to be ready...".

Why local mode misses the local builds:

1. `installer_set_local_image_env` / `Set-InstallerLocalImageEnv` copy local image names only from the **shell** environment. `installer/docker/.env`, where the local names live, is passed to compose as `--env-file` but never read by the script.
2. For the API it looks only for `GA_WEBAPI_UI_SLIM_IMAGE`. `build_webapi_ui.sh` defaults to the **Full** flavor (`guideants-webapi-ui:latest`, key `GA_WEBAPI_UI_IMAGE`). Full is Slim plus the Docker CLI, and the compose fragments supply every setting Slim bakes in, so Full works with the fragments (verified live 2026-12-01).
3. The fragments hardcode `platform: linux/amd64`. Local builds on Apple Silicon are `linux/arm64`, so compose rejects the local image and tries Docker Hub.

## Goals

- Local mode runs the locally built **API** and **AI** images, on the architecture they were built for.
- A selected API or AI image with no local build **stops the installer** before any container changes, and prints the build command to run.
- A missing **SearXNG, PlantUML or SQL Server** build falls back to the published image, with a warning naming it.
- What local mode chose is visible in one file.
- The bash and PowerShell installers behave the same.

## Non-goals

- `start_macos.sh` and the `docker/` compose files (a separate launcher with its own `DOCKER_DEFAULT_PLATFORM` bug).
- The Spark launcher (`guideants-spark.sh`).
- Changing the build scripts or which `.env` they write.

## Anti-goals

- Any change to what GHCR mode or a release install runs.
- Local mode running a published API or AI image without saying so.
- Compose falling through to Docker Hub for a local image name.

## Approaches

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | Local mode writes a generated override, `docker-compose.local-images.generated.yml`, listing each service with a local build: its image, its own platform, `pull_policy: never`. | Fragments untouched, so GHCR mode can't change. Reuses the existing `*.generated.yml` pattern (host mounts, ROCm). The choice is inspectable in one file. Slightly more new code. |
| B | Fix the env-var bridge to read `.env`, and turn each `platform: linux/amd64` into `${GA_<SVC>_PLATFORM:-linux/amd64}`. | Less code. But it edits fragments every install ships, and the choice stays invisible without `docker compose config`. |
| C (dropped) | Separate local-only compose files, like `docker/docker-compose.cpu.yml`. | Duplicates every fragment, and they drift. |

The developer picked A: it keeps the change inside local mode and leaves something concrete to inspect when debugging.

## Design

### 1. Resolution

For each **active** service, try the candidates in order. The first image that exists locally (`docker image inspect` succeeds) wins.

| Service | Active when | Candidates, in order | No local build |
|---|---|---|---|
| `guideants-webapi-ui` | DB is `separate` or `postgres` | `$GA_WEBAPI_UI_SLIM_IMAGE`, `guideants-webapi-ui-slim:latest`, `$GA_WEBAPI_UI_IMAGE`, `guideants-webapi-ui:latest` | **stop**: `./docker/build/build_webapi_ui.sh` |
| `guideants-webapi-ui` | DB is `bundled` | `$GA_WEBAPI_UI_MSSQL_IMAGE`, `guideants-webapi-ui-mssql:latest` | **stop**: `./docker/build/build_webapi_ui.sh --flavor Mssql` |
| `guideants-ai` | AI backend ≠ `none` | `$GA_AI_<KEY>_IMAGE`, `guideants-ai:<backend>-latest` | **stop**: `./docker/build/build_guideants_ai.sh --backend <backend>` |
| `searxng` | component selected | `$GA_SEARXNG_IMAGE`, `guideants-searxng:latest` | warn, use published image |
| `plantuml` | component selected | `$GA_PLANTUML_IMAGE`, `plantuml-1.2025.2:latest` | warn, use published image |
| `mssql-express` | DB is `separate` | `$GA_MSSQL_IMAGE`, `mssql2025-express-fts:latest` | warn, use published image |

- `$VAR` means: the shell environment first, then `installer/docker/.env` (the installer's `ENV_FILE`). Unset or empty values are skipped.
- **API, `separate`/`postgres` (amended 2026-12-01 during implementation):** Slim and Full are two flavors, and each is picked independently: Slim is the first existing of `$GA_WEBAPI_UI_SLIM_IMAGE`, `guideants-webapi-ui-slim:latest`; Full is the first existing of `$GA_WEBAPI_UI_IMAGE`, `guideants-webapi-ui:latest`. If both flavors exist, a flavor whose image came from a **shell** environment variable outranks one that came from `.env` or a default name. (The shipped `.env` names the defaults, so it carries no extra intent.) At equal rank, the one built most recently wins (Docker's `Created`, compared to the second); a tie goes to Slim. *Why:* this developer's machine had an 18-day-old amd64 Slim next to a fresh arm64 Full build. "Prefer Slim" would have silently run the stale one.
- AI keys: `cpu`→`GA_AI_CPU_IMAGE`, `cuda13`→`GA_AI_CUDA_IMAGE`, `rocm`→`GA_AI_ROCM_IMAGE`, `slim`→`GA_AI_SLIM_IMAGE`, `vulkan`→`GA_AI_VULKAN_IMAGE`.
- Postgres, Docling and DocumentServer always use their upstream images; local mode leaves them alone.
- All strict failures are collected and reported together (not just the first), then the installer exits non-zero without touching containers.

### 2. The generated override

`<docker dir>/docker-compose.local-images.generated.yml`: in the repo that's `installer/docker/`, in a release it's `docker/`. For each resolved service it sets `image`, `platform` (the image's own `<Os>/<Architecture>` from `docker image inspect`) and `pull_policy: never`. A header comment marks it as generated.

- Written on every local-mode start (overwritten), after resolution and before pull/up. Added to the compose args last, after the host-mount, ROCm and voice-pack overrides. Their validity checks run before the generated file exists, and the strict check then covers the final stack.
- Deleted on every GHCR-mode start, so a stale file from an earlier local run is never picked up.
- Unlike the host-mount and ROCm overrides, an invalid file is **not** silently ignored: if `docker compose config` rejects it, the installer fails.
- Gitignored next to the existing generated overrides.
- Compose arguments rebuilt from saved state (`installer_build_compose_args_from_state` / `Build-InstallerComposeArgsFromState`, used by the `--mount` restart and the stop scripts) include the generated file, last, when the saved `COMPOSE_MODE` is `local` and the file exists. Otherwise a host-mount restart would recreate the API and AI containers on the published images.
- The old env-copy bridge (`installer_set_local_image_env` / `Set-InstallerLocalImageEnv`) is removed; the override replaces it.

### 3. Pulling in local mode

Local mode no longer runs the installer's own `docker pull` loop. A bare `docker pull` of an amd64-only GHCR image fails on Apple Silicon (`no matching manifest for linux/arm64`). `docker compose up -d` already pulls missing fallback images and honors each service's `platform:`.

### 4. Output

One line per resolved service, for example `Using local image guideants-ai:cpu-latest (linux/arm64)` or `No local SearXNG build; using ghcr.io/elumenotion/guideants-searxng:main`. A strict failure lists every name it tried and the build command.

### 5. Doctor mode

`--doctor` with local mode prints the resolution and a "would start" line that includes the generated file. It writes nothing.

### 6. Unchanged

The stop scripts (`down` doesn't depend on which image a service uses), GHCR mode apart from deleting a stale generated file, and the fragments.

### 7. PowerShell

`installer-wizard.ps1` and `guideants-launcher.ps1` get the same table, file, pull change and doctor output.

## Testing

- **Bash unit test** (new, run from `validate-installer.sh`): stubs Docker through the existing `installer_docker_fn` hook to fake which images exist and their architectures. Cases:
  - everything present
  - Slim preferred over Full
  - Full used when there's no Slim
  - bundled layout needs the Mssql flavor
  - API missing → stop, with the build command
  - AI missing → stop
  - API and AI both missing → both reported
  - SearXNG missing → warning, and left out of the file
  - a name from `.env` is honored
  - the shell beats `.env`
  - GHCR mode deletes a stale file
- **Compose check** in `validate-installer.sh`: the fragments plus a sample generated file pass `docker compose config` with the expected image/platform/pull_policy.
- **PowerShell:** a mirrored test in `validate-installer.ps1`. It can't run on this machine until `pwsh` is installed.
- **Live:**
  - Re-run `./installer/guideants.sh --compose local` on this Mac (cpu, Postgres).
  - The API and AI containers run the local `linux/arm64` images.
  - `/api/startup` returns ready.
  - SearXNG stays up.

## Left to the builder

Function names, exact log wording, the generated file's header text, and where the new test file lives.
