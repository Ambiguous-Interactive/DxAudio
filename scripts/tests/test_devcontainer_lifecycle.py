#!/usr/bin/env python3
"""devcontainer lifecycle contract tests for the typed Python port (issue #171).

The four lifecycle entry points (``on_create.py``, ``post_create.py``,
``post_start.py``, ``update_content.py``) boot the container, so their
contracts run here in sandbox workspaces and homes with stub children on
PATH: no real npm install, backend install, MCP sync, or pip install is
touched, and the real ``.env.local`` is never read. The suite skips on
non-POSIX hosts, where the bash children and permission bits cannot exist.
"""

from __future__ import annotations

import json
import os
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import uuid
from pathlib import Path
from typing import Dict, List, Sequence, Tuple

sys.dont_write_bytecode = True

from _test_helpers import assert_exit_code, assert_true, failure_count, run_cases, resolve_bash

TESTS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TESTS_DIR.parent.parent
LIFECYCLE_DIR = REPO_ROOT / ".devcontainer"

BEGIN = "# >>> DxAudio devcontainer env >>>"
END = "# <<< DxAudio devcontainer env <<<"

STUB_RECORD = (
    "#!/usr/bin/env bash\n"
    '{ printf "STUB %s|" "$(basename "$0")"; printf " %s" "$@"; '
    'printf " |ENV:%s\\n" "$(env | grep -E \'^(GITHUB_PERSONAL_ACCESS_TOKEN)=\' | tr \'\\n\' \';\')"; } '
    '>> "$MARKER"\n'
    "exit 0\n"
)
FAILING_STUB = STUB_RECORD.replace("exit 0\n", "exit 1\n")

DOTNET_STUB = (
    "#!/usr/bin/env bash\n"
    'if [ "$1" = "tool" ] && [ "$2" = "restore" ]; then\n'
    '  count="$(cat "$DOTNET_STUB_COUNT" 2>/dev/null || echo 0)"; count=$((count+1)); echo "$count" > "$DOTNET_STUB_COUNT"\n'
    '  printf "dotnet tool restore attempt %s\\n" "$count" >> "$MARKER"\n'
    '  [ "$count" -ge 2 ] && exit 0\n'
    "  exit 1\n"
    "fi\n"
    "exit 0\n"
)

PYTHON3_FAILS_STUB = "#!/usr/bin/env bash\nexit 1\n"


def posix_available() -> bool:
    """The lifecycle contracts need bash children and POSIX permission bits."""
    return os.name == "posix" and resolve_bash() is not None


def stat_mode(path: Path) -> int:
    return stat.S_IMODE(os.stat(path).st_mode)


class Sandbox:
    """One isolated workspace plus home, with stub children and a marker log."""

    def __init__(self) -> None:
        self.root = Path(tempfile.gettempdir()) / f"lifecycle-{uuid.uuid4().hex}"
        self.ws = self.root / "ws"
        self.home = self.root / "home"
        self.stubs = self.root / "stubs"
        for directory in (self.ws / ".devcontainer", self.ws / ".llm/mcp", self.home, self.stubs):
            directory.mkdir(parents=True)
        self.marker = self.root / "marker.log"
        shutil.copy(LIFECYCLE_DIR / "env-local.sh", self.ws / ".devcontainer" / "env-local.sh")
        for name in ("env_local.py", "recycle_stale_opencode_service.py"):
            shutil.copy(LIFECYCLE_DIR / name, self.ws / ".devcontainer" / name)
        for relative in (
            ".devcontainer/install_npm_tools.py",
            ".devcontainer/ai_backends.py",
            ".devcontainer/antigravity_cli.py",
            ".devcontainer/codex_daemon.py",
            ".llm/mcp/sync_mcp.py",
        ):
            self.write_stub(self.ws / relative, STUB_RECORD)
        self.write_stub(self.stubs / "node", STUB_RECORD)
        # Credential-shaped variables are scrubbed from the child environment:
        # a devcontainer session forwards real secrets, and the stubs record
        # what they saw, so only sandbox-seeded values may ever be recorded.
        credential_keys = (
            "GITHUB_PERSONAL_ACCESS_TOKEN",
            "GITHUB_MCP_PAT",
            "GITHUB_TOKEN",
            "ZAI_API_KEY",
            "Z_AI_API_KEY",
            "OPENROUTER_API_KEY",
            "OPEN_ROUTER_API_KEY",
            "CONTEXT7_API_KEY",
            "UNITY_MCP_TOKEN",
            "ANTHROPIC_AUTH_TOKEN",
            "ANTHROPIC_API_KEY",
            "DXAUDIO_ENV_LOCAL_PRECEDENCE",
        )
        self.env: Dict[str, str] = {key: value for key, value in os.environ.items() if key not in credential_keys}
        self.env["HOME"] = str(self.home)
        self.env["PATH"] = f"{self.stubs}:/usr/bin:/bin"
        self.env["MARKER"] = str(self.marker)
        self.env["UNITY_MCP_HTTP_PORT"] = "1"

    def write_stub(self, path: Path, content: str) -> Path:
        if path.suffix == ".py":
            exit_code = 1 if content == FAILING_STUB else 0
            content = (
                "import os, sys\nfrom pathlib import Path\n"
                "value = os.environ.get('GITHUB_PERSONAL_ACCESS_TOKEN')\n"
                "env = 'GITHUB_PERSONAL_ACCESS_TOKEN=' + value + ';' if value is not None else ''\n"
                "with Path(os.environ['MARKER']).open('a') as marker:\n"
                "    marker.write('STUB ' + Path(__file__).name + '|' + ''.join(' ' + arg for arg in sys.argv[1:]) + ' |ENV:' + env + '\\n')\n"
                f"sys.exit({exit_code})\n"
            )
        path.write_text(content)
        path.chmod(0o755)
        return path

    def dotnet_stub(self, count_file: Path) -> None:
        self.env["DOTNET_STUB_COUNT"] = str(count_file)
        self.write_stub(self.stubs / "dotnet", DOTNET_STUB)

    def run(self, entry: str) -> Tuple[int, str]:
        completed = subprocess.run(
            [sys.executable, str(LIFECYCLE_DIR / entry), str(self.ws)],
            env=self.env,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        return completed.returncode, (completed.stdout or "") + (completed.stderr or "")

    def marker_lines(self) -> List[str]:
        if not self.marker.is_file():
            return []
        return self.marker.read_text().splitlines()

    def bashrc(self) -> str:
        return (self.home / ".bashrc").read_text()

    def zshrc(self) -> str:
        path = self.home / ".zshrc"
        return path.read_text() if path.is_file() else ""

    def cleanup(self) -> None:
        shutil.rmtree(self.root, ignore_errors=True)


def expected_block_lines(ws: Path, home: Path, precedence: bool) -> List[str]:
    """The bashrc block the ported scripts write, line for line."""
    ws_arg = str(ws)
    home_arg = str(home)
    lines = [
        BEGIN,
        "# Sourced via .devcontainer/env-local.sh (BOM/CRLF-tolerant; fills empty vars).",
    ]
    if precedence:
        lines += [
            "# precedence=file lets MCP credential names in .env.local override a stale",
            "# copy already exported into this session, so a rotated PAT applies without",
            "# rebuilding the container. PATH and other vars keep the default rule.",
        ]
    lines += [
        f'if [ -f "{ws_arg}/.devcontainer/env-local.sh" ]; then',
        f'    . "{ws_arg}/.devcontainer/env-local.sh"',
    ]
    if precedence:
        lines += ["    DXAUDIO_ENV_LOCAL_PRECEDENCE=file"]
    lines += [
        f'    load_env_local "{ws_arg}/.env.local"',
        "fi",
        f'export NANOCODER_MCPSERVERS_FILE="{ws_arg}/.nanocoder/mcp.json"',
        f'export PATH="{home_arg}/.local/bin:${{PATH}}"',
        END,
    ]
    return lines


def assert_bashrc(bashrc: str, ws: Path, home: Path, precedence: bool, above_lines: Sequence[str]) -> None:
    """Pin the whole bashrc result: the kept content, a fresh line, then the block.

    ``above_lines`` are the stripped lines that survive above the block (none
    on a fresh home). The scripts write ``stripped + newline + block`` and the
    append adds the same fresh line the bash originals added, so a re-run over
    a bashrc that already ends with the block passes the previous blank
    separator line in ``above_lines``.
    """
    block = "\n".join(expected_block_lines(ws, home, precedence)) + "\n"
    stripped = "\n".join(above_lines) + "\n" if above_lines else ""
    expected = stripped + "\n" + block
    assert_true(bashrc == expected, f"bashrc should be exactly the kept content plus the block, got:\n{bashrc!r}")


def stub_calls(lines: Sequence[str]) -> List[str]:
    """The recorded child calls in order (marker lines without the env halves)."""
    return [line.split(" |ENV:", 1)[0].strip() for line in lines if "|ENV:" in line]


def stub_envs(lines: Sequence[str]) -> List[str]:
    """The recorded child environments in order."""
    return [line.split(" |ENV:", 1)[1] for line in lines if "|ENV:" in line]


def case_on_create_bootstraps_and_is_idempotent() -> None:
    sandbox = Sandbox()
    try:
        code, output = sandbox.run("on_create.py")
        assert_exit_code(0, "on_create should succeed in a sandbox", code)
        env_local = sandbox.ws / ".env.local"
        assert_true(env_local.is_file(), "on_create should bootstrap .env.local")
        mode = stat_mode(env_local)
        assert_true(mode == 0o600, f".env.local should be mode 600, got {oct(mode)}")
        content = env_local.read_text()
        match = re.search(r"UNITY_MCP_TOKEN=([0-9a-f]{48})\n", content)
        assert_true(match is not None, f".env.local should carry a 48-hex UNITY_MCP_TOKEN, got:\n{content}")
        for key in ("ZAI_API_KEY=", "OPENROUTER_API_KEY=", "GITHUB_PERSONAL_ACCESS_TOKEN=", "CONTEXT7_API_KEY="):
            assert_true(key in content, f".env.local should list {key}")
        # A fresh home yields a bashrc that is exactly the fresh line plus the block.
        assert_bashrc(sandbox.bashrc(), sandbox.ws, sandbox.home, precedence=False, above_lines=[])
        # zsh terminals (and agents launched from them) need the same block.
        assert_bashrc(sandbox.zshrc(), sandbox.ws, sandbox.home, precedence=False, above_lines=[])
        assert_true(
            stub_calls(sandbox.marker_lines())
            == [
                "STUB install_npm_tools.py| --offline-ok",
                "STUB antigravity_cli.py|",
                "STUB ai_backends.py| install",
                f"STUB sync_mcp.py| {sandbox.ws}",
            ],
            f"on_create should call the four children with the documented arguments, got {stub_calls(sandbox.marker_lines())}",
        )

        before = env_local.read_text()
        code, output = sandbox.run("on_create.py")
        assert_exit_code(0, "a second on_create run should stay green", code)
        assert_true(env_local.read_text() == before, "a second run must keep the existing .env.local byte for byte")
        # The replacement keeps the previous block's blank separator line, so a
        # re-run's bashrc is the separator, a fresh line, then the block.
        assert_bashrc(sandbox.bashrc(), sandbox.ws, sandbox.home, precedence=False, above_lines=[""])
        assert_true(sandbox.bashrc().count(BEGIN) == 1, "a second run must not duplicate the bashrc block")
        assert_true(sandbox.zshrc().count(BEGIN) == 1, "a second run must not duplicate the zshrc block")
        print(output)
    finally:
        sandbox.cleanup()


def case_node_modules_has_a_private_volume() -> None:
    spec = (LIFECYCLE_DIR / "devcontainer.json").read_text(encoding="utf-8")
    config = json.loads(re.sub(r"(?m)^\s*//.*$", "", spec))
    mounts = [set(entry.split(",")) for entry in config["mounts"]]
    target = "target=${containerWorkspaceFolder}/node_modules"
    matches = [mount for mount in mounts if target in mount]
    assert_true(len(matches) == 1, "mount node_modules separately from the host checkout")
    assert_true(
        {"type=volume", "volume-nocopy"} <= matches[0] and any(
            part.startswith("source=") and "${devcontainerId}" in part for part in matches[0]
        ),
        "use a private named volume without copying a host install",
    )


def case_on_create_installs_project_tools_only_on_the_volume() -> None:
    sandbox = Sandbox()
    try:
        modules = sandbox.ws / "node_modules"
        modules.mkdir()
        (sandbox.ws / "package.json").write_text("{}")
        sandbox.write_stub(sandbox.stubs / "npm", STUB_RECORD)
        sandbox.write_stub(sandbox.stubs / "sudo", FAILING_STUB)
        sandbox.write_stub(sandbox.stubs / "mountpoint", FAILING_STUB)
        code, output = sandbox.run("on_create.py")
        assert_exit_code(0, "creation off the volume must leave the host install alone", code)
        assert_true(not any(line.startswith(("STUB npm|", "STUB sudo|")) for line in sandbox.marker_lines()), output)

        sandbox.write_stub(sandbox.stubs / "mountpoint", STUB_RECORD)
        for _ in range(2):
            sandbox.marker.unlink()
            code, output = sandbox.run("on_create.py")
            assert_exit_code(0, "an empty or reused volume should install the project tools", code)
            calls = stub_calls(sandbox.marker_lines())
            installs = [line for line in calls if line.startswith("STUB npm| install")]
            assert_true(len(installs) == 1, f"expected one project install on create, got {calls}")
            flags = installs[0].split()
            assert_true("--global" not in flags and {"--include=dev", "--ignore-scripts", "--no-save"} <= set(flags), installs[0])
            assert_true(not any(line.startswith("STUB sudo|") for line in calls), "a writable volume needs no sudo")

        sandbox.write_stub(sandbox.stubs / "npm", FAILING_STUB)
        code, output = sandbox.run("on_create.py")
        assert_exit_code(1, "a failed project install must fail setup", code)

        modules.rmdir()
        modules.symlink_to(sandbox.home, target_is_directory=True)
        sandbox.marker.unlink()
        code, output = sandbox.run("on_create.py")
        assert_exit_code(0, "a symbolic link must never be treated as the volume", code)
        assert_true(not any(line.startswith(("STUB npm|", "STUB sudo|")) for line in sandbox.marker_lines()), output)
    finally:
        sandbox.cleanup()


def case_on_create_repairs_an_unwritable_project_volume() -> None:
    sandbox = Sandbox()
    try:
        modules = sandbox.ws / "node_modules"
        modules.mkdir(mode=0o555)
        if os.access(modules, os.W_OK):
            print("    SKIP: this user can write to a read-only directory.")
            return
        sandbox.write_stub(sandbox.stubs / "mountpoint", STUB_RECORD)
        sandbox.write_stub(sandbox.stubs / "npm", STUB_RECORD)
        sandbox.write_stub(sandbox.stubs / "sudo", FAILING_STUB)
        code, output = sandbox.run("on_create.py")
        assert_exit_code(1, "setup must report failed ownership repair", code)
        assert_true("Cannot write" in output and str(modules) in output, output)
        assert_true(not any(line.startswith("STUB npm|") for line in sandbox.marker_lines()), "never run npm on a read-only volume")

        cache = sandbox.home / ".npm"
        cache.mkdir(mode=0o555)
        sandbox.write_stub(sandbox.stubs / "npm", STUB_RECORD.replace("exit 0", 'test -w "$HOME/.npm"'))
        sandbox.write_stub(sandbox.stubs / "sudo", STUB_RECORD.replace("exit 0", 'chmod u+w "${!#}"'))
        sandbox.marker.unlink()
        code, output = sandbox.run("on_create.py")
        assert_exit_code(0, "the project and cache volumes must be writable before npm install", code)
        calls = stub_calls(sandbox.marker_lines())
        for path in (modules, cache):
            assert_true(any(line.startswith("STUB sudo| -n chown ") and line.endswith(str(path)) for line in calls), str(calls))
        assert_true(any(line.startswith("STUB npm| install") for line in calls), str(calls))
    finally:
        sandbox.cleanup()


def case_on_create_tolerates_npm_failure_only() -> None:
    sandbox = Sandbox()
    try:
        sandbox.write_stub(sandbox.ws / ".devcontainer/install_npm_tools.py", FAILING_STUB)
        code, output = sandbox.run("on_create.py")
        assert_exit_code(0, "on_create should tolerate the npm tool refresh failing", code)
        assert_true(
            "⚠️  npm tool refresh failed at create time; image-baked versions remain installed." in output,
            f"the npm failure should warn, got:\n{output}",
        )
        assert_true("STUB sync_mcp.py" in "\n".join(sandbox.marker_lines()), "the sync should still run after the npm warning")

        sandbox.write_stub(sandbox.ws / ".devcontainer/antigravity_cli.py", FAILING_STUB)
        sandbox.marker.unlink()
        code, output = sandbox.run("on_create.py")
        assert_exit_code(0, "on_create should tolerate the Antigravity CLI refresh failing", code)
        assert_true(
            "Antigravity CLI refresh failed; image-baked version remains installed." in output,
            f"the Antigravity refresh failure should warn, got:\n{output}",
        )
        assert_true("STUB sync_mcp.py" in "\n".join(sandbox.marker_lines()), "the sync should still run after the Antigravity warning")

        sandbox.write_stub(sandbox.ws / ".devcontainer/ai_backends.py", FAILING_STUB)
        code, output = sandbox.run("on_create.py")
        assert_exit_code(1, "a backend install failure must abort on_create with its exit code", code)
        print(output)
    finally:
        sandbox.cleanup()


def case_post_create_retries_until_success() -> None:
    """The bounded retry loop runs in a child; one backoff sleep lands under suite concurrency."""
    sandbox = Sandbox()
    try:
        (sandbox.ws / ".config").mkdir()
        (sandbox.ws / ".config" / "dotnet-tools.json").write_text("{}")
        sandbox.dotnet_stub(sandbox.root / "dotnet-count")
        code, output = sandbox.run("post_create.py")
        assert_exit_code(0, "post_create should succeed when the second retry lands", code)
        attempts = [line for line in sandbox.marker_lines() if line.startswith("dotnet tool restore attempt")]
        assert_true(
            attempts == ["dotnet tool restore attempt 1", "dotnet tool restore attempt 2"],
            f"expected two restore attempts, got {attempts}",
        )
        assert_true("Retry 2/3 in" in output, f"the second attempt should be announced, got:\n{output}")
        assert_true("Warning: dotnet tool restore failed" not in output, "a landed retry must not warn")
        assert_true("DxAudio Post-Create Setup" in output, "the banner should still print")
        assert_true("Antigravity:" in output, "the verification banner should report Antigravity")
        print(output)
    finally:
        sandbox.cleanup()


def case_post_create_installs_pre_commit_hooks() -> None:
    sandbox = Sandbox()
    try:
        sandbox.write_stub(sandbox.stubs / "pre-commit", STUB_RECORD)
        sandbox.ws.joinpath(".pre-commit-config.yaml").write_text("repos: []\n")
        code, output = sandbox.run("post_create.py")
        assert_exit_code(0, "post_create should succeed with the hooks installing", code)
        assert_true("STUB pre-commit| install" in "\n".join(sandbox.marker_lines()), f"pre-commit install should run, got:\n{output}")

        sandbox.stubs.joinpath("pre-commit").unlink()
        sandbox.write_stub(sandbox.stubs / "python3", PYTHON3_FAILS_STUB)
        code, output = sandbox.run("post_create.py")
        assert_exit_code(0, "a failed pip fallback must not fail post_create", code)
        assert_true(
            "Warning: could not install pre-commit; hooks not activated." in output,
            f"the pip fallback should warn, got:\n{output}",
        )
        print(output)
    finally:
        sandbox.cleanup()


def case_post_start_replaces_block_and_loads_env() -> None:
    sandbox = Sandbox()
    try:
        sandbox.ws.joinpath(".env.local").write_text(
            "GITHUB_PERSONAL_ACCESS_TOKEN=file-value\nZAI_API_KEY=\nUNITY_MCP_HTTP_PORT=1\n"
        )
        sandbox.env["GITHUB_PERSONAL_ACCESS_TOKEN"] = "stale-value"
        legacy = "# top line\n" + BEGIN + "\nset -a; . .env.local\n" + END + "\nexport OTHER=keep\n"
        sandbox.home.joinpath(".bashrc").write_text(legacy)
        code, output = sandbox.run("post_start.py")
        assert_exit_code(0, "post_start should succeed in a sandbox", code)
        bashrc = sandbox.bashrc()
        assert_true("set -a" not in bashrc, "the legacy naive block must be replaced")
        assert_bashrc(bashrc, sandbox.ws, sandbox.home, precedence=True, above_lines=["# top line", "export OTHER=keep"])
        assert_bashrc(sandbox.zshrc(), sandbox.ws, sandbox.home, precedence=True, above_lines=[])
        calls = stub_calls(sandbox.marker_lines())
        envs = stub_envs(sandbox.marker_lines())
        assert_true(len(calls) >= 6, f"expected the install, antigravity, backend, doctor, sync, and codex daemon calls, got {calls}")
        assert_true(
            calls[0].startswith("STUB install_npm_tools.py|")
            and calls[1].startswith("STUB antigravity_cli.py|")
            and calls[2].startswith("STUB ai_backends.py|"),
            f"the npm, antigravity, and backend installs run before the load, got {calls}",
        )
        assert_true("STUB node| .llm/mcp/mcp-doctor.mjs --repair" in calls[3], f"the doctor runs before the sync, got {calls}")
        assert_true(calls[4].startswith("STUB sync_mcp.py|"), f"the sync runs after the doctor, got {calls}")
        assert_true("GITHUB_PERSONAL_ACCESS_TOKEN=stale-value;" in envs[0], f"children before the load see the exported value, got {envs[0]}")
        assert_true("GITHUB_PERSONAL_ACCESS_TOKEN=file-value;" in envs[4], f"children after the load see the file value, got {envs[4]}")
        assert_true(
            calls[5].startswith("STUB codex_daemon.py|"),
            f"the Codex daemon alignment runs after the npm refresh and the sync, got {calls}",
        )
        assert_true(
            "GITHUB_PERSONAL_ACCESS_TOKEN=file-value;" in envs[5],
            f"the daemon updater it may spawn must carry the loaded credentials, got {envs[5]}",
        )

        sandbox.write_stub(sandbox.ws / ".devcontainer/codex_daemon.py", FAILING_STUB)
        sandbox.marker.unlink()
        code, output = sandbox.run("post_start.py")
        assert_exit_code(0, "post_start should tolerate the Codex daemon alignment failing", code)
        assert_true(
            "Codex daemon alignment failed; the first codex session may use an older daemon." in output,
            f"the post_start Codex daemon failure should warn, got:\n{output}",
        )
        assert_true("✅ DxAudio dev container ready." in output, f"post_start should finish after a Codex daemon warning, got:\n{output}")
        sandbox.write_stub(sandbox.ws / ".devcontainer/codex_daemon.py", STUB_RECORD)

        sandbox.write_stub(sandbox.ws / ".devcontainer/antigravity_cli.py", FAILING_STUB)
        sandbox.marker.unlink()
        code, output = sandbox.run("post_start.py")
        assert_exit_code(0, "post_start should tolerate the Antigravity CLI refresh failing", code)
        assert_true(
            "Antigravity CLI refresh failed; keeping the image-baked version." in output,
            f"the post_start Antigravity failure should warn, got:\n{output}",
        )
        assert_true("STUB sync_mcp.py" in "\n".join(sandbox.marker_lines()), "post_start should still sync after an Antigravity warning")
        print(output)
    finally:
        sandbox.cleanup()


def case_post_start_warms_opencode_with_loaded_credentials() -> None:
    """The shared service keeps the environment of whoever starts it first.

    A lifecycle environment carries the remoteEnv-forwarded EMPTY strings for
    credentials the host never set (the devcontainer spec resolves an unset
    ``${localEnv:VAR}`` to a blank value). The warm attach must run with the
    .env.local-loaded environment, or the service it spawns expands every
    ``{env:NAME}`` reference empty and 401s the remote MCP servers all day.
    """
    sandbox = Sandbox()
    try:
        sandbox.ws.joinpath(".env.local").write_text("GITHUB_PERSONAL_ACCESS_TOKEN=file-value\n")
        sandbox.env["GITHUB_PERSONAL_ACCESS_TOKEN"] = ""
        sandbox.write_stub(sandbox.stubs / "opencode", STUB_RECORD)
        code, output = sandbox.run("post_start.py")
        assert_exit_code(0, "post_start should succeed in a sandbox", code)
        warm_calls = [line for line in sandbox.marker_lines() if line.startswith("STUB opencode|")]
        assert_true(
            len(warm_calls) == 2,
            f"the warm attach should call `opencode mcp list` twice, got {warm_calls}",
        )
        for line in warm_calls:
            assert_true(
                "GITHUB_PERSONAL_ACCESS_TOKEN=file-value;" in line,
                f"the warm attach must carry the loaded credential, got: {line}",
            )
        print(output)
    finally:
        sandbox.cleanup()


def case_post_start_warms_with_repaired_credentials() -> None:
    """A repaired credential must reach the service, not the rejected one.

    The doctor's --repair rewrites .env.local in place before the warm attach.
    Warming from the pre-repair environment would start the singleton with the
    value the repair just replaced, so post_start reloads the file first.
    """
    sandbox = Sandbox()
    try:
        env_file = sandbox.ws / ".env.local"
        env_file.write_text("GITHUB_PERSONAL_ACCESS_TOKEN=rejected-value\n")
        sandbox.env["GITHUB_PERSONAL_ACCESS_TOKEN"] = "rejected-value"
        repair_stub = (
            "#!/usr/bin/env bash\n"
            'printf "%s\\n" "GITHUB_PERSONAL_ACCESS_TOKEN=repaired-value" > "$REPAIR_TARGET"\n'
            'printf "STUB node| repair\\n" >> "$MARKER"\n'
            "exit 0\n"
        )
        sandbox.write_stub(sandbox.stubs / "node", repair_stub)
        sandbox.env["REPAIR_TARGET"] = str(env_file)
        sandbox.write_stub(sandbox.stubs / "opencode", STUB_RECORD)
        code, output = sandbox.run("post_start.py")
        assert_exit_code(0, "post_start should succeed in a sandbox", code)
        warm_calls = [line for line in sandbox.marker_lines() if line.startswith("STUB opencode|")]
        assert_true(len(warm_calls) == 2, f"the warm attach should call `opencode mcp list` twice, got {warm_calls}")
        for line in warm_calls:
            assert_true(
                "GITHUB_PERSONAL_ACCESS_TOKEN=repaired-value;" in line,
                f"the warm attach must carry the repaired credential, got: {line}",
            )
        daemon_calls = [line for line in sandbox.marker_lines() if line.startswith("STUB codex_daemon.py|")]
        assert_true(
            len(daemon_calls) == 1 and "GITHUB_PERSONAL_ACCESS_TOKEN=repaired-value;" in daemon_calls[0],
            f"the Codex daemon alignment must carry the repaired credential, got {daemon_calls}",
        )
        print(output)
    finally:
        sandbox.cleanup()


AGY_STUB = (
    "#!/usr/bin/env bash\n"
    'version="$(cat "$AGY_VERSION_FILE" 2>/dev/null || echo 0.0.0)"\n'
    'if [ "$1" = "--version" ]; then printf "%s\\n" "$version"; exit 0; fi\n'
    'if [ "$1" = "update" ]; then\n'
    '  printf "STUB agy| update\\n" >> "$MARKER"\n'
    '  if [ -f "$AGY_UPDATE_FAILS" ]; then exit 1; fi\n'
    '  if [ -f "$AGY_UPDATE_HANGS" ]; then sleep 5; exit 0; fi\n'
    '  printf "1.1.0" > "$AGY_VERSION_FILE"\n'
    "  exit 0\n"
    "fi\n"
    "exit 0\n"
)


def run_antigravity_cli(sandbox: Sandbox, euid: int = 1000) -> Tuple[int, str]:
    return run_refresh_tool(sandbox, "antigravity_cli.py", euid)


def run_refresh_tool(sandbox: Sandbox, script_name: str, euid: int) -> Tuple[int, str]:
    # Isolate the effective UID inside the child process so root-run test
    # environments never trigger the root guard unintentionally and concurrent
    # cases in the parent process stay untouched.
    runner = (
        "import os, runpy, sys\n"
        f"os.geteuid = lambda: {int(euid)}\n"
        "script = sys.argv[1]\n"
        "sys.argv = [script]\n"
        "runpy.run_path(script, run_name='__main__')\n"
    )
    completed = subprocess.run(
        [sys.executable, "-c", runner, str(LIFECYCLE_DIR / script_name)],
        env=sandbox.env,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
    )
    return completed.returncode, (completed.stdout or "") + (completed.stderr or "")


def case_antigravity_refresh_warns_when_binary_is_missing() -> None:
    """An old image without the baked binary warns with the remediation and never fails the boot."""
    sandbox = Sandbox()
    try:
        empty_bin = sandbox.root / "empty-bin"
        empty_bin.mkdir()
        sandbox.env["PATH"] = str(empty_bin)
        code, output = run_antigravity_cli(sandbox)
        assert_exit_code(0, "a missing agy is a warning, never a boot failure", code)
        assert_true(
            "not installed" in output and "rebuild the image" in output,
            f"the missing binary should warn with the remediation, got:\n{output}",
        )
        assert_true(sandbox.marker_lines() == [], f"a missing binary must not invoke the updater, got {sandbox.marker_lines()}")

        sandbox.write_stub(sandbox.stubs / "agy", AGY_STUB)
        sandbox.env["PATH"] = f"{sandbox.stubs}:{sandbox.env['PATH']}"
        code, root_output = run_antigravity_cli(sandbox, euid=0)
        assert_exit_code(0, "running as root skips the updater cleanly", code)
        assert_true(
            "Skipping the Antigravity CLI updater for root" in root_output,
            f"root execution should warn and skip updating, got:\n{root_output}",
        )
        assert_true(sandbox.marker_lines() == [], f"root execution must not invoke the updater, got {sandbox.marker_lines()}")
        print(output)
    finally:
        sandbox.cleanup()


def case_antigravity_refresh_updates_and_tolerates_failure() -> None:
    """The self-updater refreshes the baked copy; any update failure keeps it and exits zero."""
    sandbox = Sandbox()
    try:
        version_file = sandbox.root / "agy-version"
        version_file.write_text("1.0.0")
        sandbox.env["AGY_VERSION_FILE"] = str(version_file)
        sandbox.write_stub(sandbox.stubs / "agy", AGY_STUB)

        code, output = run_antigravity_cli(sandbox)
        assert_exit_code(0, "a successful update exits zero", code)
        assert_true("1.0.0 -> 1.1.0" in output, f"the version transition should be logged, got:\n{output}")

        sandbox.env["DXAUDIO_ANTIGRAVITY_UPDATE_TIMEOUT_SECONDS"] = "not-a-number"
        code, output = run_antigravity_cli(sandbox)
        assert_exit_code(0, "an already-current binary exits zero even with an invalid timeout override", code)
        assert_true("1.1.0 is current." in output, f"an unchanged version should report current, got:\n{output}")
        assert_true("must be a positive integer" in output, f"an invalid timeout override should warn, got:\n{output}")
        sandbox.env.pop("DXAUDIO_ANTIGRAVITY_UPDATE_TIMEOUT_SECONDS")

        version_file.write_text("1.0.0")
        fails_marker = sandbox.root / "agy-fails"
        fails_marker.write_text("")
        sandbox.env["AGY_UPDATE_FAILS"] = str(fails_marker)
        code, output = run_antigravity_cli(sandbox)
        assert_exit_code(0, "a failed update keeps the installed copy and exits zero", code)
        assert_true("keeping" in output and "1.0.0" in output, f"the failed update should warn and keep 1.0.0, got:\n{output}")
        assert_true(version_file.read_text() == "1.0.0", "a failed update must not change the installed version")

        hangs_marker = sandbox.root / "agy-hangs"
        hangs_marker.write_text("")
        sandbox.env.pop("AGY_UPDATE_FAILS")
        sandbox.env["AGY_UPDATE_HANGS"] = str(hangs_marker)
        sandbox.env["DXAUDIO_ANTIGRAVITY_UPDATE_TIMEOUT_SECONDS"] = "1"
        code, output = run_antigravity_cli(sandbox)
        assert_exit_code(0, "a hung updater times out, keeps the copy, and exits zero", code)
        assert_true("keeping" in output, f"the timeout should warn and keep the installed copy, got:\n{output}")
        assert_true(version_file.read_text() == "1.0.0", "a timed-out update must not change the installed version")
        print(output)
    finally:
        sandbox.cleanup()


# Plays the shapes the real CLI prints (pinned from codex-cli 0.177.3): one
# JSON report per update, a null installedVersion with status "unsupported"
# on a volume with no daemon package yet, status "unsupported" beside the
# version already installed, and a prompt-free pinned CLI copy. ok-trailing
# adds a non-report JSON line and one nested past Python's recursion limit;
# fail-installed is a failed CLI copy while a timed-out production install
# finishes in the background.
CODEX_STUB = r"""#!/usr/bin/env bash
cli="${CODEX_CLI_VERSION:-0.177.3}"
if [ "$1" = "--version" ]; then printf 'codex-cli %s\n' "$cli"; exit 0; fi
if [ "$1 $2 $3" != "app-server daemon update" ]; then exit 2; fi
shift 3
printf 'STUB codex| update%s\n' "${*:+ $*}" >> "$MARKER"
if [ "$*" = "--from-cli --yes" ]; then
  mode="${CODEX_PIN_MODE:-ok}"; version="$cli"
else
  mode="${CODEX_PRODUCTION_MODE:-ok}"; version="${CODEX_PRODUCTION_VERSION:-$cli}"
fi
case "$mode" in
  ok) printf 'progress line\n{"status":"updated","installedVersion":"%s","runningVersion":null}\n' "$version" ;;
  ok-trailing)
    printf '{"status":"updated","installedVersion":"%s","runningVersion":null}\n{"event":"done"}\n{"a":' "$version"
    head -c 100000 /dev/zero | tr '\0' '['; printf '\n' ;;
  fail-installed)
    bin="$CODEX_HOME/packages/app-server-daemon/current/bin"; mkdir -p "$bin"
    printf '#!/usr/bin/env bash\nprintf "codex-cli %s\\n"\n' "$cli" > "$bin/codex"; chmod +x "$bin/codex"; exit 1 ;;
  unsupported) printf '{"status":"unsupported","installedVersion":null,"runningVersion":null}\n' ;;
  unsupported-installed) printf '{"status":"unsupported","installedVersion":"%s","runningVersion":null}\n' "$version" ;;
  silent) printf 'no report\n' ;;
  fail) printf 'error: installer unavailable\n' >&2; exit 1 ;;
  hang) exec sleep 5 ;;
esac
exit 0
"""

CODEX_MODE_KEYS = ("CODEX_CLI_VERSION", "CODEX_PRODUCTION_MODE", "CODEX_PRODUCTION_VERSION", "CODEX_PIN_MODE", "DXAUDIO_CODEX_DAEMON_UPDATE_TIMEOUT_SECONDS")


def run_codex_daemon(sandbox: Sandbox, euid: int = 1000, **modes: str) -> Tuple[int, str, List[str]]:
    """Run one alignment with fresh stub modes; return its exit code, output, and update calls."""
    for key in CODEX_MODE_KEYS:
        sandbox.env.pop(key, None)
    # The container may set CODEX_HOME; the alignment must only ever see the sandbox's.
    sandbox.env["CODEX_HOME"] = str(sandbox.home / ".codex")
    sandbox.env.update(modes)
    if sandbox.marker.is_file():
        sandbox.marker.unlink()
    code, output = run_refresh_tool(sandbox, "codex_daemon.py", euid)
    return code, output, [line for line in sandbox.marker_lines() if line.startswith("STUB codex|")]


PRODUCTION_CALL = "STUB codex| update"
PIN_CALL = "STUB codex| update --from-cli --yes"


def case_codex_daemon_skips_without_cli_or_as_root() -> None:
    """No CLI, or a root run, is a warning that never touches a daemon package."""
    sandbox = Sandbox()
    try:
        code, output, calls = run_codex_daemon(sandbox)
        assert_exit_code(0, "a missing codex is a warning, never a boot failure", code)
        assert_true("is not installed" in output, f"the missing CLI should warn with the remediation, got:\n{output}")
        assert_true(calls == [], f"a missing CLI must not run an update, got {calls}")

        sandbox.write_stub(sandbox.stubs / "codex", CODEX_STUB)
        code, output, calls = run_codex_daemon(sandbox, euid=0)
        assert_exit_code(0, "a root run skips the alignment cleanly", code)
        assert_true("Skipping the Codex daemon alignment for root" in output, f"root should warn and skip, got:\n{output}")
        assert_true(calls == [], f"a root run must not touch the daemon package, got {calls}")
        print(output)
    finally:
        sandbox.cleanup()


def case_codex_daemon_keeps_production_updates_when_current() -> None:
    """A production release at or past the CLI stays unpinned, so its hourly updater keeps running."""
    sandbox = Sandbox()
    try:
        sandbox.write_stub(sandbox.stubs / "codex", CODEX_STUB)
        code, output, calls = run_codex_daemon(sandbox)
        assert_exit_code(0, "a current production daemon exits zero", code)
        assert_true(calls == [PRODUCTION_CALL], f"a current daemon must not be pinned, got {calls}")
        assert_true(
            "Codex daemon 0.177.3 (production updates on; CLI 0.177.3)." in output,
            f"the aligned versions should be reported, got:\n{output}",
        )

        code, output, calls = run_codex_daemon(sandbox, CODEX_PRODUCTION_VERSION="0.178.0")
        assert_exit_code(0, "a production daemon newer than the CLI exits zero", code)
        assert_true(calls == [PRODUCTION_CALL], f"a newer production daemon must not be downgraded to the CLI, got {calls}")
        assert_true("Codex daemon 0.178.0" in output, f"the newer daemon should be reported, got:\n{output}")

        # SemVer ranks a release above its prereleases and a later prerelease above an earlier one, and ignores build metadata.
        for cli, production in (
            ("0.178.0-alpha.2", "0.178.0"),
            ("0.178.0-alpha.2", "0.178.0-alpha.10"),
            ("0.178.0-alpha.2", "0.178.0-beta"),
            ("0.177.3-rc.1+z", "0.177.3-rc.1+a"),
        ):
            code, output, calls = run_codex_daemon(sandbox, CODEX_CLI_VERSION=cli, CODEX_PRODUCTION_VERSION=production)
            assert_exit_code(0, f"production {production} at or past CLI {cli} exits zero", code)
            assert_true(calls == [PRODUCTION_CALL], f"production {production} is not older than CLI {cli}, so it must not be pinned, got {calls}")

        # A prefixed version, a later non-report line and a line nested past the recursion limit still leave the report.
        code, output, calls = run_codex_daemon(sandbox, CODEX_PRODUCTION_MODE="ok-trailing", CODEX_PRODUCTION_VERSION="codex-cli 0.177.3")
        assert_exit_code(0, "a report followed by other JSON lines exits zero", code)
        assert_true(calls == [PRODUCTION_CALL], f"the report before other JSON lines should count, got {calls}")
        assert_true(
            "Codex daemon 0.177.3 (production updates on; CLI 0.177.3)." in output,
            f"the version should be reported without its prefix, got:\n{output}",
        )

        # An unsupported update still names the installed daemon, and pinning the CLI would downgrade a newer one.
        code, output, calls = run_codex_daemon(sandbox, CODEX_PRODUCTION_MODE="unsupported-installed", CODEX_PRODUCTION_VERSION="0.180.0")
        assert_exit_code(0, "an unsupported update of a newer daemon exits zero", code)
        assert_true(calls == [PRODUCTION_CALL], f"a daemon newer than the CLI must not be downgraded, got {calls}")
        assert_true(
            "Codex daemon 0.180.0 kept" in output and "reported status unsupported" in output,
            f"the kept daemon and the unsupported update should be reported, got:\n{output}",
        )
        print(output)
    finally:
        sandbox.cleanup()


def case_codex_daemon_pins_cli_when_production_falls_short() -> None:
    """Every way the production update can leave the daemon behind the CLI pins the CLI's own package."""
    sandbox = Sandbox()
    try:
        sandbox.write_stub(sandbox.stubs / "codex", CODEX_STUB)
        shortfalls: Tuple[Tuple[Dict[str, str], str], ...] = (
            ({"CODEX_PRODUCTION_VERSION": "0.174.0"}, "installed 0.174.0, older than CLI 0.177.3"),
            ({"CODEX_PRODUCTION_VERSION": "0.177.3-rc.1"}, "installed 0.177.3-rc.1, older than CLI 0.177.3"),
            ({"CODEX_PRODUCTION_MODE": "fail"}, "exited 1"),
            ({"CODEX_PRODUCTION_MODE": "unsupported"}, "reported status unsupported"),
            ({"CODEX_PRODUCTION_MODE": "unsupported-installed"}, "reported status unsupported"),
            ({"CODEX_PRODUCTION_MODE": "silent"}, "printed no status report"),
            ({"CODEX_PRODUCTION_VERSION": "9" * 5000 + ".0.0"}, "installed nothing (status updated)"),
            (
                {"CODEX_PRODUCTION_MODE": "hang", "DXAUDIO_CODEX_DAEMON_UPDATE_TIMEOUT_SECONDS": "1"},
                "timed out after 1s",
            ),
        )
        for modes, reason in shortfalls:
            code, output, calls = run_codex_daemon(sandbox, **modes)
            assert_exit_code(0, f"a production shortfall ({reason}) still exits zero", code)
            assert_true(calls == [PRODUCTION_CALL, PIN_CALL], f"a production shortfall ({reason}) should pin the CLI, got {calls}")
            assert_true(
                "Codex daemon pinned to CLI 0.177.3" in output and reason in output and "Traceback" not in output,
                f"the pin should name its reason ({reason}), got:\n{output}",
            )
        print(output)
    finally:
        sandbox.cleanup()


def case_codex_daemon_warns_when_alignment_fails() -> None:
    """When neither update aligns the daemon, the boot continues with the retry command named."""
    sandbox = Sandbox()
    try:
        sandbox.write_stub(sandbox.stubs / "codex", CODEX_STUB)
        code, output, calls = run_codex_daemon(sandbox, CODEX_PRODUCTION_MODE="fail", CODEX_PIN_MODE="fail")
        assert_exit_code(0, "a failed alignment is a warning, never a boot failure", code)
        assert_true(calls == [PRODUCTION_CALL, PIN_CALL], f"both updates should be attempted, got {calls}")
        assert_true(
            "Codex daemon alignment failed" in output and "codex app-server daemon update" in output,
            f"the failure should warn with the retry command, got:\n{output}",
        )

        # A failed update names no version, so the installed daemon's own binary decides whether the CLI copy would downgrade it.
        # The binary's version counts only from a successful run, and a volume with no new package root still runs the standalone one.
        packages = sandbox.home / ".codex" / "packages"
        for layout in ("app-server-daemon/current/bin/codex", "app-server-daemon/current/codex", "standalone/current/bin/codex"):
            for daemon, status, pins in (("0.180.0", 0, False), ("0.177.3", 0, False), ("0.174.0", 0, True), ("0.180.0", 1, True)):
                binary = packages / layout
                binary.parent.mkdir(parents=True, exist_ok=True)
                sandbox.write_stub(binary, f"#!/usr/bin/env bash\nprintf 'codex-cli {daemon}\\n'\nexit {status}\n")
                code, output, calls = run_codex_daemon(sandbox, CODEX_PRODUCTION_MODE="fail")
                shutil.rmtree(packages)
                assert_exit_code(0, f"a failed update over daemon {daemon} ({layout}) exits zero", code)
                expected = [PRODUCTION_CALL, PIN_CALL] if pins else [PRODUCTION_CALL]
                assert_true(
                    calls == expected,
                    f"daemon {daemon} exiting {status} at {layout} should {'' if pins else 'not '}be pinned, got {calls}",
                )
                if not pins:
                    assert_true(
                        f"Codex daemon {daemon} kept" in output and "exited 1" in output,
                        f"the kept daemon and the failed update should be reported, got:\n{output}",
                    )

        # A CLI copy that reports unsupported has not pinned anything, whatever version it names.
        code, output, calls = run_codex_daemon(sandbox, CODEX_PRODUCTION_MODE="fail", CODEX_PIN_MODE="unsupported-installed")
        assert_exit_code(0, "an unsupported CLI copy is a warning, never a boot failure", code)
        assert_true(calls == [PRODUCTION_CALL, PIN_CALL], f"both updates should be attempted, got {calls}")
        assert_true(
            "Codex daemon alignment failed" in output and "reported status unsupported" in output and "pinned" not in output,
            f"an unsupported CLI copy should warn, not claim a pin, got:\n{output}",
        )

        # An unreadable package folder reads as no daemon, so the CLI copy runs instead of a traceback.
        packages.mkdir(parents=True)
        packages.chmod(0)
        try:
            code, output, calls = run_codex_daemon(sandbox, CODEX_PRODUCTION_MODE="fail")
        finally:
            packages.chmod(0o755)
        shutil.rmtree(packages)
        assert_exit_code(0, "an unreadable package folder still aligns", code)
        assert_true(
            calls == [PRODUCTION_CALL, PIN_CALL] and "Traceback" not in output,
            f"an unreadable package folder should fall back to the CLI copy, got {calls}:\n{output}",
        )

        # A timed-out production install keeps going and can finish while the CLI copy runs and fails.
        code, output, calls = run_codex_daemon(
            sandbox,
            CODEX_PRODUCTION_MODE="hang",
            DXAUDIO_CODEX_DAEMON_UPDATE_TIMEOUT_SECONDS="1",
            CODEX_PIN_MODE="fail-installed",
        )
        shutil.rmtree(packages, ignore_errors=True)
        assert_exit_code(0, "a late production install exits zero", code)
        assert_true(calls == [PRODUCTION_CALL, PIN_CALL], f"both updates should be attempted, got {calls}")
        assert_true(
            "Codex daemon 0.177.3 is at or past CLI 0.177.3" in output and "alignment failed" not in output,
            f"a daemon that finished in the background needs no warning, got:\n{output}",
        )

        # Past Python's 4,300-digit limit, int() would raise, and a huge timeout would overflow the wait.
        for override in ("not-a-number", "3601", "9" * 5000):
            code, output, calls = run_codex_daemon(sandbox, DXAUDIO_CODEX_DAEMON_UPDATE_TIMEOUT_SECONDS=override)
            assert_exit_code(0, f"an invalid timeout override ({override[:12]}) still aligns", code)
            assert_true("must be a positive integer of at most 3600" in output, f"an invalid timeout override should warn, got:\n{output}")
            assert_true(calls == [PRODUCTION_CALL], f"the default timeout should still run the production update, got {calls}")
        print(output)
    finally:
        sandbox.cleanup()


def case_update_content_restores_and_syncs_only_when_present() -> None:
    sandbox = Sandbox()
    try:
        code, output = sandbox.run("update_content.py")
        assert_exit_code(0, "update_content should succeed in a sandbox", code)
        assert_true(
            stub_calls(sandbox.marker_lines()) == [f"STUB sync_mcp.py| {sandbox.ws}"],
            f"update_content should only sync without the dotnet manifest, got {stub_calls(sandbox.marker_lines())}",
        )

        (sandbox.ws / ".config").mkdir()
        (sandbox.ws / ".config" / "dotnet-tools.json").write_text("{}")
        sandbox.dotnet_stub(sandbox.root / "dotnet-count")
        sandbox.marker.unlink()
        code, output = sandbox.run("update_content.py")
        assert_exit_code(0, "update_content should stay green when the guarded restore fails", code)
        lines = sandbox.marker_lines()
        assert_true(len(lines) == 2, f"update_content should restore and then sync, got {lines}")
        assert_true(lines[0] == "dotnet tool restore attempt 1", f"the restore should be recorded first, got {lines}")
        assert_true(lines[1].startswith(f"STUB sync_mcp.py| {sandbox.ws} |ENV:"), f"the sync should be recorded second, got {lines}")

        sandbox.env["PATH"] = "/bin"
        sandbox.marker.unlink()
        code, output = sandbox.run("update_content.py")
        assert_exit_code(0, "update_content should succeed without dotnet or node reachable", code)
        assert_true(sandbox.marker_lines() == [], f"neither tool should run, got {sandbox.marker_lines()}")
        print(output)
    finally:
        sandbox.cleanup()


def case_missing_workspace_fails_for_every_entry() -> None:
    missing = Path(tempfile.gettempdir()) / f"lifecycle-missing-{uuid.uuid4().hex}"
    for entry in ("on_create.py", "post_create.py", "post_start.py", "update_content.py"):
        completed = subprocess.run(
            [sys.executable, str(LIFECYCLE_DIR / entry), str(missing)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        output = (completed.stdout or "") + (completed.stderr or "")
        assert_exit_code(1, f"{entry} should fail on a missing workspace", completed.returncode)
        assert_true("❌ Workspace not found" in output, f"{entry} should print the workspace failure, got:\n{output}")


def main() -> int:
    print("== devcontainer lifecycle contract tests ==")
    if not posix_available():
        print("    SKIP: bash/POSIX not available; lifecycle contracts need a POSIX shell.")
        print("== devcontainer lifecycle: 0 failure(s) ==")
        return 0

    run_cases([
        ("OnCreate_BootstrapsEnvLocalAndIsIdempotent", case_on_create_bootstraps_and_is_idempotent),
        ("NodeModules_HasAPrivateVolume", case_node_modules_has_a_private_volume),
        ("OnCreate_InstallsProjectToolsOnlyOnTheVolume", case_on_create_installs_project_tools_only_on_the_volume),
        ("OnCreate_RepairsAnUnwritableProjectVolume", case_on_create_repairs_an_unwritable_project_volume),
        ("OnCreate_ToleratesNpmRefreshFailureOnly", case_on_create_tolerates_npm_failure_only),
        ("PostCreate_RetriesUntilTheThirdAttemptSucceeds", case_post_create_retries_until_success),
        ("PostCreate_InstallsPreCommitHooksBestEffort", case_post_create_installs_pre_commit_hooks),
        ("PostStart_ReplacesBashrcBlockAndLoadsEnvWithFilePrecedence", case_post_start_replaces_block_and_loads_env),
        ("PostStart_WarmsOpencodeWithLoadedCredentials", case_post_start_warms_opencode_with_loaded_credentials),
        ("PostStart_WarmsWithRepairedCredentials", case_post_start_warms_with_repaired_credentials),
        ("AntigravityRefresh_WarnsWhenBinaryIsMissing", case_antigravity_refresh_warns_when_binary_is_missing),
        ("AntigravityRefresh_UpdatesAndToleratesFailure", case_antigravity_refresh_updates_and_tolerates_failure),
        ("CodexDaemon_SkipsWithoutCliOrAsRoot", case_codex_daemon_skips_without_cli_or_as_root),
        ("CodexDaemon_KeepsProductionUpdatesWhenCurrent", case_codex_daemon_keeps_production_updates_when_current),
        ("CodexDaemon_PinsCliWhenProductionFallsShort", case_codex_daemon_pins_cli_when_production_falls_short),
        ("CodexDaemon_WarnsWhenAlignmentFails", case_codex_daemon_warns_when_alignment_fails),
        ("UpdateContent_RestoresAndSyncsOnlyWhenPresent", case_update_content_restores_and_syncs_only_when_present),
        ("Lifecycle_MissingWorkspaceFailsForEveryEntry", case_missing_workspace_fails_for_every_entry),
    ])

    failures = failure_count()
    print(f"== devcontainer lifecycle: {failures} failure(s) ==")
    return 1 if failures > 0 else 0


if __name__ == "__main__":
    sys.exit(main())
