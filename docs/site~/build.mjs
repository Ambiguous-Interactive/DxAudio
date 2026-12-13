// Build from Unity's manual. Keep Pages templates and generated files out of Documentation~.
import { execFileSync } from "node:child_process";
import { copyFileSync, cpSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const project = fileURLToPath(new URL(".", import.meta.url));
const root = resolve(project, "../..");
const manual = join(root, "Documentation~");
const { version, name, documentationUrl } = JSON.parse(readFileSync(join(root, "package.json"), "utf8"));
const site = new URL(documentationUrl, import.meta.url);
if (site.protocol !== "https:" || !site.pathname.endsWith("/") || site.search || site.hash || site.username || site.password) {
    throw new Error("package.json documentationUrl must be an absolute HTTPS directory URL ending in a slash.");
}
const github = "https://github.com/Ambiguous-Interactive/DxAudio";
const stage = mkdtempSync(join(tmpdir(), "dxaudio-manual-"));

try {
    const pages = join(stage, "docs");
    mkdirSync(join(pages, "images/brand"), { recursive: true });
    mkdirSync(join(pages, "stylesheets"));
    for (const entry of readdirSync(manual, { withFileTypes: true })) {
        if (!entry.isFile() || !entry.name.endsWith(".md")) continue;
        const text = readFileSync(join(manual, entry.name), "utf8")
            .replaceAll("](../Samples~/", `](${github}/tree/main/Samples~/`)
            .replaceAll("](../", `](${github}/blob/main/`)
            .replace(/^> \[!(TIP|WARNING)\]\n((?:> [^\n]+\n?)+)/gm, (_, kind, body) => `!!! ${kind.toLowerCase()}\n\n${body.replace(/^> /gm, "    ")}`);
        writeFileSync(join(pages, entry.name === "index.md" ? "manual.md" : entry.name), text);
    }
    for (const entry of readdirSync(join(manual, "images"), { withFileTypes: true })) {
        if (entry.isFile() && entry.name.endsWith(".png")) {
            copyFileSync(join(manual, "images", entry.name), join(pages, "images", entry.name));
        }
    }
    for (const file of ["stylesheets/dxaudio.css", "images/brand/dxaudio-mark.svg", "images/brand/dxaudio-mark-light.svg", "images/brand/dxaudio-social-preview.png"]) {
        copyFileSync(join(root, "docs", file), join(pages, file));
    }

    const config = readFileSync(join(project, "mkdocs.yml"), "utf8");
    const metadata = `\nsite_url: ${JSON.stringify(site.href)}\nextra: ${JSON.stringify({ version, name })}\n`;
    writeFileSync(join(stage, "mkdocs.yml"), config + metadata);
    cpSync(join(project, "overrides"), join(stage, "overrides"), { recursive: true });
    copyFileSync(join(project, "index.md"), join(pages, "index.md"));

    execFileSync("uv", ["run", "--project", project, "--isolated", "--locked", "mkdocs", "build", "--strict", "--site-dir", join(root, ".artifacts/site")], {
        cwd: stage,
        stdio: "inherit",
    });
} finally {
    rmSync(stage, { recursive: true, force: true });
}
