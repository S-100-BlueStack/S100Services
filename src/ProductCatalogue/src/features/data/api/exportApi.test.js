import assert from "node:assert/strict";
import test from "node:test";

import { buildExportRequestPath, exportRollback } from "./exportApi.js";

test("queues the next version at the package resource with an encoded name", () => {
  assert.equal(
    buildExportRequestPath("101DK0040943E"),
    "datasets/101DK0040943E/exports?productSpecification=S-101"
  );
  assert.equal(
    buildExportRequestPath("101 DK/004?"),
    "datasets/101%20DK%2F004%3F/exports?productSpecification=S-101"
  );
});

test("Discard commits through the resolved package resource", async (t) => {
  const originalWindow = globalThis.window;
  globalThis.window = { setTimeout, clearTimeout };
  t.after(() => {
    if (originalWindow === undefined) delete globalThis.window;
    else globalThis.window = originalWindow;
  });
  t.mock.method(globalThis, "fetch", async (url, options) => {
    if (url === "/products/101DK0040943E") {
      return Response.json({
        Data: {
          Name: "101DK0040943E",
          PackageId: "build-id",
          Members: [{ DatasetName: "101DK0040943E", ProductSpecification: "S-101" }],
        },
      });
    }
    assert.equal(url, "/packages/101DK0040943E/discard");
    assert.deepEqual(JSON.parse(options.body), { packageId: "build-id" });
    assert.equal(options.method, "PUT");
    return new Response(null, { status: 204 });
  });
  assert.equal((await exportRollback("101DK0040943E")).status, 204);
});
