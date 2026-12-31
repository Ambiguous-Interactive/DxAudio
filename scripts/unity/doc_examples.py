"""Compile the manual as consumer code in Unity's disposable validation projects."""

from __future__ import annotations

import json
import subprocess
import sys
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from pathlib import Path

PACKAGE = "WallstopStudios.DxAudio"


def definitions(*, with_integration: bool) -> dict[str, dict[str, object]]:
    references = [PACKAGE, f"{PACKAGE}.Components"]
    if with_integration:
        references.extend([f"{PACKAGE}.Integration.DxMessaging", "WallstopStudios.DxMessaging"])
    return {
        "DocSnippets.asmdef": {
            "name": f"{PACKAGE}.Documentation.Validation",
            "references": references,
        },
        "Editor/DocSnippets.Editor.asmdef": {
            "name": f"{PACKAGE}.Documentation.Editor.Validation",
            "references": [PACKAGE, f"{PACKAGE}.Editor"],
            "includePlatforms": ["Editor"],
        },
    }


def stage(root: Path, destination: Path, *, with_integration: bool) -> None:
    if destination.resolve().is_relative_to(root.resolve()):
        raise ValueError("The documentation fixtures must be staged outside the checkout.")
    command = [
        sys.executable,
        str(root / ".github/scripts/compile_docs_snippets.py"),
        "--root",
        str(root),
        "--target",
        "unity",
        "--output",
        str(destination),
    ]
    if with_integration:
        command.append("--with-integration")
    subprocess.run(command, check=True)  # noqa: S603 - fixed interpreter and repository script.
    for path, definition in definitions(with_integration=with_integration).items():
        target = destination / path
        # Historical screenshot baselines use their own generator, which may predate Editor examples.
        if target.parent.is_dir():
            target.write_text(json.dumps(definition), encoding="utf-8")
