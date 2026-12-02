# 0. Install Checklist

Install these on your dev machine before doing anything else. Most are cross-platform; where a tool needs a platform-specific link, all three are listed. Sections 1–6 below describe *why* each tool is needed and how it is wired into the codebase.

## Required for every lane

- **Git** — <https://git-scm.com/downloads>
- **Docker Desktop** (Windows / macOS) or **Docker Engine 24+ with the Compose plugin** (Linux)
  - Windows / macOS: <https://www.docker.com/products/docker-desktop/>
  - Linux Engine: <https://docs.docker.com/engine/install/>
  - Linux Compose plugin: <https://docs.docker.com/compose/install/linux/>
- **PowerShell 7+ (PowerShell Core, `pwsh`)** — required by every build/deploy helper in `docker/build/` and the npm `server:rebuild` / `db:reset` scripts. PowerShell Core is cross-platform and works on Windows, macOS, and Linux; this is **not** Windows-only.
  - Windows: <https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows>
  - macOS: <https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-macos>
  - Linux: <https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-linux>
- **`curl`** — pre-installed on Windows 10+, macOS, and most Linux distros. Used by the launchers to poll `http://localhost:5107/`.
- **Disk: ~60 GB free** — for Docker images and local model sets.

## Required for client dev (`src/client`)

- **Node.js 20.x or 22.x** (ships with `npm`)
  - All platforms: <https://nodejs.org/en/download>
- After cloning, install all JS dependencies in one step from the `package.json` folder:

  ```bash
  cd src/client
  npm install
  ```

  `npm install` is the single source of truth for client tooling. It installs everything pinned in `package.json` (React 19, Vite 6, TypeScript 5.8, Vitest 4, Electron 41, electron-builder, TailwindCSS, Knip, cross-env, etc.) — there is no separate install step for any of those tools.

## Required for server dev (`src/server`)

- **.NET 8 SDK** — <https://dotnet.microsoft.com/download/dotnet/8.0>
- **EF Core CLI tools** (only if running/creating migrations on the host):

  ```bash
  dotnet tool install --global dotnet-ef
  ```

NuGet packages restore automatically on `dotnet build` / `dotnet run`.

## Windows-only host requirement

- **WSL2** — Docker Desktop's default backend on Windows. Verify with `wsl --status` (the Windows launcher does this for you).
  - <https://learn.microsoft.com/windows/wsl/install>

## Optional accelerators

- **NVIDIA driver R580+** plus the **NVIDIA Container Toolkit** — enables the `cuda13` backend. The Windows launcher enforces driver major ≥ 580 via `nvidia-smi`.
  - Driver: <https://www.nvidia.com/Download/index.aspx>
  - Container Toolkit: <https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html>
- **AMD GPU + ROCm-capable driver** — enables the `rocm` backend.
  - <https://rocm.docs.amd.com/projects/install-on-linux/en/latest/>
- **Vulkan-capable GPU** (NVIDIA, AMD, or Intel) — enables the `vulkan` backend for GPU-accelerated llama + image generation on Docker Desktop (Windows/macOS) and native Linux. On Windows, when NVIDIA is detected but the driver is below R580 (CUDA 13 minimum), the launcher falls back to `vulkan` instead of `cpu`. See [`docker/guideants-ai-vulkan.md`](../docker/guideants-ai-vulkan.md).
- With none of the above, the launcher auto-selects the `cpu` backend.

## Optional secrets

- **Hugging Face token** (read scope) — needed by the in-app wizard to download models. Configured inside the app at `Settings → Connections → HuggingFace`, **not** via environment variable.
  - Generate at <https://huggingface.co/settings/tokens>

## One-shot smoke check

From the repo root, after installing:

```bash
git --version
docker --version
docker compose version
pwsh -Version
node --version          # client dev only
npm --version           # client dev only
dotnet --list-sdks      # server dev only
```

Every command should print a version. If any fail, fix the install before moving on.

---

## Contributors — catalog models and chat behavior

Before adding **any** catalog model (OpenAI, Anthropic, Gemini, HF, OpenRouter, Azure, llama-cpp) or any feature touching sampling / reasoning / thinking control, read **[model-chat-behavior-contract.md](model-chat-behavior-contract.md)**. Chat behavior is owned by each `Models` row at runtime for every provider; runtime profiles are a local install copy bridge only.

---

# 1. Cross-Cutting / Host Requirements

These are needed regardless of which lane you work in.

| Requirement | Used By | Notes |
|---|---|---|
| **Docker Desktop (Win/macOS) or Docker Engine 24+ with Compose plugin** | All lanes; mandatory for SQL, AI gateway, search, docling, plantuml | The root launcher (`start_windows.cmd`, `start_linux.sh`, `start_macos.sh`) validates `docker`, `docker compose`, and that the daemon is reachable. |
| **PowerShell 7+ (`pwsh`, PowerShell Core)** | All build/deploy helpers under `docker/build/` and the npm scripts `server:rebuild` / `db:reset` invoke `pwsh -File ...` | Cross-platform: Windows, macOS, and Linux. See §0 for install links per OS. |
| **WSL2** (Windows only) | Docker Desktop backend | `start_windows.cmd` runs `wsl --status` and warns if default version isn't 2. |
| **`curl`** | Health probing | Used by all launcher scripts to wait for `http://localhost:5107/`. |
| **Git** | All work | Submodule-free, but builds clone llama.cpp / stable-diffusion.cpp inside Docker. |
| **Disk: ~60 GB** | Local model sets and Docker images | Called out in `docs/setup-guide.md` §3. |

Optional accelerators:

- **NVIDIA driver R580+** (with NVIDIA Container Toolkit) → enables `cuda13` backend. `start_windows.cmd` enforces driver major ≥ 580 via `nvidia-smi`; below R580 on Windows, the launcher selects `vulkan` instead.
- **AMD GPU + ROCm-capable driver** → enables `rocm` backend.
- **Vulkan GPU** (any vendor) → use `--backend vulkan` for vendor-neutral llama + SD acceleration; Linux launchers set `GA_VULKAN_*` automatically when needed.
- Otherwise → `cpu` backend is selected automatically.

Optional secrets:

- **Hugging Face token** (read scope) — needed when using the in-app wizard to download models from HF. Configured in `Settings → Connections → HuggingFace`, *not* via env at request-time.

---

## 2. Client Lane — `src/client`

A React 19 + Vite app that targets both browser and Electron.

### Runtime tooling

| Tool | Version (from configs) | Source of truth |
|---|---|---|
| **Node.js** | Compatible with Vite 6 / Vitest 4 / Electron 41 (Node 20+ recommended) | `package.json` engines aren't pinned; `@types/node` is `^22.15.24` |
| **npm** | Bundled with Node | `package-lock.json` is committed |
| **TypeScript** | `^5.8.3` | dependency in `package.json` |
| **Vite** | `^6.3.5` | dev/build |
| **Vitest** | `^4.0.10` | tests, with `@vitest/coverage-v8` and `@vitest/ui` |
| **Electron** | `^41.2.0` (devDep) | desktop build only |
| **electron-builder** | `^26.8.1` | desktop packaging (NSIS x64 target) |
| **TailwindCSS** | `^3.4.1` (+ `postcss`, `autoprefixer`) | styling |
| **Knip** | `^5.0.0` | orphan/dependency analysis |
| **Cross-env** | `^7.0.3` | sets `ANALYZE=true` for bundle visualizer |

### Required env files

The client has three Vite modes; each requires an env file with `VITE_API_URL`:

```7:7:src/client/.env.development
VITE_API_URL=http://localhost:5106/api
```

```7:7:src/client/.env.production
VITE_API_URL=http://localhost:5106/api
```

```7:7:src/client/.env.docker
VITE_API_URL=/api
```

`vite.config.browser.ts` throws on startup if `VITE_API_URL` is missing or malformed — this is a hard requirement, no fallback.

### Notable npm scripts

```10:31:src/client/package.json
    "dev": "vite",
    "build": "tsc && vite build",
    "browser:dev": "vite --config vite.config.browser.ts",
    "browser:build:docker": "tsc --project tsconfig.browser.json && vite build --mode docker --config vite.config.browser.ts",
    "electron:dev": "node scripts/electron-dev.mjs",
    "electron:build": "npm run build && electron-builder",
    "docker:up": "cd ../server && docker compose up -d",
    "server:rebuild": "cd ../server && pwsh -File ./rebuild_server.ps1",
    "db:reset": "cd ../server && pwsh -File ./reset_dev_env.ps1",
    "test": "vitest",
```

Heads-up: `server:rebuild` and `db:reset` point at `../server/rebuild_server.ps1` and `../server/reset_dev_env.ps1`, which are not present in `src/server` in the current tree — those scripts are missing or stale references.

### Browser dev server expectations

`vite.config.browser.ts` proxies `/api`, `/chat`, `/sandbox` to whatever absolute URL is in `VITE_API_URL`. So a typical browser dev flow is: API on `:5106`, Vite dev server on `:5173`.

---

## 3. Server Lane — `src/server`

ASP.NET Core 8 solution with multiple projects.

### Required SDKs

| Tool | Version | Where pinned |
|---|---|---|
| **.NET SDK** | **8.0** | `GuideAntsApi.csproj` (`<TargetFramework>net8.0</TargetFramework>`) and the build Dockerfile (`mcr.microsoft.com/dotnet/sdk:8.0`) |
| **EF Core CLI** (`dotnet-ef`) | 9.0.11 design package | `Microsoft.EntityFrameworkCore.Design` pinned in csproj; needed for migrations |

### Solution structure (`GuideAntsApi.sln`)

- `GuideAntsApi` — main Web API host + serves built UI from `Ui:RootPath`
- `GuideAntsApi.DataModel` (+ tests) — EF Core models, `DbContext`, SQL Server migrations
- `GuideAntsApi.DataModel.Postgres` — Postgres migrations (see [Postgres instead of SQL Server](#postgres-instead-of-sql-server))
- `GuideAntsApi.BackgroundJobs` — extraction / transcription / indexing / embeddings / retention
- `GuideAnts.Usage` — usage & cost tracking
- `AntRunner.Chat` family (Abstractions, OpenAI, Anthropic, GoogleGemini, HuggingFace, LlamaCpp, OpenRouter, ToolCalling) — provider-routed chat runtime
- `HtmlAgilityPackExtensions` — HTML utilities
- `ScriptExecutionAgent` — staged into the AI image during build
- `GuideAntsApi.Tests`, `GuideAntsApi.IntegrationTests`, `GuideAntsApi.DatabaseParity.Tests` (compares the SQL Server and Postgres schemas; needs Docker)

### Runtime dependencies (from API project)

- ASP.NET Core 8.0 hosting
- `Microsoft.AspNetCore.Authentication.JwtBearer` (first-party app-issued JWT auth)
- `Microsoft.AspNetCore.SpaServices.Extensions`
- `Swashbuckle.AspNetCore` 9.0.6 (Swagger)
- `Microsoft.CognitiveServices.Speech` 1.47.0 (Azure Speech SDK)
- `SixLabors.ImageSharp` 3.1.12
- `CliWrap` 3.10.0

### Required local config

The API ships *example* settings only; you must create the live files yourself:

- `src/server/GuideAntsApi/appsettings.json`
- `src/server/GuideAntsApi/appsettings.Development.json`

Minimum config keys needed for local dev:

- `ConnectionStrings:DefaultConnection` — SQL Server. Default points to `localhost,1434` which matches the compose-published port for `mssql-express`.
- `Database:Provider` — optional: `SqlServer` (the default when it's missing) or `Postgres`. See [Postgres instead of SQL Server](#postgres-instead-of-sql-server).
- `Jwt:Issuer`, `Jwt:Audience`, `Jwt:LifetimeMinutes`, `Jwt:SigningKey` — first-party auth token settings. Keep `SigningKey` out of source control (use `dotnet user-secrets` or environment variable `Jwt__SigningKey` for local host runs).
- `SettingsSecrets:ActiveKeyId` + `SettingsSecrets:Keys:<id>` — a base64-encoded 16/24/32-byte AES key. The container default `MDEyMzQ1Njc4OUFCQ0RFRjAxMjM0NTY3ODlBQkNERUY=` is `local-dev` only.
- `LocalServiceHosts:*` URLs — six keys pointing at the AI/docling containers (probed by the Settings → Infrastructure UI). Docling probes use `{DocumentIntelligenceBaseUrl}/version`.
- `DocumentIntelligence:Docling*` — per-conversion options forwarded to docling-serve multipart requests (OCR, tables, pipeline, enrichments). Optional `DocumentIntelligence:DoclingApiKey` must match `DOCLING_SERVE_API_KEY` when the server requires `X-Api-Key` (do not set an empty `DOCLING_SERVE_API_KEY` in compose — docling-serve v1.21+ rejects it).
- `LlamaCpp:BaseUrl` — `http://localhost:8110/llama-cpp` for direct host runs.
- `Ui:RootPath` — where the built browser UI lives (`./ui` in container, blank in dev when Vite serves it).
- `FileStorage:Path` — host or container path for project/notebook content files. Dev launchSettings uses `../../../docker/volumes/content-files`.
- `DocumentServer:*` — for DocumentServer integration:
  - `DocumentServer:Enabled` (true/false)
  - `DocumentServer:PublicUrl` (for local compose default: `http://localhost:8082`)
  - `DocumentServer:ApiBaseUrl` (host-API dev: `http://host.docker.internal:5106`)
  - `DocumentServer:JwtEnabled` (optional, default false)
  - `DocumentServer:JwtSecret` (required only when `DocumentServer:JwtEnabled=true`)
  - `DocumentServer:JwtHeader` / `DocumentServer:JwtInBody` (optional advanced settings)

JWT enablement rule (must match exactly):

- `GA_DOCUMENTSERVER_JWT_ENABLED=true` and `DOCUMENTSERVER_JWT_SECRET=<secret>` in Docker env
- `DocumentServer:JwtEnabled=true` and `DocumentServer:JwtSecret=<same secret>` in API config

### Launch profiles

```16:33:src/server/GuideAntsApi/Properties/launchSettings.json
    "http": {
      "applicationUrl": "http://localhost:5106",
      ...
    },
    "https": {
      "applicationUrl": "https://localhost:7096;http://localhost:5106",
```

So local API URL = `http://localhost:5106` (which is what the client `.env.development` expects).

### Database expectation

- **SQL Server 2025 Express** with **Full-Text Search** enabled.
- Easiest path: start only the stack's database, `docker compose -f docker/docker-compose.cpu.yml up -d mssql-express` (binds host port 1434 → container 1433), and let the API run migrations on first boot. (`docker/docker-compose.mssql.yml` is a different thing: it runs SQL Server bundled inside the app image and publishes only the app's port 5108, so the API on the host can't reach its database.)

### Postgres instead of SQL Server

SQL Server stays the default. To run on Postgres, use **PostgreSQL 18 or later with pgvector** (the initializer refuses an older server). Switching provider points the install at a different, empty database; nothing is migrated.

- **Setting:** `Database:Provider` = `SqlServer` (the default when it's missing) or `Postgres`, next to a Postgres `ConnectionStrings:DefaultConnection` (Npgsql format), for example `Host=localhost;Port=5433;Database=guideants-dev;Username=guideants;Password=YourStrong!Passw0rd`. The API creates the database if it's missing (it connects to the `postgres` maintenance database, so the user needs `CREATEDB`) and runs the Postgres migrations on first boot.
- **API on the host:** `docker compose -f docker/docker-compose.pgsql.yml up -d` starts Postgres only (`pgvector/pgvector:pg19-trixie`, host port **5433**), matching the defaults above and the design-time factory used by `dotnet ef`. The stack override below also binds host port 5433, so the two can't run at the same time.
- **Docker stack:** add `docker/docker-compose.postgres.yml` after the stack file (`docker compose -f docker-compose.ghcr-cpu.yml -f docker-compose.postgres.yml --env-file .env up -d`, and the same `-f` list for `down`). It adds a `postgres` service (container `guideants-postgres`, volume `postgres_data` at `/var/lib/postgresql`, host port 5433), keeps `mssql-express` from starting (it moves behind the `sqlserver` profile), and sets `Database__Provider=Postgres` plus the Postgres connection string on `guideants-webapi-ui`. It needs **Docker Compose 2.24.4+** (it replaces `depends_on` with `!override`) and works with every stack file that defines `mssql-express`, not the `slim` ones (their UI image bundles SQL Server). `installer/docker/docker-compose.postgres.yml` is the same file for the `installer/docker` layout.
- **Launchers:** `--db sqlserver|postgres`, or `GA_DB_PROVIDER` when the flag is absent. `start_macos.sh` / `start_linux.sh` / `start_windows.cmd` add the override above (and refuse `--backend slim`). `installer/guideants.sh` / `guideants.cmd` swap `compose/core-*.yml` for `compose/postgres-separate.yml`, save the choice in `.installer_state.env` (so later runs and `stop_guideants.*` use it), and accept `--db` again to switch.
- **Switching an existing stack:** stop the running stack first, then start with `--db postgres`. For the installer, run `./installer/stop_guideants.sh` (or `stop_guideants.cmd`). For `start_*`, run `docker compose -f <stack file> --env-file .env down` from the stack's folder with the **original** `-f` list. `start_*` don't pass `--remove-orphans`, and the override only puts `mssql-express` behind a profile, so starting Postgres over a running SQL Server stack leaves `mssql-express` running. A later `down` with the Postgres `-f` list doesn't remove it either. If that already happened, add `--profile sqlserver` to that `down` (no `-v`). To go back, stop the same way (the Postgres `-f` list) and start without `--db`, or with `--db sqlserver` for the installer, which remembers the choice. SQL Server and Postgres use separate databases: data doesn't move between them, and `down` without `-v` leaves both providers' volumes (`mssql_*`, `postgres_data`) untouched.
- **Compose env:** `GA_POSTGRES_IMAGE` (default `pgvector/pgvector:pg19-trixie`), `GA_POSTGRES_PASSWORD` (default `YourStrong!Passw0rd`), and the existing `GA_DB_NAME`. The password goes into the Npgsql connection string unquoted, so it must not contain `;`, `=` or quotes.
- **Migrations:** every schema change needs one migration per provider: `GuideAntsApi.DataModel` for SQL Server and `GuideAntsApi.DataModel.Postgres` for Postgres, the latter generated with `-- --provider Postgres`. CI's `migrations-in-sync` job fails when either has pending model changes, and its `database-parity` job fails when the two migrated schemas or seeded rows differ. The commands are in [`EF_COMMANDS.md`](../src/server/GuideAntsApi.DataModel/EF_COMMANDS.md).
- **Tests:** the integration tests run on SQL Server by default. Set `GA_INTEGRATION_TEST_DB_PROVIDER=Postgres` to run them on Postgres. `GA_INTEGRATION_TEST_POSTGRES_IMAGE` overrides the image (default `pgvector/pgvector:pg19-trixie`), as `GA_INTEGRATION_TEST_MSSQL_IMAGE` does for SQL Server. `GuideAntsApi.DatabaseParity.Tests` starts both databases. CI runs the integration job once per provider.
- **Known differences:** every behavioral difference between the two databases, with what was done about it and its proving test, is in [`docs/postgres-parity-report.md`](postgres-parity-report.md).

### Copying a SQL Server database to Postgres

A **provider switch** starts on an empty database. To bring an existing SQL Server install's data along, a developer runs the database copy once. It is a command, not part of the launchers or the installer.

- **What it does:** copies every row of every GuideAnts table from SQL Server into Postgres, then reads both databases back and compares every row. It commits only if every table matches; any failure or mismatch rolls the whole copy back. SQL Server is only read: the command never changes it, so switching back is always possible.
- **What it doesn't do:** it doesn't copy files (notebook and project files live under `FileStorage:Path`, not in the database), it doesn't move encryption keys, and it doesn't keep the databases in sync. Keep the **same `SettingsSecrets`** (encrypted settings are copied as stored) and the **same file storage** when you start the install on Postgres.
- **Stop the app first.** The command refuses, naming each program, if anything else is connected to the SQL Server database or the Postgres database. A SQL Server login without `VIEW SERVER STATE` can't see other sessions: the command warns and trusts you. The default `sa` login can.
- **Both databases must match this build's schema.** If SQL Server is behind, start the app on SQL Server once with this version (it migrates on startup), then rerun. The command creates and migrates the Postgres database itself.
- **Command** (from `src/server`):

  ```bash
  dotnet run --project GuideAntsApi.DatabaseCopy -- \
    --source "<SQL Server connection string>" --target "<Postgres connection string>" [--replace]
  ```

  Both connection strings are required. Without `--replace` the target must be new: a database that doesn't exist, or one with no GuideAnts tables. If you already started the app on Postgres even once (that creates tables and seed rows), add `--replace`, which empties every GuideAnts table before copying. Exit codes: `0` copied and verified, `1` bad arguments, `2` refused (nothing was written), `3` failed (rolled back).
- **Your own stack (`start_*`)**: stop the stack, then start only the two databases: `docker compose -f <stack file> -f docker-compose.postgres.yml --env-file .env --profile sqlserver up -d mssql-express postgres`. Then:
  - source: `Server=localhost,1434;Initial Catalog=<GA_DB_NAME>;User ID=sa;Password=<GA_SQL_SA_PASSWORD>;Encrypt=False;TrustServerCertificate=True` (`GA_DB_NAME` defaults to `guideants-dev`)
  - target: `Host=127.0.0.1;Port=5433;Database=<GA_DB_NAME>;Username=guideants;Password=<GA_POSTGRES_PASSWORD>`
  - afterwards `docker compose ... down` with the same `-f` list and start the stack with `--db postgres`.
- **Developer setup (API on the host):** `docker compose -f docker/docker-compose.cpu.yml up -d mssql-express` (SQL Server on `localhost,1434`) and `docker compose -f docker/docker-compose.pgsql.yml up -d` (Postgres on `localhost:5433`), with the connection strings above.
- **Installer stacks** don't publish their database ports. *Not yet tried end to end.* The idea: stop `guideants-webapi-ui`; run a temporary `alpine/socat` container on the stack's network (`guideants_guideants-network`) that forwards `127.0.0.1:1434` to `mssql-express:1433`; start a temporary `pgvector/pgvector:pg19-trixie` container on the installer's Postgres volume (check `docker volume ls`), publishing `127.0.0.1:5433`, with the installer's `POSTGRES_*` values; run the copy; remove both temporary containers; then run the installer with `--db postgres`.
- **What a failure leaves behind:** the copy itself runs in one Postgres transaction, so a failed run leaves no copied data. Creating the database and its tables happens before it and isn't undone, so a failure against a new target leaves a migrated database with only the migrations' seed rows; the message then says to rerun with `--replace`. A row Postgres rejects (for example two names that are equal under Postgres's case rules but not SQL Server's) fails the run with the table, constraint and row; fix that data on SQL Server and rerun.
- **What changes on purpose** (and is reported): dates are cut to whole microseconds (Postgres's precision; SQL Server keeps 100 ns), and a U+0000 character in text becomes U+FFFD (Postgres text can't hold it). An unpaired UTF-16 surrogate ("half an emoji") also becomes U+FFFD, but SqlClient already does that while reading, so the command can't count it.
- **Earlier Postgres databases:** one migrated before the two in-place baseline edits recorded in the parity report keeps its old behavior (`--replace` empties tables but doesn't rebuild them). Drop and recreate such a database.

### Bootstrap requirements

On first boot the API seeds `Resources/bootstrap/` data (guides, assistants, runtime-profile **install templates**). Chat behavior at inference is read from catalog `Models` rows after install. Seeding is idempotent. See [model-chat-behavior-contract.md](model-chat-behavior-contract.md).

---

## 4. Docker Lane — `docker/`

This is the operator + integration build lane.

### Pre-requisites to *use* the stack

Already covered above: Docker, Compose plugin, optional GPU runtime, ~60 GB disk, an `HF_TOKEN` if you'll download models through the wizard, and `curl`.

### Pre-requisites to *build* the images locally

| Image | Build tool | Extra pre-requisites |
|---|---|---|
| `guideants-webapi-ui` (`docker/build/webapi-ui/Dockerfile`) | `build_webapi_ui.ps1` / `.sh` | Requires the client UI to be built first via `npm run browser:build:docker` (produces `src/client/dist-browser/`). Multi-stage uses `mcr.microsoft.com/dotnet/sdk:8.0`. |
| `guideants-ai` (`docker/build/guideants-ai/Dockerfile.{cpu,cuda,rocm,vulkan,slim}`) | `build_guideants_ai.ps1` / `.sh` | Requires `dotnet publish` of `ScriptExecutionAgent` (so a host .NET 8 SDK is needed even though Dockerfiles also have an SDK stage) and BuildKit (`DOCKER_BUILDKIT=1`). CPU/CUDA/ROCm/Vulkan are full local AI variants; each bakes Node.js 22 for `mcp+sandbox://` package MCP. `slim` is the sandbox-oriented AI image for Python script execution without starting local model runtime services. The AI image also bakes the script-agent admin assets and `ga-script-exec` privacy wrapper. For cache export (`--cache-to`), use `desktop-linux` context and enable Docker Desktop containerd image store. |
| `mssql2025-express-fts` (`docker/build/mssql-fts/Dockerfile`) | `-All` switch on the AI build script | Standard Docker build. |
| `plantuml-1.2025.2` (`docker/build/Sandboxes/PlantUml/dockerfile`) | `-All` switch on the AI build script | Standard Docker build. |
| `guideants-searxng` | `docker compose build searxng` | Repo-root build context. |

### Windows line endings and Linux container entrypoints

If freshly built Linux containers fail at startup with:

`/usr/bin/env: 'bash\r': No such file or directory`

this indicates CRLF line endings in a shell entrypoint copied into the image.

Why this can be machine-specific:
- One Windows machine may have Git `core.autocrlf=true` while others do not.
- Without explicit attributes, `.sh` files can be checked out as CRLF on that machine.

Repo policy:
- `.gitattributes` enforces LF for shell scripts: `*.sh text eol=lf`.

Recovery:
1. Rebuild WebAPI+UI with no cache:
   - `pwsh .\docker\build\build_webapi_ui.ps1 -NoCache`
2. Recreate service:
   - `docker compose -f docker/docker-compose.cuda.yml up -d --no-deps --force-recreate guideants-webapi-ui`
3. Rebuild/recreate SearXNG:
   - `docker compose -f docker/docker-compose.cuda.yml build searxng`
   - `docker compose -f docker/docker-compose.cuda.yml up -d --no-deps --force-recreate searxng`

If SearXNG still appears stale, remove and rebuild:
- `docker rmi guideants-searxng:latest`
- rerun the SearXNG build.

The full AI builds are heavy: they compile local model runtime pieces such as `stable-diffusion.cpp` and include the full local AI service set. The `guideants-ai slim` build is intentionally for sandbox use: it starts `ScriptExecutionAgent` and the non-model media service, and it does not start llama, llama-admin, ASR, TTS, SD, or embeddings. BuildKit cache is mandatory for sane iteration (the script tags `guideants-ai-deps:<backend>-cache` for layer reuse).

Script execution package/config persistence is handled by `script_agent_admin_state`, mounted into `guideants-ai` at `/var/lib/guideants/script-agent-admin`. Use the admin API/state files for durable apt/pip changes; direct `apt-get install` or `pip install` inside a running container is lost when the container is recreated. Scoped venvs extend the baked `/opt/venv` runtime through `SCRIPT_EXECUTION_BASE_PYTHON_VENV`, so per-guide packages add to or override the image-provided packages instead of replacing them.

### Required env values for compose

The committed `docker/.env`:

```1:13:docker/.env
GA_WEBAPI_UI_IMAGE=guideants-webapi-ui:26132.1055
DOCLING_SERVE_MAX_SYNC_WAIT=600
DOCLING_SERVE_MAX_FILE_SIZE=524288000
DOCLING_SERVE_ENG_LOC_NUM_WORKERS=2
DOCLING_NUM_THREADS=4
# DOCLING_SERVE_API_KEY=
# GA_DOCLING_CUDA_VISIBLE_DEVICES=
GA_CONTENT_FILES_HOST_PATH=./volumes/content-files
GA_SEARXNG_CONFIG_HOST_PATH=./volumes/searxng/config
GA_SEARXNG_DATA_HOST_PATH=./volumes/searxng/data
GA_AI_CUDA_IMAGE=guideants-ai:cuda13-26132.1047
GA_AI_CPU_IMAGE=guideants-ai:cpu-26126.1012
GA_AI_ROCM_IMAGE=guideants-ai:rocm-26131.2226
GA_AI_VULKAN_IMAGE=guideants-ai:vulkan-latest
GA_EMB_DEFAULT_MODEL_PATH=harrier-oss-v1-0.6b
GA_EMB_WARMUP_ON_LOAD=1
GA_DB_NAME=guideants-dev-major-refactor-20260415
GA_DOCUMENTSERVER_ENABLED=true
GA_DOCUMENTSERVER_JWT_ENABLED=false
```

These tags must exist locally for the `local` compose files. For `ghcr` compose files (the launcher default), the images are pulled from `ghcr.io/elumenotion/*` and these `GA_AI_*` tags are not strictly required.

Optional env passthroughs the compose files read: `HF_TOKEN`,
`GA_SQL_SA_PASSWORD`, GPU layer counts, and load-mechanics settings. Routing and
model lifecycle are owned by GuideAntsApi; no container autoload setting exists.
For local debugging with API on the host and services in Docker, use `docker/.env.api-local-debug.example` as the baseline env file.

### Ports the stack publishes

| Port | Service |
|---|---|
| `5107` | `guideants-webapi-ui` (UI + API) |
| `1434` | `mssql-express` (host) → `1433` (container) |
| `5433` | `postgres` (host) → `5432` (container), only with `docker-compose.postgres.yml` (loopback-only) |
| `8110` | `guideants-ai` (full variants: llama-cpp, ASR, TTS, SD, EMB, media, sandbox via nginx; slim variant: sandbox/media only) |
| `5001` | `docling-serve` |
| `8082` | `documentserver` (loopback-only) |
| `8111` | `plantuml` |
| `8091` | `searxng` (loopback-only) |

Conflicts with local dev API on `5106` and Vite dev server on `5173` — both are free of compose collisions.

---

## 5. Recommended Setup Paths

### 5a) "Just want to run the product"

1. Install Docker Desktop / WSL2 (Windows).
2. Run `start_windows.cmd` (or the `.sh` equivalent).
3. Wait for `http://localhost:5107/` — launcher opens browser.

The launcher auto-picks `cuda13`, `rocm`, `vulkan` (Windows NVIDIA below R580), or `cpu` and pulls GHCR images. No SDKs required. Use `--backend vulkan` to force the vendor-neutral GPU stack.

### 5b) Client-only dev (UI work against dockerized API)

1. Docker stack running per 5a. For a smaller dependency set during UI work, run a split stack service subset such as `guideants-webapi-ui` plus `mssql-express` from `docker/docker-compose.cpu.yml`.
2. Node 20+ and `npm install` in `src/client`.
3. `npm run browser:dev` — connects to `http://localhost:5106/api` per `.env.development`. (Update that file or your stack to align ports if you map differently.)

### 5c) Full server dev (API on host, dependencies in Docker)

1. .NET 8 SDK on host.
2. PowerShell 7+ (PowerShell Core — works on Windows, macOS, and Linux).
3. Start dependencies only: `docker compose -f docker/docker-compose.cpu.yml up -d mssql-express` (DB; `docker-compose.mssql.yml` bundles SQL Server inside the app image instead), or `docker compose -f docker/docker-compose.pgsql.yml up -d` for Postgres (see [Postgres instead of SQL Server](#postgres-instead-of-sql-server)), and the AI services compose for whichever backend you need.
4. Create `appsettings.Development.json` from the example.
   - Ensure:
     - `DocumentServer:PublicUrl = http://localhost:8082`
     - `DocumentServer:ApiBaseUrl = http://host.docker.internal:5106`
     - `DocumentServer:JwtEnabled = false` (or true if explicitly enabling DocumentServer JWT mode)
     - if enabling JWT: `DocumentServer:JwtSecret` matches `DOCUMENTSERVER_JWT_SECRET`
5. `dotnet run --project src/server/GuideAntsApi` (or run from VS via `http` profile → `http://localhost:5106`).
6. Run client in `browser:dev` mode pointing at `:5106`.

### 5d) Image builder / docker contributor

1. Everything in 5c.
2. BuildKit enabled (`DOCKER_BUILDKIT=1` — the build scripts set this).
3. For CUDA AI image builds: NVIDIA container runtime + enough disk for multi-stage CUDA 13 images. For Vulkan builds: see [`docker/guideants-ai-vulkan.md`](../docker/guideants-ai-vulkan.md).
4. PowerShell scripts at `docker/build/build_guideants_ai.ps1` for AI backends and `docker/build/build_support_images.ps1` for MSSQL FTS, PlantUML, SearXNG, and WebAPI/UI.

---

## 6. Gaps / Things to Verify in Your Environment

A few items worth confirming explicitly before onboarding a new dev:

- **Missing scripts**: `src/client/package.json` references `../server/rebuild_server.ps1` and `../server/reset_dev_env.ps1`, but neither exists in `src/server/`. Either restore them or remove those npm scripts.
- **No pinned Node engine** in `src/client/package.json` — pin to avoid drift (Vite 6 + Vitest 4 + Electron 41 → Node 20.x or 22.x).
- **`appsettings.example.json` is not auto-copied** to `appsettings.json` — first-time devs must do this manually and replace the `SettingsSecrets` key.
- **`docker/.env` ships with stale-style local image tags** (`guideants-ai:cuda13-26132.1047` etc.) — irrelevant if you use the GHCR compose files but will fail `docker compose up` on the `local` compose files unless you build them first.
- **CUDA 13 needs NVIDIA R580+ drivers** — the Windows launcher enforces this for `cuda13` and falls back to `vulkan` when the driver is older; manual `docker compose` does not auto-select.
- **HF token must be set in UI** (`Settings → Connections → HuggingFace`); the API does *not* accept per-request token overrides per the setup guide.
- **Python**: there is no required host Python install. `src/python/pptx` runs inside the `ScriptExecutionAgent`/sandbox containers; Python 3.11 and Node.js 22 are baked into the full `guideants-ai` images (cpu/cuda/rocm/vulkan), including `npx` for package MCP. The sandbox-oriented `slim` AI variant also includes Node.js. Script executions use per-`project + guide` venvs in the `script_agent_admin_state` volume, layered over the image's `/opt/venv` packages. Only install Python on the host if you specifically want to iterate on `src/python/pptx` outside Docker.

---

## Summary Matrix

| Lane | Mandatory | Optional |
|---|---|---|
| **Run only** | Docker + Compose, ~60 GB disk, curl, WSL2 (Win) | NVIDIA R580+, AMD ROCm GPU, Vulkan GPU (`--backend vulkan`), HF token |
| **Client dev** | Node 20+/22+, npm, `.env.*` files, a running API | Electron 41 (desktop), ANALYZE=true tooling |
| **Server dev** | .NET 8 SDK, PowerShell 7+ (cross-platform), `appsettings*.json`, SQL Server (containerized) | EF CLI tools for migrations, Azure Speech key (if testing Azure speech path), local/admin test accounts for role-gated endpoint checks |
| **Docker builds** | All of the above + BuildKit, GPU runtime for CUDA/ROCm/Vulkan image builds, dotnet publish for ScriptExecutionAgent | GHCR write access (only for publish workflows) |

---

## 7. System Guide (GuideAnts Guide)

The **System Guide** is a seeded, admin-managed in-app assistant exposed via the header flyout
(GuideAnts Guide button). It is **not** a normal user project.

| Topic | Detail |
|---|---|
| **What it is** | Two bootstrap guides (user + admin) in a hidden **system project**, each published with **App Identity** auth so signed-in GuideAnts users chat without API keys or webhooks. |
| **Visibility** | The system project is excluded from Home/Projects listings. Non-admins receive **404** on direct project URLs; admins reach it via **Settings → System Guides** (`/settings/system-guides`). |
| **Auth** | Published guides use `AuthMode = AppIdentity`. The flyout sends the same-host `GuideAnts.Auth` session cookie — **no token is minted or stored client-side**. |
| **Admin editing** | Admins open **Settings → System Guides** to edit guide instructions, publish settings (Auth tab is read-only App Identity), and workspace content. |
| **Seeding** | On startup, `GuideAntsSystemSeeder` creates one system project, two guides, two AppIdentity published rows, and persists IDs in the `GuideAntsSystem` settings section. Re-runs are idempotent. |

For implementation and acceptance details, see `docs/guideants-guide-implementation-plan.md` and
`docs/guideants-guide/STATUS.md`.
