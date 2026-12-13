"""Run portable checks from an immutable unity-helpers Git tree on DxAudio."""

from __future__ import annotations

import contextlib
import functools
import importlib
import json
import math
import os
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
import xml.etree.ElementTree as ET
from collections.abc import Callable, Iterator, Mapping, Sequence
from pathlib import Path
from time import sleep
from typing import Any

_SCRIPTS_DIR = str(Path(__file__).resolve().parents[2] / "scripts")
if _SCRIPTS_DIR not in sys.path:
    sys.path.append(_SCRIPTS_DIR)
_previous_dont_write_bytecode = sys.dont_write_bytecode
sys.dont_write_bytecode = True
try:
    from process_tree import ActiveProcessRegistry, close_pipes, stop_process_tree
finally:
    sys.dont_write_bytecode = _previous_dont_write_bytecode

_ACTIVE_PROCESSES = ActiveProcessRegistry()


@contextlib.contextmanager
def stop_active_on_sigterm(*, launching: bool = False) -> Iterator[Callable[[], None]]:
    """Deliver a main-thread launch signal only once the command owns its cleanup (#257)."""
    supervisor = not launching
    pending = False

    def ready() -> None:
        nonlocal launching
        launching = False
        if pending:
            raise SystemExit(128 + signal.SIGTERM)

    if sys.platform == "win32" or threading.current_thread() is not threading.main_thread():
        yield ready
        return
    previous = signal.getsignal(signal.SIGTERM)
    if previous != signal.SIG_DFL:
        yield ready
        return

    def _handle_sigterm(signum: int, _frame: Any) -> None:
        nonlocal pending
        if launching:
            pending = True
            return
        if supervisor:
            _ACTIVE_PROCESSES.cancel(grace_seconds=0.0)
        raise SystemExit(128 + signum)

    signal.signal(signal.SIGTERM, _handle_sigterm)
    try:
        yield ready
    finally:
        signal.signal(signal.SIGTERM, previous)

UPSTREAM = "https://github.com/Ambiguous-Interactive/unity-helpers.git"
# Each fetch from the upstream took 0.3 to 0.6 s. Three attempts of at most 30 s ride out a short outage, such as the
# 21 s connect timeout in #279, and still end soon when GitHub stays out of reach.
FETCH_SECONDS = 30.0
FETCH_PAUSES = (5.0, 15.0)
# The time that a stopped git gets to remove its lock files before it is killed.
STOP_GRACE = 5.0
DRAIN_SECONDS = 2.0
SHELL_PORTABILITY_TIMEOUT = 30.0
PYYAML_DEPENDENCIES = (
    "--with", "pyyaml==6.0.3; python_version < '3.10'",
    "--with", "pyyaml==6.0.4; python_version >= '3.10'",
)
MODULES = (
    "check_eol",
    "cli_encoding",
    "csharp_sources",
    "lint_asmdef",
    "lint_comment_block_form",
    "lint_comparison_direction",
    "lint_concurrent_cache_fill",
    "lint_conditional_call_chains",
    "lint_drawer_multiobject",
    "lint_no_regions",
    "lint_preserve_attributes",
    "lint_unity_file_naming",
)
SOURCE_ROOTS = ("Runtime", "Editor", "Tests", "Samples~", ".net-tests")


def check_pinned_sdk(root: Path) -> None:
    tooling = root / ".net-tests"
    sdk = json.loads((tooling / "global.json").read_text(encoding="utf-8"))["sdk"]
    selected = run_timed(["dotnet", "--version"], cwd=tooling, capture_output=True, text=True, check=True, timeout=15).stdout.strip()
    if selected != sdk["version"]:
        raise ValueError(f"Expected .NET SDK {sdk['version']}, selected {selected}")
    print(f"[unity-helpers-coverage] selected .NET SDK {selected}")


def fetch(upstream: Path, revision: str) -> None:
    """Clone the commit with no file contents: `prefetch` fetches the files that a step reads."""
    subprocess.run(["git", "init", "--quiet", str(upstream)], check=True, env=environment())
    subprocess.run(["git", "-C", str(upstream), "remote", "add", "origin", UPSTREAM], check=True, env=environment())
    fetch_retried(upstream, ("--depth=1", "--filter=blob:none", "origin", revision))


@functools.cache
def local_variables() -> frozenset[str]:
    """The variables, such as GIT_DIR, that point git at the caller's repository."""
    return frozenset(subprocess.check_output(["git", "rev-parse", "--local-env-vars"], text=True).split())


def environment(**extra: str) -> dict[str, str]:
    """The environment for git in a clone of these checks: without the caller's repository, and with no credential
    prompt, which would wait to the limit."""
    kept = {name: value for name, value in os.environ.items() if name not in local_variables()}
    return {**kept, "GIT_TERMINAL_PROMPT": "0", **extra}


def offline() -> dict[str, str]:
    """The environment for a read from the clone: git's own fetch of a missing file has no retry and no limit (#279)."""
    return environment(GIT_NO_LAZY_FETCH="1")


def prefetch(upstream: Path, revision: str, paths: tuple[str, ...]) -> None:
    """Fetch every file under `paths` at `revision` that the clone lacks, in one call."""
    listed = subprocess.check_output(["git", "-C", str(upstream), "ls-tree", "-r", revision, "--", *paths], text=True, env=offline())
    entries = (line.partition("\t")[0].split() for line in listed.splitlines())
    blobs = {name for _, kind, name in entries if kind == "blob"}
    # The objects in the clone. Unlike a lookup of each blob, this list never fetches, whatever the git version. In a
    # partial clone it always warns that some objects are not there, which is why it runs here, so keep that quiet.
    local = subprocess.run(
        ["git", "-C", str(upstream), "cat-file", "--batch-all-objects", "--batch-check=%(objectname)"],
        capture_output=True, text=True, env=environment(), check=False,
    )
    if local.returncode != 0:
        raise ValueError(f"git cat-file in {upstream} failed: {local.stderr.strip()}")
    missing = sorted(blobs.difference(local.stdout.split()))
    if missing:
        flags = ("--no-tags", "--no-write-fetch-head", "--recurse-submodules=no", "--filter=blob:none", "--stdin")
        fetch_retried(upstream, (*flags, "origin"), "".join(f"{name}\n" for name in missing))


def fetch_retried(upstream: Path, arguments: tuple[str, ...], objects: str = "") -> None:
    """Run `git fetch` with `objects` on its input, each attempt stopped at its limit, and try again after a failure."""
    # As in git's own fetch of missing files, the request names no commit that the clone has, so the server sends
    # every file that it names.
    command = ["git", "-C", str(upstream), "-c", "fetch.negotiationAlgorithm=noop", "fetch", "--quiet", *arguments]
    for attempt, pause in enumerate((*FETCH_PAUSES, None), 1):
        why = fetch_once(command, objects)
        if why is None:
            return
        if pause is None:
            raise ValueError(f"git fetch in {upstream} failed {attempt} times; the last attempt {why}")
        print(f"[unity-helpers-coverage] git fetch attempt {attempt} {why}; trying again in {pause:g} s", file=sys.stderr, flush=True)
        # A git that stopped with no chance to clean up, as on Windows, leaves its shallow.lock, which would fail every
        # later attempt. git has stopped, and nothing else uses the clone, so the lock is stale.
        (upstream / ".git" / "shallow.lock").unlink(missing_ok=True)
        sleep(pause)


def _abort(process: subprocess.Popen[Any]) -> None:
    try:
        stop(process, grace=0.0)
    finally:
        close_pipes(process)


def _launch(command: Sequence[str], **options: Any) -> subprocess.Popen[Any]:
    """Either register a new process group or stop it if the supervisor cancelled during launch."""
    if _ACTIVE_PROCESSES.cancelled:
        raise InterruptedError("Upstream checks cancelled before launch")
    process = subprocess.Popen(
        command,
        creationflags=subprocess.CREATE_NEW_PROCESS_GROUP if sys.platform == "win32" else 0,
        start_new_session=sys.platform != "win32",
        **options,
    )
    if not _ACTIVE_PROCESSES.register(process):
        _abort(process)
        raise InterruptedError("Upstream checks cancelled during launch")
    return process


def fetch_once(command: list[str], objects: str) -> str | None:
    """Run one fetch attempt, and return why it failed, or None when it worked."""
    with stop_active_on_sigterm(launching=True) as ready:
        process = _launch(command, stdin=subprocess.PIPE, text=True, env=environment())
        try:
            ready()
            process.communicate(objects, timeout=FETCH_SECONDS)
        except subprocess.TimeoutExpired:
            stop(process)
            return f"stopped at its {FETCH_SECONDS:g} s limit"
        except BaseException:
            _abort(process)
            raise
        finally:
            _ACTIVE_PROCESSES.unregister(process)
        return None if process.returncode == 0 else f"failed with exit code {process.returncode}"


def stop(process: subprocess.Popen[Any], *, grace: float | None = None) -> None:
    """Stop a process and its whole process tree, which could otherwise hold pipes open.

    git removes its lock files, such as shallow.lock, when it gets SIGTERM.
    """
    stop_process_tree(process, grace_seconds=STOP_GRACE if grace is None else grace)


def run_timed(
    command: Sequence[str],
    *,
    timeout: float,
    cwd: Path | str | None = None,
    env: Mapping[str, str] | None = None,
    capture_output: bool = False,
    text: bool = False,
    check: bool = False,
    grace: float | None = None,
) -> subprocess.CompletedProcess[Any]:
    """Run a command with closed stdin in its own process group, stopping the whole tree on timeout (#257)."""
    if not math.isfinite(timeout) or timeout <= 0.0:
        raise ValueError(f"timeout must be positive and finite, got {timeout!r}")
    stdout_pipe = subprocess.PIPE if capture_output else None
    stderr_pipe = subprocess.PIPE if capture_output else None
    with stop_active_on_sigterm(launching=True) as ready:
        process = _launch(
            list(command),
            cwd=str(cwd) if cwd is not None else None,
            env=dict(env) if env is not None else None,
            stdin=subprocess.DEVNULL,
            stdout=stdout_pipe,
            stderr=stderr_pipe,
            text=text,
            encoding="utf-8" if text else None,
            errors="replace" if text else None,
        )
        try:
            ready()
            stdout, stderr = process.communicate(timeout=timeout)
        except subprocess.TimeoutExpired as error:
            stop(process, grace=grace)
            out = error.stdout
            err = error.stderr
            if capture_output:
                try:
                    out, err = process.communicate(timeout=DRAIN_SECONDS)
                except subprocess.TimeoutExpired as drain_error:
                    close_pipes(process)
                    out = drain_error.stdout or out
                    err = drain_error.stderr or err
            raise subprocess.TimeoutExpired(command, timeout, output=out, stderr=err) from None
        except BaseException:
            _abort(process)
            raise
        finally:
            _ACTIVE_PROCESSES.unregister(process)

    if check and process.returncode != 0:
        raise subprocess.CalledProcessError(process.returncode, command, output=stdout, stderr=stderr)
    return subprocess.CompletedProcess(command, process.returncode, stdout, stderr)


def stage_paths(upstream: Path, revision: str, destination: Path, paths: tuple[str, ...]) -> None:
    destination.mkdir(exist_ok=True)
    # Fetch the sources and their internal helper modules together, then write them with no network.
    prefetch(upstream, revision, paths)
    subprocess.run(
        ["git", "-C", str(upstream), f"--work-tree={destination}", "restore", "--source", revision, "--worktree", "--", *paths],
        check=True, env=offline(),
    )


def stage_modules(upstream: Path, revision: str, destination: Path) -> None:
    paths = tuple(f"scripts/{module}.py" for module in MODULES) + (
        "scripts/comment-stripping.ps1",
        "scripts/tests/test-shell-portability.sh",
        "scripts/lint_pwsh_invocations.py",
        "scripts/lint_license_headers.py",
        "scripts/lint_odin_undo_safety.py",
        "scripts/lint_yaml.py",
        "scripts/pwsh_invocation_asts.py",
        "scripts/pwsh_invocation_text.py",
        "scripts/read-pwsh-invocation-facts.ps1",
        "scripts/tests/test-comment-stripping.ps1",
        "scripts/tests/test-deprecated-external-links.ps1",
        "scripts/tests/test-out-parameter-discipline.js",
        "scripts/tests/test-pr-workflow-concurrency.ps1",
        "scripts/tests/test-workflow-license-secret-scope.ps1",
        "scripts/tests/test-workflow-repository-guard.ps1",
        "scripts/tests/test_csharp_lints.py",
        "scripts/tests/test_yaml_lint.py",
    )
    stage_paths(upstream, revision, destination, paths)


def run_contract_controls(root: Path, staged: Path) -> None:
    tests = staged / "scripts/tests"
    subprocess.run(["pwsh", "-NoProfile", "-File", str(tests / "test-comment-stripping.ps1")], check=True)
    check_deprecated_references(root, tests / "test-deprecated-external-links.ps1")
    check_shell_portability(root, tests / "test-shell-portability.sh")

    upstream = tests / "test-out-parameter-discipline.js"
    text = upstream.read_text(encoding="utf-8")
    replacements = {
        'const root = path.resolve(__dirname, "../..");': "const root = process.cwd();",
        'const BASELINE = new Set(require("./out-parameter-baseline.json"));': "const BASELINE = new Set();",
        'anchorFile: "Runtime/Core/DataStructure/Adapters/SerializableDictionary.cs",\n    anchorMethod: "TryGetValue"':
            'anchorFile: "Runtime/Core/SfxVoiceArbiter.cs",\n    anchorMethod: "TryChoose"',
        'anchorFile: "Editor/CustomDrawers/SerializableDictionaryPropertyDrawer.cs",\n    anchorMethod: "TryResolveKeyValueTypes"':
            'anchorFile: "Editor/SfxCueClipDefaults.cs",\n    anchorMethod: "TryMeasure"',
    }
    for expected, replacement in replacements.items():
        if text.count(expected) != 1:
            raise ValueError("upstream out-parameter check layout differs from the pinned adapter")
        text = text.replace(expected, replacement)
    adapted = tests / "test-dxaudio-out-parameters.cjs"
    adapted.write_text(text, encoding="utf-8")
    subprocess.run(["node", str(adapted)], cwd=root, check=True)

    workflows = staged / ".github/workflows"
    workflows.mkdir(parents=True)
    for workflow in (root / ".github/workflows").glob("*.y*ml"):
        staged_name = workflow.name if workflow.suffix == ".yml" else f"{workflow.stem}-yaml.yml"
        destination = workflows / staged_name
        if destination.exists():
            raise ValueError(f"duplicate staged workflow name: {staged_name}")
        shutil.copyfile(workflow, destination)
    workflow_checks = (
        "test-pr-workflow-concurrency.ps1",
        "test-workflow-license-secret-scope.ps1",
        "test-workflow-repository-guard.ps1",
    )
    for script in workflow_checks:
        subprocess.run(["pwsh", "-NoProfile", "-File", str(tests / script)], check=True)

    fixture = workflows / "contract-negative-control.yml"
    fixture.write_text(
        "name: Broken control\non:\n  pull_request:\njobs:\n  broken:\n"
        "    if: github.repository == 'somewhere/else'\n    runs-on: ubuntu-latest\n"
        "    env:\n      UNITY_SERIAL: ${{ secrets.UNITY_SERIAL }}\n"
        "    steps:\n      - run: echo broken\n",
        encoding="utf-8",
    )
    expected = (
        "must define top-level concurrency",
        "puts secrets.UNITY_SERIAL in scope",
        "must not gate on a hard-coded repository name",
    )
    for script, diagnostic in zip(workflow_checks, expected):
        result = subprocess.run(
            ["pwsh", "-NoProfile", "-File", str(tests / script)],
            capture_output=True, text=True, encoding="utf-8",
        )
        if result.returncode != 1 or diagnostic not in result.stdout:
            raise ValueError(f"{script} missed its negative workflow control: {result.stdout}{result.stderr}")
    fixture.unlink()

    invocation_lint = [sys.executable, str(staged / "scripts/lint_pwsh_invocations.py"), "--verbose", "--repo-root"]
    subprocess.run([*invocation_lint, str(root)], check=True)
    with tempfile.TemporaryDirectory(prefix="dxaudio-pwsh-control-") as folder:
        control = Path(folder)
        scripts = control / "scripts"
        scripts.mkdir()
        specimen = scripts / "control.sh"
        specimen.write_text("pwsh -NoProfile -File flags.ps1 -Paths input.txt\n", encoding="utf-8")
        subprocess.run([*invocation_lint, folder], capture_output=True, check=True)
        specimen.write_text("pwsh -NoProfile -File flags.ps1 -- input.txt\n", encoding="utf-8")
        broken = subprocess.run([*invocation_lint, folder], capture_output=True, text=True, encoding="utf-8")
        if broken.returncode != 1 or "control.sh:1:" not in broken.stdout:
            raise ValueError(f"the PowerShell invocation check missed its negative control: {broken.stdout}{broken.stderr}")

    # DxAudio normalizes the same input classes to LF. The upstream checker
    # also inspects Git blobs, rejects BOMs, and safely skips deleted entries.
    eol = importlib.import_module("check_eol")
    eol.requires_lf = lambda _path: True
    with tempfile.TemporaryDirectory(prefix="dxaudio-eol-control-") as folder:
        control = Path(folder)
        subprocess.run(["git", "init", "--quiet", str(control)], check=True)
        (control / ".gitattributes").write_bytes(b"* text eol=lf\n")
        specimen = control / "Control.cs"
        specimen.write_bytes(b"class Control {}\n")
        subprocess.run(["git", "-C", str(control), "add", ".gitattributes", "Control.cs"], check=True)
        clean = eol.inspect(control)
        if clean.failed or clean.subjects != 1:
            raise ValueError("the EOL check rejected its positive control")
        specimen.write_bytes(b"\xef\xbb\xbfclass Control {}\r\n")
        broken = eol.inspect(control)
        if len(broken.endings) != 1 or broken.boms != ["Control.cs"]:
            raise ValueError("the EOL check missed its CRLF or BOM control")
    checkout = eol.inspect(root)
    if checkout.failed:
        messages = checkout.endings + checkout.boms + checkout.blobs
        raise ValueError("checkout LF and UTF-8 check failed: " + "; ".join(messages))
    print(f"[unity-helpers-eol] checked {checkout.subjects} tracked text files")


def check_shell_portability(root: Path, upstream: Path) -> None:
    source = upstream.read_text(encoding="utf-8")
    # DxAudio has a direct PowerShell runner and package-owned metadata tool.
    # Reuse the shell corpus policies without Unity Helpers' Docker/export fixtures.
    b2 = source.index("# B2: Unity test runner")
    c1 = source.index("# Section C:", b2)
    metadata = source.index("# Section G:", c1)
    summary = source.index("# Summary", metadata)
    source = source[:b2] + source[c1:metadata] + source[summary:]
    for before, after in (
        ('REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"', 'REPO_ROOT="$1"'),
        ('find "$REPO_ROOT/scripts" -name \'*.sh\'', 'find "$REPO_ROOT/scripts" "$REPO_ROOT/.devcontainer" -name \'*.sh\''),
        ('find "$REPO_ROOT/scripts/unity" -name \'*.sh\'', 'find "$REPO_ROOT/scripts" "$REPO_ROOT/.devcontainer" -name \'*.sh\''),
    ):
        if source.count(before) != 1:
            raise ValueError("the pinned shell-portability corpus no longer matches the adapter")
        source = source.replace(before, after)
    script = upstream.with_name("dxaudio-shell-portability.sh")
    script.write_text(source, encoding="utf-8")
    # DxAudio has no PowerShell file under scripts/, so a section can run grep with no file, which reads stdin (#253).
    # Stop bash's whole process group on timeout so no child keeps an output pipe open (#257).
    run_timed(["bash", str(script), str(root)], check=True, timeout=SHELL_PORTABILITY_TIMEOUT)
    with tempfile.TemporaryDirectory(prefix="dxaudio-shell-control-") as folder:
        control = Path(folder)
        subprocess.run(["git", "init", "--quiet", folder], check=True)
        scripts = control / "scripts"
        scripts.mkdir()
        specimen = scripts / "control.sh"
        specimen.write_text("#!/usr/bin/env bash\ngrep -E 'a|b' input.txt\n", encoding="utf-8")
        specimen.chmod(0o755)
        subprocess.run(["git", "-C", folder, "add", "scripts/control.sh"], check=True)
        command = ["bash", str(script), folder]
        run_timed(command, capture_output=True, check=True, timeout=SHELL_PORTABILITY_TIMEOUT)
        specimen.write_text("#!/usr/bin/env bash\ngrep 'a\\|b' input.txt\n", encoding="utf-8")
        specimen.chmod(0o644)
        broken = run_timed(command, capture_output=True, text=True, timeout=SHELL_PORTABILITY_TIMEOUT)
        diagnostics = ("Found grep with BRE", "Found shell entrypoints without executable git metadata")
        if broken.returncode != 1 or any(diagnostic not in broken.stdout for diagnostic in diagnostics):
            raise ValueError(f"the shell portability checker missed a negative control: {broken.stdout}{broken.stderr}")


def check_deprecated_references(root: Path, upstream: Path) -> None:
    pattern = re.compile(r"DeprecatedUrl\s*=\s*'([^']+)'\s+ReplacementUrl\s*=\s*'([^']+)'")
    cases = tuple(pattern.findall(upstream.read_text(encoding="utf-8-sig")))
    if not cases:
        raise ValueError("no legacy URL redirects were found in the pinned fixture")

    def matches(text: str) -> list[tuple[str, str]]:
        return [(old, new) for old, new in cases if old in text]

    old, new = cases[0]
    if matches(old) != [(old, new)] or matches(new):
        raise ValueError("the deprecated-link check failed its controls")
    data = subprocess.check_output(
        ["git", "ls-files", "--cached", "--others", "--exclude-standard", "-z", "--", "*.md"], cwd=root
    )
    seen = 0
    problems = []
    for name in sorted(set(os.fsdecode(item) for item in data.split(b"\0") if item)):
        path = root / name
        if not path.is_file():
            continue
        if not path.resolve().is_relative_to(root):
            raise ValueError(f"documentation path escapes the repository: {name}")
        seen += 1
        problems.extend(f"{name}: use {preferred} for {legacy}" for legacy, preferred in matches(path.read_text(encoding="utf-8-sig")))
    if not seen or problems:
        raise ValueError("deprecated reference validation failed: " + "; ".join(problems))
    print(f"[unity-helpers-references] {len(cases)} redirect policies checked in {seen} documents")


def run_language_fixtures(staged: Path) -> None:
    tests = staged / "scripts/tests"
    command = [
        "uv", "run", "--no-project", "--python", ">=3.10",
        "--with", "pytest==9.2.0", "--with", "yamllint==1.38.0", *PYYAML_DEPENDENCIES, "pytest", "-q",
    ]
    subprocess.run(
        command + [str(tests / "test_yaml_lint.py"), "-k", "not foreign_directory_launcher"],
        cwd=staged, check=True,
    )
    conditional = (
        "conditional and not legacy or literals_and_comments or comment_attributes or corpus_requires "
        "or generated_and_linked or invalid_encoding or unterminated_ordinary_literal"
    )
    subprocess.run(command + [str(tests / "test_csharp_lints.py"), "-k", conditional], cwd=staged, check=True)


def run_source_checks(root: Path, modules: Path) -> list[str]:
    sys.dont_write_bytecode = True
    sys.path[:0] = [str(modules), str(Path(__file__).resolve().parents[1] / "scripts")]
    package_policy = importlib.import_module("package_check")
    sources = importlib.import_module("csharp_sources")
    assembly_definitions = importlib.import_module("lint_asmdef")
    comparisons = importlib.import_module("lint_comparison_direction")
    caches = importlib.import_module("lint_concurrent_cache_fill")
    conditional = importlib.import_module("lint_conditional_call_chains")
    drawers = importlib.import_module("lint_drawer_multiobject")
    regions = importlib.import_module("lint_no_regions")
    filenames = importlib.import_module("lint_unity_file_naming")
    preserve = importlib.import_module("lint_preserve_attributes")
    available_roots = tuple(name for name in SOURCE_ROOTS if (root / name).exists())
    problems = []
    methods = []
    files = sources.source_files(root, available_roots)
    if not files:
        raise ValueError("source checks found no C# inputs")
    assembly_definitions.EXTERNAL_ASSEMBLIES |= {name.lower() for name in package_policy.OPTIONAL_ASSEMBLIES}
    assembly_definitions.SOURCE_ROOTS = tuple(name for name in available_roots if name != ".net-tests")
    if assembly_definitions.check(root) != 0:
        problems.append("upstream assembly definition validation failed")
    for path in files:
        text = path.read_text(encoding="utf-8-sig")
        relative = path.relative_to(root).as_posix()
        for _, _, line in regions.directives(text):
            problems.append(f"{relative}:{line}: region directives are not allowed")
        for line, message in filenames.analyze(text, path.name):
            problems.append(f"{relative}:{line}: {message}")
        if relative.startswith("Editor/") and path.name.lower().endswith("drawer.cs"):
            for finding in drawers.analyze(text):
                problems.append(f"{relative}:{finding.line}: {finding.message}")
        if relative.startswith(("Runtime/", "Editor/")):
            for finding in caches.scan_source(text).findings:
                problems.append(f"{relative}:{finding.line}: {finding.message}")
            found, unparsed = conditional.methods_in(text, relative)
            methods.extend(found)
            problems.extend(unparsed)
        if not relative.startswith(("Samples~/", ".net-tests/")):
            tokens = comparisons.tokenize(text)
            for finding in comparisons.find_violations(tokens, comparisons.mark_generics(tokens)):
                problems.append(f"{relative}:{finding.line}:{finding.column}: use an ascending comparison")
    problems.extend(conditional.violations(methods))
    _, preservation_failures = preserve.analyze(root / "Runtime")
    problems.extend(preservation_failures)
    print(f"[unity-helpers-source] checked {len(files)} C# sources")
    return problems


UNSAFE_PATHS = (
    "scripts/lint-unsafe-code.js",
    "Generator~/Directory.Build.props",
    "Generator~/CheckProjects.ruleset",
    "Generator~/ProductionCheckProjects.ruleset",
    "Generator~/WallstopStudios.UnityHelpers.SyntaxPolicy",
    "Runtime/Analyzers",
)
SYNTAX_DIRECTORY = Path("Generator~/WallstopStudios.UnityHelpers.SyntaxPolicy")
SYNTAX_NAME = "WallstopStudios.UnityHelpers.SyntaxPolicy"


def stage_fixtures(root: Path, upstream: Path, revision: str, destination: Path, paths: tuple[str, ...]) -> None:
    stage_paths(upstream, revision, destination, paths)
    shutil.copyfile(root / ".net-tests/global.json", destination / "global.json")


def run_unsafe_checks(root: Path, destination: Path) -> None:
    environment = dict(os.environ, DOTNET_ROLL_FORWARD="Major")
    report_dir = Path(os.environ["RUNNER_TEMP"]) if os.environ.get("GITHUB_ACTIONS") == "true" else destination
    report = report_dir / "dxaudio-unsafe-code.sarif"
    report.unlink(missing_ok=True)
    subprocess.run(
        ["node", str(Path(__file__).with_name("unity_helpers_unsafe.cjs")), str(destination), str(root), str(report)],
        cwd=destination, env=environment, check=True,
    )
    data = json.loads(report.read_text(encoding="utf-8"))
    invocation = data["runs"][0]["invocations"][0]
    if data["version"] != "2.1.0" or invocation["exitCode"] != 0:
        raise ValueError(f"The unsafe-code scan did not produce a successful SARIF receipt: {report.name}")


def run_syntax_checks(root: Path, destination: Path) -> None:
    project = destination / SYNTAX_DIRECTORY
    program = project / "Program.cs"
    text = program.read_text(encoding="utf-8-sig")
    for original, replacement in (
        ('            "Generator~",\n', '            ".net-tests",\n'),
        ('            "Styles",\n', ""),
    ):
        if text.count(original) != 1:
            raise ValueError("upstream C# syntax policy source roots no longer match the pinned adapter")
        text = text.replace(original, replacement)
    program.write_text(text, encoding="utf-8")
    environment = dict(os.environ, DOTNET_ROLL_FORWARD="Major")
    subprocess.run(
        ["dotnet", "build", str(project / f"{SYNTAX_NAME}.csproj"), "-c", "Release", "--nologo"],
        cwd=destination, env=environment, check=True,
    )
    subprocess.run(
        ["dotnet", str(project / "bin/Release/net9.0" / f"{SYNTAX_NAME}.dll")],
        cwd=root, env=environment, check=True,
    )


ANALYZER_TESTS = "Generator~/WallstopStudios.UnityHelpers.Analyzers.Tests"
ANALYZER_FIXTURE_PATHS = (
    ANALYZER_TESTS,
    "Generator~/WallstopStudios.UnityHelpers.Analyzers",
    "Generator~/Directory.Build.props",
    "Generator~/CheckProjects.ruleset",
    "Generator~/ProductionCheckProjects.ruleset",
    "Editor/Tools/AnalyzerPolicyExamples.cs",
    "Editor/Tools/AnalyzerPolicyWindow.cs",
    "Runtime/Analyzers",
    "Runtime/Core/DataStructure/Adapters/SerializableDictionary.cs",
    "Runtime/Core/DataStructure/Adapters/SerializableHashSet.cs",
    "Runtime/Core/DataStructure/Adapters/SerializableList.cs",
    "Runtime/Core/Extension/DictionaryExtensions.cs",
    "Runtime/Core/Extension/RandomExtensions.cs",
    "Runtime/Core/Helper/Helpers.cs",
    "Runtime/Core/Helper/RestorableGlobal.cs",
    "Runtime/Core/Random/RandomState.cs",
    "Runtime/Core/Random/UnityRandom.cs",
    "Runtime/Core/Threading/SemaphoreLease.cs",
    "Runtime/Tags/AttributeUtilities.cs",
    "Runtime/Tags/EffectHandle.cs",
    "Runtime/Tags/EffectHandler.cs",
    "Runtime/Tags/TagHandler.cs",
    "Runtime/Utils/BufferAction.cs",
    "Runtime/Utils/BufferFunc.cs",
    "Runtime/Utils/DisposalLease.cs",
    "Runtime/Utils/RuntimeSingleton.cs",
)


def run_analyzer_fixtures(destination: Path) -> None:
    # The upstream launcher targets .NET 9. Run it on the already pinned .NET 10 runtime.
    environment = dict(os.environ, DOTNET_ROLL_FORWARD="Major")
    subprocess.run(
        ["dotnet", "test", f"{ANALYZER_TESTS}/WallstopStudios.UnityHelpers.Analyzers.Tests.csproj",
         "-c", "Release", "--nologo", "-p:CopyAnalyzerPayload=false",
         "--logger", "trx;LogFileName=fixtures.trx", "--results-directory", str(destination / "results")],
        cwd=destination,
        env=environment,
        check=True,
    )

    counters = ET.parse(destination / "results" / "fixtures.trx").find(".//{*}Counters")
    if counters is None or int(counters.get("passed", "0")) == 0:
        raise ValueError("upstream analyzer fixture run did not execute any passing tests")


def verify_source_controls(root: Path, modules: Path) -> list[str]:
    runtime = root / "Runtime"
    runtime.mkdir(parents=True)
    editor = root / "Editor"
    editor.mkdir()
    fault = runtime / "Fault.cs"
    drawer = editor / "FaultDrawer.cs"
    definition = runtime / "Control.asmdef"
    definition.write_text('{"name":"WrongName","rootNamespace":"Control"}\n', encoding="utf-8")
    fault.write_text("""#region hidden
public class Renamed : MonoBehaviour
{
    ConcurrentDictionary<int, int> cache;
    public void Fill(int key) { cache[key] = 1; }
    public bool Active(int count) { return count > 0; }
    [Conditional("ONE")]
    public void First() { Second(); }
    [Conditional("TWO")]
    public void Second() { }
    public void Read() { this.GetCustomAttribute<FeatureAttribute>(); }
}
public class FeatureAttribute : Attribute { }
#endregion
""", encoding="utf-8")
    drawer.write_text("""public class FaultDrawer
{
    public void OnGUI()
    {
        property.intValue = 1;
    }
}
""", encoding="utf-8")
    diagnostics = "\n".join(run_source_checks(root, modules))
    expected = (
        "region directives are not allowed",
        "use an ascending comparison",
        "[Conditional] method 'First' calls [Conditional] method 'Second'",
        "is not marked [Preserve]",
        "Renamed.cs",
        "Property assignment during render",
        "filled through its indexer",
        "upstream assembly definition validation failed",
    )
    problems = [f"Negative control did not report {label!r}" for label in expected if label not in diagnostics]
    fault.write_text("""public class Fault : MonoBehaviour
{
    public bool Active(int count) { return 0 < count; }
    [Conditional("ONE")]
    public void First() { }
    public void Read() { this.GetCustomAttribute<FeatureAttribute>(); }
}
[Preserve]
public class FeatureAttribute : Attribute { }
""", encoding="utf-8")
    drawer.write_text("public class FaultDrawer { }\n", encoding="utf-8")
    definition.write_text('{"name":"Control","rootNamespace":"Control"}\n', encoding="utf-8")
    problems.extend(f"Green control failed: {message}" for message in run_source_checks(root, modules))
    return problems
