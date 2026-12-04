"""Build deterministic Unity archives and publish verified release files."""

from __future__ import annotations

import argparse
import base64
import gzip
import hashlib
import io
import json
import os
import re
import subprocess
import sys
import tarfile
import time
from pathlib import Path
from typing import TypedDict, cast
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode

from package_check import NAME, archive_paths, unity_visible
from release_service import PublishedVersion, api, registry, run

# npm listed new versions 76-310 s after publish (#267). Past this wall-clock limit the
# release stays a draft, and Weekly auto-release publishes it once npm lists the version.
NPM_LISTING_WAIT = 300
# Exit status of the npm step when npm accepted the publish but has not listed it yet.
NPM_PENDING = 75


class Release(TypedDict):
    id: int
    tag_name: str
    draft: bool


class Asset(TypedDict):
    id: int
    name: str
    digest: str | None


def read_member(archive: tarfile.TarFile, member: str) -> bytes:
    stream = archive.extractfile(member)
    if stream is None:
        raise ValueError(f"Missing archive file {member}")
    with stream:
        return stream.read()


def build_unitypackage(source: Path, output: Path) -> None:
    paths, problems = archive_paths(source)
    if problems:
        raise ValueError("\n".join(problems))
    visible = {path for path in paths if unity_visible(path)}
    seen: set[bytes] = set()
    with (
        tarfile.open(source) as archive,
        output.open("wb") as stream,
        gzip.GzipFile(filename="", fileobj=stream, mode="wb", mtime=0) as compressed,
        tarfile.open(fileobj=compressed, mode="w|", format=tarfile.USTAR_FORMAT) as package,
    ):
        for path in sorted(visible):
            if not path.endswith(".meta"):
                if f"{path}.meta" not in visible:
                    raise ValueError(f"Missing Unity meta for {path}")
                continue
            asset_path = path.removesuffix(".meta")
            meta = read_member(archive, f"package/{path}")
            match = re.search(rb"(?m)^guid: ([0-9a-fA-F]{32})\s*$", meta)
            if match is None or match[1].lower() in seen:
                raise ValueError(f"Invalid or duplicate Unity GUID in {path}")
            guid = match[1].lower().decode()
            seen.add(match[1].lower())
            entries: dict[str, bytes] = {}
            if asset_path in visible:
                entries["asset"] = read_member(archive, f"package/{asset_path}")
            elif not re.search(rb"(?m)^folderAsset: yes\s*$", meta):
                raise ValueError(f"Missing Unity asset for {path}")
            entries["asset.meta"] = meta
            entries["pathname"] = f"Packages/{NAME}/{asset_path}".encode()
            for name, data in entries.items():
                member = tarfile.TarInfo(f"{guid}/{name}")
                member.size = len(data)
                package.addfile(member, io.BytesIO(data))
    if not seen:
        raise ValueError("Unity package is empty")


def npm_integrity(path: Path) -> str:
    return "sha512-" + base64.b64encode(hashlib.sha512(path.read_bytes()).digest()).decode()


def listed(version: str) -> PublishedVersion | None:
    # A transient read failure while npm settles counts as not listed yet; the deadline bounds it.
    try:
        return registry(version)
    except HTTPError as error:
        if error.code != 429 and error.code < 500:
            raise
    except (ConnectionError, TimeoutError, URLError):
        pass
    return None


def publish_npm(version: str, tarball: Path, prerelease: bool) -> bool:
    """Verify the tarball on npm; False if npm accepted the publish but has not listed it yet."""
    entry = registry(version)
    if entry is None:
        if registry("latest") is None:
            raise ValueError("Create the npm package and configure trusted publishing first")
        flags = ["--tag", "next"] if prerelease else []
        run("npm", "publish", str(tarball), "--access", "public", *flags)
        published = time.monotonic()
        deadline = published + NPM_LISTING_WAIT
        while (entry := listed(version)) is None:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                return False
            time.sleep(min(10, remaining))
        print(f"npm listed {NAME}@{version} {time.monotonic() - published:.0f} s after publish.")
    if entry["dist"]["integrity"] != npm_integrity(tarball):
        raise ValueError(f"npm integrity mismatch for {NAME}@{version}")
    return True


def upload_asset(release_id: int, path: Path) -> Asset:
    repo = os.environ["GITHUB_REPOSITORY"]
    query = urlencode({"name": path.name})
    uploaded = run(
        "gh",
        "api",
        f"https://uploads.github.com/repos/{repo}/releases/{release_id}/assets?{query}",
        "--method",
        "POST",
        "-H",
        "Content-Type: application/octet-stream",
        "--input",
        str(path),
    )
    return cast("Asset", json.loads(uploaded))


def verify_asset(asset: Asset, path: Path) -> None:
    if asset["name"] != path.name:
        raise ValueError(f"GitHub Release asset name mismatch for {path.name}")
    digest = asset.get("digest")
    if digest is None:
        downloaded = subprocess.check_output(  # noqa: S603 - fixed authenticated GitHub asset download
            [  # noqa: S607 - pinned runner GitHub CLI
                "gh",
                "api",
                "-H",
                "Accept: application/octet-stream",
                f"repos/{{owner}}/{{repo}}/releases/assets/{asset['id']}",
            ]
        )
        digest = "sha256:" + hashlib.sha256(downloaded).hexdigest()
    if digest != "sha256:" + hashlib.sha256(path.read_bytes()).hexdigest():
        raise ValueError(f"GitHub Release asset digest mismatch for {path.name}")


def github_release(operation: str, tag: str, tarball: Path, prerelease: bool) -> None:
    pages = cast("list[list[Release]]", api("releases?per_page=100", paginate=True))
    matches = [release for page in pages for release in page if release["tag_name"] == tag]
    if len(matches) > 1:
        raise ValueError(f"Multiple GitHub Releases for {tag}")
    if matches:
        release = matches[0]
    else:
        if operation != "stage":
            raise ValueError(f"Missing GitHub Release for {tag}")
        if api(f"git/ref/tags/{tag}", missing=True) is None:
            raise ValueError(f"Missing Git tag {tag}")
        release = cast(
            "Release",
            api(
                "releases",
                method="POST",
                body={
                    "tag_name": tag,
                    "target_commitish": run("git", "rev-parse", "HEAD"),
                    "name": f"DxAudio {tag[1:]}",
                    "body": (tarball.parent / "notes.md").read_text(encoding="utf-8"),
                    "draft": True,
                    "prerelease": prerelease,
                },
            ),
        )
        if release["tag_name"] != tag or not release["draft"]:
            raise ValueError(f"GitHub returned an unexpected release for {tag}")

    assets = {
        asset["name"]: asset
        for page in cast(
            "list[list[Asset]]", api(f"releases/{release['id']}/assets?per_page=100", paginate=True)
        )
        for asset in page
    }
    for suffix in (".tgz", ".tgz.sha256", ".unitypackage", ".unitypackage.sha256"):
        path = tarball.with_suffix(suffix)
        asset = assets.get(path.name)
        if asset is None:
            if operation != "stage" or not release["draft"]:
                raise ValueError(f"Missing GitHub Release asset {path.name}")
            asset = upload_asset(release["id"], path)
        verify_asset(asset, path)
    if operation == "finalize" and release["draft"]:
        api(f"releases/{release['id']}", method="PATCH", body={"draft": False})


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=("build", "stage", "npm", "finalize"))
    parser.add_argument("tarball", type=Path)
    parser.add_argument("--tag")
    parser.add_argument("--prerelease", action="store_true")
    args = parser.parse_args()
    if args.operation == "build":
        unity = args.tarball.with_suffix(".unitypackage")
        build_unitypackage(args.tarball, unity)
        unity.with_suffix(".unitypackage.sha256").write_text(
            f"{hashlib.sha256(unity.read_bytes()).hexdigest()}  {unity.name}\n"
        )
    elif args.tag is None:
        parser.error("--tag is required to publish")
    elif args.operation == "npm":
        if not publish_npm(args.tag[1:], args.tarball, args.prerelease):
            print(
                f"::warning::npm accepted {NAME}@{args.tag[1:]} but has not listed it, so the "
                "release stays a draft. Dispatch Release on the tag, or let reconciliation do it, "
                "once npm lists it."
            )
            sys.exit(NPM_PENDING)
    else:
        github_release(args.operation, args.tag, args.tarball, args.prerelease)


if __name__ == "__main__":
    main()
