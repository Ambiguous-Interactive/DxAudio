// Exercise the decision that runs on GitHub, including contradictory skips and incomplete cleanup.
"use strict";

const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const { parse } = require("yaml");
const { classifyUnityChanges, parseDeclaredIndependentPaths } = require(path.join(process.argv[2], "classify-unity-changes.js"));
const { evaluateValidationGate } = require(path.join(process.argv[2], "require-unity-validation.js"));

const { jobs } = parse(readFileSync(".github/workflows/unity-tests.yml", "utf8"));
const classify = jobs["change-classifier"].steps.find((step) => step.id === "classify");
const independent = parseDeclaredIndependentPaths(classify.with["independent-paths"]);
const docs = ["docs/adr/0001-docs-stack.md", ".llm/context.md", "CHANGELOG.md"];
assert.equal(classifyUnityChanges(docs, independent), false);
for (const file of ["Runtime/Clip.cs", "Tests/Editor/Test.cs", "Editor/Clip.cs", "Documentation~/quickstart.md", ".github/workflows/unity-tests.yml"]) {
    assert.equal(classifyUnityChanges([...docs, file], independent), true, file);
}

const played = {
    staticValidationResult: "success",
    classifierResult: "success",
    unityRequired: "true",
    trustedRevision: "true",
    preflightResult: "success",
    unityResult: "success",
    fallbackResult: "success",
    fallbackCleanupResult: "noop",
};
const skipped = { ...played, unityRequired: "false", unityResult: "skipped", fallbackResult: "skipped", fallbackCleanupResult: "" };
const fork = { ...skipped, unityRequired: "true", trustedRevision: "false", preflightResult: "skipped" };
for (const valid of [played, skipped, fork]) {
    assert.equal(evaluateValidationGate(valid).safe, true);
    for (const key of ["staticValidationResult", "classifierResult", "preflightResult", "unityResult", "fallbackResult"]) {
        assert.equal(evaluateValidationGate({ ...valid, [key]: "failure" }).safe, false, key);
    }
}
for (const invalid of [
    { ...played, unityResult: "cancelled" },
    { ...played, fallbackCleanupResult: "quarantined" },
    { ...skipped, unityRequired: "true" },
    { ...skipped, unityRequired: "" },
    { ...fork, preflightResult: "success" },
]) {
    assert.equal(evaluateValidationGate(invalid).safe, false);
}
console.log("Verified Unity path classification and the licensed, independent and untrusted outcomes.");
