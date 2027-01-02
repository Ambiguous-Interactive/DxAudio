#!/usr/bin/env python3
"""The web worklet module check: which sources count, which edits need a new module, and the build's guards."""

from __future__ import annotations

import contextlib
import hashlib
import io
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from typing import TYPE_CHECKING
from unittest.mock import patch

if TYPE_CHECKING:
    from collections.abc import Callable

REPO_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO_ROOT / "scripts"))
sys.dont_write_bytecode = True

import web_worklet  # noqa: E402 - the repository module is imported after its path is added.

PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <Compile Include="*.cs" />
    <Compile Include="../../Runtime/Core/*.cs" Exclude="
      ../../Runtime/Core/*Options.cs;
      ../../Runtime/Core/Bake?*.cs" />
    <Compile Include="../../Runtime/Other.cs" />
  </ItemGroup>
</Project>
"""


class SourceTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory(prefix="dxaudio worklet ")
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.write(str(web_worklet.PROJECT), PROJECT)
        self.write(".net-tests/Worklet/Voice.cs", "class Voice { int a = 1; }\n")
        self.write(".net-tests/Worklet/obj/Generated.cs", "class Generated { }\n")
        self.write("Runtime/Core/Filter.cs", 'class Filter { string s = "a // b"; }\n')
        self.write("Runtime/Core/FilterOptions.cs", "class FilterOptions { }\n")
        self.write("Runtime/Core/BakeA.cs", "class BakeA { }\n")
        self.write("Runtime/Core/Bake.cs", "class Bake { }\n")
        self.write("Runtime/Other.cs", "class Other { }\n")
        self.write("Runtime/Unused.cs", "class Unused { }\n")
        module = self.root / web_worklet.MODULE
        module.parent.mkdir(parents=True)
        web_worklet.write_module(self.root, b"module")

    def write(self, path: str, text: str) -> None:
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")

    def problem(self) -> str:
        try:
            web_worklet.check(self.root)
        except web_worklet.WorkletFailure as error:
            return str(error)
        return ""

    def test_the_sources_are_what_the_project_compiles(self) -> None:
        names = [path.name for path in web_worklet.find_sources(self.root)]
        assert names == ["DxAudio.Worklet.csproj", "Voice.cs", "Bake.cs", "Filter.cs", "Other.cs"]

    def test_the_order_of_the_sources_does_not_depend_on_the_system(self) -> None:
        names = [path.as_posix() for path in web_worklet.find_sources(web_worklet.REPO_ROOT)]
        assert names == sorted(names)
        assert [name.lower() for name in names] != sorted(name.lower() for name in names)

    def test_a_pattern_without_a_file_is_an_error(self) -> None:
        (self.root / "Runtime/Other.cs").unlink()
        assert "names no file with '../../Runtime/Other.cs'" in self.problem()

    def test_edits_of_code_need_a_new_module(self) -> None:
        cases = {
            "Runtime/Core/Filter.cs": 'class Filter { string s = "a // c"; }\n',
            ".net-tests/Worklet/Voice.cs": "class Voice { int a = 2; }\n",
            "Runtime/Core/New.cs": "class New { }\n",
            str(web_worklet.PROJECT): PROJECT.replace("<ItemGroup>", "<ItemGroup Label='a'>"),
        }
        for path, text in cases.items():
            with self.subTest(path=path):
                target = self.root / path
                before = target.read_text(encoding="utf-8") if target.is_file() else None
                self.write(path, text)
                assert "changed after its build" in self.problem()
                if before is None:
                    target.unlink()
                else:
                    self.write(path, before)
                assert self.problem() == ""

    def test_comments_indentation_and_other_files_do_not(self) -> None:
        self.write(
            "Runtime/Core/Filter.cs",
            '// New.\n  class Filter { string s = "a // b"; } // "c"\r\n\n/* d */\n',
        )
        self.write("Runtime/Core/FilterOptions.cs", "class FilterOptions { int b; }\n")
        self.write("Runtime/Unused.cs", "class Unused { int b; }\n")
        self.write(".net-tests/Worklet/obj/Generated.cs", "class Generated { int b; }\n")
        assert self.problem() == ""

    def test_another_module_fails(self) -> None:
        (self.root / web_worklet.MODULE).write_bytes(b"modulE")
        assert "is not the module that" in self.problem()

    def test_a_build_with_the_same_code_keeps_the_module(self) -> None:
        first = bytes(100)
        assert web_worklet.write_module(self.root, first)
        assert not web_worklet.write_module(self.root, bytes(40) + b"\1" * 16 + bytes(44))
        assert (self.root / web_worklet.MODULE).read_bytes() == first
        assert web_worklet.write_module(self.root, bytes(40) + b"\1" * 17 + bytes(43))
        assert self.problem() == ""


class CommentTests(unittest.TestCase):
    def test_only_comments_and_indentation_go(self) -> None:
        cases = {
            "a; // b\nc;": "a;\nc;",
            "a /* b\n c */ d": "a  d",
            "new/**/Voice();": "new Voice();",
            "a +/* b */+c;": "a + +c;",
            "f(/* b */1)": "f(1)",
            "/// <summary>x</summary>\n  int a;\r\n\n": "int a;",
            'x = "// y";': 'x = "// y";',
            'x = "/* y */"; // z': 'x = "/* y */";',
            'x = @"c:\\"; // y': 'x = @"c:\\";',
            'x = $"{a}// {b}"; // c': 'x = $"{a}// {b}";',
            'x = $"{a}//b"; // c': 'x = $"{a}//b";',
            'x = $"{a}/* {b} */"; c': 'x = $"{a}/* {b} */"; c',
            "x = '/'; // y": "x = '/';",
            "a / b; c /d": "a / b; c /d",
            "// only": "",
            "a /* open": "a",
        }
        for source, expected in cases.items():
            with self.subTest(source=source):
                assert web_worklet.strip_comments(source) == expected

    def test_each_change_of_a_literal_shows(self) -> None:
        pairs = [
            ('x = "a  b";', 'x = "a b";'),
            ('x = $"{a}  {b}";', 'x = $"{a} {b}";'),
            ('x = $"a  {b}";', 'x = $"a {b}";'),
            ('x = @"a\n  b";', 'x = @"a\n b";'),
            ('x = @"a\n\nb";', 'x = @"a\nb";'),
            ('x = $"{a}//b";', 'x = $"{a}//c";'),
            ("x = ' ';", "x = '\t';"),
        ]
        for first, second in pairs:
            with self.subTest(source=first):
                assert web_worklet.strip_comments(first) != web_worklet.strip_comments(second)


class ModuleTests(unittest.TestCase):
    def test_only_one_run_of_sixteen_bytes_may_differ(self) -> None:
        base = bytes(64)
        assert web_worklet.differs_only_by_id(base, base)
        assert web_worklet.differs_only_by_id(base, bytes(10) + b"\1" * 16 + bytes(38))
        assert not web_worklet.differs_only_by_id(base, bytes(10) + b"\1" * 17 + bytes(37))
        assert not web_worklet.differs_only_by_id(base, b"\1" + bytes(62) + b"\1")
        assert not web_worklet.differs_only_by_id(base, bytes(65))

    def test_the_module_in_the_package_matches(self) -> None:
        web_worklet.check(REPO_ROOT)
        assert len(web_worklet.find_sources(REPO_ROOT)) > 100


class DownloadTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory(prefix="dxaudio wasi ")
        self.addCleanup(directory.cleanup)
        self.cache = Path(directory.name)
        environment = patch.dict(
            os.environ, {"XDG_CACHE_HOME": str(self.cache), "WASI_SDK_PATH": ""}
        )
        environment.start()
        self.addCleanup(environment.stop)

    def failure(self, body: Callable[[], object]) -> str:
        try:
            body()
        except web_worklet.WorkletFailure as error:
            return str(error)
        raise AssertionError("expected WorkletFailure")

    def test_a_folder_of_the_user_wins(self) -> None:
        with patch.dict(os.environ, {"WASI_SDK_PATH": "/sdk"}):
            assert web_worklet.find_wasi_sdk() == Path("/sdk")

    def test_an_unknown_computer_is_told_where_the_module_is(self) -> None:
        with patch("platform.machine", return_value="riscv64"):
            assert "'Web worklet'" in self.failure(web_worklet.find_wasi_sdk)

    def test_an_archive_with_another_hash_is_refused_and_removed(self) -> None:
        with (
            patch("platform.machine", return_value="x86_64"),
            patch.object(sys, "platform", "linux"),
            patch("tarfile.data_filter", create=True),
            patch("urllib.request.urlopen", return_value=io.BytesIO(b"other")),
            contextlib.redirect_stdout(io.StringIO()),
        ):
            message = self.failure(web_worklet.find_wasi_sdk)
        assert hashlib.sha256(b"other").hexdigest() in message
        assert list((self.cache / "dxaudio").iterdir()) == []


class CommandTests(unittest.TestCase):
    def run_main(self, *arguments: str) -> tuple[int, str]:
        output = io.StringIO()
        with contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
            return web_worklet.main(list(arguments)), output.getvalue()

    def test_the_default_checks_without_a_build(self) -> None:
        with patch.object(web_worklet, "build", side_effect=AssertionError("a build")):
            assert self.run_main() == (0, "")
            code, text = self.run_main("--verbose")
        assert code == 0
        assert "matches its sources" in text

    def test_verify_compares_and_changes_nothing(self) -> None:
        module = (REPO_ROOT / web_worklet.MODULE).read_bytes()
        stamp = (REPO_ROOT / web_worklet.STAMP).read_bytes()
        with patch.object(web_worklet, "build", return_value=module):
            assert self.run_main("--verify")[0] == 0
        with patch.object(web_worklet, "build", return_value=module + b"\0"):
            code, text = self.run_main("--verify")
        assert code == 1
        assert "is not what its sources build here" in text
        assert (REPO_ROOT / web_worklet.MODULE).read_bytes() == module
        assert (REPO_ROOT / web_worklet.STAMP).read_bytes() == stamp

    def test_the_stamp_has_two_hashes(self) -> None:
        stamp = json.loads((REPO_ROOT / web_worklet.STAMP).read_text(encoding="utf-8"))
        assert sorted(stamp) == ["module", "sources"]
        assert all(len(value) == 64 for value in stamp.values())


if __name__ == "__main__":
    unittest.main()
