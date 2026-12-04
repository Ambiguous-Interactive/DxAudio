"""Regression tests for version decisions and release artifacts."""

# Keep these tests runnable with the standard library on release runners.
# ruff: noqa: PT027

import io
import json
import tarfile
import tempfile
import unittest
from datetime import date
from pathlib import Path
from unittest.mock import patch

import auto_release
from auto_release import (
    WORKFLOWS,
    WorkflowRun,
    candidate_head,
    candidates,
    classify,
    dispatch,
    prepare,
    promote,
    release_edits,
    required_statuses,
    rotate,
)
from package_check import ROOT
from release_assets import (
    build_unitypackage,
    github_release,
    npm_integrity,
    publish_npm,
    read_member,
)


class ReleaseDecisionTests(unittest.TestCase):
    def test_release_policy(self) -> None:
        for current, notes, expected in (
            ("0.3.0", "", None),
            ("0.3.0", "### Fixed\n\n- Fix a bug.\n", "0.3.1"),
            ("0.3.0", "### Fixed\n\n- Fix a bug.\n\n### Added\n\n- Add a feature.\n", "0.4.0"),
            ("0.3.0", "### Changed\n\n- **Breaking:** Rename an API.\n", "0.4.0"),
            ("1.7.2", "### Removed\n\n- Remove an API.\n", "2.0.0"),
            ("1.7.2", "### Deprecated\n\n- Deprecate an API.\n", "1.8.0"),
        ):
            with self.subTest(current=current, notes=notes):
                assert expected == classify(current, notes)[0]

    def test_unknown_sections_and_prerelease_baselines_fail(self) -> None:
        for current, notes in (
            ("1.0.0", "### Misc\n- Change something."),
            ("1.0.0-rc.1", "### Fixed\n- Fix a bug."),
        ):
            with self.subTest(current=current, notes=notes), self.assertRaises(ValueError):
                classify(current, notes)

    def test_rotate_keeps_notes_and_history(self) -> None:
        source = "# Changelog\n\n## [Unreleased]\n\n### Added\n\n- Add a feature.\n\n## [0.3.0] - 2026-11-15\n"
        result = rotate(source, "0.4.0", date(2026, 11, 22))
        assert "## [Unreleased]\n\n## [0.4.0] - 2026-11-22\n\n### Added" in result
        assert result.endswith("## [0.3.0] - 2026-11-15\n")

    def test_release_edits_bump_every_public_pin(self) -> None:
        pins = {
            "README.md": 2,
            "Documentation~/install.md": 2,
            "docs/images/brand/dxaudio-banner.svg": 1,
            "docs/images/brand/dxaudio-banner-light.svg": 1,
        }
        paths = ("package.json", ".llm/context.md", *pins)
        base = {path: (ROOT / path).read_text(encoding="utf-8") for path in paths}
        version = json.loads(base["package.json"])["version"]
        candidate = "99.1.2"

        def show(command: str, ref: str) -> str:
            assert command == "show"
            return base[ref.removeprefix("base:")].strip()

        with patch("auto_release.git", side_effect=show):
            edits = release_edits("base", version, candidate, "new notes\n")

        for path, count in pins.items():
            with self.subTest(path=path):
                assert edits[path].count(candidate) == count
                assert edits[path].replace(candidate, version) == base[path]


class PromotionTests(unittest.TestCase):
    repository = "Ambiguous-Interactive/DxAudio"
    sha = "a" * 40
    base = "b" * 40
    branch = f"release-verify/v0.4.0-{base}"

    def run_data(self, conclusion: str | None) -> WorkflowRun:
        return {
            "id": 17,
            "status": "completed",
            "conclusion": conclusion,
            "event": "workflow_dispatch",
            "head_sha": self.sha,
            "head_branch": self.branch,
            "head_repository": {"full_name": self.repository},
            "html_url": "https://example.com/run",
        }

    def api_response(self, path: str, **_kwargs: object) -> object:
        if path.startswith("actions/runs/"):
            return [
                {
                    "jobs": [
                        {
                            "name": context,
                            "head_sha": self.sha,
                            "conclusion": "success",
                            "html_url": "https://example.com/gate",
                        }
                        for context in ("Build and package safety", "Unity CI Success")
                    ]
                }
            ]
        if path.startswith("pulls?"):
            return []
        if path == "pulls":
            return {"html_url": "https://example.com/pull"}
        return {"workflow_runs": []}

    def test_dispatch_accepts_a_response_without_a_run_url(self) -> None:
        with (
            patch("auto_release.api", return_value=None) as api,
            patch("auto_release.summary") as summary,
        ):
            dispatch("ci.yml", self.branch)
        api.assert_called_once_with(
            "actions/workflows/ci.yml/dispatches", method="POST", body={"ref": self.branch}
        )
        summary.assert_called_once_with(f"Dispatched ci.yml on {self.branch}.")

    def test_reconciliation_uses_only_an_existing_candidate(self) -> None:
        for existing in (None, self.sha):
            with (
                self.subTest(candidate=existing),
                patch("auto_release.plan", return_value=("0.4.0", "Minor bump", "notes")),
                patch("auto_release.release_edits", return_value={}),
                patch("auto_release.ref_sha", side_effect=[None, existing]),
                patch("auto_release.registry", return_value=None),
                patch("auto_release.candidates", return_value={}),
                patch("auto_release.git") as git,
                patch("auto_release.summary"),
                patch("auto_release.promote") as promote,
            ):
                prepare(self.base, "0.3.0", preview=False, create=False, retry=False)
            git.assert_not_called()
            if existing:
                promote.assert_called_once_with(
                    self.branch, existing, retry=False, dispatch_missing=True
                )
            else:
                promote.assert_not_called()

    def test_reconciliation_fails_while_an_older_candidate_is_unpublished(self) -> None:
        stale = f"release-verify/v0.4.0-{'c' * 40}"
        shipped = f"release-verify/v0.3.0-{'d' * 40}"
        for others, fails in (
            ({}, False),
            ({shipped: "0.3.0"}, False),
            ({stale: "0.4.0", shipped: "0.3.0"}, True),
        ):
            with (
                self.subTest(others=others),
                patch("auto_release.plan", return_value=("0.4.0", "Minor bump", "notes")),
                patch("auto_release.release_edits", return_value={}),
                patch("auto_release.ref_sha", return_value=None),
                patch("auto_release.registry", return_value=None),
                patch("auto_release.candidates", return_value=others),
                patch("auto_release.api") as api,
                patch("auto_release.git") as git,
                patch("auto_release.summary") as summary,
                patch("auto_release.promote") as promote,
            ):
                if fails:
                    with self.assertRaisesRegex(ValueError, rf"behind main: {stale}\. .*prepare"):
                        prepare(self.base, "0.3.0", preview=False, create=False, retry=False)
                else:
                    prepare(self.base, "0.3.0", preview=False, create=False, retry=False)
                    summary.assert_called_with(
                        "No release candidate is pending for the current main commit."
                    )
            api.assert_not_called()
            git.assert_not_called()
            promote.assert_not_called()

    def test_candidates_lists_only_release_candidate_branches(self) -> None:
        refs = [
            {"ref": f"refs/heads/{name}", "object": {"sha": self.sha}}
            for name in (self.branch, "release-verify/notes", f"release-verify/v1.2-{self.base}")
        ]
        with patch("auto_release.api", return_value=refs) as api:
            assert candidates() == {self.branch: "0.4.0"}
        api.assert_called_once_with("git/matching-refs/heads/release-verify/")

    def test_prepare_deletes_the_candidates_it_replaces(self) -> None:
        stale = f"release-verify/v0.4.0-{'c' * 40}"
        shipped = f"release-verify/v0.3.0-{'d' * 40}"
        calls: list[str] = []

        def api(path: str, **_kwargs: object) -> None:
            calls.append(path)

        def git(*_args: str) -> str:
            calls.append("git")
            return self.sha

        with (
            patch("auto_release.plan", return_value=("0.4.0", "Minor bump", "notes")),
            patch("auto_release.release_edits", return_value={}),
            patch("auto_release.ref_sha", return_value=None),
            patch("auto_release.registry", return_value=None),
            patch(
                "auto_release.candidates",
                return_value={stale: "0.4.0", self.branch: "0.4.0", shipped: "0.3.0"},
            ),
            patch("auto_release.api", side_effect=api),
            patch("auto_release.git", side_effect=git),
            patch("auto_release.summary"),
            patch("auto_release.promote") as promote,
        ):
            prepare(self.base, "0.3.0", preview=False, create=True)
        deleted = [f"git/refs/heads/{name}" for name in (stale, shipped)]
        assert calls == ["git", "git", "git", *deleted]
        promote.assert_called_once_with(self.branch, self.sha, retry=True, dispatch_missing=True)

    def test_a_merged_pull_request_stands_in_for_its_deleted_branch(self) -> None:
        unmerged = {"html_url": "u", "merged_at": None, "head": {"sha": self.base}}
        merged = {"html_url": "m", "merged_at": "2026-12-06T12:00:00Z", "head": {"sha": self.sha}}
        for branch_sha, pulls, expected in (
            (self.sha, None, self.sha),
            (None, [unmerged, merged], self.sha),
            (None, [unmerged], None),
            (None, [], None),
        ):
            with (
                self.subTest(branch=branch_sha, pulls=pulls),
                patch.dict("os.environ", {"GITHUB_REPOSITORY": self.repository}),
                patch("auto_release.ref_sha", return_value=branch_sha),
                patch("auto_release.api", return_value=pulls) as api,
            ):
                assert candidate_head(self.branch) == expected
            if pulls is None:
                api.assert_not_called()
            else:
                api.assert_called_once_with(
                    "pulls?head=Ambiguous-Interactive%3A"
                    + self.branch.replace("/", "%2F")
                    + "&base=main&state=closed"
                )

    def test_resume_finishes_a_release_after_github_deletes_its_branch(self) -> None:
        def git(*args: str) -> str:
            return {"origin/main": self.sha, f"{self.sha}^": self.base}.get(args[-1], self.sha)

        for merged_at in ("2026-12-06T12:00:00Z", None):
            pull = {"html_url": "p", "merged_at": merged_at, "head": {"sha": self.sha}}

            def api(path: str, pull: object = pull, **_kwargs: object) -> object:
                return [pull] if path.startswith("pulls?") else None

            with (
                self.subTest(merged=bool(merged_at)),
                patch.dict("os.environ", {"GITHUB_REPOSITORY": self.repository}),
                patch("sys.argv", ["auto_release.py", "resume"]),
                patch("auto_release.git", side_effect=git),
                patch("auto_release.read_version", return_value="0.4.0"),
                patch("auto_release.ref_sha", return_value=None),
                patch("auto_release.registry", return_value=None),
                patch("auto_release.api", side_effect=api),
                patch("auto_release.promote") as promote,
            ):
                if merged_at:
                    auto_release.main()
                    promote.assert_called_once_with(
                        self.branch, self.sha, retry=True, dispatch_missing=True
                    )
                else:
                    with self.assertRaisesRegex(ValueError, "manual release workflow"):
                        auto_release.main()
                    promote.assert_not_called()

    def test_promotion_resumes_after_github_deletes_the_merged_branch(self) -> None:
        checks: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        refs = {f"heads/{self.branch}": None, "heads/main": self.sha, "tags/v0.4.0": None}
        merged = {"html_url": "p", "merged_at": "2026-12-06T12:00:00Z", "head": {"sha": self.sha}}

        def git(*args: str) -> str:
            return f"{self.sha} {self.base}" if args[0] == "rev-list" else self.sha

        def api(path: str, **_kwargs: object) -> object:
            if path.startswith("pulls?"):
                return [merged]
            return {"workflow_runs": []}

        with (
            patch.dict(
                "os.environ",
                {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
            ),
            patch("auto_release.verify_edits"),
            patch("auto_release.read_version", return_value="0.4.0"),
            patch("auto_release.ref_sha", side_effect=refs.__getitem__),
            patch("auto_release.git", side_effect=git),
            patch("auto_release.validation_runs", return_value=checks),
            patch("auto_release.api", side_effect=api) as api_call,
            patch("auto_release.dispatch") as dispatch,
            patch("auto_release.summary"),
        ):
            promote(self.branch, self.sha, retry=True)
        api_call.assert_any_call(
            "git/refs", method="POST", body={"ref": "refs/tags/v0.4.0", "sha": self.sha}
        )
        assert all(call.args[0] != "git/refs/heads/main" for call in api_call.call_args_list)
        dispatch.assert_called_once_with("release.yml", "v0.4.0", {"expected_sha": self.sha})

    def test_main_advances_only_through_an_open_pull_request(self) -> None:
        checks: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        query = (
            "pulls?head=Ambiguous-Interactive%3A"
            + self.branch.replace("/", "%2F")
            + "&base=main&state=open"
        )
        for existing in ([], [{"html_url": "https://example.com/pull/1"}]):
            calls: list[tuple[str, str]] = []

            def respond(
                path: str,
                *,
                method: str = "GET",
                existing: list[dict[str, str]] = existing,
                calls: list[tuple[str, str]] = calls,
                **_kwargs: object,
            ) -> object:
                calls.append((method, path))
                if path == query:
                    return existing
                if path == "pulls":
                    return {"html_url": "https://example.com/pull/2"}
                return self.api_response(path)

            with (
                self.subTest(existing=bool(existing)),
                patch.dict(
                    "os.environ",
                    {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
                ),
                patch("auto_release.verify_edits"),
                patch("auto_release.read_version", return_value="0.4.0"),
                patch("auto_release.ref_sha", side_effect=[self.sha, self.base, None]),
                patch("auto_release.git", return_value=f"{self.sha} {self.base}"),
                patch("auto_release.validation_runs", return_value=checks),
                patch("auto_release.api", side_effect=respond) as api,
                patch("auto_release.dispatch"),
                patch("auto_release.summary"),
            ):
                promote(self.branch, self.sha, retry=False)
            order = [call for call in calls if call[1].startswith(("pulls", "git/refs/heads/main"))]
            opened = [] if existing else [("POST", "pulls")]
            assert order == [("GET", query), *opened, ("PATCH", "git/refs/heads/main")]
            if not existing:
                api.assert_any_call(
                    "pulls",
                    method="POST",
                    body={
                        "title": "Release v0.4.0",
                        "head": self.branch,
                        "base": "main",
                        "body": f"Validated release commit {self.sha}. "
                        "The weekly release workflow fast-forwards main to it.",
                    },
                )

    def test_cannot_tag_until_every_check_passes(self) -> None:
        for conclusion in (None, "failure", "cancelled", "skipped", "success"):
            with self.subTest(conclusion=conclusion):
                checks: dict[str, WorkflowRun | None] = dict.fromkeys(
                    WORKFLOWS, self.run_data("success")
                )
                checks["unity-tests.yml"] = self.run_data(conclusion) if conclusion else None
                with (
                    patch.dict(
                        "os.environ",
                        {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
                    ),
                    patch("auto_release.verify_edits"),
                    patch("auto_release.read_version", return_value="0.4.0"),
                    patch("auto_release.ref_sha", side_effect=[self.sha, self.base, None]),
                    patch("auto_release.git", return_value=f"{self.sha} {self.base}"),
                    patch("auto_release.validation_runs", return_value=checks),
                    patch("auto_release.api", side_effect=self.api_response) as api,
                    patch("auto_release.dispatch") as dispatch,
                    patch("auto_release.summary"),
                ):
                    promote(self.branch, self.sha, retry=False)
                if conclusion == "success":
                    api.assert_any_call(
                        f"statuses/{self.sha}",
                        method="POST",
                        body={
                            "context": "Build and package safety",
                            "state": "success",
                            "target_url": "https://example.com/gate",
                        },
                    )
                    api.assert_any_call(
                        "git/refs/heads/main",
                        method="PATCH",
                        body={"sha": self.sha, "force": False},
                    )
                    api.assert_any_call(
                        "git/refs", method="POST", body={"ref": "refs/tags/v0.4.0", "sha": self.sha}
                    )
                    dispatch.assert_called_once_with(
                        "release.yml", "v0.4.0", {"expected_sha": self.sha}
                    )
                else:
                    api.assert_not_called()
                    dispatch.assert_not_called()

    def test_required_job_must_succeed_on_the_candidate_sha(self) -> None:
        runs: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        for job_sha, conclusion in ((self.base, "success"), (self.sha, "skipped")):
            with self.subTest(sha=job_sha, conclusion=conclusion):
                job = {
                    "name": "Build and package safety",
                    "head_sha": job_sha,
                    "conclusion": conclusion,
                    "html_url": "https://example.com/gate",
                }
                with (
                    patch("auto_release.api", return_value=[{"jobs": [job]}]),
                    self.assertRaisesRegex(ValueError, "no successful Build and package safety"),
                ):
                    required_statuses(runs, self.sha)

    def test_conflicting_tag_blocks_the_main_update(self) -> None:
        checks = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        with (
            patch.dict(
                "os.environ",
                {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
            ),
            patch("auto_release.verify_edits"),
            patch("auto_release.read_version", return_value="0.4.0"),
            patch("auto_release.ref_sha", side_effect=[self.sha, self.base, "wrong-tag"]),
            patch("auto_release.git", side_effect=[f"{self.sha} {self.base}", "wrong-tag"]),
            patch("auto_release.validation_runs", return_value=checks),
            patch("auto_release.api") as api,
            patch("auto_release.summary"),
            self.assertRaisesRegex(ValueError, "points to a different commit"),
        ):
            promote(self.branch, self.sha, retry=False)
        api.assert_not_called()

    def test_retry_preserves_existing_tag_and_does_not_dispatch_twice(self) -> None:
        checks: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        with (
            patch.dict(
                "os.environ",
                {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
            ),
            patch("auto_release.verify_edits"),
            patch("auto_release.read_version", return_value="0.4.0"),
            patch("auto_release.ref_sha", return_value=self.sha),
            patch("auto_release.git", side_effect=[f"{self.sha} {self.base}", self.sha]),
            patch("auto_release.validation_runs", return_value=checks),
            patch(
                "auto_release.api",
                return_value={
                    "workflow_runs": [{"head_branch": "v0.4.0", "status": "in_progress"}]
                },
            ) as api,
            patch("auto_release.dispatch") as dispatch,
            patch("auto_release.summary"),
        ):
            promote(self.branch, self.sha, retry=True)
            api.assert_called_once()
            dispatch.assert_not_called()


class ArchiveTests(unittest.TestCase):
    def test_missing_tag_prevents_draft_creation(self) -> None:
        archive = Path("example.tgz")
        with (
            patch("release_assets.api", side_effect=[[], None]) as api,
            self.assertRaisesRegex(ValueError, "Missing Git tag"),
        ):
            github_release("stage", "v0.4.0", archive, False)
        assert api.call_count == 2

    def test_new_draft_uploads_to_the_returned_release_id(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            folder = Path(scratch)
            tarball = folder / "example.tgz"
            (folder / "notes.md").write_text("Release notes", encoding="utf-8")
            for suffix in (".tgz", ".tgz.sha256", ".unitypackage", ".unitypackage.sha256"):
                tarball.with_suffix(suffix).write_bytes(b"archive bytes")
            with (
                patch(
                    "release_assets.api",
                    side_effect=[
                        [],
                        {"object": {"sha": "a" * 40}},
                        {"id": 42, "tag_name": "v0.4.0", "draft": True},
                        [],
                    ],
                ) as api,
                patch("release_assets.run", return_value="a" * 40),
                patch("release_assets.upload_asset") as upload,
                patch("release_assets.verify_asset"),
            ):
                github_release("stage", "v0.4.0", tarball, False)
            assert [call.args[0] for call in upload.call_args_list] == [42, 42, 42, 42]
            api.assert_any_call("releases/42/assets?per_page=100", paginate=True)
            assert api.call_count == 4

    def test_existing_npm_version_requires_matching_bytes(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            archive = Path(scratch) / "archive.tgz"
            archive.write_bytes(b"validated archive")
            for digest in ("unexpected digest", npm_integrity(archive)):
                with (
                    self.subTest(digest=digest),
                    patch("release_assets.registry", return_value={"dist": {"integrity": digest}}),
                    patch("release_assets.run") as publish,
                ):
                    if digest == npm_integrity(archive):
                        publish_npm("0.4.0", archive, False)
                    else:
                        with self.assertRaisesRegex(ValueError, "npm integrity mismatch"):
                            publish_npm("0.4.0", archive, False)
                    publish.assert_not_called()

    def test_new_npm_version_can_take_minutes_to_appear(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            archive = Path(scratch) / "archive.tgz"
            archive.write_bytes(b"validated archive")
            published = {"version": "0.4.0", "dist": {"integrity": npm_integrity(archive)}}
            elapsed = 0.0
            visible_after = 0

            def registry(version: str) -> object:
                return published if version == "latest" or visible_after <= elapsed else None

            def monotonic() -> float:
                return elapsed

            def sleep(seconds: float) -> None:
                nonlocal elapsed
                elapsed += seconds

            for visible_after in (200, 301):
                elapsed = 0.0
                with (
                    self.subTest(visible_after=visible_after),
                    patch("release_assets.registry", side_effect=registry),
                    patch("release_assets.run") as publish,
                    patch("release_assets.time.monotonic", side_effect=monotonic),
                    patch("release_assets.time.sleep", side_effect=sleep),
                ):
                    if visible_after == 200:
                        publish_npm("0.4.0", archive, False)
                        assert elapsed == 200
                    else:
                        with self.assertRaisesRegex(ValueError, "resume this release"):
                            publish_npm("0.4.0", archive, False)
                        assert elapsed == 300
                    publish.assert_called_once_with(
                        "npm", "publish", str(archive), "--access", "public"
                    )

    def test_unity_archive_is_deterministic_and_preserves_guid(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            source = root / "package.tgz"
            guid = "a" * 32
            with tarfile.open(source, "w:gz") as archive:
                entries = {
                    "package/package.json": b"{}",
                    "package/package.json.meta": f"fileFormatVersion: 2\nguid: {guid}\n".encode(),
                    "package/Samples~/demo.txt": b"sample",
                }
                for name, data in entries.items():
                    member = tarfile.TarInfo(name)
                    member.size = len(data)
                    archive.addfile(member, io.BytesIO(data))
            first = root / "first.unitypackage"
            second = root / "second.unitypackage"
            build_unitypackage(source, first)
            build_unitypackage(source, second)
            assert first.read_bytes() == second.read_bytes()
            assert npm_integrity(source).startswith("sha512-")
            with tarfile.open(first) as archive:
                assert [
                    f"{guid}/asset",
                    f"{guid}/asset.meta",
                    f"{guid}/pathname",
                ] == archive.getnames()
                assert (
                    read_member(archive, f"{guid}/pathname")
                    == b"Packages/com.wallstop-studios.dxaudio/package.json"
                )


if __name__ == "__main__":
    unittest.main()
