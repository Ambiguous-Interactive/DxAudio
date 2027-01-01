---
doc_type: how-to
---

# Development

## The engine-free core

`Runtime/Core` (the arbiter, rate limit, take selection, duck stack, attenuation, ramps, hand-off and override) uses no
Unity types. Run the Core suite on plain .NET:

```bash
npm test
```

The same tests, plus tests of the assets and players, run in Unity's Test Runner when the package is listed under
`testables` in your project manifest.

## Refresh the editor screenshots

The README and [editor guide](editor-tools.md) share two screenshots. After a layout change, run **Unity Tests**
on the branch with **Compare DSP graph screenshots and repaint timing** checked. Use `main` for the baseline.
The job renders a five-take cue in Studio and a graph in Authoring with the same 1920 × 1080 viewport.

1. Download `graph-canvas-<run attempt>` from the successful attempt. For example, attempt 2 produces
   `graph-canvas-2`. Find `graph-canvas/manual` under the folder ending in `canvas-after`. Check both images for
   clipped labels, missing controls and empty panels.
2. Copy both PNGs and `capture-manifest.json` together into `Documentation~/images`. The manifest records the
   editor, skin, graphics API, revision, dimensions and SHA-256 hashes of the images and window sources.
3. From the repository root, format the downloaded JSON with the project's Prettier installation.
   Run `npm exec --offline -- prettier --write Documentation~/images/capture-manifest.json`.
4. Run `uv run scripts/unity/unity_validation.py check-manual-captures`. The gate and CI run the same check.
   Commit all three files together. If the layout starts using another source, add that file to `MANUAL_SOURCES`
   before the capture.

## Check Mix Monitor with a known mix

The same graphics job captures Mix Monitor in the temporary project. Open the candidate's `graph-canvas`
folder and compare these 1440 × 1080 views.

| File                 | What to look for                                                                                                    |
| -------------------- | ------------------------------------------------------------------------------------------------------------------- |
| `monitor.png`        | The Hit take selected on voice 6 at 8.1 seconds. Cave and Chase overlap while Dialogue and Pause hold music at 35%. |
| `monitor-repeat.png` | The same paused selection. The two images must match exactly.                                                       |
| `monitor-scrub.png`  | The cursor moved back to 3.5 seconds, during Growl's pause.                                                         |
| `monitor-mix.png`    | The lower player and master meters and the music spectrum.                                                          |

`monitor.json` is the window's history export. It covers ten seconds at 20 Hz, including both ends.
The check follows every voice, the music fades, held ducks and drops. It checks that scrubbing and
scrolling change the image. The `monitor` section of `report.json` records the five file hashes.
To repeat the comparison locally, set `BEFORE` and `AFTER` to the downloaded `graph-canvas` folders.

```bash
uv run --no-project scripts/unity/unity_validation.py compare-graph-canvas --before "$BEFORE" --after "$AFTER"
```

The fixture supplies a timeline and feeds a 48 kHz stereo signal to the meters at the selected mix level.
The master meter reads a separate tap so device audio cannot change the recording. The fixture runs in Edit Mode.
Look for about −12 LUFS and a true peak near −6.5 dBTP. The spectrum runs from 47 Hz to 24 kHz.
Scrubbing changes the history view while the live meters keep their readings. Use a running game to
check scheduling, device output and the sound itself.

## Work on the package

The package repo lives under a Unity project's `Packages/` folder. Open this folder in VS Code and choose **Reopen in
Container** for the full toolchain. Copy `.env.local.example` to `.env.local` and fill the keys you need.

On the host, keep the Unity editor open and start the MCP bridge:

```bash
npm run unity:mcp:host
```

For container tests, set `UNITY_MCP_PROJECT` in `.env.local` to the Unity project root on the host.
Run these checks in the container or on the host.

```bash
npm run check:gate      # format, lints, harness self-tests, npm payload
npm run unity:tests     # EditMode via the host bridge in a container, or batch mode on the host
npm run check:analysis  # C# 9 compatibility, static analysis, and Core tests
npm run check:upstream  # pinned unity-helpers checks and analyzer fixtures
```

### Build the WebAssembly module again

`Runtime/Platforms/WebGL/Worklet` holds `Runtime/Core` as WebAssembly, so a change there needs a new module.
`check:gate` and CI fail until you build it. This command needs the .NET SDK and downloads the WASI SDK once:

```bash
uv run scripts/web_worklet.py --build
```

Commit the module with `.net-tests/Worklet/module.json`. To hear it in a browser without Unity:

```bash
uv run --no-project --with playwright==1.66.1 python -m playwright install firefox webkit
uv run --no-project --with playwright==1.66.1 scripts/unity/unity_validation.py listen \
  --engine firefox --report-dir .artifacts/listen
```

See [.devcontainer/README.md](../.devcontainer/README.md) for the container lifecycle and
[.llm/context.md](../.llm/context.md) for agent rules.

## Preview the manual

Edit the pages in `Documentation~`. For each new page, add a link under `nav` in
the [site configuration](../docs/site~/mkdocs.yml). The home page and theme live in `docs/site~`.
The build uses `documentationUrl` from `package.json` for canonical links and social previews.

From the repository root, build the site with Node.js and uv. Then serve it on your machine.

```bash
node docs/site~/build.mjs
python3 -m http.server 8000 --bind 127.0.0.1 --directory .artifacts/site
```

Open `http://127.0.0.1:8000/` in your browser. Check the links, search and both color themes.
Press Ctrl+C to stop the server. Run the build again after each edit.

The [Manual workflow](../.github/workflows/pages.yml) checks changes to the site on pull requests.
It publishes the site to GitHub Pages when those changes reach `main`.
