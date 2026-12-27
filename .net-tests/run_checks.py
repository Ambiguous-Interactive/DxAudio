#!/usr/bin/env python3
"""Run DxAudio's locked, development-only C# checks."""

from __future__ import annotations

import argparse
import ast
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from functools import partial
from pathlib import Path
from xml.sax.saxutils import quoteattr

ROOT = Path(__file__).resolve().parent
COMPATIBILITY = Path("Compatibility/DxAudio.Core.Compatibility.csproj")
TESTS = Path("DxAudio.Tests.csproj")
CATALOG = Path("Catalog/DxAudio.AnalyzerCatalog.csproj")
INSTRUCTIONS = Path("DspInstructions/check_dsp_instructions.py")
CONTROLS = ROOT / "Catalog" / "Controls"
RUN_CATALOG = ("run", "--project", str(CATALOG), "-c", "Release", "--no-restore", "--")
FINDING = re.compile(r"^([^:\s]+\.cs:\d+):\d+: \[([A-Za-z0-9-]+)\] ")
MARKER = re.compile(r"// flagged: ([A-Za-z0-9-]+(?:, [A-Za-z0-9-]+)*)$")
SHAPED = re.compile(r"^\S+: \[[A-Za-z0-9-]+\] ")
# Unity compiles a control in these folders only where the assembly definition written beside it allows
# (#476). They are written into the scratch copy, so that no tool takes them for package assemblies.
ASSEMBLY_CONTROLS = {
    "Runtime/Integrations/Absent": {"defineConstraints": ["DXAUDIO_CONTROL_ABSENT"]},
    "Runtime/Integrations/Present": {"defineConstraints": ["DXMESSAGING_PRESENT"]},
    "Editor/Only": {"includePlatforms": ["Editor"]},
    "Runtime/Platforms/Except": {"excludePlatforms": ["WebGL"]},
    "Tests/Editor": {"includePlatforms": ["Editor"], "defineConstraints": ["UNITY_INCLUDE_TESTS"]},
}
UNNAMED = re.compile(r"needs '\??'")
PACKAGE_SCRIPT = ROOT.parent / "scripts" / "unity" / "prepare-package.py"
VALIDATION_SCRIPT = ROOT.parent / "scripts" / "unity" / "unity_validation.py"
COPIED = re.compile(r'"\.net-tests/UnityValidation/(\w+\.cs)"')
PLAYER_TESTS = re.compile(r'"(Tests/Editor/[\w/]+\.cs)"')
COUNTS_ALLOCATIONS = re.compile(r"\b(?:AllocationCounter|GetAllocatedBytesForCurrentThread)\b")


def dotnet(
    *args: str,
    check: bool = True,
    capture_output: bool = False,
    env: dict[str, str] | None = None,
) -> subprocess.CompletedProcess[str]:
    executable = shutil.which("dotnet")
    if executable is None:
        raise SystemExit("The .NET SDK is required for DxAudio checks.")
    return subprocess.run(  # noqa: S603 - SDK resolved from PATH and fixed build arguments.
        [str(Path(executable).resolve()), *args],
        cwd=ROOT,
        check=check,
        capture_output=capture_output,
        text=True,
        env=env,
    )


def verify_red_controls(environment: dict[str, str]) -> None:
    controls = (
        (COMPATIBILITY, "CS1030", "#warning DxAudio compiler control"),
        (
            COMPATIBILITY,
            "CS0117",
            "internal class Probe { internal void Verify(object value) { System.ArgumentNullException.ThrowIfNull(value); } }",
        ),
        (
            COMPATIBILITY,
            "RS0030 WUH026 ERP021 EPS06 CA2200",
            """
            internal struct Large
            {
                internal long A, B, C, D;
                internal long Read() => A + B + C + D;
            }

            internal sealed class Probe
            {
                private readonly Large _value = new Large { A = 1, B = 1, C = 1, D = 1 };
                internal long Copy() => _value.Read();
                internal bool Both(bool a, bool b) => a & b;
                internal object Linq() => System.Linq.Enumerable.Empty<int>();

                internal void Rethrow(System.Action run)
                {
                    try { run(); }
                    catch (System.Exception error) { throw error; }
                }
            }
            """,
        ),
        (
            TESTS,
            "NUnit2009",
            """
            internal sealed class NUnitProbe
            {
                [NUnit.Framework.Test]
                public void AssertsTheSameValue()
                {
                    int value = 1;
                    NUnit.Framework.Assert.That(value, NUnit.Framework.Is.EqualTo(value));
                }
            }
            """,
        ),
    )
    with tempfile.TemporaryDirectory(prefix="dxaudio-compiler-controls-") as directory:
        fixture = Path(directory) / "Control.cs"
        project_import = Path(directory) / "Control.targets"
        project_import.write_text(
            f"<Project><ItemGroup><Compile Include={quoteattr(fixture.as_posix())} /></ItemGroup></Project>",
            encoding="utf-8",
        )
        for project, expected, source in controls:
            fixture.write_text(source, encoding="utf-8")
            result = dotnet(
                "build",
                str(project),
                "-c",
                "Release",
                "--no-restore",
                "--no-incremental",
                f"-p:CustomAfterMicrosoftCommonTargets={project_import}",
                capture_output=True,
                check=False,
                env=environment,
            )
            if not result.returncode or any(
                f"error {code}:" not in result.stdout for code in expected.split()
            ):
                raise SystemExit(
                    f"Compiler control failed to produce {expected}.\n{result.stdout}\n{result.stderr}"
                )
        print("Compiler and analyzer negative controls passed.", flush=True)


def git(*arguments: str, cwd: Path, env: dict[str, str] | None = None) -> str:
    """Run git in cwd and return its output, or stop with its error."""
    executable = shutil.which("git")
    if executable is None:
        raise SystemExit("git is required to list the .cs files that the source checks must read.")
    result = subprocess.run(  # noqa: S603 - git resolved from PATH and fixed arguments.
        [str(Path(executable).resolve()), *arguments],
        cwd=cwd,
        env=env,
        check=False,
        capture_output=True,
        encoding="utf-8",
    )
    if result.returncode != 0:
        raise SystemExit(
            f"git {arguments[0]} failed, so the source checks cannot run.\n{result.stderr}"
        )
    return result.stdout


def listed_sources(repository: Path, env: dict[str, str] | None = None) -> list[str]:
    """Return the .cs files outside the control tree that git tracks or would add, and that exist.

    Untracked files count and ignored ones (build output) do not, unless git tracks them. A deleted
    file stays in the index until its deletion is staged, so only files on disk count.
    """
    listing = git(
        "ls-files", "-z", "--cached", "--others", "--exclude-standard", cwd=repository, env=env
    )
    controls = CONTROLS.relative_to(ROOT.parent).as_posix() + "/"
    return sorted(
        {
            path
            for path in listing.split("\0")
            if path.endswith(".cs")
            and not path.startswith(controls)
            and (repository / path).is_file()
        }
    )


def check_listing() -> None:
    """Prove on a scratch repository that listed_sources returns what the source checks must read."""
    control = CONTROLS.relative_to(ROOT.parent).as_posix() + "/Runtime/Control.cs"
    tracked = [
        "Runtime/Tracked.cs",
        "Runtime/Deleted.cs",
        "Runtime/Notes.txt",
        ".net-tests/Tool.cs",
        ".net-tests/Catalog/ControlsNear.cs",
        control,
    ]
    with tempfile.TemporaryDirectory(prefix="dxaudio-listing-") as directory:
        home = Path(directory) / "home"
        repository = Path(directory) / "repository"
        home.mkdir()
        # Git variables from a hook, and system or user settings and ignore files, must not reach the
        # scratch repository. An empty home hides the user's files from every git version.
        isolated = {
            name: value for name, value in os.environ.items() if not name.startswith("GIT_")
        }
        isolated |= {"GIT_CONFIG_NOSYSTEM": "1", "HOME": str(home), "XDG_CONFIG_HOME": str(home)}
        for path in [
            *tracked,
            "Runtime/obj/Forced.cs",
            "Runtime/obj/Ignored.cs",
            "Tests/Untracked.cs",
        ]:
            (repository / path).parent.mkdir(parents=True, exist_ok=True)
            (repository / path).write_text("", encoding="utf-8")
        (repository / ".gitignore").write_text("obj/\n", encoding="utf-8")
        try:
            git("init", "-q", cwd=repository, env=isolated)
            git("add", ".gitignore", *tracked, cwd=repository, env=isolated)
            git("add", "-f", "Runtime/obj/Forced.cs", cwd=repository, env=isolated)
            (repository / "Runtime" / "Deleted.cs").unlink()
            listed = listed_sources(repository, env=isolated)
        except SystemExit as error:
            raise SystemExit(
                f"The listing control failed on its scratch repository.\n{error}"
            ) from error
    expected = [
        ".net-tests/Catalog/ControlsNear.cs",
        ".net-tests/Tool.cs",
        "Runtime/Tracked.cs",
        "Runtime/obj/Forced.cs",
        "Tests/Untracked.cs",
    ]
    if listed != expected:
        raise SystemExit(f"The listing control must list exactly {expected}, not {listed}.")
    print("Listing control passed.", flush=True)


def prepare_analyzers(analyzers: Path) -> None:
    """Stage the pinned WUH analyzer and the NUnit analyzer that Unity loads (#476)."""
    subprocess.run(  # noqa: S603 - fixed Python script and argument vector.
        [sys.executable, "prepare_analyzers.py", "--output-dir", str(analyzers), "--unity-nunit"],
        cwd=ROOT,
        check=True,
    )


def check_copies() -> None:
    """Fail when a licensed lane compiles C# in a way the analyzer pass does not model (#476).

    Unity compiles each script that prepare-package.py copies into the package with the tests, and
    the IL2CPP allocation lane builds ALLOCATION_SUITE into a player, both under the ruleset, so
    UnityAnalyzers.Copies and UnityAnalyzers.PlayerTests must name the same files.
    """
    package = PACKAGE_SCRIPT.read_text(encoding="utf-8")
    copied = {
        path.name
        for path in (ROOT / "UnityValidation").glob("*.cs")
        if re.search(rf'["/]{re.escape(path.name)}"', package)
    }
    analyzers = (ROOT / "Catalog" / "UnityAnalyzers.cs").read_text(encoding="utf-8")
    checked = set(COPIED.findall(analyzers))
    if not copied or copied != checked:
        raise SystemExit(
            f"prepare-package.py copies {sorted(copied)} into the package, but UnityAnalyzers.Copies "
            f"names {sorted(checked)}. Make them equal, so Unity's analyzers check each copy here."
        )
    suite = next(
        ast.literal_eval(node.value)
        for node in ast.parse(VALIDATION_SCRIPT.read_text(encoding="utf-8")).body
        if isinstance(node, ast.Assign)
        and any(
            isinstance(target, ast.Name) and target.id == "ALLOCATION_SUITE"
            for target in node.targets
        )
    )
    player = {f"Tests/Editor/{source}" for source in suite}
    listed = set(PLAYER_TESTS.findall(analyzers))
    if player != listed:
        raise SystemExit(
            f"The IL2CPP allocation lane builds {sorted(player)} into a player, but "
            f"UnityAnalyzers.PlayerTests names {sorted(listed)}. Make them equal."
        )


def check_sources(environment: dict[str, str] | None, analyzers: Path) -> None:
    """Prove the Roslyn source checks on their control tree and the listing on a scratch repository,
    then run the checks on the repository (#240).

    The control tree mirrors the package and gets the real TypeTraits guard. The checks must
    report exactly the control lines that end in "// flagged: <rule>[, <rule>]", for those rules.
    The checks read only the files they are given; the repository run gives them the .cs files that
    git lists outside the control tree. Both runs also run the WUH and NUnit analyzers that Unity
    loads, under the ruleset Unity uses, over the C# that Unity compiles (#476).
    """
    check_copies()
    run_dotnet = partial(dotnet, *RUN_CATALOG, "--source-checks", env=environment)
    unity = (str(analyzers), str(ROOT / "UnityHelpers.ruleset"))
    with tempfile.TemporaryDirectory(prefix="dxaudio-source-checks-") as directory:
        root = Path(directory) / "controls"
        shutil.copytree(CONTROLS, root)
        for folder, definition in ASSEMBLY_CONTROLS.items():
            name = f"Controls.{Path(folder).name}"
            (root / folder / f"{name}.asmdef").write_text(
                json.dumps({"name": name, **definition}), encoding="utf-8"
            )
        shutil.copy2(ROOT.parent / "Runtime" / "Core" / "TypeTraits.cs", root / "Runtime" / "Core")
        shutil.copy2(ROOT.parent / "Runtime" / "Core" / "AudioMath.cs", root / "Runtime" / "Core")
        expected = {
            (f"{path.relative_to(root).as_posix()}:{number}", rule)
            for path in root.rglob("*.cs")
            for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1)
            if (marker := MARKER.search(line))
            for rule in marker.group(1).split(", ")
        }
        listing = Path(directory) / "controls.txt"
        listing.write_text(
            "\n".join(path.relative_to(root).as_posix() for path in root.rglob("*.cs")),
            encoding="utf-8",
        )
        # A file left out of the list must not be read, so its default reports nothing.
        unlisted = root / "Runtime" / "Unlisted" / "Unread.cs"
        unlisted.parent.mkdir()
        unlisted.write_text(
            "internal static class Unread\n{\n    internal static System.TimeSpan Zero() => default;\n}\n",
            encoding="utf-8",
        )
        result = run_dotnet(str(root), str(listing), *unity, check=False, capture_output=True)
        lines = result.stdout.splitlines()
        found = {match.groups() for match in map(FINDING.match, lines) if match}
        # A finding that FINDING cannot read, such as an analyzer's exception, would pass unseen.
        stray = [line for line in lines if SHAPED.match(line) and not FINDING.match(line)]
        # A finding for a type that does not resolve must name it, or the hint cannot be followed.
        unnamed = [line for line in lines if UNNAMED.search(line)]
        if result.returncode != 1 or found != expected or stray or unnamed:
            raise SystemExit(
                f"The source-check control must report exactly {sorted(expected)}, and name each type"
                f" that does not resolve.\n{result.stdout}\n{result.stderr}"
            )
        print("Source-check control passed.", flush=True)
        check_listing()
        listed = listed_sources(ROOT.parent)
        if not listed:
            raise SystemExit(
                "git lists no .cs file outside the control tree, so the source checks would read nothing."
            )
        sources = Path(directory) / "sources.txt"
        sources.write_text("\n".join(listed), encoding="utf-8")
        run_dotnet(str(ROOT.parent), str(sources), *unity)


def check_instruction_build() -> None:
    """Compile the build that CI's instruction check profiles, where Mono's references exist (#497)."""
    subprocess.run(  # noqa: S603 - fixed Python script and argument vector.
        [sys.executable, str(INSTRUCTIONS)], cwd=ROOT, check=True
    )


def allocation_tests() -> str:
    """Selects each test class that counts allocations, from its source, so a new one needs no entry here."""
    sources = [*ROOT.glob("*Tests.cs"), *(ROOT.parent / "Tests/Editor/Core").rglob("*Tests.cs")]
    classes = sorted(
        source.stem
        for source in sources
        if COUNTS_ALLOCATIONS.search(source.read_text(encoding="utf-8"))
    )
    if not classes:
        raise SystemExit("No test counts allocations, so the Debug run would check nothing.")
    return "|".join(f"FullyQualifiedName~.{name}." for name in classes)


def run_checks(*, test_only: bool, inventory: bool, scratch: Path | None = None) -> int:
    environment = dict(os.environ)
    reports = ROOT.parent / ".artifacts" / "analysis"
    analyzers = ROOT.parent / ".artifacts" / "analyzers"
    test_artifacts = reports / "vstest"
    if scratch is not None:
        analyzers = scratch / "analyzers"
        test_artifacts = scratch / "vstest"
        environment.update(
            ArtifactsPath=str(scratch / "build"),
            UseSharedCompilation="false",
            DxAudioAnalyzerDirectory=str(analyzers),
        )
        print(
            "Rebuilding in a fresh artifact directory with shared compilation disabled.", flush=True
        )
    environment["VSTEST_ARTIFACTS_DIRECTORY"] = str(test_artifacts)
    run_dotnet = partial(dotnet, env=environment)
    projects = (TESTS,) if test_only else (COMPATIBILITY, TESTS)
    for project in projects:
        run_dotnet("restore", str(project), "--locked-mode", "-warnaserror")
    if inventory:
        reports.mkdir(parents=True, exist_ok=True)
        failures = 0
        for project in projects:
            result = run_dotnet(
                "build",
                str(project),
                "-c",
                "Release",
                "--no-restore",
                "--no-incremental",
                "-p:AnalysisLevel=10.0-all",
                f"-p:ErrorLog={reports / (project.stem + '.sarif')}",
                check=False,
            )
            failures += bool(result.returncode)
        return int(bool(failures))

    if not test_only:
        check_instruction_build()
        run_dotnet("restore", str(CATALOG), "--locked-mode", "-warnaserror")
        prepare_analyzers(analyzers)
        run_dotnet(
            *RUN_CATALOG,
            str(analyzers / "WallstopStudios.UnityHelpers.Analyzers.dll"),
            "UnityHelpers.ruleset",
        )
        check_sources(environment, analyzers)
        verify_red_controls(environment)
        run_dotnet("build", str(COMPATIBILITY), "-c", "Release", "--no-restore", "-warnaserror")
    test_artifacts.mkdir(parents=True, exist_ok=True)
    # Debug IL too: there the JIT runs a box that it skips in Release IL, as the Unity editor can (#207).
    # Only a test that counts allocations can see it. All tests in Debug took a third of the CI step.
    for configuration, selected in (("Release", ()), ("Debug", ("--filter", allocation_tests()))):
        run_dotnet(
            "test",
            str(TESTS),
            "-c",
            configuration,
            "--no-restore",
            "-warnaserror",
            *selected,
        )
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--test-only", action="store_true", help="run the .NET test project only")
    parser.add_argument(
        "--inventory",
        action="store_true",
        help="run the full SDK analyzer profile and retain SARIF",
    )
    parser.add_argument(
        "--clean",
        action="store_true",
        help="use fresh build artifacts and disable shared compilation",
    )
    parser.add_argument(
        "--source-checks",
        action="store_true",
        help="run only the Roslyn source checks with their control, and the DSP instruction build",
    )
    options = parser.parse_args()
    if options.source_checks:
        if options.test_only or options.inventory or options.clean:
            parser.error("--source-checks runs alone")
        check_instruction_build()
        dotnet("restore", str(CATALOG), "--locked-mode", "-warnaserror")
        analyzers = ROOT.parent / ".artifacts" / "analyzers"
        prepare_analyzers(analyzers)
        check_sources(None, analyzers)
        return 0
    if options.clean:
        if options.test_only or options.inventory:
            parser.error("--clean runs the complete compiler and test gate")
        with tempfile.TemporaryDirectory(prefix="dxaudio-compiler-clean-") as scratch:
            return run_checks(test_only=False, inventory=False, scratch=Path(scratch))
    return run_checks(test_only=options.test_only, inventory=options.inventory)


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except subprocess.CalledProcessError as error:
        raise SystemExit(error.returncode) from None
