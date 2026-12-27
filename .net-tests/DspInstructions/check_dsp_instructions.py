"""Compare warmed DSP render instruction counts using the same Mono and Callgrind."""

import os
import re
import shutil
import subprocess
import sys
import tarfile
from argparse import ArgumentParser
from io import BytesIO
from pathlib import Path
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
from csharp_mask import mask  # noqa: E402 - scripts is on the path only here.

SDK = HERE.parent
RUNTIME = Path("Runtime/Core")
WORKLOAD = ROOT / "Tests/Editor/Core/Dsp/DspRenderWorkload.cs"
# Allow minor runtime and JIT differences while preserving a per-scenario comparison.
MAX_INCREASE_PERCENT = 2


def tool(name: str) -> str:
    executable = shutil.which(name)
    if executable is None:
        raise FileNotFoundError(f"Required profiler tool is missing: {name}")
    return str(Path(executable).absolute())


def capture(command: list[str], cwd: Path = ROOT) -> str:
    return subprocess.check_output(command, cwd=cwd, text=True).strip()  # noqa: S603 - argv only


# The top-level types that a file declares, and its extension methods, which a caller names without the type.
DECLARATION = re.compile(
    r"^ {4}(?:\w+ )*(?:class|struct|enum|interface) (\w+)"
    r"|^ {4}(?:\w+ )*delegate .*?(\w+)(?:<[\w, ]+>)?\("
    r"|\bstatic .*?(\w+)(?:<[\w, ]+>)?\(\s*this ",
    re.MULTILINE,
)


def helpers_used(runtime: Path, roots: list[Path]) -> list[Path]:
    """Return the Core files that the roots use, directly or through another one.

    Mono's reference assemblies cannot compile every Core file, so the build takes only what it
    needs. A word in a comment is no use of a type.
    """
    text = "\n".join(mask(path.read_text(encoding="utf-8")) for path in roots)
    pending = {
        path: mask(path.read_text(encoding="utf-8")) for path in sorted(runtime.glob("*.cs"))
    }
    used: list[Path] = []
    grew = True
    while grew:
        grew = False
        for helper, source in list(pending.items()):
            names = [name for found in DECLARATION.findall(source) for name in found if name]
            if any(re.search(rf"\b{name}\b", text) for name in names):
                del pending[helper]
                used.append(helper)
                text += "\n" + source
                grew = True
    return used


def build(runtime: Path, output: Path, refs: Path, compiler: Path) -> None:
    roots = [*sorted((runtime / "Dsp").glob("*.cs")), WORKLOAD, HERE / "Program.cs"]
    sources = [*helpers_used(runtime, roots), *roots]
    references = [refs / name for name in ("mscorlib.dll", "System.dll", "System.Core.dll")]
    compiled = subprocess.run(  # noqa: S603 - local build or profiling tool with argv only
        [
            tool("dotnet"),
            str(compiler),
            "-nologo",
            "-optimize+",
            "-noconfig",
            "-nostdlib+",
            "-warnaserror+",
            "-langversion:9.0",
            "-target:exe",
            f"-out:{output}",
            *[f"-r:{path}" for path in references],
            *map(str, sources),
        ],
        cwd=SDK,
        check=False,
        capture_output=True,
        text=True,
    )
    if compiled.returncode:
        raise SystemExit(
            f"{compiled.stdout}{compiled.stderr}"
            f"The DSP instruction build of {runtime} does not compile."
        )


def count(mono: str, program: Path, index: int, work: Path, label: str) -> int:
    profile = work / f"{label}-{index}.callgrind"
    env = os.environ.copy()
    env["LD_LIBRARY_PATH"] = str(work) + os.pathsep + env.get("LD_LIBRARY_PATH", "")
    subprocess.run(  # noqa: S603 - local build or profiling tool with argv only
        [
            tool("valgrind"),
            "--tool=callgrind",
            "--instr-atstart=no",
            "--quiet",
            f"--callgrind-out-file={profile}",
            tool(mono),
            str(program),
            str(index),
        ],
        cwd=work,
        env=env,
        check=True,
    )
    data = profile.read_text(encoding="utf-8")
    match = re.search(r"^totals: ([1-9][0-9]*)$", data, re.MULTILINE)
    if match is None or "events: Ir\n" not in data:
        raise ValueError(f"No instruction count in {profile.name}")
    return int(match[1])


def sdk_compiler() -> Path:
    sdk_version = capture([tool("dotnet"), "--version"], SDK)
    sdk_line = next(
        line
        for line in capture([tool("dotnet"), "--list-sdks"], SDK).splitlines()
        if line.startswith(sdk_version + " ")
    )
    sdk_root = Path(sdk_line.split("[", 1)[1].removesuffix("]"))
    return sdk_root / sdk_version / "Roslyn/bincore/csc.dll"


def check(base: str, mono: str, refs: Path, work: Path) -> int:
    base = capture([tool("git"), "rev-parse", "--verify", "--end-of-options", base + "^{commit}"])
    compiler = sdk_compiler()
    archive = subprocess.check_output(  # noqa: S603 - resolved Git revision and source path
        [tool("git"), "archive", base, str(RUNTIME)], cwd=ROOT
    )
    reference = work / "reference"
    (reference / RUNTIME / "Dsp").mkdir(parents=True)
    with tarfile.open(fileobj=BytesIO(archive), mode="r:") as source:
        for entry in source:
            path = Path(entry.name)
            if (
                entry.isfile()
                and path.suffix == ".cs"
                and path.parent in (RUNTIME, RUNTIME / "Dsp")
            ):
                data = source.extractfile(entry)
                if data is None:
                    raise ValueError(f"Missing reference source {entry.name}")
                (reference / path).write_bytes(data.read())

    baseline = work / "baseline.exe"
    candidate = work / "candidate.exe"
    build(reference / RUNTIME, baseline, refs, compiler)
    build(ROOT / RUNTIME, candidate, refs, compiler)
    subprocess.run(  # noqa: S603 - local build or profiling tool with argv only
        [
            tool("cc"),
            "-shared",
            "-fPIC",
            "-o",
            str(work / "libdxaudio_callgrind.so"),
            str(HERE / "count.c"),
        ],
        check=True,
    )

    names = capture([tool(mono), str(candidate), "list"]).splitlines()
    if not names or names != capture([tool(mono), str(baseline), "list"]).splitlines():
        raise ValueError("The two builds did not list the same DSP workloads.")
    print(
        f"Comparing {len(names)} DSP workloads against {base}, using {capture([tool('valgrind'), '--version'])}.",
        flush=True,
    )
    print(capture([tool(mono), "--version"]).splitlines()[0], flush=True)
    failures = 0
    for index, name in enumerate(names):
        before = count(mono, baseline, index, work, "baseline")
        after = count(mono, candidate, index, work, "candidate")
        exceeded = after * 100 > before * (100 + MAX_INCREASE_PERCENT)
        failures += int(exceeded)
        result = "OVER" if exceeded else "within"
        print(
            f"{name}: {before:,} -> {after:,} Ir ({after / before - 1:+.2%}, {result} +{MAX_INCREASE_PERCENT}%)",
            flush=True,
        )
    return int(failures != 0)


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument(
        "base",
        nargs="?",
        help="Git revision containing the reference runtime; without one, only build the working tree",
    )
    parser.add_argument("--mono", default="mono")
    parser.add_argument("--mono-references", type=Path, default=Path("/usr/lib/mono/4.5"))
    args = parser.parse_args()
    refs = args.mono_references.resolve()
    if args.base is None and not (refs / "mscorlib.dll").is_file():
        parser.exit(message=f"Skipped the DSP instruction build: {refs} has no Mono references.\n")
    with TemporaryDirectory(prefix="dxaudio-instructions-") as directory:
        if args.base is None:
            build(ROOT / RUNTIME, Path(directory) / "candidate.exe", refs, sdk_compiler())
            print("The DSP instruction build compiles.")
        else:
            raise SystemExit(check(args.base, args.mono, refs, Path(directory)))
