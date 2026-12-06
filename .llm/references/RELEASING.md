# Releasing

The weekly workflow starts Sunday at 4 a.m. Pacific time. It reads the
`Unreleased` section in `CHANGELOG.md` and prepares one release candidate.
The workflow uses GitHub's built-in token and the existing npm trusted publisher.

## Version rules

| Unreleased changes                           | Bump                                |
| -------------------------------------------- | ----------------------------------- |
| Breaking or removed API                      | Major from 1.0.0. Minor during 0.x. |
| Added or deprecated features                 | Minor                               |
| Compatible changes, fixes, or security fixes | Patch                               |
| No entries                                   | Skip                                |

Use a `Breaking` section or start an entry with `**Breaking:**` and include
migration instructions. The largest applicable bump wins. Maintainers cut
the first 1.0.0 release through the manual workflow.

A change that users cannot see, such as a test, CI or a refactor, gets no
entry ([ship changes](../skills/ship-changes/SKILL.md#changelog)). When
`Unreleased` has no entries, the run skips the release and lists the package
files changed since the last tag. The next release with notes ships them.

## Preview and rehearsal

Run `Weekly auto-release` with `preview` to see the decision and diff.
Set `AUTO_RELEASE_PAUSED` to `true` to pause automated writes.
In a test repository, set `AUTO_RELEASE_VALIDATE_ONLY` to `true` to run CI
and stop before advancing `main` or tagging. A manual `Unity Tests` run
with `unitypackage_smoke` also checks both editors.

Keep the `npm` environment restricted to version tags. The hosted release
job uses npm OIDC for provenance.

A maintainer with npm 2FA can configure the trusted publisher for an existing
package. A new trust entry expires unless a publish uses it within two days.

```bash
npx --yes npm@12.2.3 trust github com.wallstop-studios.dxaudio \
  --repo Ambiguous-Interactive/DxAudio --file release.yml --env npm --allow-publish
```

## Validation and recovery

The candidate gets a `release-verify/vX.Y.Z-<base SHA>` branch.
The candidate updates the install pins and banner chip from the new package version.
CI, Unity Tests, LLM Instructions Lint, and External documentation links
run on the candidate SHA. Unity checks both editors and both archive formats.

After validation, the workflow fast-forwards `main` to the checked commit.
The workflow verifies the Build and package safety and Unity CI Success
jobs on that SHA and reports their outcomes as GitHub Actions commit
statuses. GitHub enforces both statuses when the workflow updates `main`.

The `main` ruleset refuses a ref update unless an open pull request carries
it. The workflow opens a pull request from the candidate branch first, so
`main` gets the checked SHA and GitHub marks the pull request merged.
GitHub then deletes the candidate branch, and later runs find the candidate
through that merged pull request.
Enable **Settings > Actions > General > Allow GitHub Actions to create and
approve pull requests**, or the built-in token cannot open that pull request.
If `main` still refuses the update, the pull request stays open. Resolve any
review threads on it, then use `resume`. Do not merge it on GitHub: a squash
merge rewrites the checked SHA, and the release then needs the manual path.

If `main` advances during CI, the workflow leaves that candidate untagged.
While release notes are pending, reconciliation and `resume` then fail until
a manual `prepare` or the next weekly run prepares a candidate from the new
`main`. That run deletes the candidates it replaces.

The workflow tags the validated commit and dispatches `Release` on the tag.
Release stages the UPM tarball, Unity import archive, and their SHA-256 files
on a draft. It verifies the tarball on npm before publishing the draft.
npm can take minutes to list a new version (310 s for 0.5.0). Release waits
up to 5 minutes and logs the delay. If npm accepted the tarball but has not
listed it by then, Release passes with a warning and leaves the draft.
The next reconciliation that finds the version on npm dispatches Release on
the tag, which verifies the tarball and publishes the draft. The first
reconciliation an hour or more after Release fails if npm still lacks it.
Monday to Saturday that check runs once a day, so a draft can wait a day.
Stable versions use `latest`. Prereleases use `next`.

Use `resume` to retry failed validation or finish a pending publication.
GitHub can suppress completion callbacks for checks dispatched by its built-in
token. The Sunday run prepares the candidate at 4 a.m. Pacific time.
Reconciliation checks it at :20 and :50 through Sunday and at 4:20 a.m.
Monday through Saturday. It can start missing checks and publish once all
checks pass. A failed check fails each reconciliation and completion
callback with that run's link. A failed Release run fails each
reconciliation the same way. Both stay red until `resume` or the next
weekly run re-runs the failed run. Find the cause first. If a check's fix
lands on `main`, run `prepare` instead to validate a new candidate.
Check run summaries for the exact commit, the validation run links, and
the archive digests. If a tag or digest disagrees, resolve the conflict
before retrying. A published version can be corrected with a new release.

## Manual release

After updating `package.json`, run `python3 .github/scripts/sync_docs_version.py --fix`
to sync the install pins and banner chip. Merge the manifest, context version,
install pins, banner chip, and dated changelog section to `main`.
Validate that commit, then tag that exact commit.

```bash
git tag vX.Y.Z <validated-commit>
git push origin vX.Y.Z
```

Re-run Release or dispatch `gh workflow run release.yml --ref vX.Y.Z` to
finish a partial release. If npm accepted the tarball but has not listed it,
wait until npm lists it: npm refuses a second publish of the same version. A package name that does not exist on npm needs a
maintainer to publish its first tarball with npm 2FA and configure trust.

## Secrets

<!-- release-secrets:begin -->

No custom secrets are required.

<!-- release-secrets:end -->

GitHub supplies the workflow token and npm OIDC.
