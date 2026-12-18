# DxAudio dev container

A fast, reliable VS Code devcontainer for working on this Unity UPM package, with every agentic coding frontend
pre-installed and wired to a shared MCP server fleet.

## What's inside

| Layer            | Tools                                                                                                                                                                                                                                                             |
| ---------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Runtimes         | .NET SDK 10.0.404, Node.js LTS via NVM, Python 3 + uv/uvx                                                                                                                                                                                                         |
| Coding CLIs      | `@nanocollective/nanocoder`, `@opencode/cli` (OpenCode v2), `@openai/codex`, `@anthropic-ai/claude-code` (npm `latest`, refreshed on create and every start), Google Antigravity `agy` (native binary baked from the vendor manifest, refreshed via `agy update`) |
| Gateway backends | `codex-zai`, `claude-zai` (Z.ai GLM Coding Plan) and `codex-openrouter`, `claude-openrouter` (OpenRouter) launchers                                                                                                                                               |
| Repo tooling     | PowerShell (lint scripts), CSharpier via `dotnet tool restore`                                                                                                                                                                                                    |
| MCP servers      | unity (official Unity CLI, ~140 tools), github (all toolsets), context7, fetch, git, zai-vision, zai-web-search, zai-image — auto-configured into Claude Code, Codex, OpenCode, Nanocoder, VS Code, Cursor, and Antigravity                                       |
| CLI comfort      | ripgrep, fd, bat, fzf, zoxide, jq, tree, htop, ncdu                                                                                                                                                                                                               |

## Why `npm install` never needs sudo

The npm coding CLIs are installed **as the `vscode` user** during the image build. The base image's NVM directory is
group-writable through the stable `nvm` group, and the global npm prefix is `chgrp nvm` + `chmod g+rws` so the tree
survives Dev Containers' UID remapping. `install_npm_tools.py` verifies every required path is writable before doing
anything and **fails with a remediation message instead of invoking sudo** or creating mixed-ownership installs. If npm
is temporarily unreachable at container start, the image-baked versions keep working (bounded offline checks with
`--offline-ok`).

## Project tools

Each checkout has a Docker volume for `node_modules`. The spelling checker and formatters load their files from
the volume. Your host keeps its own install. A container rebuild activates the mount for an existing checkout.

On creation, `on_create.py` checks the mount, repairs project and cache ownership if needed, then installs the project
tools as `vscode`. The install uses the npm cache and leaves the host lockfile alone. If the install fails, correct the error
and run `npm install --include=dev --ignore-scripts --no-save` inside the container. Run the same command after
changing the development dependencies in `package.json`.

## Open speed and rebuilds

- The Dockerfile builds with Docker layer cache **enabled** (unlike NovaSharp's `--no-cache` setup): cold builds take a
  few minutes, rebuilds are seconds.
- The moving npm `latest` dist-tags are resolved at container create/start by `install_npm_tools.py`, which only
  installs tools whose installed version differs — a no-op when everything is current.
- Other named volumes persist npm + uv caches and every agent's auth home (`~/.codex`, `~/.claude`, `~/.claude-zai`,
  `~/.claude-openrouter`, `~/.local/share/opencode`, `~/.config/nanocoder`, `~/.gemini`) across **full rebuilds**: log in once. The
  image pre-creates those mount targets with `vscode` ownership so fresh volumes start writable (Docker seeds a new
  volume from the image path when it exists, and from `root:root` when it does not); `post_start.py` and the launchers
  additionally self-heal any root-owned volume in place via passwordless sudo.

## Credentials: `.env.local` first

Secrets live in a gitignored `.env.local` at the workspace root (template: `.env.local.example`). `on_create.py`
bootstraps it (auto-generating `UNITY_MCP_TOKEN`) and sources it into every interactive shell via a marker- delimited
`~/.bashrc` block. The gateway launchers additionally **self-load `.env.local`** (workspace root beside the script, then
the current directory, or `AI_BACKENDS_ENV_FILE`), so agent Bash tools, tasks, and CI — which skip rc files — resolve
credentials too. Variables already exported in the environment always win over the file. `remoteEnv` additionally
forwards `GITHUB_PERSONAL_ACCESS_TOKEN`, `GITHUB_TOKEN`, `ZAI_API_KEY`, `OPENROUTER_API_KEY`, and `GEMINI_API_KEY` from the
host shell as fallbacks, and it points `UV_PROJECT_ENVIRONMENT` at `/home/vscode/.venvs/dxaudio`. The checkout is a bind mount of the
host drive, so a project `.venv` would be shared with the host platform and each side would rewrite `pyvenv.cfg` for
itself; the container keeps its environment outside the checkout instead. Prefer `.env.local`; never commit it.

Regenerate the machine-local MCP configs any time with `npm run mcp:sync`.

## Codex app-server daemon

The `codex` TUI does not run the agent itself. It attaches to a managed app-server daemon, a second copy of Codex
that Codex installs under `~/.codex/packages/app-server-daemon` and updates on its own. The daemon fetches the model
list with its own version as `client_version`, so a daemon older than the CLI hides newer models. The npm refresh
never touches that package, and `~/.codex` is a persisted volume. The daemon's updater runs only while the container
is up: five minutes after the daemon starts, then hourly. Without help, a Codex release that lands while the
container is stopped leaves the next start's first session on the previous daemon.

`post_start.py` therefore runs `codex_daemon.py` after the npm refresh. It runs `codex app-server daemon update`,
which installs the production release and keeps the daemon's hourly updates on. When that fails, times out, or
leaves the daemon older than the CLI, it pins the CLI's own package with `--from-cli --yes`, and the next start
returns the daemon to production updates. A daemon newer than the CLI stays, since the copy would downgrade it, and
so does an equal one that can still update itself. A failure is a warning, never a boot failure. The update can start the
daemon's updater loop, which passes its environment to every daemon it launches, so it runs with `.env.local`
loaded. Check the versions with `codex app-server daemon version` while a session is open: `appServerVersion`
should be at least `cliVersion`. To align by hand, run `python3 .devcontainer/codex_daemon.py`. That restarts a
running daemon, so restart open `codex` sessions afterwards.

## Antigravity CLI (`agy`)

The Antigravity CLI is a native single binary, not an npm package. The image bakes the vendor manifest's latest
payload (`antigravity-cli-auto-updater` service, sha512-verified — the same channel the official `install.sh` uses)
into the user-owned `~/.local/bin/agy`, and `antigravity_cli.py` refreshes it through the binary's own `agy update`
on create and start. A missing or un-updatable copy is a warning that keeps the baked version, never a boot failure.

`agy` authenticates with an interactive Google login on first run, persisted in the `dxaudio-antigravity-home`
volume (`~/.gemini`, where `agy` writes `antigravity-cli/antigravity-oauth-token` with mode 0600 when no Linux Secret
Service keyring is running), so you log in once per rebuild. `GEMINI_API_KEY` is forwarded as an optional credential
for API-key/headless mode; on a fresh home without OAuth, API-key mode also requires setting
`"modelProvider": "gemini"` in `~/.gemini/antigravity-cli/settings.json` (or passing
`--settings='{"modelProvider":"gemini"}'`; see [Antigravity install docs](https://antigravity.google/docs/install/)).
`npm run mcp:sync` writes the workspace `.agents/mcp_config.json` (seventh frontend): stdio
entries carry no `type` field (Antigravity infers stdio from `command`), and every credential-bearing server spawns
through a bash wrapper that sources `.env.local` at spawn time, because Antigravity's env expansion inside
`headers` is undocumented.

## Native and gateway backends

`codex` and `claude` keep their native OpenAI/Anthropic backends. Profile and approval-file writes are handled by typed
`backend_state.py`; the launcher owns credential loading and launches. The gateway launchers are per-process opt-ins
installed by `python3 .devcontainer/ai_backends.py install` (run at create and start):

- `codex-zai` uses a `devcontainer-zai` profile against Z.ai's Responses API with a pinned glm-5.3 model catalog.
- `claude-zai` uses Z.ai's Anthropic-compatible endpoint with a separate `~/.claude-zai` state directory, so native
  credentials and sessions stay isolated. The launcher keeps `ZAI_API_KEY` (and the `Z_AI_API_KEY` alias) exported — the
  same secret already present as `ANTHROPIC_AUTH_TOKEN` — so project `.mcp.json` `${ZAI_API_KEY}` expansion reaches MCP
  servers; `zai-web-search` sends an empty bearer and `zai-vision` refuses to start without it.
- `codex-openrouter` uses a `devcontainer-openrouter` profile against OpenRouter's OpenAI-compatible Responses API
  (`https://openrouter.ai/api/v1`) with command-backed auth, which unlocks OpenRouter's live model catalog.
- `claude-openrouter` uses OpenRouter's Anthropic skin (`ANTHROPIC_BASE_URL=https://openrouter.ai/api`,
  `ANTHROPIC_AUTH_TOKEN`, explicitly empty `ANTHROPIC_API_KEY`) with an isolated `~/.claude-openrouter` state directory
  and gateway model discovery enabled.
- Credentials come from `ZAI_API_KEY`/`Z_AI_API_KEY` and `OPENROUTER_API_KEY`/`OPEN_ROUTER_API_KEY` (`.env.local` is
  self-loaded) and are never written to a repository or generated profile.
- Z.ai overrides: `CODEX_ZAI_MODEL`, `CODEX_ZAI_REASONING_EFFORT` (`low|high|max`), `ZAI_API_TIMEOUT_MS`,
  `CLAUDE_ZAI_CONFIG_DIR`, `CLAUDE_ZAI_{SONNET,OPUS,HAIKU}_MODEL`.
- OpenRouter overrides: `CODEX_OPENROUTER_MODEL`, `CODEX_OPENROUTER_REASONING_EFFORT` (`low|medium|high|xhigh|max`),
  `OPENROUTER_API_TIMEOUT_MS`, `CLAUDE_OPENROUTER_CONFIG_DIR`, `CLAUDE_OPENROUTER_{FABLE,SONNET,OPUS,HAIKU}_MODEL`,
  `CLAUDE_OPENROUTER_SUBAGENT_MODEL`, `CLAUDE_OPENROUTER_GATEWAY_DISCOVERY`.
- Contract tests live in `scripts/tests/test_ai_backends.py` (stubs, no network) and `scripts/tests/test_mcp_sync.py`
  (syncs into a throwaway workspace; asserts fleet parity across frontends and that no secrets land on disk). Both run
  via `scripts/tests/run_all.py` in CI.

Inside the container Claude's experimental Linux subprocess scrubber is disabled by default
(`AI_BACKENDS_CLAUDE_SUBPROCESS_ENV_SCRUB=0`; legacy `CLAUDE_ZAI_SUBPROCESS_ENV_SCRUB` stays honored): Docker's seccomp
profile blocks bubblewrap's namespaces, and the outer devcontainer is already the isolation boundary. Outside a
container the stronger scrubber is retained.

## Unity workflow (host + container)

Unity's official CLI MCP server (`unity mcp`, ~140 tools) runs on the **host**; agents in the container reach it over
`host.docker.internal`:

```bash
# On the host (once per project):
cd /path/to/UnityProject && unity pipeline install

# On the host (keep running while agent containers are up):
npm run unity:mcp:host             # bridges `unity mcp` on http://0.0.0.0:9020/mcp

# Host-side GUI clients (Cursor, Windsurf, Claude Desktop):
unity mcp configure <client>
```

Container agents connect to `http://host.docker.internal:<port>/mcp` (default 9020, configured automatically by
`npm run mcp:sync`). Automatic port forwarding, restoration, and forwarding on URL open are disabled: these create
host-to-container tunnels, while Unity needs container-to-host access. A tunnel on the bridge port can shadow the
Windows host listener and return no HTTP bytes. These settings do not close tunnels already active in a running VS Code
window. If an older session still forwards a bridge port, stop it in VS Code's Ports view. Restart the host bridge;
Windows startup now checks the Docker host route and selects another port if that route is intercepted. Explicit
forwarding for container services remains available in that view. Full details: `.llm/mcp/README.md`.

## Host networking note (Linux)

On Linux hosts the container reaches host services via the `host-gateway` add-host in `runArgs`. Keep wired Ethernet and
Wi-Fi from being active simultaneously on the same IPv4 subnet (weak-host ARP ambiguity breaks long-lived model
streams). macOS/Docker Desktop is unaffected.
