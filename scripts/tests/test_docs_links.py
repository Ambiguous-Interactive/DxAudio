#!/usr/bin/env python3
"""Documentation-link and sample-reference lint contract tests.

The lint rejects broken relative links, including links that break after
installation or sample import. It also rejects unknown heading fragments
and scene GUIDs without a committed ``.meta`` file.
External URLs, site-absolute paths, links inside fenced code, and
Unity's built-in resource GUIDs must pass silently. Every case drives the
real lint as a subprocess against its own throwaway tree.
"""

from __future__ import annotations

import subprocess
import sys
from pathlib import Path
from typing import Sequence, Tuple

sys.dont_write_bytecode = True

from _test_helpers import (
    assert_exit_code,
    assert_true,
    find_python,
    new_temp_root,
    remove_temp_root,
    run_cases,
    run_tool_output,
    write_fixture_file,
)

TESTS_DIR = Path(__file__).resolve().parent
LINT = TESTS_DIR.parent / "lint_docs_links.py"

GUID = "a" * 32


class LintSandbox:
    """A throwaway repository tree the lint scans through --repo-root."""

    def __init__(self) -> None:
        self.root = new_temp_root(prefix="docs-links-test-")
        self.last_exit = -1
        self.output = ""

    def write(self, relative: str, content: str) -> None:
        write_fixture_file(self.root, relative, content)

    def write_manual(self, relative: str, content: str) -> None:
        self.write(f"Documentation~/{relative}", "---\ndoc_type: reference\n---\n" + content)

    def commit_all(self) -> None:
        """Make the tree a git repository whose current content is committed."""
        for arguments in (
            ("init", "-q"),
            ("config", "user.email", "agent@example.com"),
            ("config", "user.name", "Agent"),
            ("add", "-A"),
            ("commit", "-q", "-m", "base"),
        ):
            completed = subprocess.run(
                ["git", "-C", str(self.root), *arguments],
                capture_output=True,
                text=True,
                check=False,
            )
            assert_exit_code(0, f"git {' '.join(arguments)} failed: {completed.stderr}", completed.returncode)

    def run(self) -> None:
        self.output, self.last_exit = run_tool_output(
            [find_python(), str(LINT), "--repo-root", str(self.root)]
        )

    def destroy(self) -> None:
        remove_temp_root(self.root)


def seed_manual(sandbox: LintSandbox) -> None:
    """A manual with a page, a heading, a cross-file anchor and a README."""
    sandbox.write("README.md", "# Package\n\n## Clip lifetime\n")
    sandbox.write_manual(
        "index.md",
        "# Manual\n\n## Install\n\nSee [clip lifetime](../README.md#clip-lifetime) and [Cues](cues.md).\n",
    )
    sandbox.write_manual("cues.md", "# Cues\n\nBack to [the manual](index.md).\n")


def case_valid_manual_passes() -> None:
    sandbox = LintSandbox()
    try:
        seed_manual(sandbox)
        sandbox.run()
        assert_exit_code(0, f"a resolving manual must pass: {sandbox.output}", sandbox.last_exit)
        assert_true("[docs-links] ok" in sandbox.output, "the pass line reports the scan result")
    finally:
        sandbox.destroy()


def case_manual_pages_require_one_valid_doc_type() -> None:
    sandbox = LintSandbox()
    try:
        page = "Documentation~/concepts/voices.md"
        for metadata in (
            "",
            "---\ntitle: Voices\n---\n",
            "---\ndoc_type: guide\n---\n",
            "---\ndoc_type: explanation\n",
            "---\ndoc_type: tutorial\ndoc_type: explanation\n---\n",
        ):
            sandbox.write(page, metadata + "# Voices\n")
            sandbox.run()
            assert_exit_code(1, f"invalid front matter {metadata!r} must fail", sandbox.last_exit)
            assert_true(f"{page}: " in sandbox.output and "doc_type" in sandbox.output, "the error names the page and field")

        for doc_type in ("tutorial", "how-to", "reference", "explanation"):
            sandbox.write(page, f"---\ntitle: Voices\ndoc_type: {doc_type}\n---\n# Voices\n")
            sandbox.run()
            assert_exit_code(0, f"{doc_type} must pass: {sandbox.output}", sandbox.last_exit)
    finally:
        sandbox.destroy()


def case_missing_page_fails() -> None:
    sandbox = LintSandbox()
    try:
        seed_manual(sandbox)
        sandbox.write_manual("index.md", "# Manual\n\nSee [Gone](gone.md).\n")
        sandbox.run()
        assert_exit_code(1, "a link to an uncommitted page must fail", sandbox.last_exit)
        assert_true("Documentation~/index.md" in sandbox.output, "the failure names the linking page")
        assert_true("gone.md" in sandbox.output, "the failure names the missing target")
    finally:
        sandbox.destroy()


def case_missing_anchor_fails() -> None:
    sandbox = LintSandbox()
    try:
        seed_manual(sandbox)
        sandbox.write("README.md", "# Package\n\n## Something else\n")
        sandbox.run()
        assert_exit_code(1, "a fragment that names no heading must fail", sandbox.last_exit)
        assert_true("clip-lifetime" in sandbox.output, "the failure names the missing anchor")
    finally:
        sandbox.destroy()


def case_duplicate_heading_anchors_are_numbered() -> None:
    sandbox = LintSandbox()
    try:
        sandbox.write_manual(
            "index.md",
            "# Manual\n\n## Notes\n\n## Notes\n\nSee [second](../README.md#notes-1).\n",
        )
        sandbox.write("README.md", "# Package\n\n## Notes\n\n## Notes\n")
        sandbox.run()
        assert_exit_code(0, "GitHub numbers a repeated heading, so #notes-1 must resolve", sandbox.last_exit)
    finally:
        sandbox.destroy()


def check_heading_links(headings: Sequence[Tuple[str, str, str]]) -> None:
    sandbox = LintSandbox()
    try:
        sandbox.write("README.md", "".join(f"## {title}\n\n" for title, _, _ in headings))
        for valid in (True, False):
            links = (good if valid else bad for _, good, bad in headings)
            sandbox.write_manual("api.md", "".join(f"[API](../README.md#{link})\n" for link in links))
            sandbox.run()
            assert_exit_code(0 if valid else 1, sandbox.output, sandbox.last_exit)
            if not valid:
                for _, _, bad in headings:
                    assert_true(f"'../README.md#{bad}'" in sandbox.output, "name each broken fragment")
    finally:
        sandbox.destroy()


def case_literal_underscores_survive_emphasis_and_code() -> None:
    headings = (
        ("Play SFX_cue", "play-sfx_cue"),
        ("Use _italics_ for `clip_gain`", "use-italics-for-clip_gain"),
        ("Use __gain__ in `_private_field`", "use-gain-in-_private_field"),
        (r"Escaped \_cue\_", "escaped-_cue_"),
        (r"Paired \\_cue_id\\_", "paired-cue_id"),
        (r"Odd \\\_cue_id\\\_", "odd-_cue_id_"),
        (r"Escaped \`_cue_id_\`", "escaped-cue_id"),
        ("Use `` `my_key` ``", "use-my_key"),
        ("A **Mix**_cue and _play_key_", "a-mix_cue-and-play_key"),
        ("_voice_id and _music_", "_voice_id-and-music"),
        ("_voice_id and `_cue_`", "_voice_id-and-_cue_"),
        ("__level and gain_", "_level-and-gain"),
    )
    check_heading_links([(title, fragment, fragment.replace("_", "")) for title, fragment in headings])


def case_emphasis_respects_delimiter_runs() -> None:
    check_heading_links(
        [
            ("__Mix:_(gain)___", "mixgain", "mixgain__"),
            ("__Cue:_(gain)__", "cue_gain", "cuegain_"),
            ("___Track:___(gain)", "trackgain", "___trackgain___"),
            ("__Pan:_(gain)____", "__pangain___", "pangain_"),
            ("**_clip** id_", "_clip-id_", "clip-id"),
            ("_Left:_►_", "_left", "left_"),
            ("_gain_", "gain", "_gain_"),
        ]
    )


def case_heading_numbers_cannot_collide_with_generated_fragments() -> None:
    sandbox = LintSandbox()
    try:
        sandbox.write("README.md", "## Notes\n## Notes-1\n## Notes\n\n## Beats\n## Beats\n## Beats-1\n")
        sandbox.write_manual("index.md", "[Notes](../README.md#notes-2) and [Beats](../README.md#beats-1-1)\n")
        sandbox.run()
        assert_exit_code(0, sandbox.output, sandbox.last_exit)
    finally:
        sandbox.destroy()


def case_readme_links_survive_install_and_sample_copy() -> None:
    sandbox = LintSandbox()
    try:
        sandbox.write_manual("play.md", "# Play\n")
        sandbox.write("LICENSE.md", "License\n")
        sandbox.write("Samples~/Demo/play.cs", "// Example\n")
        sandbox.write("Samples~/Other/README.md", "# Other\n")
        sandbox.write(
            "README.md",
            "[![Play](missing-badge.png)](Documentation~/play.md)\n"
            "[Demo](Samples~/Demo/README.md)\n",
        )
        sandbox.write(
            "Samples~/Demo/README.md",
            "[Guide](../../Documentation~/play.md) and [Other](../Other/README.md)\n",
        )
        sandbox.run()
        assert_exit_code(1, "the checkout has files missing from an install", sandbox.last_exit)
        for target in (
            "missing-badge.png",
            "Documentation~/play.md",
            "Samples~/Demo/README.md",
            "../../Documentation~/play.md",
            "../Other/README.md",
        ):
            assert_true(f"'{target}'" in sandbox.output, f"report the missing installed link {target}")

        sandbox.write("README.md", "[License](LICENSE.md)\n[![Play](https://example.org/play.png)](https://example.org/play/)\n")
        sandbox.write("Samples~/Demo/README.md", "[Script](play.cs)\n[Guide](https://example.org/play/)\n")
        sandbox.run()
        assert_exit_code(0, sandbox.output, sandbox.last_exit)
    finally:
        sandbox.destroy()


def case_external_and_code_links_are_skipped() -> None:
    sandbox = LintSandbox()
    try:
        sandbox.write_manual(
            "index.md",
            "# Manual\n\n"
            "[Unity](https://unity.com), [mail](mailto:dev@example.com), [site](/manual/start.md).\n\n"
            "```markdown\n[example](not-a-real-file.md)\n```\n",
        )
        sandbox.run()
        assert_exit_code(0, "external, absolute, and example links need no file", sandbox.last_exit)
    finally:
        sandbox.destroy()


def case_sample_scene_reference_must_resolve() -> None:
    sandbox = LintSandbox()
    try:
        sandbox.write("Samples~/Demo/README.md", "# Demo\n")
        sandbox.write("Samples~/Demo/Demo.unity", f"--- !u!114\n  m_Script: {{guid: {GUID}, type: 3}}\n")
        sandbox.run()
        assert_exit_code(1, "a scene GUID with no companion must fail", sandbox.last_exit)
        assert_true(GUID in sandbox.output, "the failure names the unknown GUID")

        sandbox.write("Runtime/Players.cs.meta", f"fileFormatVersion: 2\nguid: {GUID}\nMonoImporter:\n")
        sandbox.run()
        assert_exit_code(0, "a scene GUID a committed meta owns must pass", sandbox.last_exit)
    finally:
        sandbox.destroy()


def case_untracked_targets_are_not_committed() -> None:
    sandbox = LintSandbox()
    try:
        seed_manual(sandbox)
        sandbox.commit_all()

        # A link to a scratch file resolves on this machine but not on a
        # fresh checkout, so it must fail even though the file exists.
        sandbox.write_manual("scratch.md", "# Scratch\n")
        sandbox.write_manual("index.md", "# Manual\n\nSee [scratch](scratch.md).\n")
        sandbox.run()
        assert_exit_code(1, "a link to an untracked file must fail", sandbox.last_exit)
        assert_true("scratch.md" in sandbox.output, "the failure names the untracked target")

        # The same rule guards GUIDs: a .meta the commit does not carry will
        # not exist for the reader who imports the sample.
        sandbox.write("Samples~/Demo/Demo.unity", f"--- !u!114\n  m_Script: {{guid: {GUID}, type: 3}}\n")
        sandbox.write("Runtime/Players.cs.meta", f"fileFormatVersion: 2\nguid: {GUID}\n")
        sandbox.write("README.md", "# Package\n")
        sandbox.run()
        assert_exit_code(1, "a GUID owned by an untracked .meta must fail", sandbox.last_exit)
        assert_true(GUID in sandbox.output, "the failure names the uncommitted GUID")
    finally:
        sandbox.destroy()


def case_built_in_scene_guids_are_allowed() -> None:
    sandbox = LintSandbox()
    try:
        sandbox.write(
            "Samples~/Demo/Demo.unity",
            f"--- !u!114\n  m_Script: {{guid: {'0' * 16}{'f' * 16}, type: 3}}\n",
        )
        sandbox.run()
        assert_exit_code(0, "Unity's built-in resource GUIDs live in no repository meta", sandbox.last_exit)
    finally:
        sandbox.destroy()


CASES = (
    case_valid_manual_passes,
    case_manual_pages_require_one_valid_doc_type,
    case_missing_page_fails,
    case_missing_anchor_fails,
    case_duplicate_heading_anchors_are_numbered,
    case_literal_underscores_survive_emphasis_and_code,
    case_emphasis_respects_delimiter_runs,
    case_heading_numbers_cannot_collide_with_generated_fragments,
    case_readme_links_survive_install_and_sample_copy,
    case_external_and_code_links_are_skipped,
    case_sample_scene_reference_must_resolve,
    case_untracked_targets_are_not_committed,
    case_built_in_scene_guids_are_allowed,
)


def main() -> int:
    assert_true(LINT.is_file(), f"lint not found at {LINT}")
    print("== documentation-link lint contract tests ==")
    failures = run_cases([(case.__name__, case) for case in CASES])
    print(f"== documentation-link lint: {failures} failure(s) ==")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
