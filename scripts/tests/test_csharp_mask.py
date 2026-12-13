#!/usr/bin/env python3
"""The C# source lints share a position-preserving scanner."""

from __future__ import annotations

import sys
import unittest
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from csharp_mask import mask  # noqa: E402 - scripts is on the path only here.


class CSharpMaskTests(unittest.TestCase):
    def test_holes_keep_code_and_blank_nested_literal_text(self) -> None:
        cases = (
            '$"{{Hide}} {Keep("Hide")} Hide {Keep(2)}"',
            '$@"Hide ""Hide"" {Keep(@"Hide")} {Keep(2)}"',
            '@$"Hide {{{Keep("Hide")}}} {Keep(2)}"',
            '$"Hide {Keep($"Hide {Keep(2)}")} Hide"',
            '$"Hide {Keep(new[] { "Hide", "Hide" })} {Keep(2)}"',
            """$"Hide {Keep('}')} {Keep(2) /* Hide } */}" """,
            '$@"Hide {Keep(1) // Hide }\n} {Keep(2)}"',
            '$"{(global::Keep((true ? "Hide" : "Hide"))):Hide} {Keep(2)}"',
            '$"{Keep(1)::Hide} {Keep(2)}"',
            '$"{Keep(global::Type.Member)} {Keep(2)}"',
            '$$"""Hide {Hide} {{Keep("Hide")}} {{{Keep(2)}}}"""',
            '$"""Hide {Keep("Hide")} {Keep(2)}"""',
        )
        for source in cases:
            with self.subTest(source=source):
                result = mask(source)
                assert len(source) == len(result), result
                assert "Hide" not in result, result
                assert result.count("Keep") == 2, result
                assert result.index("Keep") == source.index("Keep"), result
                assert result.index("Keep(2)") == source.index("Keep(2)"), result

    def test_literals_and_comments_preserve_following_code_and_crlf(self) -> None:
        for value in (
            '"Hide"u8',
            '@"Hide"U8',
            '"""Hide"""u8',
            r'"Hide \" Hide"',
            r"'\''",
            "'\"'",
            '@"Hide ""Hide""\r\nHide"',
            '""""Hide """ Hide""""',
            "/* Hide\r\nHide */",
            "// Hide",
        ):
            with self.subTest(value=value):
                source = f"Keep {value}\r\nNext"
                expected = "".join(c if c in "\r\n" else " " for c in value)
                assert mask(source) == f"Keep {expected}\r\nNext"

    def test_all_csharp_line_breaks_end_a_comment(self) -> None:
        for line_break in ("\r", "\n", "\r\n", "\u0085", "\u2028", "\u2029"):
            with self.subTest(line_break=line_break):
                assert mask(f"// Hide{line_break}Keep") == f"       {line_break}Keep"

    def test_unfinished_edits_preserve_source_length(self) -> None:
        for source in ('"Hide', '"Hide\\', "/* Hide", '$"Hide {Keep()', "'"):
            with self.subTest(source=source):
                assert len(source) == len(mask(source))


if __name__ == "__main__":
    unittest.main()
