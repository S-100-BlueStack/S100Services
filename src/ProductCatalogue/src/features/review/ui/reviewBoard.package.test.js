import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { runInNewContext } from "node:vm";
import test from "node:test";
import { createHistoryActions } from "../../timeline/ui/historyAttempts.js";
import { createValidationFiles } from "../../validationViewer/ui/validationFiles.js";
import {
  appendWorkspaceDeliveries,
  appendWorkspaceHistory,
} from "../../timeline/ui/workspaceHistory.js";
import { appendValidationViewerAction } from "../../validationViewer/ui/validationViewerAction.js";
import { normalizeCandidateArtifacts } from "../../data/normalizers/productArtifact.js";
import { fetchCanonicalProductHistory } from "../../timeline/api/canonicalProductHistory.js";
import * as list from "../domain/reviewProductList.js";
import * as presentation from "./reviewContentPresentation.js";
import { appendIcEncReportViewerAction } from "../../icEncReportViewer/ui/icEncReportViewerAction.js";
import {
  getEncPackageStatusLabel,
  normalizeEncPackageStatus,
  normalizePackageDisplayStatus,
} from "../../dataSources/domain/encPackageStatus.js";
import { packageStatusColorConfig } from "../../../shared/config/colorsConfig.js";
import { loadReviewHistories } from "../services/reviewHistoryLoader.js";
import { createReviewPackageFixture, packageNames } from "../testSupport/reviewPackageFixture.js";

// Only the external Calcite registration is removed. The production board and
// History state renderers execute against an application-owned DOM contract.
class Element {
  children = [];
  dataset = {};
  attributes = {};
  textContent = "";
  style = { setProperty() {} };
  className = "";
  classList = {
    add: (...names) => {
      this.className += ` ${names.join(" ")}`;
    },
  };
  append(...children) {
    this.children.push(...children);
  }
  appendChild(child) {
    this.children.push(child);
    return child;
  }
  hasChildNodes() {
    return this.children.length > 0;
  }
  setAttribute(name, value) {
    this.attributes[name] = value;
  }
  addEventListener() {}
  querySelectorAll(selector) {
    return byClass(this, selector.slice(1));
  }
}
const document = {
  createElement: () => Object.assign(new Element(), { ownerDocument: document }),
  createDocumentFragment: () => new Element(),
};
const historySource = (
  await readFile(new URL("../../timeline/ui/productHistoryRenderers.js", import.meta.url), "utf8")
)
  .replace(/^import "[^"]+";\s*/gm, "")
  .replace(/export function/g, "function");
const historyRenderers = runInNewContext(
  `${historySource}\n({createProductHistoryBanner,createProductHistoryStateMessage,formatHistoryTimestamp});`,
  { document }
);
const indicatorSource = (
  await readFile(new URL("../../../shared/ui/packageStatusIndicator.js", import.meta.url), "utf8")
)
  .replace(/^import[\s\S]*?from "[^"]+";\s*/gm, "")
  .replace("export function", "function");
const createPackageStatusIndicator = runInNewContext(
  `${indicatorSource}\ncreatePackageStatusIndicator;`,
  {
    document,
    getEncPackageStatusLabel,
    normalizeEncPackageStatus,
    normalizePackageDisplayStatus,
    packageStatusColorConfig,
  }
);
const boardSource = (await readFile(new URL("reviewBoard.js", import.meta.url), "utf8"))
  .replace(/^import "[^"]+";\s*/gm, "")
  .replace(/^import[\s\S]*?from "[^"]+";\s*/gm, "")
  .replace("export function createReviewBoard", "function createReviewBoard");
const boardExports = runInNewContext(
  `${boardSource}\n({createReviewBoard,createCompactHistoryItem,getVisibleEventDetails});`,
  {
    document,
    ...list,
    ...presentation,
    ...historyRenderers,
    createPackageStatusIndicator,
    appendIcEncReportViewerAction,
    appendValidationViewerAction,
    createHistoryActions,
    appendWorkspaceHistory,
    appendWorkspaceDeliveries,
    createValidationFiles,
    getStatusName: (status) => ({ 5: "Hold", 11: "Ready For Distribution", 15: "Error" })[status],
    getStatusIdByName: (name) =>
      ({
        Error: 15,
        "Ready For Distribution": 11,
        Idle: 1,
      })[name] ?? null,
    applyProductStatusTone: (element, status) => {
      if (status !== null && status !== undefined) element.classList.add("pc-status-chip--colored");
    },
  }
);
const {
  createReviewBoard: createBoard,
  createCompactHistoryItem,
  getVisibleEventDetails,
} = boardExports;
const nodes = (node) => [node, ...node.children.flatMap(nodes)];
const byClass = (root, name) =>
  nodes(root).filter((node) => node.className.split(" ").includes(name));

test("board has one package column with two ordered member sections and one ordinary column", async () => {
  const h = createReviewPackageFixture();
  const products = await loadReviewHistories([...packageNames, "Simple A"], h.options);
  const items = list.createReviewProductItems([packageNames[0], "Simple A"]);
  const board = createBoard({
    productItems: items,
    enabledDatasetNames: items.map((item) => item.datasetName),
    products,
  });
  const columns = byClass(board, "pc-review-column");
  assert.equal(columns.length, 2);
  const indicators = byClass(columns[0], "pc-package-status-indicator");
  assert.equal(indicators.length, 1);
  assert.equal(indicators[0].textContent, "Package status: Error");
  assert.equal(byClass(columns[1], "pc-package-status-indicator").length, 0);
  const sections = byClass(columns[0], "pc-review-member");
  assert.deepEqual(
    sections.map((section) => section.dataset.reviewMemberKey),
    ["s101", "s57"]
  );
  assert.equal(byClass(columns[1], "pc-review-member").length, 0);
  assert.deepEqual(
    byClass(sections[0], "pc-review-member__status").map((node) => node.textContent),
    ["Ready For Distribution"]
  );
  assert.deepEqual(
    byClass(sections[1], "pc-review-member__edition").map((node) => node.textContent),
    ["Edition 7"]
  );
  assert.equal(
    byClass(sections[0], "pc-review-member__dataset-name")[0].textContent,
    packageNames[0]
  );
  assert.equal(
    byClass(sections[1], "pc-review-member__dataset-name")[0].textContent,
    packageNames[1]
  );
  assert.ok(
    byClass(sections[0], "pc-review-member__status")[0].className.includes(
      "pc-status-chip--colored"
    )
  );
  assert.equal(byClass(sections[0], "pc-review-member__meta")[0].children.length, 2);
  assert.equal(byClass(columns[0], "pc-review-column__meta").length, 0);
  assert.equal(byClass(columns[0], "pc-review-content-card").length, 6);
  assert.ok(
    byClass(columns[0], "pc-review-content-card").every((card) =>
      ["content", "empty", "unavailable", "failed"].includes(card.dataset.reviewContentState)
    )
  );
  assert.equal(byClass(columns[1], "pc-review-content-card").length, 3);
  for (const section of sections) {
    const headers = byClass(section, "pc-review-member__header");
    assert.equal(headers.length, 1);
    assert.equal(section.children[0], headers[0]);
    const identity = byClass(section, "pc-review-member__identity")[0];
    assert.deepEqual(identity.children, [
      byClass(section, "pc-review-member__title")[0],
      byClass(section, "pc-review-member__dataset-name")[0],
    ]);
    assert.deepEqual(headers[0].children, [
      identity,
      byClass(section, "pc-review-member__meta")[0],
    ]);
    assert.equal(byClass(headers[0], "pc-review-content-card").length, 0);
    assert.ok(
      byClass(section, "pc-review-content-card__status").some(
        (node) => node.textContent === "0 files"
      )
    );
    assert.ok(
      byClass(section, "pc-review-content-card__status").some(
        (node) => node.textContent === "0 events"
      )
    );
  }
  assert.equal(byClass(sections[1], "pc-review-member__status")[0].textContent, "Error");
  assert.equal(
    nodes(sections[0]).some((node) => node.textContent.startsWith("Message:")),
    false
  );
  assert.equal(
    nodes(sections[1]).filter((node) => node.textContent.startsWith("Message:"))[0]?.textContent,
    "Message: S-57 compilation failed"
  );
  const links = nodes(sections[1]).filter((node) => node.href);
  assert.equal(links.length, 1);
  assert.match(links[0].href, /\/artifact\/[^/]+\/download$/);
});

test("outer content and bulk toggles apply identically to both members without child controls", async () => {
  const h = createReviewPackageFixture();
  const products = await loadReviewHistories(packageNames, h.options);
  let items = list.createReviewProductItems([packageNames[0]]);
  items = list.toggleReviewProductContentType(items, items[0].id, "history", false);
  items = list.toggleAllReviewProductContentTypes(items, "ic-enc-reports", false);
  let board = createBoard({
    productItems: items,
    enabledDatasetNames: [packageNames[0]],
    products,
  });
  assert.equal(byClass(board, "pc-review-column").length, 1);
  assert.equal(byClass(board, "pc-review-content-card").length, 2);
  assert.ok(
    byClass(board, "pc-review-content-card").every(
      (node) => node.dataset.reviewContentType === "internal-validation-reports"
    )
  );
  items = list.toggleAllReviewProductContentTypes(items, "internal-validation-reports", false);
  board = createBoard({ productItems: items, enabledDatasetNames: [packageNames[0]], products });
  assert.equal(byClass(board, "pc-review-member").length, 2);
  assert.equal(byClass(board, "pc-review-content-card").length, 0);
  assert.equal(
    nodes(board).filter((node) => node.textContent === "No review content selected.").length,
    2
  );
  items = list.toggleReviewProductItem(items, items[0].id, false);
  board = createBoard({ productItems: items, enabledDatasetNames: [], products: [] });
  assert.equal(byClass(board, "pc-review-column").length, 0);
});

test("retained package refresh warning stays outside successful member presentation states", async () => {
  const h = createReviewPackageFixture();
  const [product] = await loadReviewHistories(packageNames, h.options);
  const items = list.createReviewProductItems([packageNames[0]]);
  const board = createBoard({
    productItems: items,
    enabledDatasetNames: [packageNames[0]],
    products: [{ ...product, refreshError: "Mapping rejected" }],
  });
  assert.equal(byClass(board, "pc-review-member").length, 2);
  assert.ok(nodes(board).some((node) => node.textContent === "Mapping rejected"));
  assert.equal(
    byClass(board, "pc-package-status-indicator")[0].textContent,
    "Package status: Error"
  );
  assert.equal(byClass(board, "pc-review-content-card").length, 6);
});

test("refreshing package A retains ordinary column DOM, scroll and disclosure state", async () => {
  const h = createReviewPackageFixture();
  const products = await loadReviewHistories([...packageNames, "Simple A"], h.options);
  products[1] = {
    ...products[1],
    history: {
      endpointAvailable: true,
      events: [
        {
          type: "status",
          title: "Stable history event",
          timestamp: "2026-10-01T12:00:00Z",
          details: [],
        },
      ],
    },
  };
  const items = list.createReviewProductItems([packageNames[0], "Simple A"]);
  const first = createBoard({
    productItems: items,
    enabledDatasetNames: items.map((item) => item.datasetName),
    products,
  });
  const columns = byClass(first, "pc-review-column");
  const ordinaryContent = byClass(columns[1], "pc-review-column__content")[0];
  const disclosure = byClass(columns[1], "pc-review-history-event")[0];
  ordinaryContent.scrollTop = 87;
  disclosure.open = true;
  h.controls.edition = 4;
  const [refreshed] = await loadReviewHistories([packageNames[0]], h.options);
  const next = createBoard({
    productItems: items,
    enabledDatasetNames: items.map((item) => item.datasetName),
    products: [refreshed, products[1]],
    previousBoard: first,
  });
  const nextColumns = byClass(next, "pc-review-column");
  assert.notEqual(nextColumns[0], columns[0]);
  assert.equal(nextColumns[1], columns[1]);
  assert.equal(byClass(nextColumns[1], "pc-review-column__content")[0].scrollTop, 87);
  assert.equal(byClass(nextColumns[1], "pc-review-history-event")[0], disclosure);
  assert.equal(disclosure.open, true);
});

test("Review hides redundant History record bounds while keeping event details", () => {
  const details = [
    { label: "Status", value: "Accepted" },
    { label: "From", value: "2026-01-01" },
    { label: "To", value: "Present" },
    { label: "Update", value: "2" },
    { label: "Owner", value: "User" },
    { label: "Edition", value: "4" },
  ];
  assert.deepEqual(
    Array.from(getVisibleEventDetails(details), (detail) => detail.label),
    ["Status", "Edition"]
  );
});

test("Review History uses explicit event presentation types for markers", () => {
  const common = {
    title: "Export: Failed",
    timestamp: "2026-11-01T09:00:00Z",
    details: [],
  };
  const outcomeNote = createCompactHistoryItem({
    ...common,
    type: "export",
    presentationType: "note",
  });
  assert.ok(outcomeNote.className.includes("pc-review-history-list__item--note"));
  assert.equal(
    byClass(outcomeNote, "pc-review-history-event__marker")[0].children[0].icon,
    "clock"
  );
  const successfulExport = createCompactHistoryItem({
    ...common,
    type: "export",
    presentationType: "export",
  });
  assert.equal(
    byClass(successfulExport, "pc-review-history-event__marker")[0].children[0].icon,
    "upload"
  );
  const transition = createCompactHistoryItem({ ...common, type: "status" });
  assert.equal(
    byClass(transition, "pc-review-history-event__marker")[0].children[0].icon,
    "information"
  );
});

test("Review status history icons use actual ProductState results when known", () => {
  const row = (value) =>
    createCompactHistoryItem({
      type: "status",
      timestamp: "2026-11-01T09:00:00Z",
      title: "Status changed",
      details: [{ label: "New status", value }],
    });
  const icon = (value) =>
    byClass(row(value), "pc-review-history-event__marker")[0].children[0].icon;
  assert.equal(icon("Error"), "x-circle");
  assert.equal(icon("Ready For Distribution"), "check");
  assert.equal(icon("Idle"), "clock");
  assert.equal(icon("Unknown backend state"), "information");
  assert.equal(icon("15"), "x-circle");
});

test("Review renders IC-ENC report downloads with exact member and revision metadata", async () => {
  const h = createReviewPackageFixture();
  h.records[0].Kind = "IcEncReport";
  h.records[0].Id = "10000000-0000-4000-8000-000000000001";
  h.records[0].Url = `/artifact/${h.records[0].Id}/download`;
  const products = await loadReviewHistories(packageNames, h.options);
  const items = list.createReviewProductItems([packageNames[0]]);
  const board = createBoard({
    productItems: items,
    enabledDatasetNames: [packageNames[0]],
    products,
  });
  const sections = byClass(board, "pc-review-member");
  const icEncCards = sections.map((section) =>
    byClass(section, "pc-review-content-card").find(
      (card) => card.dataset.reviewContentType === "ic-enc-reports"
    )
  );
  assert.equal(icEncCards.length, 2);
  assert.equal(icEncCards[0].dataset.reviewContentState, "content");
  assert.equal(icEncCards[1].dataset.reviewContentState, "empty");
  const links = nodes(icEncCards[0]).filter((node) => node.href);
  assert.equal(links.length, 1);
  assert.match(links[0].href, /artifact/);
  const actions = byClass(icEncCards[0], "pc-validation-viewer-action");
  assert.equal(actions.length, 1);
  assert.equal(actions[0].dataset.icEncReportKey, links[0].href);
  assert.equal(byClass(icEncCards[1], "pc-validation-viewer-action").length, 0);
  assert.equal(
    byClass(icEncCards[0], "pc-review-content-card__artifact-revision")[0].textContent,
    "Revision ID: current"
  );
  assert.equal(byClass(icEncCards[1], "pc-review-content-card__artifact-revision").length, 0);
});

test("Review shows Hold and neutral Unknown with same-member diagnostic text", async () => {
  const h = createReviewPackageFixture();
  h.controls.memberStates = [
    { Status: "5", ErrorMessage: "Awaiting operator" },
    { Status: 99, ErrorMessage: null },
  ];
  const products = await loadReviewHistories([packageNames[1]], h.options);
  const board = createBoard({
    productItems: list.createReviewProductItems([packageNames[0]]),
    enabledDatasetNames: [packageNames[0]],
    products,
  });
  const chips = byClass(board, "pc-review-member__status");
  assert.deepEqual(
    chips.map((chip) => chip.textContent),
    ["Hold", "Unknown"]
  );
  assert.equal(chips[1].className.includes("pc-status-chip--colored"), false);
  assert.deepEqual(
    nodes(board)
      .filter((node) => node.textContent.startsWith("Message:"))
      .map((node) => node.textContent),
    ["Message: Awaiting operator"]
  );
});

test("the workspace package indicator displays every aggregate label, including zero", () => {
  const labels = [
    [0, "Idle"],
    [2, "Ready"],
    [3, "InTransit"],
    [4, "Error"],
    [5, "Hold"],
    [undefined, "Unknown"],
    [99, "Unknown"],
  ];
  for (const [value, label] of labels) {
    assert.equal(createPackageStatusIndicator(value).textContent, `Package status: ${label}`);
  }
});

test("canonical Review renders failed steps, deliveries and exact candidate report actions", async (t) => {
  const previous = globalThis.document;
  globalThis.document = document;
  t.after(() => {
    globalThis.document = previous;
  });
  const products = await loadReviewHistories(packageNames, createReviewPackageFixture().options);
  const [product] = products;
  const [member] = product.members;
  const candidate = {
    candidateId: "11111111-1111-1111-1111-111111111111",
    productId: "22222222-2222-2222-2222-222222222222",
    packageId: "33333333-3333-3333-3333-333333333333",
    edition: 4,
    update: 2,
    deliveries: [],
  };
  const atUtc = "2026-12-01T10:00:00Z";
  candidate.deliveries.push({
    deliveryId: "55555555-5555-5555-5555-555555555555",
    jobId: "66666666-6666-6666-6666-666666666666",
    candidateId: candidate.candidateId,
    state: "Absent",
    mode: "Simulation",
    reservedAtUtc: atUtc,
  });
  const history = await fetchCanonicalProductHistory(member.datasetName, {
    productId: candidate.productId,
    specification: "S-101",
    get: async () => ({
      candidates: [candidate],
      events: [
        {
          ...candidate,
          eventId: 1,
          operation: "ExportDataset.Succeeded",
          status: "Exported",
          atUtc,
        },
        { ...candidate, eventId: 2, operation: "ValidateDataset.Failed", status: "Error", atUtc },
      ],
    }),
  });
  const files = normalizeCandidateArtifacts(
    [
      {
        artifactId: "44444444-4444-4444-4444-444444444444",
        candidateId: candidate.candidateId,
        fileName: "report.vld",
        kind: "ValidationReport",
        bytes: 42,
        sha256: "a".repeat(64),
        createdAtUtc: atUtc,
      },
    ],
    member.datasetName
  );
  history.attempts[0].files.push(...files);
  const diagnostics = ["summary.json", "shapes.zip"].map((suffix, index) => ({
    ...files[0],
    id: String(index + 7).repeat(8) + "-1111-1111-1111-111111111111",
    kind: "ValidationDiagnostic",
    fileName: `product-validation-${suffix}`,
    url: `/artifacts/${index}/download`,
  }));
  Object.assign(member, {
    history,
    lifecycleLabel: "Error",
    edition: 4,
    update: 2,
    validationArtifacts: [...diagnostics, ...files],
  });
  product.packageLabel = "Hold · Error";
  product.displayPackageStatus = 5;
  const board = createBoard({
    productItems: list.createReviewProductItems([packageNames[0]]),
    enabledDatasetNames: [packageNames[0]],
    products,
  });
  assert.equal(
    byClass(board, "pc-package-status-indicator")[0].textContent,
    "Package status: Hold · Error"
  );
  const [section] = byClass(board, "pc-review-member");
  assert.equal(
    byClass(section, "pc-review-member__edition")[0].textContent,
    "Edition 4 · Update 2"
  );
  const events = byClass(section, "pc-review-history-event");
  assert.equal(events.length, 1);
  assert.equal(events[0].open, true);
  assert.ok(nodes(events[0]).some((node) => node.textContent.includes("Dataset exported")));
  const cards = byClass(section, "pc-review-content-card");
  const [group] = byClass(section, "pc-validation-files");
  assert.equal(group.children.length, 1);
  assert.equal(byClass(group, "pc-validation-files__row").length, 3);
  assert.equal(byClass(group, "pc-validation-viewer-action").length, 1);
  assert.deepEqual(
    nodes(group)
      .filter((node) => node.href)
      .map((node) => node.download),
    ["report.vld", "product-validation-summary.json", "product-validation-shapes.zip"]
  );
  const reports = cards.find((card) => card.dataset.reviewContentType === "ic-enc-reports");
  assert.equal(byClass(reports, "pc-icenc-history").length, 1);
  assert.equal(byClass(section, "pc-icenc-history").length, 1);
  const actions = byClass(section, "pc-history-files");
  assert.equal(actions.length, 1);
  assert.equal(byClass(actions[0], "pc-validation-viewer-action").length, 1);
});
