#!/usr/bin/env python3
"""The DSP instruction build takes the Core files that it uses, with no list to keep (#497)."""

from __future__ import annotations

import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

REPO_ROOT = Path(__file__).resolve().parents[2]
REFERENCES = Path("/usr/lib/mono/4.5")

sys.dont_write_bytecode = True
sys.path.insert(0, str(REPO_ROOT / ".net-tests" / "DspInstructions"))
import check_dsp_instructions as instructions  # noqa: E402 - its folder is on the path only here.

CORE = {
    "Direct": "public sealed class Direct\n    {\n        private Chained _next;\n    }",
    "Chained": "internal readonly struct Chained { }",
    "Callback": "internal interface Callback { }",
    "Tap": "public delegate (int left, int right) Tap<T>(T value);",
    "Extensions": "internal static class Extensions\n    {\n"
    "        internal static T Doubled<T>(this T value) => value;\n    }",
    "Pairs": "internal static class Pairs\n    {\n"
    "        internal static (int left, int right) Split(\n            this int value) => (value, value);\n    }",
    # Each of these is only like a use: a word in a comment or a text, a nested type and a call with "this".
    "Commented": "public enum Commented { }",
    "Quoted": "public enum Quoted { }",
    "Nested": "internal sealed class Nested\n    {\n        private struct Node { }\n    }",
    "Caller": "internal sealed class Caller\n    {\n        private int A() => Process(this);\n    }",
}
EFFECT = """namespace Sample
{
    /// <summary>Commented is no use.</summary>
    internal sealed class Effect
    {
        private struct Node { }

        private readonly Direct _direct = new();
        private readonly string _text = "Quoted";

        private readonly Tap<int> _tap = value => value.Split();

        internal int Process(Callback callback) => 2.Doubled(); // Commented
    }
}
"""


def build_errors() -> str:
    """Compile the working tree's Core, and return the errors of a failed build."""
    with tempfile.TemporaryDirectory() as directory:
        try:
            instructions.build(
                REPO_ROOT / instructions.RUNTIME,
                Path(directory) / "candidate.exe",
                REFERENCES,
                instructions.sdk_compiler(),
            )
        except SystemExit as error:
            return str(error)
    return ""


class DspInstructionTests(unittest.TestCase):
    def test_the_build_takes_each_core_file_that_it_uses_and_no_other(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            runtime = Path(directory)
            for name, source in CORE.items():
                (runtime / f"{name}.cs").write_text(
                    f"namespace Sample\n{{\n    {source}\n}}\n", encoding="utf-8"
                )
            effect = runtime / "Dsp" / "Effect.cs"
            effect.parent.mkdir()
            effect.write_text(EFFECT, encoding="utf-8")
            used = {path.stem for path in instructions.helpers_used(runtime, [effect])}
        assert used == {"Direct", "Chained", "Callback", "Tap", "Extensions", "Pairs"}, used

    @unittest.skipUnless((REFERENCES / "mscorlib.dll").is_file(), "needs Mono's references")
    def test_a_core_file_missing_from_the_build_fails_it_by_name(self) -> None:
        find = instructions.helpers_used

        def without_the_hash(runtime: Path, roots: list[Path]) -> list[Path]:
            return [path for path in find(runtime, roots) if path.name != "DxAudioHashCode.cs"]

        assert not build_errors(), build_errors()
        with mock.patch.object(instructions, "helpers_used", without_the_hash):
            errors = build_errors()
        assert "CS0246: The type or namespace name 'DxAudioHashCode'" in errors, errors


if __name__ == "__main__":
    unittest.main()
