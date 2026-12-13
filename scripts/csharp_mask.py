"""Mask C# comments and literal text while retaining expressions and source positions."""

from __future__ import annotations

import re

_BREAKS = r"\r\n\u0085\u2028\u2029"
_LINE_END = re.compile(f"[{_BREAKS}]")
_TOKEN = re.compile(rf"""//|/\*|'(?:\\.|[^'\\{_BREAKS}])*'?|(?:\$@|@\$?|\$+)?["]""")
_EXPRESSION = re.compile(_TOKEN.pattern + r"|[(){}\[\]:]")
_TEXT = re.compile(f"[^{_BREAKS}]")


def mask(source: str) -> str:
    """Leave code, including nested interpolation expressions, at its original offsets."""
    output = list(source)
    length = len(source)

    def blank(start: int, end: int) -> None:
        output[start:end] = _TEXT.sub(" ", source[start:end])

    def string(start: int, quote: int, prefix: str) -> int:
        verbatim = "@" in prefix
        braces = prefix.count("$")
        fence = '"'
        if not verbatim and source.startswith('"""', quote):
            end = quote + 3
            while end < length and source[end] == '"':
                end += 1
            fence = source[quote:end]
        raw = len(fence) > 1
        index = quote + len(fence)
        while index < length:
            if verbatim and source.startswith('""', index):
                index += 2
            elif source.startswith(fence, index):
                index += len(fence)
                if not braces and source.startswith(("u8", "U8"), index):
                    index += 2
                break
            elif not raw and not verbatim and source[index] == "\\":
                index += 2
            elif braces and source[index] == "{":
                # Ordinary strings double a literal brace. Raw strings need as many
                # opening braces as dollars, with any extra literal braces first.
                end = index + 1
                while end < length and source[end] == "{":
                    end += 1
                if (raw and end - index >= braces) or (not raw and (end - index) % 2):
                    blank(start, end - braces)
                    index = code(end, braces)
                    start = index
                else:
                    index = end
            else:
                index += 1
        blank(start, index)
        return index

    def code(index: int, braces: int = 0) -> int:
        tokens = _EXPRESSION if braces else _TOKEN
        depth = 0
        while match := tokens.search(source, index):
            lexeme = match.group()
            start = match.start()
            index = match.end()
            if lexeme == "//":
                line_end = _LINE_END.search(source, index)
                index = length if line_end is None else line_end.start()
            elif lexeme == "/*":
                end = source.find("*/", index)
                index = length if end < 0 else end + 2
            elif lexeme[0] in ('"', "$", "@"):
                index = string(start, index - 1, lexeme[:-1])
                continue
            elif lexeme[0] != "'":
                if lexeme in ("(", "[", "{"):
                    depth += 1
                elif lexeme == "}" and depth == 0:
                    return start + braces
                elif lexeme in (")", "]", "}"):
                    depth -= 1
                elif lexeme == ":" and depth == 0:
                    # The first top-level colon starts format text, even in ::.
                    # Scope operators and conditional expressions go inside parentheses.
                    end = source.find("}" * braces, index)
                    blank(start, length if end < 0 else end)
                    return length if end < 0 else end + braces
                continue
            blank(start, index)
        return length

    code(0)
    return "".join(output)
