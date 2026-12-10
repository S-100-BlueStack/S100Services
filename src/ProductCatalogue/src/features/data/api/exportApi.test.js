import assert from "node:assert/strict";
import test from "node:test";

import { buildExportRequestPath, exportRollback } from "./exportApi.js";

test("queues the next version at the dataset resource with an encoded name", () => {
  assert.equal(buildExportRequestPath("101DK0040943E"), "export/101DK0040943E");
  assert.equal(buildExportRequestPath("101 DK/004?"), "export/101%20DK%2F004%3F");
});

test("Discard commits through the product resource", async (t) => {
  t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(url, "/products/101DK0040943E/discard");
    assert.equal(options.method, "PUT");
    return new Response(null, { status: 204 });
  });
  assert.equal((await exportRollback("101DK0040943E")).status, 204);
});
