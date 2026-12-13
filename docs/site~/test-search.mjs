import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";

const site = new URL("../../.artifacts/site/", import.meta.url);
const script = "javascripts/search-input.js";

test("the home page and nested manual load the search handler", () => {
    for (const prefix of ["", "editor-tools/"]) {
        const html = readFileSync(new URL(prefix + "index.html", site), "utf8");
        assert.ok(html.includes('data-md-component="search-query"'), prefix);
        assert.ok(html.includes(`src="${prefix ? "../" : ""}${script}"`), prefix);
    }
});

test("refresh the focused query after direct edits and completed composition", async () => {
    const field = new EventTarget();
    const updates = [];
    field.addEventListener("keyup", (event) => updates.push([field.value, event.bubbles]));
    globalThis.document = {
        querySelector(selector) {
            assert.equal(selector, '[data-md-component="search-query"]');
            return field;
        },
    };
    try {
        await import(new URL(script, site));
    } finally {
        delete globalThis.document;
    }

    for (const text of ["Studio", "rhythm", ""]) {
        field.value = text;
        field.dispatchEvent(new Event("input"));
    }
    field.value = "Stu";
    field.dispatchEvent(Object.assign(new Event("input"), { isComposing: true }));
    field.value = "Studio";
    field.dispatchEvent(new Event("compositionend"));
    assert.deepEqual(updates, [
        ["Studio", false],
        ["rhythm", false],
        ["", false],
        ["Studio", false],
    ]);
});
