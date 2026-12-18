#!/usr/bin/env python3
"""Post-start script: refresh moving npm CLIs, bring Codex's managed daemon up to
the refreshed CLI, and regenerate MCP configs on every container start. This is
what makes the setup durable across full rebuilds and fresh clones: everything
machine-local is derived from committed scripts plus the gitignored .env.local.

Typed Python port of ``post-start.sh`` (issue #171).
"""

from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path
from typing import Dict, List, Optional, Sequence, Tuple

sys.dont_write_bytecode = True

from env_local import load_environment

from _lifecycle_common import (
    ENV_BLOCK_BEGIN,
    ENV_BLOCK_END,
    SHELL_RC_FILES,
    append_bashrc_block,
    awk_strip_env_block,
    bashrc_has_block_end,
    read_bashrc_text,
    repair_cache_ownership,
    repair_ownership,
    resolve_workspace,
    run_child,
    run_child_strict,
    write_bashrc_text,
)

DOCTOR_FILTER_PATTERN = re.compile(r"❌|divergent|Repairing|authenticates")

AGENT_CONFIG_DIRS: Tuple[str, ...] = (
    ".codex",
    ".claude",
    ".claude-zai",
    ".claude-openrouter",
    ".local/share/opencode",
    ".config/nanocoder",
    ".gemini",
)


def refresh_npm_tools(workspace: Path) -> None:
    """Refresh the npm coding tools with the start-time retry budgets."""
    env: Dict[str, str] = dict(os.environ)
    env["DXAUDIO_NPM_INSTALL_ATTEMPTS"] = os.environ.get("DXAUDIO_NPM_START_ATTEMPTS") or "2"
    env["NPM_CONFIG_FETCH_RETRIES"] = os.environ.get("DXAUDIO_NPM_START_FETCH_RETRIES") or "1"
    env["NPM_CONFIG_FETCH_TIMEOUT"] = os.environ.get("DXAUDIO_NPM_START_FETCH_TIMEOUT_MS") or "10000"
    run_child_strict([sys.executable, ".devcontainer/install_npm_tools.py", "--offline-ok"], workspace, env)


def refresh_antigravity(workspace: Path) -> None:
    """Refresh the native Antigravity CLI with a bounded start-time budget; the baked copy survives failure."""
    env: Dict[str, str] = dict(os.environ)
    env["DXAUDIO_ANTIGRAVITY_UPDATE_TIMEOUT_SECONDS"] = os.environ.get("DXAUDIO_ANTIGRAVITY_UPDATE_TIMEOUT_SECONDS") or "30"
    code = run_child([sys.executable, ".devcontainer/antigravity_cli.py"], workspace, env)
    if code != 0:
        print("⚠️  Antigravity CLI refresh failed; keeping the image-baked version.", file=sys.stderr)


def align_codex_daemon(workspace: Path, environment: Dict[str, str]) -> None:
    """Bring Codex's managed app-server daemon up to the refreshed CLI before the first session.

    The ``codex`` TUI attaches to a daemon that lives in the persisted
    ``~/.codex`` volume and updates itself only while the container runs, so a
    release that landed while the container was stopped would serve the first
    session from the previous daemon and hide the newer models. The update may
    spawn the daemon's updater loop, which launches every later daemon with its
    own environment, so it gets the .env.local-loaded one, like the opencode
    warm attach. A failure warns and never stops the boot.
    """
    env: Dict[str, str] = dict(environment)
    env["DXAUDIO_CODEX_DAEMON_UPDATE_TIMEOUT_SECONDS"] = environment.get("DXAUDIO_CODEX_DAEMON_UPDATE_TIMEOUT_SECONDS") or "90"
    code = run_child([sys.executable, ".devcontainer/codex_daemon.py"], workspace, env)
    if code != 0:
        print("⚠️  Codex daemon alignment failed; the first codex session may use an older daemon.", file=sys.stderr)


def repair_agent_config_ownership(home: Path) -> None:
    """Repair root-owned agent config homes in place (every later chmod fails otherwise)."""
    for relative in AGENT_CONFIG_DIRS:
        agent_dir = home / relative
        if agent_dir.is_dir() and not os.access(agent_dir, os.W_OK):
            repair_ownership(agent_dir)


def replace_bashrc_block(home: Path, workspace: Path) -> None:
    """Ensure the shell env block is present and current.

    Older images wrote a naive ``set -a; . .env.local`` which dies on a UTF-8
    BOM (leaving agent CLIs with empty credentials); replace any previous block
    with the tolerant env-local.sh loader. A block that is present is stripped
    and re-appended at the end; a bashrc without the block gains it.
    """
    for rc in SHELL_RC_FILES:
        replace_rc_block(home, workspace, rc)


def replace_rc_block(home: Path, workspace: Path, rc: str) -> None:
    """Strip and re-append the env block in one shell rc file."""
    if bashrc_has_block_end(home, rc):
        write_bashrc_text(home, awk_strip_env_block(read_bashrc_text(home, rc)), rc)
    if not bashrc_has_block_end(home, rc):
        workspace_arg = str(workspace)
        home_arg = str(home)
        block: List[str] = [
            ENV_BLOCK_BEGIN,
            "# Sourced via .devcontainer/env-local.sh (BOM/CRLF-tolerant; fills empty vars).",
            "# precedence=file lets MCP credential names in .env.local override a stale",
            "# copy already exported into this session, so a rotated PAT applies without",
            "# rebuilding the container. PATH and other vars keep the default rule.",
            f'if [ -f "{workspace_arg}/.devcontainer/env-local.sh" ]; then',
            f'    . "{workspace_arg}/.devcontainer/env-local.sh"',
            "    DXAUDIO_ENV_LOCAL_PRECEDENCE=file",
            f'    load_env_local "{workspace_arg}/.env.local"',
            "fi",
            f'export NANOCODER_MCPSERVERS_FILE="{workspace_arg}/.nanocoder/mcp.json"',
            f'export PATH="{home_arg}/.local/bin:${{PATH}}"',
            ENV_BLOCK_END,
        ]
        append_bashrc_block(home, block, rc)


def child_env_with_env_local(repo_root: Path) -> Dict[str, str]:
    """Load credentials for child tools without spawning a shell.

    File precedence applies only to managed credentials; PATH and unrelated
    non-empty variables retain their inherited values.
    """
    environment = dict(os.environ)
    if 'DXAUDIO_ENV_LOCAL_PRECEDENCE' in environment:
        environment['DXAUDIO_ENV_LOCAL_PRECEDENCE'] = 'file'
    try:
        return load_environment(repo_root / '.env.local', environment, prefer_file=True)
    except OSError:
        print('Cannot read .env.local; aborting startup.', file=sys.stderr)
        raise SystemExit(11)


def repair_credential_aliases(workspace: Path, env: Optional[Dict[str, str]]) -> None:
    """Run the MCP credential doctor when .env.local exists, showing only its findings.

    Reconciles credential aliases BEFORE the config sync: when .env.local carries
    both names for one credential with different values, every generated config
    references the stale one and the hosted GitHub MCP answers 401. ``--repair``
    probes which value actually authenticates and rewrites the loser in place; it
    never writes on an unproven guess and never prints a credential.
    """
    if not (workspace / ".env.local").is_file():
        return
    node = shutil.which("node")
    if node is None:
        print("node: command not found; skipping the credential repair.", file=sys.stderr)
        return
    completed = subprocess.run(
        [node, ".llm/mcp/mcp-doctor.mjs", "--repair"],
        cwd=str(workspace),
        env=env,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
    )
    output = (completed.stdout or "") + (completed.stderr or "")
    for line in output.splitlines():
        if DOCTOR_FILTER_PATTERN.search(line):
            print(line)


def recycle_stale_service(workspace: Path) -> None:
    """Recycle a stale shared opencode service so the next session respawns healthy.

    Every opencode session attaches to ONE shared background server
    (``serve --service``) that inherits the environment of whichever client
    started it and keeps it for life. Repairing .env.local therefore leaves NEW
    sessions still broken - they are fine, the singleton behind them is not. A
    matching service is never touched, and a missing .env.local is a no-op.
    """
    run_child([sys.executable, str(workspace / ".devcontainer" / "recycle_stale_opencode_service.py")], workspace)


def warm_opencode_service(environment: Dict[str, str]) -> None:
    """Touch the shared service so the first attach never reports no MCP servers.

    OpenCode V2 runs a shared background server (``serve --service``) that
    lazy-loads project config on first attach: the very first ``opencode mcp
    list`` after a service restart can briefly report "No MCP servers
    configured". Warm the service at startup so that race never surfaces in a
    user's first command.

    The attach must carry the .env.local-loaded environment: the service keeps
    the environment of whoever starts it first for its entire life, and the
    raw lifecycle environment holds the remoteEnv-forwarded EMPTY strings for
    credentials the host never set, which would 401 the remote MCP servers
    for every session until the next recycle.
    """
    subprocess.run(["opencode", "mcp", "list"], capture_output=True, check=False, env=environment)
    time.sleep(1)
    subprocess.run(["opencode", "mcp", "list"], capture_output=True, check=False, env=environment)


def main(argv: Sequence[str]) -> int:
    workspace = resolve_workspace(argv)
    os.chdir(workspace)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(line_buffering=True)  # type: ignore[union-attr]
    home = Path.home()

    refresh_npm_tools(workspace)
    repair_agent_config_ownership(home)
    refresh_antigravity(workspace)
    run_child_strict([sys.executable, ".devcontainer/ai_backends.py", "install"], workspace)
    replace_bashrc_block(home, workspace)
    repair_cache_ownership(home)

    env = child_env_with_env_local(workspace)
    repair_credential_aliases(workspace, env)
    run_child_strict([sys.executable, ".llm/mcp/sync_mcp.py", str(workspace)], workspace, env)

    # After the sync, so a restarted daemon reads the regenerated config, and
    # with the file reloaded, so a credential the repair rewrote reaches it.
    align_codex_daemon(workspace, child_env_with_env_local(workspace))

    if shutil.which("opencode") is not None:
        recycle_stale_service(workspace)
        # The repair above may rewrite .env.local in place, and the service keeps
        # the warm attach's environment for its whole life. Reload the file so a
        # repaired credential reaches the singleton instead of the rejected one.
        warm_opencode_service(child_env_with_env_local(workspace))

    print("✅ DxAudio dev container ready.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
