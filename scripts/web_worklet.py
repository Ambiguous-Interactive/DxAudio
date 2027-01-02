#!/usr/bin/env python3
"""The WebAssembly module of ``Runtime/Platforms/WebGL/Worklet`` matches its C# sources (#538).

A WebGL player renders a live graph on the browser's audio thread with a module that is built from
``.net-tests/Worklet`` and the files of ``Runtime/Core`` that its project names. The package ships the
built module, because a user has no compiler for it. So a change to one of those files needs a new module.

Without an option, this checks that the module belongs to the sources, with the fingerprints in
``.net-tests/Worklet/module.json``. Comments and indentation do not count. It needs no compiler, and the gate,
the fast check and CI run it.

``--build`` builds the module and writes the fingerprints. The first build downloads the WASI SDK (120 MB)
to the user's cache and checks its SHA-256. ``WASI_SDK_PATH`` names one that is there already.

``--verify`` builds the module too, but only compares it with the one in the package, byte by byte. CI runs
it. ``--output FOLDER`` keeps the built module there. The compiler gives each build a 16-byte number that
also depends on comments, so that number may differ.

Exit codes: 0 = they match, 1 = they do not or the build failed, 2 = usage error.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import platform
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path

sys.dont_write_bytecode = True

from csharp_mask import mask  # noqa: E402 - set bytecode policy before local import.

REPO_ROOT = Path(__file__).resolve().parent.parent
PROJECT = Path(".net-tests/Worklet/DxAudio.Worklet.csproj")
STAMP = PROJECT.with_name("module.json")
MODULE = Path("Runtime/Platforms/WebGL/Worklet/dxaudio-worklet.wasm.bytes")
BUILT_NAME = "dxaudio-worklet.wasm"
WASI_VERSION = "29"
WASI_URL = "https://github.com/WebAssembly/wasi-sdk/releases/download"
# The SHA-256 of each archive of the release, by machine and system.
WASI_ARCHIVES = {
    "arm64-linux": "052ad773397dc9e5aa99fb4cfef694175e6b1e81bb2ad1d3c8e7b3fc81441b7c",
    "x86_64-linux": "87d1d1a2879d139cdc624b968efad3d4a97b8078cdff95e63ac88ecafd1a0171",
    "arm64-macos": "e11552913e3f99e834d7fe7da1bd081abaf764759ed76b6097a34c63fc83665e",
    "x86_64-macos": "d0de2fd3ea5c57060efa87e4356c164bec3689972f2386f0c9a89c58e10cec8d",
}
MODULE_ID_BYTES = 16
REBUILD = "Run `uv run scripts/web_worklet.py --build` and commit the module with module.json."
_BLANK = re.compile(r"\s+")
_CODE = re.compile(r"\S")
# Two characters that C# reads as one token when nothing is between them.
_ONE_TOKEN = re.compile(r"\w\w|[-+*/%&|^<>=!?:.]{2}")


class WorkletFailure(Exception):
    """A module that does not match its sources, or a build that failed."""


def find_sources(root: Path) -> list[Path]:
    """Return each file that the module is built from: the project's folder, and what the project names."""
    project = root / PROJECT
    folder = project.parent
    sources = {
        path
        for path in folder.iterdir()
        if path.suffix in (".csproj", ".props", ".targets", ".config")
    }
    for item in ET.parse(project).iter("Compile"):  # noqa: S314 - our own project file
        excluded = {
            path.resolve()
            for pattern in item.get("Exclude", "").split(";")
            if pattern.strip()
            for path in folder.glob(pattern.strip())
        }
        included = {path.resolve() for path in folder.glob(item.get("Include", ""))}
        if not included:
            raise WorkletFailure(f"{PROJECT} names no file with {item.get('Include')!r}.")
        sources |= included - excluded
    # Windows compares paths without their case, and each system must hash the files in the same order.
    return sorted((path.resolve() for path in sources), key=lambda path: path.as_posix())


def strip_comments(source: str) -> str:
    """Return C# code without comments, empty lines and the blanks around a line. A literal stays as it is."""
    source = source.replace("\r\n", "\n")
    masked = mask(source)
    output: list[str] = []
    index = 0
    length = len(source)
    while index < length:
        if source[index].isspace() or masked[index] == source[index]:
            output.append(source[index])
            index += 1
            continue
        opening = source[index : index + 2]
        if opening == "//":
            line = source.find("\n", index)
            end = length if line < 0 else line
        elif opening == "/*":
            close = source.find("*/", index + 2)
            end = length if close < 0 else close + 2
        else:
            end = index
        # The text after a hole of an interpolated string can look like a comment. Code follows it, before its end.
        if index < end and not masked[index:end].strip():
            # `new/**/Voice()` is not `newVoice()`.
            if _ONE_TOKEN.fullmatch("".join(output[-1:])[-1:] + source[end : end + 1]):
                output.append(" ")
            index = end
            continue
        code = _CODE.search(masked, index)
        end = length if code is None else code.start()
        output.append(source[index:end].rstrip().replace("\n", "\0"))
        index += len(source[index:end].rstrip())
    lines = (line.strip() for line in "".join(output).split("\n"))
    return "\n".join(line for line in lines if line)


def fingerprint_sources(root: Path) -> str:
    digest = hashlib.sha256()
    for path in find_sources(root):
        text = path.read_text(encoding="utf-8-sig")
        content = strip_comments(text) if path.suffix == ".cs" else _BLANK.sub(" ", text)
        digest.update(f"{path.relative_to(root.resolve()).as_posix()}\n{content}\n".encode())
    return digest.hexdigest()


def fingerprint_module(root: Path) -> str:
    return hashlib.sha256((root / MODULE).read_bytes()).hexdigest()


def check(root: Path) -> None:
    """Fail when the module is not the one that was built from these sources."""
    stamp = json.loads((root / STAMP).read_text(encoding="utf-8"))
    if stamp.get("module") != fingerprint_module(root):
        raise WorkletFailure(f"{MODULE} is not the module that {STAMP} describes. {REBUILD}")
    if stamp.get("sources") != fingerprint_sources(root):
        raise WorkletFailure(f"A source of {MODULE} changed after its build. {REBUILD}")


def differs_only_by_id(first: bytes, second: bytes) -> bool:
    """Whether two modules are the same, except for the number that the compiler gives each build."""
    if len(first) != len(second):
        return False
    places = [index for index, (a, b) in enumerate(zip(first, second, strict=True)) if a != b]
    return not places or places[-1] - places[0] < MODULE_ID_BYTES


def find_wasi_sdk() -> Path:
    """Return the WASI SDK, after a download to the user's cache when it is not there."""
    override = os.environ.get("WASI_SDK_PATH", "")
    if override:
        return Path(override)
    machine = {"aarch64": "arm64", "amd64": "x86_64"}.get(platform.machine().lower())
    system = {"linux": "linux", "darwin": "macos"}.get(sys.platform, sys.platform)
    target = f"{machine or platform.machine().lower()}-{system}"
    expected = WASI_ARCHIVES.get(target)
    if expected is None:
        raise WorkletFailure(
            f"This script has no WASI SDK for {target}. Take the module from the artifact of the CI job "
            "'Web worklet', or set WASI_SDK_PATH."
        )
    name = f"wasi-sdk-{WASI_VERSION}.0-{target}"
    cache = Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache") / "dxaudio"
    folder = cache / name
    if folder.is_dir():
        return folder
    if not hasattr(tarfile, "data_filter"):
        raise WorkletFailure("Python 3.12 is needed to unpack the WASI SDK. Use `uv run`.")
    cache.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="wasi-", dir=cache) as scratch:
        archive = Path(scratch) / "sdk.tar.gz"
        url = f"{WASI_URL}/wasi-sdk-{WASI_VERSION}/{name}.tar.gz"
        print(f"Downloading {url}", flush=True)
        with (
            urllib.request.urlopen(url, timeout=60) as response,  # noqa: S310 - a fixed https address
            archive.open("wb") as output,
        ):
            shutil.copyfileobj(response, output)
        with archive.open("rb") as content:
            actual = hashlib.file_digest(content, "sha256").hexdigest()
        if actual != expected:
            raise WorkletFailure(f"{url} has the SHA-256 {actual}, not {expected}.")
        with tarfile.open(archive) as bundle:
            bundle.extractall(Path(scratch) / "sdk", filter="data")
        (Path(scratch) / "sdk" / name).rename(folder)
    return folder


def build(root: Path, output: Path) -> bytes:
    """Build the module from a clean project folder, so that no old object file gets in."""
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        raise WorkletFailure("The .NET SDK is not on PATH.")
    project = root / PROJECT
    environment = {**os.environ, "WASI_SDK_PATH": str(find_wasi_sdk())}
    for name in ("bin", "obj"):
        shutil.rmtree(project.parent / name, ignore_errors=True)
    result = subprocess.run(  # noqa: S603 - our own project
        [dotnet, "publish", str(project), "-c", "Release", "-o", str(output), "--nologo"],
        cwd=project.parent,
        env=environment,
        check=False,
    )
    module = output / BUILT_NAME
    if result.returncode != 0 or not module.is_file():
        raise WorkletFailure(f"The build of {PROJECT} failed.")
    return module.read_bytes()


def write_module(root: Path, module: bytes) -> bool:
    """Put a built module in the package with its fingerprints. Returns whether its code is new."""
    target = root / MODULE
    is_new = not target.is_file() or not differs_only_by_id(target.read_bytes(), module)
    if is_new:
        target.write_bytes(module)
    stamp = {"module": fingerprint_module(root), "sources": fingerprint_sources(root)}
    (root / STAMP).write_text(json.dumps(stamp, indent=2) + "\n", encoding="utf-8", newline="\n")
    return is_new


def main(arguments: list[str]) -> int:
    summary = (__doc__ or "").split("\n")[0]
    parser = argparse.ArgumentParser(prog="web_worklet.py", description=summary)
    action = parser.add_mutually_exclusive_group()
    action.add_argument("--build", action="store_true", help="build the module for the package")
    action.add_argument("--verify", action="store_true", help="build it and only compare")
    parser.add_argument("--output", type=Path, help="keep the built module in this folder")
    parser.add_argument("--verbose", action="store_true", help="say so when everything matches")
    options = parser.parse_args(arguments)
    try:
        if not options.build and not options.verify:
            check(REPO_ROOT)
            if options.verbose:
                count = len(find_sources(REPO_ROOT))
                print(f"The web worklet module matches its sources: {count} file(s) scanned.")
            return 0
        with tempfile.TemporaryDirectory(prefix="dxaudio-worklet-") as scratch:
            output = (options.output or Path(scratch)).resolve()
            module = build(REPO_ROOT, output)
            if options.build:
                is_new = write_module(REPO_ROOT, module)
                print(f"{MODULE}: {'new' if is_new else 'the same code'}, {len(module)} bytes.")
            elif not differs_only_by_id((REPO_ROOT / MODULE).read_bytes(), module):
                raise WorkletFailure(f"{MODULE} is not what its sources build here. {REBUILD}")
            else:
                check(REPO_ROOT)
                print(f"{MODULE} is what its sources build here: {len(module)} bytes.")
        return 0
    except WorkletFailure as error:
        print(f"error: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
