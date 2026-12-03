import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";

test("Main-map Search and Locator use the same readable icon tokens as navbar actions", async () => {
  const headerCss = await readFile(new URL("../../../styles/header.css", import.meta.url), "utf8");
  assert.match(headerCss, /#header calcite-action \{/);
  assert.match(headerCss, /--calcite-action-text-color:\s*#ffffff/);
  assert.match(headerCss, /--calcite-action-text-color-press:\s*#ffffff/);
  assert.match(headerCss, /--calcite-action-background-color-hover:\s*rgb\(0 0 0 \/ 16%\)/);
  assert.match(headerCss, /--calcite-action-background-color-press:\s*rgb\(0 0 0 \/ 28%\)/);
});

test("Locator uses the documented pin-tear Calcite icon", async () => {
  const source = await readFile(new URL("./mainMapLocator.js", import.meta.url), "utf8");
  assert.match(source, /button\.icon = "pin-tear"/);
});
