import test from "node:test";
import assert from "node:assert/strict";
import { createCatalogueClient } from "./catalogueClient.js";
import { createCatalogueService } from "./catalogueService.js";
import { normalizePackageSearchQuery } from "./packageSearch.js";
import { severityLabel } from "../domain/severity.js";

function page(fields = {}) {
  return {
    page: 1,
    pageSize: 25,
    totalCount: 0,
    totalPages: 0,
    items: [],
    appliedQuery: "",
    ...fields,
  };
}

function item(id, fields = {}) {
  return {
    id,
    category: "NM",
    assignmentStatus: "notAssigned",
    hasPipeline: false,
    pipelineBindings: [],
    ...fields,
  };
}

function fixture(payload) {
  const calls = [];
  const catalogue = createCatalogueService(
    createCatalogueClient({
      baseUrl: "/catalogue/api",
      credentials: "include",
      fetchImpl: async (url, options) => {
        calls.push({ url: new URL(url, "https://example.test"), options });
        return new Response(typeof payload === "string" ? payload : JSON.stringify(payload), {
          headers: { "content-type": "application/json" },
        });
      },
    })
  );
  return { catalogue, calls };
}

test("browse opts into explicit empty q while no-q callers and other empty parameters are unchanged", async () => {
  const { catalogue, calls } = fixture(page());
  const result = await catalogue.packages({ q: "", category: "" });
  assert.equal(result.appliedQuery, "");
  assert.equal(result.total, 0);
  assert.equal("appliedQuery" in (await catalogue.packages({ category: "" })), false);
  assert.equal(calls[0].url.pathname, "/catalogue/api/v1/packages");
  assert.deepEqual(
    calls.map(({ url }) => url.search),
    ["?page=1&pageSize=25&q=", "?page=1&pageSize=25"]
  );
});

test("literal Danish input and punctuation are encoded once with authoritative page and filters", async () => {
  const term = "Ærø & Sø  +/#? 😀\uFEFF";
  const q = `\u2002\u2028${term}\u3000\u00A0`;
  const { catalogue, calls } = fixture(
    page({
      page: 3,
      totalCount: 31,
      totalPages: 2,
      appliedQuery: term,
    })
  );
  const { signal } = new AbortController();
  const result = await catalogue.packages({
    page: 2,
    category: "NM",
    assignmentStatus: "discarded",
    q,
    signal,
  });
  assert.deepEqual(result, { items: [], page: 2, pageSize: 25, total: 31, appliedQuery: term });
  assert.deepEqual(Object.fromEntries(calls[0].url.searchParams), {
    page: "3",
    pageSize: "25",
    category: "NM",
    assignmentStatus: "discarded",
    q,
  });
  assert.equal(calls.length, 1);
  assert.equal(calls[0].options.signal, signal);
  assert.equal(calls[0].options.credentials, "include");
});

test("validation caps raw UTF-16 length, rejects invalid Unicode and controls, and matches .NET Trim", async () => {
  const outer = " \u00A0\u1680\u2000\u200A\u2028\u2029\u202F\u205F\u3000";
  assert.equal(normalizePackageSearchQuery(outer), "");
  assert.equal(normalizePackageSearchQuery(`${outer}\uFEFFe\u0301${outer}`), "\uFEFFe\u0301");
  assert.equal(normalizePackageSearchQuery("😀".repeat(100)).length, 200);
  const { catalogue, calls } = fixture(page());
  for (const q of [
    null,
    1,
    " ".repeat(201),
    "😀".repeat(101),
    "\r",
    "\t",
    "\x00",
    "\x7F",
    "\x85",
    "\x9F",
    "\uD800x",
    "\uDC00",
  ]) {
    await assert.rejects(catalogue.packages({ q }), { kind: "validation" });
  }
  assert.equal(calls.length, 0);
});

test("missing, wrong-type or nonmatching acknowledgment fails closed for empty or nonempty q", async () => {
  for (const q of ["", "Harbour"]) {
    const { catalogue, calls } = fixture(page({ appliedQuery: undefined }));
    await assert.rejects(catalogue.packages({ q }), { kind: "unsupported" });
    assert.equal(calls.length, 1);
  }
  for (const appliedQuery of [null, false, 0, {}, [], "harbour", " Harbour "]) {
    const { catalogue } = fixture(page({ appliedQuery }));
    await assert.rejects(catalogue.packages({ q: "Harbour" }), { kind: "contract" });
  }
  await assert.rejects(
    fixture(page({ appliedQuery: "unexpected" })).catalogue.packages({ q: "" }),
    {
      kind: "contract",
    }
  );
});

test("search rejects malformed bounds, partial pages, duplicate or unordered identities and invalid summaries", async () => {
  const results = (...items) => page({ items, totalCount: items.length, totalPages: 1 });
  for (const value of [
    null,
    page({ items: {} }),
    page({ page: 2 }),
    page({ pageSize: 24 }),
    page({ totalCount: -1 }),
    page({ totalCount: "9007199254740993" }),
    page({ totalPages: 1 }),
    page({ totalCount: 2, totalPages: 1, items: [item("A")] }),
    results(item("A"), item("A")),
    results(item("B"), item("A")),
    results(item(" ")),
    results(item("A", { assignmentStatus: undefined })),
    results(item("A", { assignmentStatus: "assigned" })),
    results(item("A", { assignmentStatus: "archived" })),
    results(item("A", { hasPipeline: true, pipelineBindings: null })),
    results(
      item("A", {
        assignmentStatus: "assigned",
        hasPipeline: true,
        pipelineBindings: [
          { id: "same", pipelineId: "A" },
          { id: "same", pipelineId: "B" },
        ],
      })
    ),
  ]) {
    const { catalogue, calls } = fixture(value);
    await assert.rejects(catalogue.packages({ q: "" }), { kind: "contract" });
    assert.equal(calls.length, 1);
  }
});

test("authoritative status and category must agree with the requested filters", async () => {
  const { catalogue } = fixture(
    page({
      items: [item("A", { assignmentStatus: "discarded" })],
      totalCount: 1,
      totalPages: 1,
    })
  );
  await assert.rejects(catalogue.packages({ q: "", category: "nm" }), { kind: "contract" });
  await assert.rejects(catalogue.packages({ q: "", assignmentStatus: "assigned" }), {
    kind: "contract",
  });
  assert.equal(
    (await catalogue.packages({ q: "", assignmentStatus: "discarded" })).items[0].status,
    "Discarded"
  );
});

test("raw uint64 values stay exact and metadata matches need no browser text filter", async () => {
  const terms = ["0", "9007199254740993", "18446744073709551615", "null"];
  const items = ["A", "B", "C", "D"].map((id) =>
    item(id, {
      severity: "replace-me",
      metaData: { shortId: "Different label", source: "Søkilde" },
    })
  );
  const body = JSON.stringify(
    page({
      items,
      totalCount: 4,
      totalPages: 1,
      appliedQuery: "Søkilde",
    })
  ).replace(/"replace-me"/g, () => terms.shift());
  const { catalogue } = fixture(body);
  const result = await catalogue.packages({ q: "Søkilde" });
  assert.deepEqual(
    result.items.map(({ severity }) => severity),
    ["0", "9007199254740993", "18446744073709551615", null]
  );
  assert.deepEqual(
    result.items.map(({ severity }) => severityLabel(severity)),
    ["Severity 0", "Severity 9007199254740993", "Not prioritized", "Unspecified"]
  );
});

test("failed search transport preserves HTTP and network errors without a fallback read", async () => {
  for (const status of [400, 401, 403, 503, 0]) {
    let calls = 0;
    const catalogue = createCatalogueService(
      createCatalogueClient({
        fetchImpl: async () => {
          calls++;
          if (!status) throw new Error("Offline");
          return new Response(null, { status });
        },
      })
    );
    await assert.rejects(catalogue.packages({ q: "harbour" }), {
      status,
      kind: status ? "http" : "network",
    });
    assert.equal(calls, 1);
  }
});
