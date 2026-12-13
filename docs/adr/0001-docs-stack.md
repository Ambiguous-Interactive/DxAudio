# ADR 0001. Build the manual with Material for MkDocs

Accepted on 2026-12-12 for [issue #127](https://github.com/Ambiguous-Interactive/DxAudio/issues/127).

Use MkDocs 1.6.1 and Material 9.8.2. Keep the manual in `Documentation~` so Unity and the site share the examples and links.
Use a home template, tabs and the two DxAudio palettes. Keep custom CSS separate from the manual.
The [site project](../site~/pyproject.toml) pins the two tools. Its lockfile keeps the rest of the site dependencies
out of the package and the Python lint environment.

## What decided it

A reader who searches for `priority` needs to know which voice a cue can take. Material opened the
[voice selection rules](../../Documentation~/cue-concepts.md). Zensical opened the list of links at the end of the
quickstart. Its first match for `CueDropped` described allocations in a handler. Material opened the page that
explains when playback fails and the event fires.

Both tools built the same pages. Both found all three terms. Zensical saved 39 ms per clean build, but matching
Material's first results would take more work. Keep the search behavior and theme that fit the Dx family.

| Measure                                    | Material | Zensical 0.1.6 |
| ------------------------------------------ | -------: | -------------: |
| Strict build                               |     Pass |           Pass |
| Median wall time                           |  0.350 s |        0.311 s |
| Broken local links or anchors              | 0 of 788 |       0 of 783 |
| `duck` result links (distinct pages)       |  19 (10) |         10 (5) |
| `CueDropped` result links (distinct pages) |    7 (3) |          5 (4) |
| `priority` result links (distinct pages)   |   11 (5) |          8 (5) |

## How to repeat the comparison

1. Use the same 15 manual pages, including the first cue from [#328](https://github.com/Ambiguous-Interactive/DxAudio/issues/328).
   Resolve links outside the manual against the GitHub repository. Add a tip to the Ducks page to test callouts.
2. Give each tool a separate Python environment. Run `uv run --project docs/site~ --locked --isolated mkdocs --version`
   from the repository root to check the selected environment. Use the same `mkdocs.yml`, search, navigation tabs and home template.
   Apply [DxMessaging's styles](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/docs/stylesheets/extra.css) with teal in place of amber.
3. Run `mkdocs build --clean --strict` and `zensical build --clean --strict` once to warm the file cache.
   Alternate which goes first over eight more pairs. Time each process from launch through exit.
   The comparison used Python 3.13.18 on Linux Arm64.
4. Serve each build locally. In Chromium at 1440 pixels wide, enter each term from Home. Count visible result links
   and distinct destination paths, then open the first link. Search engines group matches differently.
5. Inspect the home page and Ducks in both palettes. Compare the tab bar, active navigation link, syntax colors,
   code and tip borders, text and sidebars. Check the targets of internal links, images and fragments.

Both home templates hid the sidebars. Zensical's modern theme changed the tabs, active link and tip. With
`variant: classic`, both tools had the same computed styles for the tested elements. The active link had a
7 px corner radius. The code and tip boxes had a 1 px border on every side.

## When to revisit

Keep the build dependencies pinned. Recheck the [Zensical migration path](https://zensical.org/docs/compatibility/mkdocs/migration/)
when a supported build needs a dependency change or search ranking changes. Use the same first-click checks and
compare the desktop and mobile designs before switching.
