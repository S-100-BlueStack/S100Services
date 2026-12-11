import assert from "node:assert/strict";
import test from "node:test";
import { createCatalogueService } from "../../../shared/api/catalogueService.js";
import { bindingCommentKey } from "../../../shared/api/bindingComments.js";
import { createJobList } from "./jobList.js";
import { createPackageHistoryList } from "./createPackageHistory.js";
import { createJobsOverlay } from "../../../app/ui/createJobsOverlay.js";
import { createWorkflowNavigation } from "../../../app/ui/createWorkflowNavigation.js";
import { createJobsPanelActions } from "../../../app/ui/createJobsPanelActions.js";
import { createDraftNavigation } from "../../assignmentPage/ui/confirmDraftNavigation.js";
import { createLiveAssignmentServices } from "../../assignments/services/liveAssignmentServices.js";
import { createAssignmentSession } from "../../assignments/state/createAssignmentSession.js";
import { subscribeToNotices } from "../../notices/services/noticeService.js";
import {
  countOutstandingJobsByWorkspace,
  projectPackageOverview,
} from "../domain/packageScopeFilter.js";
import { createJobStore } from "../state/jobStore.js";

class TestElement {
  constructor(tagName) {
    this.tagName = tagName;
    this.children = [];
    this.parent = null;
    this.dataset = {};
    this.listeners = new Map();
    this.attributes = new Map();
    this.style = {};
    this.className = "";
    this.textContent = "";
    this.classes = new Set();
    this.classList = {
      add: (name) => this.classes.add(name),
      remove: (name) => this.classes.delete(name),
      contains: (name) => this.classes.has(name) || this.className.split(" ").includes(name),
      toggle: (name, forced) => {
        if (forced) this.classes.add(name);
        else this.classes.delete(name);
      },
    };
  }

  append(...children) {
    for (const child of children) child.parent = this;
    this.children.push(...children);
  }

  appendChild(child) {
    this.append(child);
    return child;
  }

  get firstElementChild() {
    return this.children[0] ?? null;
  }

  get lastElementChild() {
    return this.children.at(-1) ?? null;
  }

  get nextElementSibling() {
    return this.parent?.children[this.parent.children.indexOf(this) + 1] ?? null;
  }

  insertBefore(child, next) {
    child.remove();
    child.parent = this;
    this.children.splice(next ? this.children.indexOf(next) : this.children.length, 0, child);
  }

  remove() {
    if (!this.parent) return;
    this.parent.children.splice(this.parent.children.indexOf(this), 1);
    this.parent = null;
  }

  replaceChildren(...children) {
    this.children = [];
    this.append(...children);
  }

  contains(other) {
    return this === other || this.children.some((child) => child.contains(other));
  }

  closest(selector) {
    let node = this;
    while (node) {
      if (selector === "[data-job-focus]" && node.dataset.jobFocus) return node;
      if (selector === '[data-job-focus="comments"]' && node.dataset.jobFocus === "comments") {
        return node;
      }
      if (selector === "[data-job-id]" && node.dataset.jobId) return node;
      if (selector === "details:not([open])" && node.tagName === "details" && !node.open) {
        return node;
      }
      node = node.parent;
    }
    return null;
  }

  matches(selector) {
    return selector === ":focus-visible" && this.focusVisible === true;
  }

  setAttribute(name, value) {
    this.attributes.set(name, String(value));
  }

  getAttribute(name) {
    return this.attributes.get(name) ?? null;
  }

  removeAttribute(name) {
    this.attributes.delete(name);
  }

  addEventListener(name, listener) {
    const existing = this.listeners.get(name) ?? [];
    this.listeners.set(name, [...existing, listener]);
  }

  removeEventListener(name, listener) {
    this.listeners.set(name, this.listeners.get(name)?.filter((item) => item !== listener) ?? []);
  }

  dispatchEvent(event) {
    for (const listener of this.listeners.get(event.type) ?? []) listener(event);
    return true;
  }

  querySelectorAll(selector) {
    if (selector === "[data-job-details-id]")
      return descendants(this).filter((element) => element.dataset.jobDetailsId);
    if (selector === "[data-job-id]")
      return descendants(this).filter((element) => element.dataset.jobId);
    if (selector === '[data-job-focus="comments"]')
      return descendants(this).filter((element) => element.dataset.jobFocus === "comments");
    if (selector === "[data-job-focus]")
      return descendants(this).filter((element) => element.dataset.jobFocus);
    return [];
  }

  focus() {
    this.focused = true;
    if (globalThis.document) globalThis.document.activeElement = this;
  }

  getBoundingClientRect() {
    if (this.rect) return this.rect;
    if (this.classList.contains("data-catalogue-jobs-overlay")) {
      return { left: 0, right: 500, top: 0, bottom: 550 };
    }
    if (this.classList.contains("data-catalogue-overlay-panel__header")) {
      return { bottom: 42 };
    }
    return { left: 336, right: 360, top: 140, bottom: 164 };
  }

  showModal() {
    this.open = true;
  }

  close() {
    this.open = false;
  }

  showPopover() {
    this.topLayerOpen = true;
    this.offsetWidth = 250;
    this.offsetHeight = 140;
  }

  hidePopover() {
    this.topLayerOpen = false;
  }

  scrollIntoView() {}
}

function descendants(root) {
  return root.children.flatMap((child) => [child, ...descendants(child)]);
}

function findByClass(root, name) {
  return descendants(root).filter((element) => element.classList.contains(name));
}

function findByTag(root, tag) {
  return descendants(root).filter((element) => element.tagName === tag);
}

function elementText(root) {
  return [root.textContent, ...root.children.map(elementText)].join(" ");
}

function assertRefreshIconButton(root, { disabled = false, hidden = false } = {}) {
  const buttons = findByClass(root, "job-list__refresh-button");
  assert.equal(buttons.length, 1);
  assert.equal(buttons[0].tagName, "button");
  assert.equal(buttons[0].type, "button");
  assert.equal(
    buttons[0].attributes.get("aria-label"),
    disabled ? "Refreshing Packages" : "Refresh Packages"
  );
  assert.equal(buttons[0].title, disabled ? "Refreshing Packages" : "Refresh Packages");
  assert.equal(buttons[0].disabled, disabled);
  assert.equal(buttons[0].hidden, hidden);
  assert.equal(buttons[0].textContent, "");
  assert.equal(findByTag(buttons[0], "calcite-icon")[0].icon, "refresh");
  assert.equal(findByTag(buttons[0], "calcite-icon")[0].attributes.get("aria-hidden"), "true");
  return buttons[0];
}

function withDocument(run) {
  const oldDocument = globalThis.document;
  const oldWindow = globalThis.window;
  globalThis.document = { createElement: (name) => new TestElement(name) };
  globalThis.window = { requestAnimationFrame: (callback) => callback() };
  try {
    return run();
  } finally {
    globalThis.document = oldDocument;
    globalThis.window = oldWindow;
  }
}

function fixture(source) {
  const job = {
    id: '["package","enc","east"]',
    source,
    title: source === "live" ? "NM1000 · Harbour notice" : "Mock survey",
    packageId: "package",
    shortId: "NM1000",
    packageTitle: "Harbour notice",
    pipelineName: "ENC",
    workspaceName: "Eastern Denmark",
    severity: "9007199254740993",
    status: "todo",
    priority: "high",
    relatedAoiIds: ["ao1"],
    createdAt: "2026-10-01T00:00:00Z",
    deadline: null,
  };
  const snapshot = { jobs: [job], isLoading: false, error: null };
  return {
    job,
    store: {
      getSnapshot: () => snapshot,
      subscribe(listener) {
        listener(snapshot);
        return () => {};
      },
    },
  };
}

test("Live Jobs list uses contextual shortId cards without redundant expansion controls", () => {
  withDocument(() => {
    const { store } = fixture("live");
    const view = createJobList({ store, sourceMode: "live" });
    const card = findByClass(view.element, "job-card")[0];
    assert.equal(card.classList.contains("job-card--live"), true);
    const statusGroup = findByClass(card, "job-card__actions")[0];
    assert.equal(statusGroup.attributes.get("role"), "group");
    assert.equal(statusGroup.attributes.get("aria-label"), "Update Package status");
    assert.deepEqual(
      findByTag(statusGroup, "calcite-button").map((button) => button.textContent),
      ["Done", "No update"]
    );
    assert.equal(findByClass(view.element, "job-card__expand-action").length, 0);
    assert.equal(findByClass(view.element, "job-card__details-action").length, 1);
    assert.equal(findByClass(view.element, "job-card__title")[0].textContent, "NM1000");
    assert.equal(
      findByClass(view.element, "job-card__context")[0].textContent,
      "ENC / Eastern Denmark"
    );
    assert.equal(findByClass(view.element, "job-card__date-chip").length, 0);
    assert.equal(findByClass(view.element, "job-card__actions").length, 1);
    assert.equal(findByClass(view.element, "job-list__count")[0].textContent, "1 Package");
    assert.equal(
      findByTag(view.element, "calcite-button").filter((e) => e.textContent === "Expand all")
        .length,
      0
    );
    const assignmentLinks = findByClass(card, "job-card__assignment-link");
    assert.equal(assignmentLinks.length, 1);
    assert.equal(assignmentLinks[0].tagName, "a");
    assert.equal(assignmentLinks[0].href, "/assignments/packages/package");
    assert.equal(assignmentLinks[0].target, "_blank");
    assert.equal(assignmentLinks[0].rel, "noopener noreferrer");
    assert.equal(
      assignmentLinks[0].attributes.get("aria-label"),
      "Open Package assignment for NM1000 in new tab"
    );
    assert.equal(findByTag(assignmentLinks[0], "calcite-icon")[0].icon, "launch");
    assert.equal(card.dataset.jobId, '["package","enc","east"]');
    view.destroy();
  });
});

test("Package shortcut keeps the base path and excludes missing or invalid identities", () => {
  const originalLocation = globalThis.location;
  globalThis.location = { pathname: "/catalogue/" };
  try {
    withDocument(() => {
      const { store, job } = fixture("live");
      job.packageId = "opaque/id?x=1";
      const view = createJobList({ store, sourceMode: "live" });
      const link = findByClass(view.element, "job-card__assignment-link")[0];
      assert.equal(link.href, "/catalogue/assignments/packages/opaque%2Fid%3Fx%3D1");
      view.destroy();

      job.packageId = "";
      const noIdView = createJobList({ store, sourceMode: "live" });
      assert.equal(findByClass(noIdView.element, "job-card__assignment-link").length, 0);
      noIdView.destroy();

      job.packageId = "\uD800";
      const invalidView = createJobList({ store, sourceMode: "live" });
      assert.equal(findByClass(invalidView.element, "job-card__assignment-link").length, 0);
      invalidView.destroy();
    });
  } finally {
    if (originalLocation === undefined) delete globalThis.location;
    else globalThis.location = originalLocation;
  }
});

test("Different contextual Jobs link to the same canonical Package assignment", () => {
  withDocument(() => {
    const { job } = fixture("live");
    const sibling = {
      ...job,
      id: '["package","paper","west"]',
      pipelineName: "Paper Charts",
      workspaceName: "Western Denmark",
    };
    const snapshot = { jobs: [job, sibling], isLoading: false, error: null };
    const store = {
      getSnapshot: () => snapshot,
      subscribe(listener) {
        listener(snapshot);
        return () => {};
      },
    };
    const view = createJobList({ store, sourceMode: "live" });
    assert.deepEqual(
      findByClass(view.element, "job-card__assignment-link").map((link) => link.href),
      ["/assignments/packages/package", "/assignments/packages/package"]
    );
    const groups = findByClass(view.element, "job-list__package-group");
    assert.equal(groups.length, 1);
    assert.equal(findByClass(view.element, "job-list__count")[0].textContent, "1 Package");
    assert.equal(groups[0].open, true);
    assert.equal(findByClass(groups[0], "job-list__package-title")[0].textContent, "NM1000");
    assert.equal(findByClass(groups[0], "job-list__package-meta")[0].textContent, "2 workstreams");
    assert.deepEqual(
      findByClass(groups[0], "job-card__title").map((node) => node.textContent),
      ["ENC / Eastern Denmark", "Paper Charts / Western Denmark"]
    );
    assert.equal(findByClass(groups[0], "job-card__actions").length, 2);
    assert.equal(findByClass(groups[0], "job-card__context").length, 0);
    view.destroy();
  });
});

test("a Package in two Workspaces of one Pipeline has concise Workspace metadata", () => {
  withDocument(() => {
    const { job } = fixture("live");
    const sibling = {
      ...job,
      id: '["package","enc","west"]',
      pipelineId: "enc",
      workspaceId: "west",
      workspaceName: "Western Denmark",
      status: "todo",
    };
    const snapshot = {
      jobs: [{ ...job, pipelineId: "enc", workspaceId: "east" }, sibling],
      isLoading: false,
      error: null,
    };
    const store = {
      getSnapshot: () => snapshot,
      subscribe(listener) {
        listener(snapshot);
        return () => {};
      },
    };
    const view = createJobList({ store, sourceMode: "live" });
    try {
      const groups = findByClass(view.element, "job-list__package-group");
      assert.equal(groups.length, 1);
      assert.equal(findByClass(groups[0], "job-list__package-meta")[0].textContent, "2 workspaces");
      assert.equal(
        findByClass(groups[0], "job-card").length,
        2,
        "both contextual Jobs remain independently actionable"
      );
    } finally {
      view.destroy();
    }
  });
});

test("Live Job Details show unique context and editable status without duplicate facts", () => {
  withDocument(() => {
    const { store } = fixture("live");
    const view = createJobList({ store, sourceMode: "live" });
    const detailsAction = findByClass(view.element, "job-card__details-action")[0];
    detailsAction.dispatchEvent({ type: "click" });

    const details = findByClass(view.element, "job-details")[0];
    assert.equal(details.focused, true);
    assert.equal(details.classList.contains("job-details--live"), true);
    assert.equal(findByClass(view.element, "job-details__header--live").length, 1);
    assert.equal(findByClass(view.element, "job-details__header-actions").length, 0);
    assert.equal(findByClass(view.element, "job-details__title")[0].textContent, "NM1000");
    assert.equal(
      findByClass(view.element, "job-details__package-title")[0].textContent,
      "Harbour notice"
    );
    assert.equal(findByClass(view.element, "job-details__status")[0].textContent, "Open");
    assert.equal(
      findByClass(view.element, "job-card__priority")[0].textContent,
      "Severity 9007199254740993"
    );
    const facts = findByClass(view.element, "job-details__fact-label").map(
      (item) => item.textContent
    );
    assert.deepEqual(facts, ["Workstream", "Created"]);
    assert.equal(findByClass(view.element, "job-details__hint").length, 0);
    assert.deepEqual(
      findByClass(view.element, "job-details__section-title").map((item) => item.textContent),
      ["History"]
    );
    assert.equal(findByClass(view.element, "job-details__aoi-list").length, 0);
    assert.equal(findByClass(view.element, "job-status-button").length, 2);
    assert.ok(!elementText(view.element).includes('["package","enc","east"]'));

    view.showJobListFromDetails();
    assert.equal(findByClass(view.element, "job-card").length, 1);
    view.destroy();
  });
});

test("severity zero uses Highest priority in live chips with the exact value available", () => {
  withDocument(() => {
    for (const [source, severity, label] of [
      ["live", "0", "Highest priority"],
      ["live", "18446744073709551615", "Not prioritized"],
      ["live", null, "Unspecified"],
      ["mock", "0", "HIGH"],
    ]) {
      const { store, job } = fixture(source);
      job.severity = severity;
      const view = createJobList({ store, sourceMode: source });
      try {
        const badge = findByClass(view.element, "job-card__priority")[0];
        assert.equal(badge.textContent, label);
        const exact = findByClass(badge, "visually-hidden");
        if (label === "Highest priority") {
          assert.equal(badge.title, "Severity 0");
          assert.equal(exact[0].textContent.trim(), "(Severity 0)");
        } else assert.equal(exact.length, 0);
      } finally {
        view.destroy();
      }
    }
  });
});

test("Packages header Refresh is list-only and retains its identity after Back", () => {
  withDocument(() => {
    for (const source of ["live", "mock"]) {
      const { store, job } = fixture(source);
      const overlay = createJobsOverlay({ jobStore: store, sourceMode: source });
      const original = assertRefreshIconButton(overlay.element);
      original.focus();
      void overlay.showJobDetails({ jobId: job.id });
      assert.equal(assertRefreshIconButton(overlay.element, { hidden: true }), original);
      assert.notEqual(globalThis.document.activeElement, original);
      findByClass(overlay.element, "data-catalogue-overlay-panel__back")[0].dispatchEvent({
        type: "click",
      });
      assert.equal(assertRefreshIconButton(overlay.element), original);
      overlay.destroy();
    }
  });
});

test("Busy Packages header Refresh remains disabled with an accessible label", () => {
  withDocument(() => {
    const { store } = fixture("live");
    const getSnapshot = store.getSnapshot;
    store.getSnapshot = () => ({ ...getSnapshot(), isLoading: true });
    store.subscribe = (listener) => {
      listener(store.getSnapshot());
      return () => {};
    };
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live" });
    assertRefreshIconButton(overlay.element, { disabled: true });
    overlay.destroy();
  });
});

test("Missing Package details retain Back and error-only Retry without header Refresh", () => {
  withDocument(() => {
    const { store } = fixture("live");
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live" });
    void overlay.showJobDetails({ jobId: "missing-job" });
    assert.equal(findByClass(overlay.element, "job-list__state--error").length, 1);
    assertRefreshIconButton(overlay.element, { hidden: true });
    const back = findByClass(overlay.element, "data-catalogue-overlay-panel__back")[0];
    assert.equal(back.hidden, false);
    const retry = findByClass(
      overlay.packageInformationElement,
      "dc-package-information-panel__retry"
    )[0];
    assert.equal(retry.hidden, false);
    back.dispatchEvent({ type: "click" });
    assertRefreshIconButton(overlay.element);
    overlay.destroy();
  });
});

test("Mock Jobs retain expansion, AOI details and existing map actions", () => {
  withDocument(() => {
    const { store } = fixture("mock");
    const view = createJobList({ store, sourceMode: "mock" });
    assert.equal(findByClass(view.element, "job-card__expand-action").length, 1);
    assert.equal(
      findByTag(view.element, "calcite-button").filter((e) => e.textContent === "Expand all")
        .length,
      1
    );
    const detailsAction = findByClass(view.element, "job-card__details-action")[0];
    detailsAction.dispatchEvent({ type: "click" });
    assert.equal(findByClass(view.element, "job-details__title")[0].textContent, "Mock survey");
    assert.equal(
      findByTag(view.element, "calcite-button").filter((e) => e.textContent === "Focus map").length,
      1
    );
    assert.equal(findByClass(view.element, "job-details__aoi-item").length, 1);
    assert.equal(findByClass(view.element, "job-card__assignment-link").length, 0);
    assert.equal(findByClass(view.element, "job-details--live").length, 0);
    assert.equal(findByClass(view.element, "job-details__header--live").length, 0);
    assert.equal(findByClass(view.element, "job-details__header-actions").length, 1);
    assert.ok(
      findByClass(view.element, "job-details__fact-label").some(
        (e) => e.textContent === "Package ID"
      )
    );
    view.destroy();
  });
});

test("Optional live metadata cannot create placeholder dates or fabricated Package titles", () => {
  withDocument(() => {
    const { store, job } = fixture("live");
    job.shortId = null;
    job.packageTitle = null;
    job.createdAt = null;
    const view = createJobList({ store, sourceMode: "live" });
    assert.equal(findByClass(view.element, "job-card__title")[0].textContent, "package");
    findByClass(view.element, "job-card__details-action")[0].dispatchEvent({ type: "click" });
    assert.equal(findByClass(view.element, "job-details__title")[0].textContent, "package");
    assert.equal(findByClass(view.element, "job-details__package-title").length, 0);
    assert.deepEqual(
      findByClass(view.element, "job-details__fact-label").map((item) => item.textContent),
      ["Workstream"]
    );
    view.destroy();
  });
});

test("Initial Jobs error provides an accessible Retry that invokes one new read", () => {
  withDocument(() => {
    let reads = 0;
    const errorState = {
      jobs: [],
      isLoading: false,
      error: { message: "Workspace catalogue unavailable" },
    };
    const store = {
      getSnapshot: () => errorState,
      subscribe(listener) {
        listener(errorState);
        return () => {};
      },
      loadJobs() {
        reads++;
        return Promise.resolve({ ok: false, error: errorState.error });
      },
    };
    const view = createJobList({ store, sourceMode: "live" });
    const error = findByClass(view.element, "job-list__state--error")[0];
    assert.match(elementText(error), /Workspace catalogue unavailable/);
    const retry = findByTag(error, "calcite-button")[0];
    assert.equal(retry.textContent, "Retry");
    assert.equal(retry.disabled, false);
    retry.dispatchEvent({ type: "click" });
    assert.equal(reads, 1);
    view.destroy();
  });
});

test("Job Details error also provides an in-panel Retry", () => {
  withDocument(() => {
    const job = fixture("live").job;
    let publish;
    let snapshot = { jobs: [job], isLoading: false, error: null };
    const store = {
      getSnapshot: () => snapshot,
      subscribe(listener) {
        publish = listener;
        listener(snapshot);
        return () => {};
      },
      loadJobs() {
        return Promise.resolve({ ok: false, error: snapshot.error });
      },
    };
    const view = createJobList({ store, sourceMode: "live" });
    findByClass(view.element, "job-card__details-action")[0].dispatchEvent({ type: "click" });
    snapshot = { jobs: [], isLoading: false, error: { message: "Membership denied" } };
    publish(snapshot);
    const retry = findByTag(
      findByClass(view.element, "job-list__state--error")[0],
      "calcite-button"
    )[0];
    assert.equal(retry.textContent, "Retry");
    view.destroy();
  });
});

async function withAsyncDocument(run) {
  const oldDocument = globalThis.document;
  const oldWindow = globalThis.window;
  globalThis.document = Object.assign(new TestElement("document"), {
    createElement: (name) => new TestElement(name),
  });
  globalThis.window = Object.assign(new TestElement("window"), {
    innerWidth: 800,
    innerHeight: 600,
    requestAnimationFrame: (callback) => callback(),
    setTimeout: () => 0,
  });
  try {
    await run();
  } finally {
    globalThis.document = oldDocument;
    globalThis.window = oldWindow;
  }
}

for (const sourceMode of ["live", "mock"]) {
  test(`Retry from an initial ${sourceMode} Jobs failure recovers without a panel reopen`, async () => {
    await withAsyncDocument(async () => {
      let reads = 0;
      let resolveRetry;
      const retryResult = new Promise((resolve) => {
        resolveRetry = resolve;
      });
      const store = createJobStore({
        service: {
          loadJobs() {
            reads++;
            return reads === 1
              ? Promise.resolve({ ok: false, error: { message: "Temporary Jobs failure" } })
              : retryResult;
          },
        },
      });
      try {
        await store.loadJobs();
        const view = createJobList({ store, sourceMode });
        try {
          const error = findByClass(view.element, "job-list__state--error")[0];
          assert.match(elementText(error), /Temporary Jobs failure/);
          const retry = findByTag(error, "calcite-button")[0];
          retry.dispatchEvent({ type: "click" });
          assert.equal(reads, 2);
          assert.equal(store.getSnapshot().isLoading, true);
          assert.equal(findByClass(view.element, "job-list__state--loading").length, 1);

          resolveRetry({ ok: true, data: { jobs: [fixture(sourceMode).job] } });
          await new Promise((resolve) => setImmediate(resolve));
          assert.equal(findByClass(view.element, "job-card").length, 1);
          assert.equal(findByClass(view.element, "job-list__state--error").length, 0);
          assert.equal(store.getSnapshot().error, null);
        } finally {
          view.destroy();
        }
      } finally {
        store.destroy();
      }
    });
  });
}

test("keyboard status focus survives a store emission replacing the live Job card", () => {
  withDocument(() => {
    const { job } = fixture("live");
    let publish;
    const store = {
      getSnapshot: () => ({ jobs: [job], isLoading: false, error: null }),
      subscribe(listener) {
        publish = listener;
        listener(this.getSnapshot());
        return () => {};
      },
    };
    const view = createJobList({ store, sourceMode: "live" });
    const first = findByClass(view.element, "job-status-button").find(
      (button) => button.dataset.jobFocus === "status:done"
    );
    first.focus();
    view.element.dispatchEvent({ type: "keydown" });
    publish({ jobs: [{ ...job, status: "todo" }], isLoading: false, error: null });
    assert.notEqual(globalThis.document.activeElement, first);
    assert.equal(globalThis.document.activeElement.dataset.jobFocus, "status:done");
    assert.equal(globalThis.document.activeElement.disabled, false);
    view.destroy();
  });
});

test("Keyboard focus stays on the retained header Refresh across list rerenders", () => {
  withDocument(() => {
    const { job } = fixture("live");
    let publish;
    const store = {
      getSnapshot: () => ({ jobs: [job], isLoading: false, error: null }),
      subscribe(listener) {
        publish = listener;
        listener(this.getSnapshot());
        return () => {};
      },
    };
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live" });
    const refresh = assertRefreshIconButton(overlay.element);
    refresh.focus();
    publish({ jobs: [job], isLoading: true, error: null });
    assert.equal(globalThis.document.activeElement, refresh);
    assert.equal(refresh.disabled, true);
    publish({ jobs: [job], isLoading: false, error: null });
    assert.equal(globalThis.document.activeElement, refresh);
    assert.equal(refresh.disabled, false);
    overlay.destroy();
  });
});

test("Disappearing focused Package falls back to the stable list container", () => {
  withDocument(() => {
    const { job } = fixture("mock");
    let publish;
    const store = {
      getSnapshot: () => ({ jobs: [job], isLoading: false, error: null }),
      subscribe(listener) {
        publish = listener;
        listener(this.getSnapshot());
        return () => {};
      },
    };
    const view = createJobList({ store, sourceMode: "mock" });
    findByClass(view.element, "job-status-button")[0].focus();
    view.element.dispatchEvent({ type: "keydown" });
    publish({ jobs: [], isLoading: false, error: null });
    assert.equal(globalThis.document.activeElement, view.element);
    view.destroy();
  });
});

test("Mock Done and No update can each be set and toggled off without hiding the current card", async () => {
  await withAsyncDocument(async () => {
    const job = fixture("mock").job;
    const mutations = [];
    const store = createJobStore({
      service: {
        loadJobs: async () => ({ ok: true, data: { jobs: [job] } }),
        updateJobStatus: async (id, status) => {
          mutations.push([id, status]);
          return { ok: true, data: { job: { ...job, id, status }, createdJobs: [] } };
        },
      },
    });
    await store.loadJobs();
    const view = createJobList({ store, sourceMode: "mock" });
    try {
      for (const [action, expectedStatus] of [
        ["status:done", "done"],
        ["status:noUpdate", "noUpdate"],
        ["status:noUpdate", "todo"],
        ["status:noUpdate", "noUpdate"],
        ["status:done", "done"],
        ["status:done", "todo"],
      ]) {
        const button = findByClass(view.element, "job-status-button").find(
          (item) => item.dataset.jobFocus === action
        );
        button.dispatchEvent({ type: "click" });
        await new Promise((resolve) => setImmediate(resolve));
        assert.equal(store.getSnapshot().jobs[0].status, expectedStatus);
        assert.equal(findByClass(view.element, "job-card").length, 1);
        assert.equal(
          findByClass(view.element, "job-status-button").filter(
            (item) => item.attributes.get("aria-pressed") === "true"
          ).length,
          expectedStatus === "todo" ? 0 : 1
        );
      }
      assert.deepEqual(
        mutations.map((item) => item[1]),
        ["done", "noUpdate", "todo", "noUpdate", "done", "todo"]
      );
    } finally {
      view.destroy();
      store.destroy();
    }
  });
});

test("live Packages panel reuses a recent list but Refresh and expiry fetch fresh data", async () => {
  await withAsyncDocument(async () => {
    let reads = 0;
    const store = createJobStore({
      service: {
        async loadJobs() {
          reads++;
          return { ok: true, data: { jobs: [] } };
        },
      },
    });
    await store.loadJobs();
    let now = store.getSnapshot().lastSuccessfulLoadAt;
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live", now: () => now });
    try {
      assert.equal((await overlay.refreshJobs({ onPanelOpen: true })).reused, true);
      assert.equal(reads, 1);
      now += 59_999;
      assert.equal((await overlay.refreshJobs({ onPanelOpen: true })).reused, true);
      assert.equal(reads, 1);
      now += 1;
      assert.equal((await overlay.refreshJobs({ onPanelOpen: true })).ok, true);
      assert.equal(reads, 2);

      const refresh = assertRefreshIconButton(overlay.element);
      refresh.dispatchEvent({ type: "click" });
      await new Promise((resolve) => setImmediate(resolve));
      assert.equal(reads, 3, "Manual Refresh must bypass panel reuse");
    } finally {
      overlay.destroy();
      store.destroy();
    }
  });
});

test("live Packages panel does not restart an in-flight read, but retries after failure", async () => {
  await withAsyncDocument(async () => {
    let calls = 0;
    let finishInitial;
    const store = createJobStore({
      service: {
        loadJobs() {
          calls++;
          if (calls === 1) {
            return new Promise((resolve) => {
              finishInitial = resolve;
            });
          }
          if (calls === 2) return Promise.resolve({ ok: false, error: new Error("Offline") });
          return Promise.resolve({ ok: true, data: { jobs: [] } });
        },
      },
    });
    const pending = store.loadJobs();
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live" });
    try {
      assert.deepEqual(await overlay.refreshJobs({ onPanelOpen: true }), {
        ok: false,
        pending: true,
      });
      assert.equal(calls, 1);
      finishInitial({ ok: true, data: { jobs: [] } });
      await pending;
      assert.equal((await overlay.refreshJobs({ onPanelOpen: true })).reused, true);

      await store.loadJobs();
      assert.equal((await overlay.refreshJobs({ onPanelOpen: true })).ok, true);
      assert.equal(calls, 3, "A failed read must never be reused as successful data");
    } finally {
      overlay.destroy();
      store.destroy();
    }
  });
});

test("mock Packages panel still reloads on every open", async () => {
  await withAsyncDocument(async () => {
    let calls = 0;
    const store = createJobStore({
      service: {
        async loadJobs() {
          calls++;
          return { ok: true, data: { jobs: [] } };
        },
      },
    });
    await store.loadJobs();
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "mock" });
    try {
      await overlay.refreshJobs({ onPanelOpen: true });
      await overlay.refreshJobs({ onPanelOpen: true });
      assert.equal(calls, 3);
    } finally {
      overlay.destroy();
      store.destroy();
    }
  });
});

test("Main Map Package list filters a Pipeline and optional Workspace without merging Job statuses", () => {
  withDocument(() => {
    const { job } = fixture("live");
    const jobs = [
      { ...job, id: "enc:east", pipelineId: "enc", workspaceId: "east" },
      { ...job, id: "enc:west", pipelineId: "enc", workspaceId: "west", status: "done" },
      { ...job, id: "paper:north", pipelineId: "paper", workspaceId: "north" },
    ];
    const snapshot = { jobs, isLoading: false, error: null };
    const store = {
      getSnapshot: () => snapshot,
      subscribe(listener) {
        listener(snapshot);
        return () => {};
      },
    };
    const list = createJobList({ store, sourceMode: "live" });
    list.setPackageScope({ pipelineId: "enc", workspaceId: null });
    assert.deepEqual(
      findByClass(list.element, "job-card").map((card) => card.dataset.jobId),
      ["enc:east"]
    );
    list.setPackageScope({ pipelineId: "paper", workspaceId: "north" });
    assert.deepEqual(
      findByClass(list.element, "job-card").map((card) => card.dataset.jobId),
      ["paper:north"]
    );
    list.setPackageScope({ pipelineId: "enc", workspaceId: "west" });
    // The completed Workspace has its own Job identity and remains hidden by the default status filter.
    assert.equal(findByClass(list.element, "job-card").length, 0);
    list.destroy();
  });
});

function readInformationFields(panel) {
  const fields = findByClass(panel, "dc-information-fields")[0];
  if (!fields) return [];
  return fields.children
    .filter((node) => node.tagName === "dt")
    .map((term, index) => [term.textContent, fields.children[index * 2 + 1].textContent]);
}

function informationToggle(overlay) {
  return findByClass(overlay.element, "data-catalogue-overlay-panel__information")[0];
}

function informationClose(panel) {
  return findByTag(panel, "calcite-action").find((button) => button.icon === "x");
}

function informationStatus(panel) {
  return findByClass(panel, "dc-package-information-panel__status")[0].textContent;
}

test("Entering live Details opens the shared Package metadata without a new read", async () => {
  await withAsyncDocument(async () => {
    const job = {
      ...fixture("live").job,
      category: "NM",
      details: "Full description from the normalized Package",
      nauticalCharts: "123 / 456",
      publication: "Source publication",
    };
    let reads = 0;
    const store = createJobStore({
      service: {
        async loadJobs() {
          reads++;
          return { ok: true, data: { jobs: [job] } };
        },
      },
    });
    await store.loadJobs();
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live" });
    const panel = overlay.packageInformationElement;
    try {
      assert.equal(panel.hidden, true);
      assert.equal(informationToggle(overlay).hidden, true);
      findByClass(overlay.element, "job-card__details-action")[0].dispatchEvent({ type: "click" });
      assert.equal(panel.hidden, false);
      assert.equal(panel.inert, false);
      assert.equal(informationToggle(overlay).attributes.get("aria-controls"), panel.id);
      assert.equal(informationToggle(overlay).attributes.get("aria-expanded"), "true");
      assert.deepEqual(readInformationFields(panel), [
        ["Title", "Harbour notice"],
        ["Category", "NM"],
        ["Severity", "Severity 9007199254740993"],
        ["Details", "Full description from the normalized Package"],
        ["Nautical charts", "123 / 456"],
        ["Publication", "Source publication"],
      ]);
      assert.equal(findByClass(panel, "dc-information-panel__name")[0].textContent, "NM1000");
      assert.equal(findByClass(overlay.element, "job-status-button").length, 2);
      const refresh = assertRefreshIconButton(overlay.element, { hidden: true });
      refresh.dispatchEvent({ type: "click" });
      await new Promise((resolve) => setImmediate(resolve));
      assert.equal(reads, 1, "The hidden list action cannot start a Details refresh");
      await overlay.showJobDetails({ jobId: job.id });
      assert.equal(reads, 1, "Reopening Details must reuse the current store snapshot");
    } finally {
      overlay.destroy();
      store.destroy();
    }
  });
});

test("Closing information leaves contextual Details open and a status update does not reopen it", async () => {
  await withAsyncDocument(async () => {
    const job = fixture("live").job;
    const store = createJobStore({
      service: {
        loadJobs: async () => ({ ok: true, data: { jobs: [job] } }),
        updateJobStatus: async (id, status) => ({
          ok: true,
          data: { job: { ...job, id, status }, createdJobs: [] },
        }),
      },
    });
    await store.loadJobs();
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live" });
    const panel = overlay.packageInformationElement;
    try {
      await overlay.showJobDetails({ jobId: job.id });
      const fields = findByClass(panel, "dc-information-fields")[0];
      const close = informationClose(panel);
      close.focus();
      close.dispatchEvent({ type: "click" });
      assert.equal(panel.hidden, true);
      assert.equal(panel.inert, true);
      assert.equal(globalThis.document.activeElement, informationToggle(overlay));
      assert.equal(findByClass(overlay.element, "job-details").length, 1);
      await store.updateJobStatus(job.id, "done");
      assertRefreshIconButton(overlay.element, { hidden: true });
      assert.equal(panel.hidden, true);
      assert.equal(findByClass(panel, "dc-information-fields")[0], fields);
      informationToggle(overlay).dispatchEvent({ type: "click" });
      assert.equal(panel.hidden, false);
      assert.equal(findByClass(panel, "dc-information-fields")[0], fields);
      close.focus();
      let prevented = false;
      panel.dispatchEvent({
        type: "keydown",
        key: "Escape",
        preventDefault: () => (prevented = true),
        stopPropagation() {},
      });
      assert.equal(prevented, true);
      assert.equal(panel.hidden, true);
      await overlay.showJobDetails({ jobId: job.id });
      assert.equal(panel.hidden, false, "An explicit Details intent reopens information");
      findByClass(overlay.element, "data-catalogue-overlay-panel__back")[0].dispatchEvent({
        type: "click",
      });
      assert.equal(panel.hidden, true);
      assert.deepEqual(readInformationFields(panel), []);
      assert.equal(informationToggle(overlay).hidden, true);
    } finally {
      overlay.destroy();
      store.destroy();
    }
  });
});

test("A pending refresh cannot display another Package under the latest Details selection", async () => {
  await withAsyncDocument(async () => {
    const a = { ...fixture("live").job, details: "Description A" };
    const b = {
      ...a,
      id: '["package-b","enc","east"]',
      packageId: "package-b",
      shortId: "NM2000",
      packageTitle: "Package B",
      details: "Description B",
    };
    let reads = 0;
    let finishOld;
    let finishRetry;
    const store = createJobStore({
      service: {
        loadJobs() {
          reads++;
          if (reads === 1) return Promise.resolve({ ok: true, data: { jobs: [a, b] } });
          if (reads === 2) {
            return new Promise((resolve) => {
              finishOld = resolve;
            });
          }
          if (reads === 3) return Promise.resolve({ ok: true, data: { jobs: [a] } });
          return new Promise((resolve) => {
            finishRetry = resolve;
          });
        },
      },
    });
    await store.loadJobs();
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live" });
    const panel = overlay.packageInformationElement;
    try {
      await overlay.showJobDetails({ jobId: a.id });
      const pending = store.loadJobs();
      assert.match(informationStatus(panel), /Refreshing/);
      await overlay.showJobDetails({ jobId: b.id });
      assert.ok(elementText(panel).includes("Description B"));
      assert.ok(!elementText(panel).includes("Description A"));
      await store.loadJobs();
      assert.deepEqual(readInformationFields(panel), []);
      assert.match(informationStatus(panel), /unavailable/);
      finishOld({ ok: true, data: { jobs: [a, { ...b, details: "Stale description" }] } });
      assert.equal((await pending).stale, true);
      assert.ok(!elementText(panel).includes("Stale description"));
      const retry = findByClass(panel, "dc-package-information-panel__retry")[0];
      retry.dispatchEvent({ type: "click" });
      retry.dispatchEvent({ type: "click" });
      assert.equal(reads, 4, "One pending Retry must own the new read");
      assert.match(informationStatus(panel), /Loading/);
      finishRetry({ ok: true, data: { jobs: [b] } });
      await new Promise((resolve) => setImmediate(resolve));
      assert.equal(informationStatus(panel), "");
      assert.ok(elementText(panel).includes("Description B"));
      assert.equal(retry.hidden, true);
      overlay.clearSelectedJob();
      assert.equal(panel.hidden, true);
      assert.deepEqual(readInformationFields(panel), []);
    } finally {
      overlay.destroy();
      store.destroy();
    }
  });
});

test("A failed refresh retains only the selected Package metadata and offers shared Retry", async () => {
  await withAsyncDocument(async () => {
    const job = { ...fixture("live").job, details: "Last successful description" };
    let reads = 0;
    const store = createJobStore({
      service: {
        async loadJobs() {
          reads++;
          if (reads === 2) return { ok: false, error: new Error("Offline") };
          return { ok: true, data: { jobs: [job] } };
        },
      },
    });
    await store.loadJobs();
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live" });
    const panel = overlay.packageInformationElement;
    try {
      await overlay.showJobDetails({ jobId: job.id });
      await store.loadJobs();
      assert.match(informationStatus(panel), /Refresh failed/);
      assert.ok(elementText(panel).includes("Last successful description"));
      const retry = findByClass(panel, "dc-package-information-panel__retry")[0];
      assert.equal(retry.hidden, false);
      retry.dispatchEvent({ type: "click" });
      await new Promise((resolve) => setImmediate(resolve));
      assert.equal(reads, 3);
      assert.equal(informationStatus(panel), "");
      assert.equal(retry.hidden, true);
      await overlay.showJobDetails({ jobId: "not-loaded" });
      assert.deepEqual(readInformationFields(panel), []);
      assert.ok(!elementText(panel).includes("Last successful description"));
    } finally {
      overlay.destroy();
      store.destroy();
    }
  });
});

test("Mock Details does not mount a live Package information panel", () => {
  withDocument(() => {
    const { store, job } = fixture("mock");
    const overlay = createJobsOverlay({ jobStore: store });
    void overlay.showJobDetails({ jobId: job.id });
    assert.equal(overlay.packageInformationElement, null);
    assert.equal(informationToggle(overlay), undefined);
    overlay.destroy();
  });
});

const recordedHistoryEvent = (id, overrides = {}) => ({
  id,
  eventType: "packageCreated",
  occurredAtUtc: "2026-01-15T14:35:00Z",
  actor: null,
  pipelineId: null,
  pipelineName: null,
  severity: null,
  ...overrides,
});

const recordedHistoryPage = (id = "event-a") => ({
  items: [recordedHistoryEvent(id)],
  nextBefore: null,
});

test("Live History reads only the canonical Package after opening Details", async () => {
  await withAsyncDocument(async () => {
    const { store, job } = fixture("live");
    const calls = [];
    let resolveRead;
    const overlay = createJobsOverlay({
      jobStore: store,
      sourceMode: "live",
      readPackageHistory(id, options) {
        calls.push({ id, options });
        return new Promise((resolve) => {
          resolveRead = resolve;
        });
      },
    });
    try {
      assert.equal(calls.length, 0);
      assert.equal(findByClass(overlay.element, "package-history").length, 0);
      await overlay.showJobDetails({ jobId: job.id });
      assert.equal(calls.length, 1);
      assert.equal(calls[0].id, job.packageId);
      assert.equal(calls[0].options.before, null);
      const details = findByClass(overlay.element, "job-details")[0];
      const history = findByClass(details, "package-history")[0];
      assert.equal(details.children.at(-1), history);
      assert.ok(details.children[0].classList.contains("job-details__section--live-status"));
      assert.ok(details.children[1].classList.contains("job-details__section--live-facts"));
      assert.match(elementText(history), /Loading Package history/);
      resolveRead({
        items: [
          recordedHistoryEvent("bind", {
            eventType: "pipelineAssigned",
            pipelineId: "enc",
            pipelineName: "ENC",
          }),
          recordedHistoryEvent("metadata", {
            occurredAtUtc: "2026-01-14T10:00:00Z",
            eventType: "metadataUpdated",
            editOperationId: "operation",
            actor: "System",
            changes: [
              {
                field: "metaData.title",
                previousValueAvailable: true,
                before: null,
                after: "<Title>",
              },
            ],
          }),
          recordedHistoryEvent("changed", {
            occurredAtUtc: "2026-01-14T10:00:00Z",
            eventType: "severityUpdated",
            editOperationId: "operation",
            actor: "System",
            severity: "18446744073709551614",
            changes: [
              {
                field: "severity",
                previousValueAvailable: true,
                before: "9007199254740993",
                after: "18446744073709551614",
              },
            ],
          }),
          recordedHistoryEvent("descriptions", {
            occurredAtUtc: "2026-01-14T10:00:00Z",
            eventType: "descriptionsUpdated",
            editOperationId: "operation",
            actor: "System",
            descriptionChange: {
              previousValueAvailable: true,
              before: [{ language: null, description: " <b>Raw</b>\r\n" }],
              after: [],
            },
          }),
        ],
        nextBefore: null,
      });
      await Promise.resolve();
      // History-only completion must not replace Details or reopen the metadata panel.
      assert.equal(findByClass(overlay.element, "job-details")[0], details);
      const scroll = findByClass(history, "package-history__scroll")[0];
      assert.equal(scroll.hidden, false);
      assert.equal(scroll.tabIndex, 0);
      assert.equal(scroll.attributes.get("role"), "region");
      assert.equal(scroll.attributes.get("aria-label"), "Package history, newest first");
      assert.equal(findByTag(history, "li").length, 4);
      assert.match(elementText(history), /Workstream assigned/);
      assert.match(elementText(history), /Workstream: ENC/);
      assert.match(elementText(history), /Actor not recorded/);
      assert.match(elementText(history), /Severity updated/);
      assert.match(elementText(history), /Before: Severity 9007199254740993/);
      assert.match(elementText(history), /After: Severity 18446744073709551614/);
      assert.match(elementText(history), /Metadata updated/);
      assert.match(elementText(history), /Descriptions updated/);
      assert.match(elementText(history), /After: Empty list/);
      const [stored] = findByTag(history, "details");
      stored.open = true;
      stored.dispatchEvent({ type: "toggle" });
      assert.deepEqual(
        findByTag(stored, "pre").map(({ textContent }) => textContent),
        [" <b>Raw</b>\r\n"]
      );
      assert.equal(findByTag(stored, "b").length, 0);
      assert.equal(calls.length, 1);

      assert.match(elementText(history), /After: "<Title>"/);
      assert.match(elementText(history), /Part of the same edit operation/);
      assert.doesNotMatch(elementText(history), /Design preview|fictional|Example user/);
      assert.equal(findByClass(overlay.packageInformationElement, "package-history").length, 0);
      overlay.clearSelectedJob();
      assert.equal(findByClass(overlay.element, "package-history").length, 0);
    } finally {
      overlay.destroy();
    }
  });
});

test("History scroll and keyboard focus survive a same-context store emission only", async () => {
  await withAsyncDocument(async () => {
    const { job } = fixture("live");
    const otherContext = { ...job, id: '["package","enc","west"]', workspaceName: "West" };
    let publish;
    let reads = 0;
    const store = {
      getSnapshot: () => ({ jobs: [job, otherContext], isLoading: false, error: null }),
      subscribe(listener) {
        publish = listener;
        listener(this.getSnapshot());
        return () => {};
      },
    };
    const view = createJobList({
      store,
      sourceMode: "live",
      async readPackageHistory() {
        reads++;
        return recordedHistoryPage();
      },
    });
    try {
      await view.showJobDetails({ jobId: job.id });
      const first = findByClass(view.element, "package-history__scroll")[0];
      assert.equal(first.hidden, false);
      first.scrollTop = 80;
      first.focus();
      view.element.dispatchEvent({ type: "keydown" });
      publish({ jobs: [{ ...job, status: "done" }, otherContext], isLoading: false, error: null });
      const next = findByClass(view.element, "package-history__scroll")[0];
      assert.notEqual(next, first);
      assert.equal(next.scrollTop, 80);
      assert.equal(globalThis.document.activeElement, next);
      assert.equal(next.dataset.jobFocus, "history");
      await view.showJobDetails({ jobId: otherContext.id });
      assert.equal(reads, 1, "Same canonical Package must reuse the current history");
      assert.equal(findByClass(view.element, "package-history__scroll")[0].scrollTop, 0);
      assert.equal(globalThis.document.activeElement.dataset.jobDetailsId, otherContext.id);
      publish({ jobs: [job], isLoading: false, error: null });
      assert.equal(findByClass(view.element, "package-history").length, 0);
      assert.match(elementText(view.element), /Selected Package is unavailable/);
      await view.showJobDetails({ jobId: job.id });
      assert.equal(reads, 2);
      assert.equal(findByClass(view.element, "package-history__scroll")[0].scrollTop, 0);
      view.showJobListFromDetails();
      assert.equal(findByClass(view.element, "package-history").length, 0);
    } finally {
      view.destroy();
    }
    assert.equal(view.element.children.length, 0);
  });
});

const descriptionHistoryEvent = () =>
  recordedHistoryEvent("descriptions", {
    eventType: "descriptionsUpdated",
    actor: "PROD\\B123456",
    descriptionChange: {
      previousValueAvailable: true,
      before: [{ language: "en", description: "<p>Original</p>\n".repeat(90) }],
      after: [{ language: "da", description: "<p>Revised</p>\n".repeat(90) }],
    },
  });

function openHistoryEvidence(disclosure, scrollTop) {
  disclosure.open = true;
  disclosure.dispatchEvent({ type: "toggle" });
  disclosure.lastElementChild.scrollTop = scrollTop;
}

test("Main Map preserves expanded evidence and keyboard focus during same-Job automatic refresh", async () => {
  await withAsyncDocument(async () => {
    const createElement = document.createElement;
    document.createElement = (tagName) => {
      const element = createElement(tagName);
      let scrollTop;
      // Model the browser clamping an offset when expanded evidence has not been mounted.
      Object.defineProperty(element, "scrollTop", {
        get: () => scrollTop,
        set(value) {
          scrollTop =
            element.classList.contains("package-history__scroll") &&
            !findByTag(element, "pre").length
              ? 0
              : value;
        },
      });
      return element;
    };

    const { job } = fixture("live");
    const samePackage = { ...job, id: '["package","enc","west"]', workspaceName: "West" };
    const separatePackage = { ...job, id: "another-job", packageId: "another-package" };
    const jobs = [job, samePackage, separatePackage];
    const store = createJobStore({
      coordinateLiveRefresh: true,
      service: {
        async loadJobs() {
          return { ok: true, data: { jobs } };
        },
      },
    });
    const panel = new TestElement("div");
    const calls = [];
    const view = createJobList({
      store,
      sourceMode: "live",
      scrollContainer: panel,
      async readPackageHistory(id, { before }) {
        calls.push([id, before]);
        return { items: [descriptionHistoryEvent()], nextBefore: null };
      },
    });
    const historyList = () => findByClass(view.element, "package-history__scroll")[0];
    const disclosures = () => findByTag(historyList(), "details");
    try {
      await store.loadJobs();
      await view.showJobDetails({ jobId: job.id });
      const [before, after] = disclosures();
      openHistoryEvidence(before, 42);
      openHistoryEvidence(after, 19);
      before.firstElementChild.focus();
      view.element.dispatchEvent({ type: "keydown" });
      historyList().scrollTop = 90;
      panel.scrollTop = 60;

      const assertReadingPosition = () => {
        const [currentBefore, currentAfter] = disclosures();
        assert.equal(currentBefore.open, true);
        assert.equal(currentAfter.open, true);
        assert.equal(
          findByTag(currentBefore, "pre").length,
          1,
          "Restore materializes evidence synchronously"
        );
        assert.equal(currentBefore.lastElementChild.scrollTop, 42);
        assert.equal(currentAfter.lastElementChild.scrollTop, 19);
        assert.equal(historyList().scrollTop, 90);
        assert.equal(panel.scrollTop, 60);
        return currentBefore;
      };

      const refresh = view.refreshJobs({ automatic: true });
      assert.equal(assertReadingPosition().firstElementChild, document.activeElement);
      assert.equal((await refresh).ok, true);
      assert.equal(assertReadingPosition().firstElementChild, document.activeElement);
      assert.deepEqual(calls, [[job.packageId, null]]);

      const unrelated = new TestElement("button");
      unrelated.focus();
      await view.refreshJobs({ automatic: true });
      assertReadingPosition();
      assert.equal(document.activeElement, unrelated);

      await view.showJobDetails({ jobId: samePackage.id });
      assert.ok(disclosures().every((disclosure) => !disclosure.open));
      assert.equal(historyList().scrollTop ?? 0, 0);
      assert.deepEqual(calls, [[job.packageId, null]]);
      openHistoryEvidence(disclosures()[0], 24);
      await view.showJobDetails({ jobId: separatePackage.id });
      assert.ok(disclosures().every((disclosure) => !disclosure.open));
      assert.deepEqual(calls, [
        [job.packageId, null],
        [separatePackage.packageId, null],
      ]);
    } finally {
      view.destroy();
      store.destroy();
    }
  });
});

test("History paging and profile enrichment preserve expanded evidence and the focused inner scroll region", async () => {
  await withAsyncDocument(async () => {
    const { job, store } = fixture("live");
    const calls = [];
    const profileCalls = [];
    const panel = new TestElement("div");
    const view = createJobList({
      store,
      sourceMode: "live",
      scrollContainer: panel,
      async readPackageHistory(id, { before }) {
        calls.push([id, before]);
        return before
          ? {
              items: [recordedHistoryEvent("older", { occurredAtUtc: "2026-01-14T10:00:00Z" })],
              nextBefore: null,
            }
          : { items: [descriptionHistoryEvent()], nextBefore: "descriptions" };
      },
      readPackageHistoryProfile(id, eventId, { signal }) {
        return new Promise((resolve) => profileCalls.push({ id, eventId, signal, resolve }));
      },
    });
    try {
      await view.showJobDetails({ jobId: job.id });
      const history = findByClass(view.element, "package-history")[0];
      const scroll = findByClass(history, "package-history__scroll")[0];
      const [before, after] = findByTag(scroll, "details");
      openHistoryEvidence(before, 33);
      assert.equal(Boolean(after.open), false);
      before.lastElementChild.focus();
      scroll.scrollTop = 73;
      panel.scrollTop = 63;

      const assertReadingPosition = () => {
        const [currentBefore, currentAfter] = findByTag(scroll, "details");
        assert.equal(currentBefore.open, true);
        assert.equal(Boolean(currentAfter.open), false);
        assert.equal(findByTag(currentBefore, "pre").length, 1);
        assert.equal(currentBefore.lastElementChild.scrollTop, 33);
        assert.equal(document.activeElement, currentBefore.lastElementChild);
        assert.equal(scroll.scrollTop, 73);
        assert.equal(panel.scrollTop, 63);
      };

      const action = findByClass(history, "package-history__more")[0];
      action.dispatchEvent({ type: "click" });
      await new Promise(setImmediate);
      assertReadingPosition();
      assert.equal(action.hidden, true);
      assert.deepEqual(calls, [
        [job.packageId, null],
        [job.packageId, "descriptions"],
      ]);
      assert.equal(profileCalls.length, 1, "The cancelled transport still owns the request slot");
      assert.equal(profileCalls[0].signal.aborted, true);
      profileCalls[0].resolve({ displayName: "Retired" });
      await new Promise(setImmediate);
      assert.equal(profileCalls.length, 2);
      assert.deepEqual(
        [profileCalls[1].id, profileCalls[1].eventId],
        [job.packageId, "descriptions"]
      );

      profileCalls[1].resolve({ displayName: "Example user", photoSrc: null });
      await new Promise(setImmediate);
      assertReadingPosition();
      assert.match(elementText(history), /Example user/);
      assert.equal(calls.length, 2);
    } finally {
      view.destroy();
    }
  });
});

test("Live status controls guard pending writes and refresh only mounted Package History", async () => {
  await withAsyncDocument(async () => {
    const job = {
      ...fixture("live").job,
      pipelineId: "enc",
      workspaceId: "east",
      jobStatus: { status: "todo", revision: "A".repeat(64), updatedAtUtc: null, updatedBy: null },
    };
    let reads = 0;
    let historyReads = 0;
    let writes = 0;
    let confirm;
    const jobStatus = {
      status: "done",
      revision: "B".repeat(64),
      updatedAtUtc: "2026-12-09T11:00:00Z",
      updatedBy: "GST\\author",
    };
    const store = createJobStore({
      coordinateLiveRefresh: true,
      onPackageHistoryInvalidated: (id) => overlay.invalidatePackageHistory(id),
      service: {
        async loadJobs() {
          reads++;
          return { ok: true, data: { jobs: [job] } };
        },
        async updateJobStatus(captured, status) {
          writes++;
          assert.equal(captured.jobStatus.revision, job.jobStatus.revision);
          assert.equal(status, "done");
          await new Promise((resolve) => {
            confirm = resolve;
          });
          return { ok: true, data: { jobStatus, changed: true } };
        },
      },
    });
    await store.loadJobs();
    const overlay = createJobsOverlay({
      jobStore: store,
      sourceMode: "live",
      async readPackageHistory(id) {
        assert.equal(id, job.packageId);
        historyReads++;
        return historyReads === 1
          ? recordedHistoryPage()
          : {
              items: [
                recordedHistoryEvent("status", {
                  eventType: "jobStatusChanged",
                  pipelineId: "enc",
                  pipelineName: "ENC",
                  jobStatusChange: {
                    workspaceId: "east",
                    before: "open",
                    after: "done",
                  },
                }),
              ],
              nextBefore: null,
            };
      },
    });
    try {
      assert.equal(historyReads, 0);
      await overlay.showJobDetails({ jobId: job.id });
      assert.equal(historyReads, 1);
      const [done] = findByClass(overlay.element, "job-status-button");
      done.dispatchEvent(new Event("click"));
      assert.ok(
        findByClass(overlay.element, "job-status-button").every((button) => button.disabled)
      );
      done.dispatchEvent(new Event("click"));
      await Promise.resolve();
      assert.equal(writes, 1);
      confirm();
      await new Promise((resolve) => setImmediate(resolve));
      assert.equal(reads, 1);
      assert.equal(historyReads, 2);
      assert.match(
        elementText(findByClass(overlay.element, "package-history")[0]),
        /Compilation: Open → Done/
      );
      assert.match(
        elementText(findByClass(overlay.element, "package-history")[0]),
        /Workstream: ENC · Workspace: east/
      );
      assert.ok(
        findByClass(overlay.element, "job-status-button").every((button) => !button.disabled)
      );
      assert.equal(overlay.packageInformationElement.hidden, false);
    } finally {
      overlay.destroy();
      store.destroy();
    }
  });
});

test("History failure, retry and older-page controls do not replace the Details view", async () => {
  await withAsyncDocument(async () => {
    const { job, store } = fixture("live");
    const calls = [];
    const view = createJobList({
      store,
      sourceMode: "live",
      async readPackageHistory(id, { before }) {
        calls.push([id, before]);
        if (calls.length === 1) throw new Error("Access denied.");
        if (before)
          return {
            items: [recordedHistoryEvent("older", { occurredAtUtc: "2026-01-14T10:00:00Z" })],
            nextBefore: null,
          };
        return { items: [recordedHistoryEvent("first")], nextBefore: "first" };
      },
    });
    try {
      await view.showJobDetails({ jobId: job.id });
      const history = findByClass(view.element, "package-history")[0];
      const scroll = findByClass(history, "package-history__scroll")[0];
      const action = findByClass(history, "package-history__more")[0];
      assert.match(elementText(history), /Access denied/);
      assert.equal(scroll.hidden, true);
      assert.equal(action.textContent, "Retry");
      action.dispatchEvent({ type: "click" });
      action.dispatchEvent({ type: "click" });
      await Promise.resolve();
      assert.equal(calls.length, 2);
      assert.equal(scroll.hidden, false);
      assert.equal(action.textContent, "Load older events");
      scroll.scrollTop = 30;
      action.focus();
      action.dispatchEvent({ type: "click" });
      await Promise.resolve();
      assert.deepEqual(calls, [
        [job.packageId, null],
        [job.packageId, null],
        [job.packageId, "first"],
      ]);
      assert.equal(findByClass(view.element, "package-history")[0], history);
      assert.equal(findByTag(scroll, "li").length, 2);
      assert.equal(scroll.scrollTop, 30);
      assert.equal(action.hidden, true);
      assert.equal(globalThis.document.activeElement, scroll);
    } finally {
      view.destroy();
    }
  });
});

test("History is absent for mock Details and missing live selections", () => {
  withDocument(() => {
    const mock = fixture("mock");
    const mockView = createJobList({ store: mock.store });
    void mockView.showJobDetails({ jobId: mock.job.id });
    assert.equal(findByClass(mockView.element, "package-history").length, 0);
    mockView.destroy();

    const live = fixture("live");
    const liveView = createJobList({ store: live.store, sourceMode: "live" });
    void liveView.showJobDetails({ jobId: "missing" });
    assert.equal(findByClass(liveView.element, "package-history").length, 0);
    liveView.destroy();
  });
});

test("History list renders supplied text and optional context safely", () => {
  withDocument(() => {
    const list = createPackageHistoryList(
      [
        {
          dateTime: "2026-01-15T10:00:00Z",
          timeLabel: "15 Jan 2026, 10:00",
          title: "<img src=x onerror=alert(1)>",
          actor: "<script>Example</script>",
        },
        {
          dateTime: "2026-01-14T10:00:00Z",
          timeLabel: "14 Jan 2026, 10:00",
          title: "Example event",
          actor: "B123456",
          actorIdentity: "PROD\\B123456",
          context: "Workstream: Example / Workspace: Example",
        },
      ],
      { label: "Package history" }
    );
    const entries = findByTag(list, "li");
    assert.equal(entries.length, 2);
    assert.equal(
      findByClass(entries[0], "package-history__event")[0].textContent,
      "<img src=x onerror=alert(1)>"
    );
    assert.equal(
      findByClass(entries[0], "package-history__actor")[0].textContent,
      "<script>Example</script>"
    );
    const actor = findByClass(entries[1], "package-history__actor")[0];
    assert.equal(actor.textContent, "B123456");
    assert.equal(actor.title, "PROD\\B123456");
    assert.equal(findByTag(list, "img").length, 0);
    assert.equal(findByTag(list, "script").length, 0);
    assert.equal(findByClass(entries[0], "package-history__context").length, 0);
    assert.equal(findByClass(entries[1], "package-history__context").length, 1);
  });
});

test("History profiles preserve the recorded account and show an accessible avatar fallback", () => {
  withDocument(() => {
    const list = createPackageHistoryList(
      [
        {
          dateTime: "2026-01-15T10:00:00Z",
          timeLabel: "15 Jan 2026, 10:00",
          title: "Package created",
          actor: "B123456",
          actorIdentity: "PROD\\B123456",
          profile: {
            displayName: "Example <name>",
            photoSrc: "data:image/jpeg;base64,/9j/AA==",
          },
        },
        { actor: "B654321", actorIdentity: "PROD\\B654321", title: "Workstream assigned" },
        { actor: "System", actorIdentity: "System", title: "Package created" },
        { actor: "Actor not recorded", actorIdentity: null, title: "Package created" },
      ],
      { label: "Package history" }
    );
    const actors = findByClass(list, "package-history__actor");
    assert.equal(actors[0].textContent, "Example <name> (B123456)");
    assert.equal(actors[0].title, "PROD\\B123456");
    assert.equal(actors[1].textContent, "B654321");
    assert.equal(actors[2].textContent, "System");
    assert.equal(actors[3].textContent, "Actor not recorded");
    const avatars = findByClass(list, "package-history__avatar");
    assert.equal(avatars.length, 2);
    assert.equal(avatars[0].attributes.get("aria-hidden"), "true");
    assert.equal(findByTag(avatars[1], "calcite-icon")[0].icon, "user");
    const image = findByTag(list, "img")[0];
    assert.equal(image.alt, "");
    assert.equal(image.hidden, true);
    image.dispatchEvent({ type: "load" });
    assert.equal(image.hidden, false);
    image.dispatchEvent({ type: "error" });
    assert.equal(image.hidden, true);
  });
});

test("Profile enrichment updates only History and preserves the mounted scroll and focus", async () => {
  await withAsyncDocument(async () => {
    const { store, job } = fixture("live");
    const calls = [];
    let resolveProfile;
    const overlay = createJobsOverlay({
      jobStore: store,
      sourceMode: "live",
      async readPackageHistory() {
        return {
          items: [recordedHistoryEvent("event", { actor: "PROD\\B123456" })],
          nextBefore: null,
        };
      },
      readPackageHistoryProfile(id, eventId, options) {
        calls.push({ id, eventId, options });
        return new Promise((resolve) => {
          resolveProfile = resolve;
        });
      },
    });
    try {
      assert.equal(calls.length, 0);
      await overlay.showJobDetails({ jobId: job.id });
      await Promise.resolve();
      assert.equal(calls.length, 1);
      assert.equal(calls[0].id, job.packageId);
      assert.equal(calls[0].eventId, "event");
      const details = findByClass(overlay.element, "job-details")[0];
      const history = findByClass(details, "package-history")[0];
      const scroll = findByClass(history, "package-history__scroll")[0];
      assert.equal(findByClass(history, "package-history__actor")[0].textContent, "B123456");
      scroll.scrollTop = 32;
      scroll.focus();
      resolveProfile({ displayName: "Example user", photoSrc: null });
      await new Promise(setImmediate);
      assert.equal(findByClass(overlay.element, "job-details")[0], details);
      assert.equal(findByClass(history, "package-history__scroll")[0], scroll);
      assert.equal(scroll.scrollTop, 32);
      assert.equal(document.activeElement, scroll);
      assert.equal(
        findByClass(history, "package-history__actor")[0].textContent,
        "Example user (B123456)"
      );
      assert.equal(findByClass(overlay.packageInformationElement, "package-history").length, 0);
    } finally {
      overlay.destroy();
    }
  });
});

test("Accepted navigation refreshes only after binding changes and joins Packages open and Refresh", async (t) => {
  await withAsyncDocument(async () => {
    const job = { ...fixture("live").job, pipelineId: "enc", workspaceId: "east" };
    const bindings = new Map();
    const comments = [];
    const availabilityCalls = [];
    const reads = [];
    let finishRead;
    let delayRead = false;
    const store = createJobStore({
      service: {
        async loadJobs(options) {
          reads.push(options);
          if (delayRead) {
            delayRead = false;
            await new Promise((resolve) => {
              finishRead = resolve;
            });
          }
          const jobs = bindings.has(job.packageId) ? [job] : [];
          return { ok: true, data: { jobs, workspaceCatalogue: { workspaces: [] } } };
        },
      },
    });
    const session = createAssignmentSession({
      services: createLiveAssignmentServices(
        {
          package: async (id) => ({ id }),
          bindings: async (id) => bindings.get(id) ?? [],
          async bind(packageId, pipelineId) {
            const item = { id: packageId, packageId, pipelineId, workspaces: [] };
            bindings.set(packageId, [...(bindings.get(packageId) ?? []), item]);
          },
          async unbind(id) {
            bindings.delete(id);
          },
          bindingComments: async () => ({ items: comments, nextBefore: null }),
          async addBindingComment(_id, comment) {
            comments.push({ id: comment.id, pipelineId: comment.workStreamId, text: comment.text });
          },
        },
        {
          onMembershipInvalidated: store.invalidateMembership,
          onCommentsInvalidated: (binding) => overlay.invalidateComments(binding),
        }
      ),
    });
    const overlay = createJobsOverlay({
      jobStore: store,
      sourceMode: "live",
      async readCommentAvailability(bindings) {
        availabilityCalls.push(bindings);
        return new Map(bindings.map((pair) => [bindingCommentKey(pair), comments.length > 0]));
      },
      readBindingComments: async () => assert.fail("Navigation must not preload comment text"),
    });
    const assignmentHost = new TestElement("assignment");
    const guard = createDraftNavigation({
      session,
      host: assignmentHost,
      onSaved() {},
    });
    const dialog = assignmentHost.children[0];
    let waitingForChoice = false;
    dialog.showModal = () => {
      waitingForChoice = true;
    };
    dialog.remove = () => {};
    function choose(choice) {
      assert.equal(waitingForChoice, true);
      waitingForChoice = false;
      dialog.returnValue = choice;
      dialog.dispatchEvent({ type: "close" });
    }

    const button = new TestElement("assignment-button");
    const home = new TestElement("home");
    const updated = new TestElement("updated");
    const navbar = {
      element: {
        querySelector: (selector) =>
          ({
            "#feature-assignment-toggle": button,
            ".navbar-title-link": home,
            "#last-updated": updated,
          })[selector],
      },
      jobsButton: new TestElement("jobs-button"),
      filtersButton: new TestElement("filters-button"),
      filtersPopover: new TestElement("filters-popover"),
    };
    const jobsWorkflowHost = new TestElement("jobs-workflow");
    jobsWorkflowHost.append(overlay.element);
    const locationRef = { pathname: "/catalogue/assignments" };
    const historyRef = {
      pushState(_state, _title, pathname) {
        locationRef.pathname = pathname;
      },
      replaceState(_state, _title, pathname) {
        locationRef.pathname = pathname;
      },
    };
    const windowRef = new EventTarget();
    const panelActions = createJobsPanelActions({
      isOpen: () => !overlay.element.hidden,
      resetContext: overlay.clearSelectedJob,
      prepareOpen() {
        overlay.clearAoiFilter();
        void overlay.refreshJobs({ onPanelOpen: true });
      },
      setOpen(open) {
        overlay.element.hidden = !open;
        overlay.setPanelOpen(open);
      },
    });
    let returns = 0;
    let completion;
    let routeToPackage;
    const navigation = createWorkflowNavigation({
      shellElement: new TestElement("shell"),
      navbar,
      jobsWorkflowHost,
      locationRef,
      historyRef,
      windowRef,
      createPage({ onPackageSelected }) {
        routeToPackage = onPackageSelected;
        return {
          element: assignmentHost,
          activate() {},
          deactivate: session.clearSaveConfirmation,
          allowLeave: guard.allow,
          selectPackage: session.select,
          destroy: guard.destroy,
        };
      },
      onOpenJobs: panelActions.open,
      onLeaveMainMap() {
        overlay.setMainMapActive(false);
        store.cancelNavigationLoad();
      },
      onReturnMainMap({ openJobs }) {
        returns++;
        if (store.hasPendingMembershipRefresh()) {
          completion = overlay.refreshJobs({ afterAssignment: true });
        }
        overlay.setMainMapActive(true, { openJobs });
      },
    });
    const flush = () => new Promise(setImmediate);
    try {
      await flush();
      assert.equal(jobsWorkflowHost.hidden, true);
      assert.equal(button.focused, undefined, "Direct Assignment does not force focus");
      overlay.element.hidden = true;
      await store.loadJobs();
      const startingReads = reads.length;

      await session.select(job.packageId);
      routeToPackage(job.packageId);
      session.setAssigned(job.pipelineId, true);
      home.dispatchEvent(new Event("click"));
      choose("cancel");
      await flush();
      assert.equal(locationRef.pathname, "/catalogue/assignments/packages/package");
      assert.equal(returns, 0);
      assert.equal(reads.length, startingReads);

      home.dispatchEvent(new Event("click"));
      choose("discard");
      await flush();
      assert.equal(returns, 1);
      assert.equal(overlay.element.hidden, true);
      assert.equal(reads.length, startingReads);
      t.diagnostic(
        "Canceled leave and unchanged/discarded Home return: 0 logical membership loads"
      );

      await navigation.openAssignment();
      session.setAssigned(job.pipelineId, true);
      home.dispatchEvent(new Event("click"));
      choose("save");
      await flush();
      assert.ok(completion, JSON.stringify(session.snapshot()));
      assert.equal(await completion.then(({ ok }) => ok), true);
      assert.equal(locationRef.pathname, "/catalogue/");
      assert.equal(jobsWorkflowHost.hidden, false);
      assert.equal(overlay.element.hidden, true, "Home preserves the closed panel");
      assert.equal(store.getSnapshot().jobs[0].id, job.id);
      assert.equal(session.snapshot().saveConfirmed, false, "Deactivation clears Save feedback");

      await navigation.openAssignment();
      assert.equal(await session.save(), true, "Clean Save has no membership effect");
      assert.equal(session.addComment(job.pipelineId), true);
      session.editComment(
        session.snapshot().draft.comments[0].id,
        "A comment on the saved binding"
      );
      assert.equal(await session.save(), true);
      assert.equal(session.snapshot().saveConfirmed, true);
      const beforeCommentReturn = reads.length;
      await navigation.openJobs();
      assert.equal(overlay.element.hidden, false);
      assert.equal(reads.length, beforeCommentReturn);
      assert.deepEqual(
        availabilityCalls,
        [[{ packageId: "package", pipelineId: "enc" }]],
        "Hidden dirty return and open share a round"
      );
      t.diagnostic(
        "Clean Save and comment-only return to a recent Packages panel: 0 membership loads"
      );

      await navigation.openAssignment();
      for (const packageId of ["another", "third"]) {
        await session.select(packageId);
        routeToPackage(packageId);
        session.setAssigned(job.pipelineId, true);
        assert.equal(await session.save(), true);
      }
      const beforeHistoryReturn = reads.length;
      const assignmentPath = locationRef.pathname;
      delayRead = true;
      locationRef.pathname = "/catalogue/";
      windowRef.dispatchEvent(new Event("popstate"));
      await flush();
      overlay.refreshButton.dispatchEvent({ type: "click" });
      assert.equal(reads.length - beforeHistoryReturn, 1);
      assert.equal(reads.at(-1).freshWorkspaceCatalogue, true);
      assert.equal(overlay.element.hidden, false);
      finishRead();
      assert.equal((await completion).ok, true);
      assert.deepEqual(availabilityCalls, [
        [{ packageId: "package", pipelineId: "enc" }],
        [{ packageId: "package", pipelineId: "enc" }],
      ]);
      t.diagnostic("Two Package saves + browser Back + Packages open + Refresh: 1 membership load");

      locationRef.pathname = assignmentPath;
      windowRef.dispatchEvent(new Event("popstate"));
      await flush();
      assert.equal(jobsWorkflowHost.hidden, true);
      locationRef.pathname = "/catalogue/";
      windowRef.dispatchEvent(new Event("popstate"));
      await flush();
      assert.equal(
        reads.length - beforeHistoryReturn,
        1,
        "Unchanged history return reuses the list"
      );

      overlay.setPipelineCatalogue([
        {
          id: "enc",
          name: "ENC",
          workspaces: [{ pipelineId: "enc", workspaceId: "east", name: "East" }],
        },
      ]);
      assert.equal(availabilityCalls.length, 2, "Unchanged history return reuses the summary");
      const scope = overlay.getWorkScope();
      await overlay.showJobDetails(job);
      assert.equal(findByClass(overlay.element, "job-details").length, 1);
      await navigation.openAssignment();
      await session.select("another");
      session.setAssigned(job.pipelineId, false);
      assert.equal(await session.save(), true);
      home.dispatchEvent(new Event("click"));
      await flush();
      assert.equal((await completion).ok, true);
      assert.equal(
        findByClass(overlay.element, "job-details").length,
        1,
        "Valid selection survives"
      );

      await navigation.openAssignment();
      await session.select(job.packageId);
      session.setAssigned(job.pipelineId, false);
      assert.equal(await session.save(), true);
      home.dispatchEvent(new Event("click"));
      await flush();
      assert.equal((await completion).ok, true);
      assert.equal(
        findByClass(overlay.element, "job-details").length,
        0,
        "Removed selection clears"
      );
      assert.deepEqual(overlay.getWorkScope(), scope);
      assert.equal(overlay.element.hidden, false, "Home preserves the open panel");
    } finally {
      navigation.destroy();
      session.destroy();
      overlay.destroy();
      store.destroy();
    }
  });
});

test("CARIS and ESRI are separate popups; ENC and a different Package have no comments", async () => {
  await withAsyncDocument(async () => {
    const { job } = fixture("live");
    const makeJob = (id, pipelineId, pipelineName, workspaceId, packageId = "nm-1041-24") => ({
      ...job,
      id,
      packageId,
      pipelineId,
      pipelineName,
      workspaceId,
    });
    const jobs = [
      makeJob("caris-east", "caris", "Paper Chart CARIS", "east"),
      makeJob("caris-west", "caris", "Paper Chart CARIS", "west"),
      makeJob("esri", "esri", "Paper Chart ESRI", "east"),
      makeJob("enc", "enc", "ENC", "east"),
      makeJob("other", "caris", "Paper Chart CARIS", "east", "different-package"),
    ];
    const store = createJobStore({
      service: { loadJobs: async () => ({ ok: true, data: { jobs } }) },
    });
    const calls = [];
    const pages = [];
    const raw = "<img src=x onerror=alert(1)>\nPaper Chart CARIS";
    const overlay = createJobsOverlay({
      jobStore: store,
      sourceMode: "live",
      async readCommentAvailability(pairs) {
        calls.push(pairs);
        return new Map(
          pairs.map((pair) => [
            bindingCommentKey(pair),
            pair.packageId === "nm-1041-24" && pair.pipelineId !== "enc",
          ])
        );
      },
      readBindingComments(packageId, { pipelineId, signal }) {
        return new Promise((resolve) => {
          pages.push({ packageId, pipelineId, signal, resolve });
        });
      },
    });
    const flush = () => new Promise(setImmediate);
    const click = (button) => button.dispatchEvent({ type: "click" });
    const comment = (pipelineId, text) => ({
      id: pipelineId,
      pipelineId,
      occurredAtUtc: "2026-11-25T13:00:00Z",
      text,
      actor: "PROD\\reader",
    });
    try {
      overlay.setPanelOpen(true);
      await store.loadJobs();
      await flush();
      const find = (id) =>
        findByClass(overlay.element, "job-card__comments").find(
          (button) => button.dataset.commentJobId === id
        );
      const east = find("caris-east");
      const west = find("caris-west");
      const viewer = findByClass(overlay.element, "package-comment-viewer").find(
        (element) => element.id === "data-catalogue-package-comments"
      );
      const list = findByClass(overlay.element, "job-list")[0];
      assert.equal(viewer.parent, overlay.element);
      assert.equal(list.contains(viewer), false);
      assert.equal(viewer.getAttribute("popover"), "manual");
      assert.equal(east.parent.className, "job-card__evidence-actions");
      assert.equal(east.dataset.availability, "present");
      assert.equal(west.dataset.availability, "present");
      assert.equal(find("esri").dataset.availability, "present");
      assert.equal(find("enc").dataset.availability, "absent");
      assert.equal(find("other").dataset.availability, "absent");
      assert.match(find("enc").getAttribute("aria-label"), /ENC/);
      assert.deepEqual(
        calls.map((batch) => batch.length),
        [4]
      );
      assert.equal(pages.length, 0);
      const pointerListeners = document.listeners.get("pointerdown").length;

      click(east);
      west.rect = { left: 300, right: 324, top: 260, bottom: 284 };
      document.dispatchEvent({ type: "pointerdown", target: west });
      click(west);
      assert.equal(viewer.topLayerOpen, true);
      assert.equal(viewer.style.top, "288px");
      assert.equal(viewer.getAttribute("role"), "dialog");
      assert.equal(findByClass(overlay.element, "job-details").length, 0);
      assert.deepEqual(
        pages.map(({ packageId, pipelineId }) => [packageId, pipelineId]),
        [["nm-1041-24", "caris"]]
      );

      const focus = document.activeElement;
      pages[0].resolve({ items: [comment("caris", raw)], nextBefore: null });
      await flush();
      assert.equal(document.activeElement, focus);
      assert.equal(findByClass(viewer, "package-comment-viewer__text")[0].textContent, raw);
      assert.equal(findByTag(viewer, "img").filter((image) => !image.hidden).length, 0);
      assert.match(elementText(viewer), /Comments · Paper Chart CARIS/);
      west.rect = { left: 300, right: 324, top: 492, bottom: 516 };
      window.dispatchEvent({ type: "scroll", target: overlay.element });
      assert.equal(viewer.style.top, "348px", "A low anchor opens above its trigger");
      viewer.dispatchEvent({
        type: "keydown",
        key: "Escape",
        preventDefault() {},
        stopPropagation() {},
      });
      assert.equal(viewer.topLayerOpen, false);
      assert.equal(document.activeElement, west);
      assert.equal(pages[0].signal.aborted, true);

      click(find("esri"));
      pages[1].resolve({ items: [comment("esri", "ESRI only")], nextBefore: null });
      await flush();
      assert.match(elementText(viewer), /Comments · Paper Chart ESRI/);
      assert.doesNotMatch(elementText(viewer), /Paper Chart CARIS/);
      click(find("esri"));
      assert.equal(viewer.topLayerOpen, false);

      click(find("enc"));
      pages[2].resolve({ items: [], nextBefore: null });
      await flush();
      assert.match(elementText(viewer), /No saved comments/);
      assert.doesNotMatch(elementText(viewer), /ESRI only/);
      document.dispatchEvent({ type: "pointerdown", target: overlay.refreshButton });
      assert.equal(viewer.topLayerOpen, false);
      assert.notEqual(
        document.activeElement,
        find("enc"),
        "Outside pointer leaves focus to its target"
      );

      click(east);
      const group = findByClass(overlay.element, "job-list__package-group")[0];
      group.isConnected = true;
      group.open = false;
      group.dispatchEvent({ type: "toggle" });
      assert.equal(viewer.topLayerOpen, false);
      assert.equal(pages[3].signal.aborted, true);
      assert.equal(calls.length, 1, "Popup gestures and collapsing do not reload the summary");
      assert.equal(document.listeners.get("pointerdown").length, pointerListeners);
    } finally {
      overlay.destroy();
    }
  });
});

test("Manual Refresh joins an automatic read with one publication and one explicit completion", async () => {
  await withAsyncDocument(async () => {
    const job = { ...fixture("live").job, pipelineId: "enc", workspaceId: "east" };
    let reads = 0;
    let release;
    const store = createJobStore({
      coordinateLiveRefresh: true,
      service: {
        async loadJobs() {
          if (++reads === 2) await new Promise((resolve) => (release = resolve));
          return { ok: true, data: { jobs: [job] } };
        },
      },
    });
    let availabilityReads = 0;
    const overlay = createJobsOverlay({
      jobStore: store,
      sourceMode: "live",
      async readCommentAvailability() {
        availabilityReads++;
        return new Map([[bindingCommentKey(job), true]]);
      },
      readBindingComments: () => assert.fail("Refresh must not fetch comment bodies"),
      readPackageHistory: () => assert.fail("Refresh must not fetch History"),
      readPackageHistoryProfile: () => assert.fail("Refresh must not fetch profiles"),
    });
    const list = findByClass(overlay.element, "job-list")[0];
    const completions = [];
    list.addEventListener("data-catalogue:jobs-refreshed", ({ detail }) => {
      completions.push(detail.source);
    });
    overlay.setPanelOpen(true);
    await store.loadJobs();
    await new Promise(setImmediate);
    overlay.element.scrollTop = 73;
    const periodic = overlay.refreshJobs({ automatic: true });
    assert.equal((await overlay.refreshJobs({ onPanelOpen: true })).pending, true);
    assert.equal(overlay.refreshButton.disabled, false);
    overlay.refreshButton.dispatchEvent({ type: "click" });
    overlay.refreshButton.dispatchEvent({ type: "click" });
    await Promise.resolve();
    assert.equal(reads, 2);
    assert.deepEqual(completions, []);
    release();
    assert.equal((await periodic).ok, true);
    await new Promise(setImmediate);
    assert.deepEqual(completions, ["manual"]);
    assert.equal(store.getSnapshot().lastChange.sequence, 2);
    assert.equal(overlay.element.scrollTop, 73);
    assert.equal(availabilityReads, 2, "one availability batch per visible publication");
    overlay.destroy();
    store.destroy();
  });
});

test("Automatic failures retain Packages and produce no notices; explicit Retry reports recovery", async () => {
  await withAsyncDocument(async () => {
    const job = fixture("live").job;
    let available = true;
    const store = createJobStore({
      coordinateLiveRefresh: true,
      service: {
        async loadJobs() {
          return available
            ? { ok: true, data: { jobs: [job] } }
            : { ok: false, error: new Error("Catalogue unavailable") };
        },
      },
    });
    const overlay = createJobsOverlay({ jobStore: store, sourceMode: "live" });
    const notices = [];
    const unsubscribe = subscribeToNotices((items) => notices.push(items[0]));
    try {
      await store.loadJobs();
      const lastSuccess = store.getSnapshot().lastSuccessfulLoadAt;
      available = false;
      assert.equal((await overlay.refreshJobs({ automatic: true })).ok, false);
      assert.equal((await overlay.refreshJobs({ automatic: true })).ok, false);
      assert.equal(store.getSnapshot().lastSuccessfulLoadAt, lastSuccess);
      assert.equal(store.getSnapshot().jobs[0].id, job.id);
      assert.equal(notices.length, 1, "Only the subscription's initial state was emitted");
      const retry = findByTag(overlay.element, "calcite-button").find(
        ({ textContent }) => textContent === "Retry"
      );
      assert.ok(retry);
      available = true;
      retry.dispatchEvent({ type: "click" });
      await new Promise(setImmediate);
      assert.equal(store.getSnapshot().error, null);
      assert.equal(notices.length, 2);
      assert.equal(notices.at(-1).title, "Packages refreshed");
    } finally {
      unsubscribe();
      overlay.destroy();
      store.destroy();
    }
  });
});

test("QC scope switches locally; reject keeps its draft across refresh and requires a newly confirmed revision", async (t) => {
  await withAsyncDocument(async () => {
    const utc = "2026-12-09T11:00:00Z";
    const actor = "GST\\B654321";
    const compiler = "GST\\B123456";
    const qc = { status: "pending", updatedAtUtc: null, updatedBy: null, rejection: null };
    const pending = {
      ...fixture("live").job,
      pipelineId: "enc",
      workspaceId: "east",
      status: "noUpdate",
      jobStatus: {
        status: "noUpdate",
        revision: "A".repeat(64),
        updatedAtUtc: utc,
        updatedBy: compiler,
        qc,
      },
    };
    const approved = {
      ...pending,
      id: "approved-context",
      workspaceId: "west",
      workspaceName: "Western Denmark",
      status: "done",
      jobStatus: {
        status: "done",
        revision: "B".repeat(64),
        updatedAtUtc: utc,
        updatedBy: compiler,
        qc: { ...qc, status: "approved", updatedAtUtc: utc, updatedBy: actor },
      },
    };
    let items = [pending, approved];
    let loadCount = 0;
    const writes = [];
    const store = createJobStore({
      coordinateLiveRefresh: true,
      service: {
        async loadJobs() {
          loadCount++;
          return { ok: true, data: { jobs: items } };
        },
        async updateJobQc(job, action, reason) {
          writes.push({ id: job.id, action, revision: job.jobStatus.revision, reason });
          if (writes.length === 1) return { ok: false, error: { status: 413, kind: "http" } };
          const jobStatus = {
            status: "todo",
            revision: "D".repeat(64),
            updatedAtUtc: utc,
            updatedBy: actor,
            qc: {
              status: "notReady",
              updatedAtUtc: utc,
              updatedBy: actor,
              rejection: { reason, actor, occurredAtUtc: utc, eventId: "qc-event" },
            },
          };
          return { ok: true, data: { jobStatus, changed: true } };
        },
      },
    });
    await store.loadJobs();
    const host = new TestElement("aside");
    let historyReads = 0;
    const reasonText = "Check <source>\nReview the chart";
    const list = createJobList({
      store,
      sourceMode: "live",
      scrollContainer: host,
      async readPackageHistory() {
        historyReads++;
        return {
          items: [
            recordedHistoryEvent("qc", {
              eventType: "jobQcChanged",
              pipelineId: "enc",
              pipelineName: "ENC",
              actor,
              jobQcChange: {
                workspaceId: "east",
                workspaceName: "Eastern Denmark",
                action: "reject",
                compilationBefore: "noUpdate",
                compilationAfter: "open",
                qcBefore: "pending",
                qcAfter: "notReady",
                reason: reasonText,
              },
            }),
          ],
          nextBefore: null,
        };
      },
    });
    host.append(list.element);
    const setMode = (mode) =>
      list.setPackageScope({ pipelineIds: ["enc"], workspaceKeys: null, mode });
    const details = () => findByClass(host, "job-details")[0];
    const dialog = () => findByTag(host, "dialog")[0];
    const action = (name) =>
      descendants(list.element).find((element) => element.dataset.jobFocus === `qc:${name}`);
    const confirm = () => findByTag(dialog(), "calcite-button")[0];
    const select = findByTag(list.element, "select")[0];
    const choose = (value) => {
      select.value = value;
      select.dispatchEvent(new Event("change"));
    };
    const click = (node) => node.dispatchEvent(new Event("click"));
    const flush = () => new Promise((resolve) => setImmediate(resolve));
    try {
      setMode("compilation");
      assert.equal(findByClass(host, "job-card").length, 0);
      setMode("qc");
      assert.equal(select.value, "pending");
      assert.equal(findByClass(host, "job-card").length, 1);
      choose("all");
      assert.equal(findByClass(host, "job-card").length, 2);
      assert.equal(findByClass(host, "job-list__count")[0].textContent, "1 Package");
      assert.match(elementText(host), /No update by B123456/);
      assert.match(elementText(host), /Compiled by B123456/);
      assert.match(elementText(host), /No update · Pending QC/);
      assert.match(elementText(host), /Done · Approved/);
      assert.ok(action("approve") && action("undoApproval"));
      assert.equal(loadCount, 1);
      assert.equal(historyReads, 0);
      await list.showJobDetails({ jobId: pending.id });
      await flush();
      const history = findByClass(details(), "package-history")[0];
      assert.match(elementText(history), /QC rejected/);
      assert.match(elementText(history), /Compilation: No update → Open/);
      assert.equal(findByClass(history, "package-history__qc-reason")[0].textContent, reasonText);
      click(action("reject"));
      assert.equal(dialog().open, true);
      assert.equal(confirm().kind, "danger");
      assert.equal(confirm().appearance, "solid");
      const cancel = new Event("cancel", { cancelable: true });
      dialog().dispatchEvent(cancel);
      await flush();
      assert.equal(cancel.defaultPrevented, true);
      assert.equal(dialog(), undefined);
      assert.equal(globalThis.document.activeElement, action("reject"));
      click(action("reject"));
      const input = findByTag(dialog(), "textarea")[0];
      assert.equal(globalThis.document.activeElement, input);
      input.value = "\u0085";
      click(confirm());
      assert.equal(input.attributes.get("aria-invalid"), "true");
      assert.equal(writes.length, 0);
      input.value = "x".repeat(4001);
      click(confirm());
      assert.equal(writes.length, 0);
      input.value = reasonText;
      click(confirm());
      await flush();
      assert.equal(writes.length, 1);
      assert.equal(input.value, reasonText);
      items = [
        { ...pending, jobStatus: { ...pending.jobStatus, revision: "C".repeat(64) } },
        approved,
      ];
      await store.loadJobs();
      assert.equal(input.value, reasonText);
      assert.equal(confirm().textContent, "Review latest status");
      assert.equal(confirm().kind, "neutral");
      click(confirm());
      assert.equal(writes.length, 1);
      assert.equal(confirm().textContent, "Reject");
      click(confirm());
      await flush();
      assert.equal(writes.length, 2);
      assert.deepEqual(writes.at(-1), {
        action: "reject",
        id: pending.id,
        revision: "C".repeat(64),
        reason: reasonText,
      });
      assert.equal(dialog(), undefined);
      assert.equal(details(), undefined);
      assert.equal(findByClass(host, "job-card").length, 1);
      assert.ok(action("undoApproval"));
      setMode("compilation");
      assert.ok(action("feedback"));
      assert.doesNotMatch(elementText(list.element), /QC rejection: Check/);
      assert.equal(loadCount, 2);
      assert.equal(historyReads, 1);
      t.diagnostic(
        "Compilation/QC mode switches issued zero reads; one explicit refresh and two deliberate QC confirmations."
      );
    } finally {
      list.destroy();
      store.destroy();
    }
  });
});

test("Live list Status follows receipts, keeps one choice per mode, and leaves explicit Details available", async (t) => {
  await withAsyncDocument(async () => {
    const utc = "2026-12-10T09:00:00Z";
    const compiler = "GST\\B123456";
    const reviewer = "GST\\B654321";
    const makeQc = (status) => ({ status, updatedAtUtc: null, updatedBy: null, rejection: null });
    const first = {
      ...fixture("live").job,
      pipelineId: "enc",
      workspaceId: "east",
      jobStatus: { status: "todo", revision: "A".repeat(64), qc: makeQc("notReady") },
    };
    const sibling = {
      ...first,
      id: "approved-in-other-workspace",
      workspaceId: "west",
      workspaceName: "West",
      status: "noUpdate",
      jobStatus: {
        status: "noUpdate",
        revision: "B".repeat(64),
        updatedAtUtc: utc,
        updatedBy: compiler,
        qc: { ...makeQc("approved"), updatedAtUtc: utc, updatedBy: reviewer },
      },
    };
    let jobs = [first, sibling];
    let loadCount = 0;
    let historyReads = 0;
    let statusReceipt;
    let revision = 16;
    const calls = [];
    function apply(job, overrides) {
      const jobStatus = {
        ...job.jobStatus,
        revision: (revision++).toString(16).padStart(64, "0").toUpperCase(),
        ...overrides,
      };
      jobs = jobs.map((row) =>
        row.id === job.id ? { ...row, status: jobStatus.status, jobStatus } : row
      );
      return { ok: true, data: { changed: true, jobStatus } };
    }
    const store = createJobStore({
      coordinateLiveRefresh: true,
      service: {
        async loadJobs() {
          loadCount++;
          return { ok: true, data: { jobs } };
        },
        async updateJobStatus(job, status) {
          calls.push([job.id, status]);
          if (calls.length === 1) {
            return new Promise((resolve) => {
              statusReceipt = resolve;
            });
          }
          return apply(job, {
            status,
            updatedAtUtc: utc,
            updatedBy: compiler,
            qc: makeQc(status === "todo" ? "notReady" : "pending"),
          });
        },
        async updateJobQc(job, action) {
          calls.push([job.id, action]);
          return apply(job, {
            qc: {
              ...makeQc(action === "approve" ? "approved" : "pending"),
              updatedAtUtc: utc,
              updatedBy: reviewer,
            },
          });
        },
      },
    });
    await store.loadJobs();
    const list = createJobList({
      store,
      sourceMode: "live",
      async readPackageHistory() {
        historyReads++;
        return { items: [], nextBefore: null };
      },
    });
    const select = findByTag(list.element, "select")[0];
    const choose = (value) => {
      select.value = value;
      select.dispatchEvent(new Event("change"));
    };
    const rows = () => findByClass(list.element, "job-card").map((row) => row.dataset.jobId);
    const focus = (key) =>
      descendants(list.element).find((element) => element.dataset.jobFocus === key);
    const click = (key) => focus(key).dispatchEvent(new Event("click"));
    const flush = () => new Promise(setImmediate);
    const scope = (mode) =>
      list.setPackageScope({ pipelineIds: ["enc"], workspaceKeys: null, mode });
    try {
      scope("compilation");
      assert.deepEqual(
        select.children.map(({ textContent }) => textContent),
        ["Open", "Completed", "All"]
      );
      assert.equal(select.value, "open");
      assert.deepEqual(rows(), [first.id]);
      click("status:done");
      await flush();
      assert.deepEqual(rows(), [first.id], "The in-flight write does not hide the card");
      statusReceipt({ ok: false, error: { status: 403, kind: "http" } });
      await flush();
      assert.deepEqual(rows(), [first.id], "An unsuccessful write keeps the verified card");
      click("status:noUpdate");
      await flush();
      assert.deepEqual(rows(), []);
      assert.match(elementText(list.element), /No Packages match Open/);
      assert.equal(findByClass(list.element, "job-list__count")[0].textContent, "0 Packages");

      choose("completed");
      assert.deepEqual(rows(), [first.id, sibling.id]);
      assert.equal(findByClass(list.element, "job-list__count")[0].textContent, "1 Package");
      await list.refreshJobs({ manual: true });
      await list.refreshJobs({ automatic: true });
      assert.equal(select.value, "completed");
      assert.equal(findByTag(list.element, "select")[0], select);
      assert.deepEqual(rows(), [first.id, sibling.id]);
      assert.equal(loadCount, 3);

      scope("qc");
      assert.deepEqual(
        select.children.map(({ textContent }) => textContent),
        ["Pending QC", "Approved", "All"]
      );
      assert.equal(select.value, "pending");
      assert.deepEqual(rows(), [first.id]);
      const pendingActions = findByClass(list.element, "job-card__actions")[0];
      assert.deepEqual(
        pendingActions.children.map((button) => [button.textContent, button.kind, button.width]),
        [
          ["Approve", "brand", "full"],
          ["Reject", "danger", "full"],
        ]
      );
      assert.equal(pendingActions.getAttribute("aria-label"), "Quality control");
      click("qc:approve");
      await flush();
      assert.deepEqual(rows(), []);
      choose("approved");
      assert.deepEqual(rows(), [first.id, sibling.id]);
      assert.match(elementText(list.element), /No update by B123456/);
      assert.doesNotMatch(elementText(list.element), /No update by B654321/);

      // Explicit Details is allowed when the context fails the chosen list status.
      choose("pending");
      await list.showJobDetails({ jobId: first.id });
      assert.match(elementText(list.element), /No update · Approved/);
      click("qc:undoApproval");
      await flush();
      assert.match(elementText(list.element), /No update · Pending QC/);
      assert.equal(findByClass(list.element, "job-details").length, 1);
      list.showJobListFromDetails();
      assert.deepEqual(rows(), [first.id]);
      choose("all");
      assert.deepEqual(rows(), [first.id, sibling.id]);

      scope("compilation");
      assert.equal(select.value, "completed");
      click("status:noUpdate");
      await flush();
      assert.deepEqual(rows(), [sibling.id], "Reopen removes only the target from Completed");
      choose("all");
      assert.deepEqual(rows(), [first.id, sibling.id]);
      assert.equal(historyReads, 1);
      assert.equal(loadCount, 3, "Only the initial load and two explicit refreshes read the list");
      assert.equal(calls.length, 5);
      t.diagnostic(
        "All status and mode changes were local, with five deliberate writes and only one explicit Details History read."
      );
    } finally {
      list.destroy();
      store.destroy();
    }
  });
});

test("QC feedback presents the whole contextual reason and retires when its event changes", async () => {
  await withAsyncDocument(async () => {
    const utc = "2026-12-09T11:00:00Z";
    const text = "<script>reason</script>\n".padEnd(4000, "X");
    const rejection = { eventId: "a", reason: text, actor: "GST\\B654321", occurredAtUtc: utc };
    const job = {
      ...fixture("live").job,
      pipelineId: "enc",
      workspaceId: "east",
      jobStatus: { status: "todo", qc: { status: "notReady", rejection } },
    };
    const sibling = { ...job, id: "west", workspaceId: "west", jobStatus: null };
    let rows = [job, sibling];
    let loadCount = 0;
    let historyReads = 0;
    const store = createJobStore({
      service: {
        async loadJobs() {
          loadCount++;
          return { ok: true, data: { jobs: rows } };
        },
      },
    });
    await store.loadJobs();
    const host = new TestElement("aside");
    host.rect = { top: 0, bottom: 550, left: 0, right: 500 };
    const list = createJobList({
      store,
      scrollContainer: host,
      sourceMode: "live",
      async readPackageHistory() {
        historyReads++;
        return { items: [], nextBefore: null };
      },
    });
    host.append(list.element);
    const viewer = findByClass(host, "job-qc-feedback")[0];
    const buttons = () => findByClass(list.element, "job-qc-feedback-trigger");
    const click = (item) => item.dispatchEvent(new Event("click"));
    try {
      list.setPackageScope({ pipelineIds: ["enc"], workspaceKeys: null, mode: "compilation" });
      assert.equal(buttons().length, 1);
      assert.doesNotMatch(elementText(list.element), /<script>/);
      assert.match(buttons()[0].getAttribute("aria-label"), /Eastern Denmark/);
      click(buttons()[0]);
      assert.equal(viewer.topLayerOpen, true);
      assert.equal(buttons()[0].getAttribute("aria-expanded"), "true");
      assert.equal(findByClass(viewer, "package-comment-viewer__text")[0].textContent, text);
      assert.equal(findByTag(viewer, "script").length, 0);
      assert.match(elementText(viewer), /NM1000 · ENC \/ Eastern Denmark/);
      assert.match(elementText(viewer), /B654321/);
      assert.equal(findByTag(viewer, "time")[0].dateTime, utc);
      assert.equal(loadCount, 1);
      assert.equal(historyReads, 0);

      await list.refreshJobs({ automatic: true });
      assert.equal(viewer.topLayerOpen, true);
      assert.equal(buttons()[0].getAttribute("aria-expanded"), "true");
      viewer.dispatchEvent({
        type: "keydown",
        key: "Escape",
        preventDefault() {},
        stopPropagation() {},
      });
      assert.equal(viewer.topLayerOpen, false);
      assert.equal(document.activeElement, buttons()[0]);
      click(buttons()[0]);
      document.dispatchEvent({ type: "pointerdown", target: host });
      assert.equal(viewer.topLayerOpen, false);
      click(buttons()[0]);
      rows = [
        { ...job, jobStatus: { ...job.jobStatus, qc: { status: "notReady", rejection: null } } },
        sibling,
      ];
      await list.refreshJobs({ manual: true });
      assert.equal(viewer.topLayerOpen, false);
      assert.equal(buttons().length, 0);
      assert.equal(historyReads, 0);

      rows = [job, sibling];
      await store.loadJobs();
      await list.showJobDetails({ jobId: job.id });
      assert.equal(historyReads, 1);
      assert.equal(buttons().length, 1);
      click(buttons()[0]);
      assert.equal(viewer.topLayerOpen, true);
      list.showJobListFromDetails();
      assert.equal(viewer.topLayerOpen, false);
      assert.equal(historyReads, 1);
    } finally {
      list.destroy();
      store.destroy();
    }
    assert.equal(viewer.parent, null);
  });
});

test("QC Details enrich the compiler from existing Package History while keeping the recorded account", async () => {
  await withAsyncDocument(async () => {
    const compiler = "GST\\B123456";
    const approver = "GST\\B654321";
    const utc = "2026-12-10T09:00:00Z";
    const { job } = fixture("live");
    const approved = {
      ...job,
      pipelineId: "enc",
      workspaceId: "east",
      status: "done",
      jobStatus: {
        status: "done",
        updatedBy: compiler,
        updatedAtUtc: utc,
        qc: { status: "approved", updatedBy: approver, updatedAtUtc: utc, rejection: null },
      },
    };
    const snapshot = { jobs: [approved], isLoading: false, lastSuccessfulLoadAt: 1 };
    const store = {
      getSnapshot: () => snapshot,
      subscribe(listener) {
        listener(snapshot);
        return () => {};
      },
    };
    const requests = [];
    let releaseCompiler;
    const list = createJobList({
      store,
      sourceMode: "live",
      async readPackageHistory(id) {
        requests.push(["history", id]);
        return {
          items: [
            recordedHistoryEvent("approved", { actor: approver }),
            recordedHistoryEvent("compiled", { actor: compiler }),
          ],
          nextBefore: null,
        };
      },
      readPackageHistoryProfile(id, eventId, { actor }) {
        requests.push(["profile", id, eventId, actor]);
        if (actor === compiler)
          return new Promise((resolve) => {
            releaseCompiler = resolve;
          });
        return Promise.resolve({ displayName: "QC reviewer" });
      },
    });
    try {
      list.setPackageScope({ pipelineIds: ["enc"], workspaceKeys: null, mode: "qc" });
      assert.equal(requests.length, 0);
      await list.showJobDetails({ jobId: job.id });
      const evidence = findByClass(list.element, "job-qc-compiler")[0];
      assert.match(elementText(evidence), /Compiled by B123456/);
      assert.doesNotMatch(elementText(evidence), /QC reviewer/);
      releaseCompiler({
        displayName: "Compiler display name",
        photoSrc: "data:image/jpeg;base64,/9j/AA==",
      });
      await new Promise(setImmediate);
      assert.equal(findByClass(list.element, "job-qc-compiler")[0], evidence);
      assert.match(elementText(evidence), /Compiled by Compiler display name \(B123456\)/);
      assert.equal(
        findByTag(evidence, "img")[0].getAttribute("src"),
        "data:image/jpeg;base64,/9j/AA=="
      );
      assert.deepEqual(requests, [
        ["history", job.packageId],
        ["profile", job.packageId, "approved", approver],
        ["profile", job.packageId, "compiled", compiler],
      ]);
    } finally {
      list.destroy();
    }
  });
});

test("Live pagination retains whole Package groups, publishes Status once, and leaves the full overview scope", async (t) => {
  await withAsyncDocument(async () => {
    const job = fixture("live").job;
    const pipelineId = "enc";
    const make = (number, workspaceId = "east", status = "todo") => ({
      ...job,
      id: `${number}:${workspaceId}`,
      packageId: `package-${number}`,
      severity: String(number),
      pipelineId,
      workspaceId,
      status,
      jobStatus: { status, revision: "A".repeat(64), qc: { status: "pending" } },
    });
    let rows = Array.from({ length: 51 }, (_, index) => make(index + 1));
    rows.splice(25, 0, make(25, "west"));
    rows.push(make(52, "west", "done"));
    let reads = 0;
    let historyReads = 0;
    let writes = 0;
    const scopeChanges = [];
    const store = createJobStore({
      coordinateLiveRefresh: true,
      service: {
        async loadJobs() {
          reads++;
          return { ok: true, data: { jobs: rows } };
        },
        async updateJobStatus(selected, status) {
          writes++;
          if (writes === 1)
            return { ok: false, error: { status: 409, reason: "jobStatusRevisionConflict" } };
          const jobStatus = { ...selected.jobStatus, revision: "B".repeat(64), status };
          rows = rows.map((row) => (row.id === selected.id ? { ...row, status, jobStatus } : row));
          return { ok: true, data: { changed: true, jobStatus } };
        },
        async readWorkspaceJobs(selected) {
          return { ok: true, data: rows.filter((row) => row.workspaceId === selected.workspaceId) };
        },
      },
    });
    await store.loadJobs();
    const overlay = createJobsOverlay({
      jobStore: store,
      sourceMode: "live",
      onScopeChange(scope) {
        scopeChanges.push(scope);
      },
      async readPackageHistory() {
        historyReads++;
        return { items: [], nextBefore: null };
      },
    });
    overlay.setPipelineCatalogue([
      {
        id: pipelineId,
        name: "ENC",
        workspaces: [
          { pipelineId, workspaceId: "east", name: "East" },
          { pipelineId, workspaceId: "west", name: "West" },
        ],
      },
    ]);
    const { element } = overlay;
    const click = (node) => node.dispatchEvent(new Event("click"));
    const next = findByTag(element, "button").find((node) => node.title === "Next page");
    const prev = findByTag(element, "button").find((node) => node.title === "Previous page");
    const ids = () => findByClass(element, "job-card").map((row) => row.dataset.jobId);
    const count = () => findByClass(element, "job-list__count")[0].textContent;
    const select = findByTag(element, "select")[0];
    const choose = (value) => {
      select.value = value;
      select.dispatchEvent(new Event("change"));
    };
    const project = () => projectPackageOverview(store.getSnapshot().jobs, scopeChanges.at(-1));
    try {
      assert.equal(count(), "1–25 of 51 · Page 1/3");
      assert.deepEqual(ids().slice(-2), ["25:east", "25:west"]);
      assert.equal(ids().length, 26);
      assert.equal(project().packageIds.length, 51);
      assert.ok(prev.disabled);
      click(next);
      assert.equal(count(), "26–50 of 51 · Page 2/3");
      assert.equal(ids()[0], "26:east");
      await overlay.showJobDetails({ jobId: "1:east" });
      assert.equal(findByClass(element, "job-details")[0].dataset.jobId, "1:east");
      click(findByClass(element, "data-catalogue-overlay-panel__back")[0]);
      assert.equal(count(), "26–50 of 51 · Page 2/3");
      assert.equal(historyReads, 1);
      next.focus();
      click(next);
      assert.equal(count(), "51–51 of 51 · Page 3/3");
      assert.equal(document.activeElement, prev);
      assert.equal(next.disabled, true);
      assert.deepEqual(ids(), ["51:east"]);
      const save = () => ids().length && click(findByClass(element, "job-status-button")[0]);
      save();
      await new Promise(setImmediate);
      assert.equal(count(), "51–51 of 51 · Page 3/3");
      save();
      await new Promise(setImmediate);
      assert.equal(count(), "26–50 of 50 · Page 2/2");
      assert.equal(project().packageIds.length, 50);
      assert.equal(countOutstandingJobsByWorkspace(rows, "compilation").get('["enc","east"]'), 50);
      await overlay.refreshJobs({ manual: true });
      assert.equal(count(), "26–50 of 50 · Page 2/2");
      assert.equal(scopeChanges.length, 1);
      const [compilationRadio, qcRadio] = findByTag(element, "input").filter(
        (node) => node.name === "dc-package-work-mode"
      );
      const switchTo = (radio) => {
        compilationRadio.checked = radio === compilationRadio;
        qcRadio.checked = radio === qcRadio;
        radio.dispatchEvent(new Event("change"));
      };
      switchTo(qcRadio);
      assert.equal(select.value, "pending");
      assert.deepEqual(project().packageIds, ["package-51", "package-52"]);
      choose("approved");
      assert.equal(count(), "0 Packages");
      switchTo(compilationRadio);
      assert.equal(select.value, "open");
      assert.equal(count(), "1–25 of 50 · Page 1/2");
      switchTo(qcRadio);
      assert.equal(select.value, "approved");
      switchTo(compilationRadio);
      assert.equal(reads, 2);
      choose("completed");
      assert.equal(count(), "2 Packages");
      assert.deepEqual(project().packageIds, ["package-51", "package-52"]);
      assert.equal(scopeChanges.length, 7);
      assert.equal(next.disabled, true);
      assert.equal(prev.disabled, true);
      assert.equal(reads, 2);
      assert.equal(historyReads, 1);
      t.diagnostic(
        "Page and Status navigation reused the snapshot. One explicit Details History read, one refresh and one conflict reconciliation."
      );
    } finally {
      overlay.destroy();
      store.destroy();
    }
  });
});

test("QC feedback profile requests use the recorded event and ignore late responses after replacement or close", async () => {
  await withAsyncDocument(async () => {
    const utc = "2026-12-10T09:00:00Z";
    const firstEvent = "00000000-0000-4000-8000-000000000001";
    const nextEvent = "00000000-0000-4000-8000-000000000002";
    const firstActor = "GST\\B123456";
    const nextActor = "GST\\B654321";
    const job = { ...fixture("live").job, pipelineId: "enc", workspaceId: "east" };
    const rejected = (eventId, actor) => ({
      ...job,
      jobStatus: {
        qc: {
          status: "notReady",
          rejection: {
            eventId,
            actor,
            occurredAtUtc: utc,
            reason: "Recorded before directory lookup",
          },
        },
      },
    });
    let current = rejected(firstEvent, firstActor);
    const reads = [];
    const store = createJobStore({
      service: {
        async loadJobs() {
          return { ok: true, data: { jobs: [current] } };
        },
      },
    });
    await store.loadJobs();
    const host = new TestElement("aside");
    host.rect = { top: 0, bottom: 550, left: 0, right: 500 };
    const list = createJobList({
      store,
      sourceMode: "live",
      scrollContainer: host,
      readPackageHistoryProfile(id, eventId, { actor, signal }) {
        return new Promise((resolve, reject) =>
          reads.push({ id, eventId, actor, signal, resolve, reject })
        );
      },
    });
    host.append(list.element);
    const feedback = findByClass(host, "job-qc-feedback")[0];
    const trigger = () => findByClass(list.element, "job-qc-feedback-trigger")[0];
    const click = (node) => node.dispatchEvent(new Event("click"));
    const dismiss = findByTag(feedback, "button")[0];
    const photo = findByTag(feedback, "img")[0];
    try {
      click(trigger());
      await new Promise(setImmediate);
      assert.match(elementText(feedback), /B123456/);
      assert.match(elementText(feedback), /Rejection reason/);
      assert.match(elementText(feedback), /Recorded before directory lookup/);
      assert.deepEqual(
        reads.map(({ id, eventId, actor }) => [id, eventId, actor]),
        [[job.packageId, firstEvent, firstActor]]
      );
      await store.loadJobs();
      assert.equal(reads.length, 1, "The same open rejection shares its pending lookup");
      current = rejected(nextEvent, nextActor);
      await store.loadJobs();
      assert.equal(reads[0].signal.aborted, true);
      assert.equal(feedback.hidden, true);
      click(trigger());
      reads[0].resolve({
        displayName: "Previous rejector",
        photoSrc: "data:image/jpeg;base64,/9j/AA==",
      });
      await new Promise(setImmediate);
      assert.doesNotMatch(elementText(feedback), /Previous rejector/);
      assert.equal(photo.getAttribute("src"), null);
      assert.equal(reads[1].eventId, nextEvent);
      assert.equal(reads[1].actor, nextActor);
      reads[1].resolve({
        displayName: "Recorded rejector",
        photoSrc: "data:image/jpeg;base64,/9j/AA==",
      });
      await new Promise(setImmediate);
      assert.match(elementText(feedback), /Recorded rejector \(B654321\)/);
      assert.equal(photo.getAttribute("src"), "data:image/jpeg;base64,/9j/AA==");
      click(dismiss);
      click(trigger());
      assert.equal(reads.length, 2, "Reopening an enriched event reuses its authorized profile");
      click(dismiss);

      current = rejected(firstEvent, firstActor);
      await store.loadJobs();
      click(trigger());
      await new Promise(setImmediate);
      assert.equal(reads.length, 3);
      reads[2].reject(new Error("Directory unavailable"));
      await new Promise(setImmediate);
      assert.match(elementText(feedback), /B123456/);
      assert.equal(photo.getAttribute("src"), null);
      click(dismiss);
      click(trigger());
      await new Promise(setImmediate);
      assert.equal(reads.length, 3, "A recent failed profile lookup does not immediately retry");
      list.setPackageScope({ mode: "qc", pipelineIds: ["enc"] });
      assert.equal(feedback.hidden, true);
    } finally {
      list.destroy();
      store.destroy();
    }
  });
});

const compilationEvent = (number) => `00000000-0000-4000-8000-${String(number).padStart(12, "0")}`;
const compilerAccount = (number) => `GST\\B${number}`;
const compilationUtc = "2026-12-10T09:00:00.1234567Z";

function compilerJob(base, number, compiler, options = {}) {
  const {
    workspaceId = "east",
    pipelineId = "enc",
    event = number,
    status = "done",
    qcStatus = "pending",
  } = options;
  return {
    ...base,
    id: `${number}:${pipelineId}:${workspaceId}`,
    packageId: `opaque/package ${number}`,
    severity: String(number),
    pipelineId,
    workspaceId,
    status,
    jobStatus: {
      status,
      revision: "A".repeat(64),
      updatedBy: compiler,
      updatedAtUtc: compilationUtc,
      compilationEventId: compilationEvent(event),
      qc: {
        status: qcStatus,
        updatedBy: qcStatus === "approved" ? compilerAccount(900) : null,
        updatedAtUtc: qcStatus === "approved" ? compilationUtc : null,
        rejection: null,
      },
    },
  };
}

test("Live QC list uses only current-page compiler events and patches mounted attribution", async (t) => {
  await withAsyncDocument(async () => {
    const { job } = fixture("live");
    const rows = Array.from({ length: 51 }, (_, index) => {
      const number = index + 1;
      const actor = number <= 25 ? (number % 2 ? 100 : 200) : number <= 50 ? 500 : 600;
      return compilerJob(job, number, compilerAccount(number === 2 ? 300 : actor), {
        status: number === 1 ? "noUpdate" : "done",
      });
    });
    rows.push(
      compilerJob(job, 2, compilerAccount(400), { workspaceId: "west", event: 102 }),
      compilerJob(job, 52, compilerAccount(700), { qcStatus: "approved" }),
      compilerJob(job, 53, compilerAccount(800), { pipelineId: "paper" })
    );
    delete rows[4].jobStatus.compilationEventId;
    let loads = 0;
    let emissions = 0;
    let historyPages = 0;
    let scopeChanges = 0;
    const store = createJobStore({
      service: {
        async loadJobs() {
          loads++;
          return { ok: true, data: { jobs: rows } };
        },
      },
    });
    await store.loadJobs();
    const unsubscribe = store.subscribe(() => emissions++);
    const calls = [];
    let releaseFirst;
    const catalogue = createCatalogueService({
      async request(path, { signal }) {
        calls.push({ path, signal });
        const [, , , id, route, eventId, resource] = path.split("/");
        assert.equal(route, "history");
        assert.equal(resource, "profile");
        const item = rows.find(
          (entry) =>
            entry.packageId === decodeURIComponent(id) &&
            entry.jobStatus.compilationEventId === eventId
        );
        assert.ok(item, "The canonical Package/event pair identifies the Compilation change");
        if (item === rows[0]) {
          await new Promise((resolve) => {
            releaseFirst = resolve;
          });
        }
        return {
          actor: item.jobStatus.updatedBy,
          displayName: `<Compiler ${item.jobStatus.updatedBy.split("B").at(-1)}>`,
          photoMediaType: "image/jpeg",
          photoBase64: "/9j/AA==",
        };
      },
    });
    const overlay = createJobsOverlay({
      jobStore: store,
      sourceMode: "live",
      onScopeChange() {
        scopeChanges++;
      },
      async readPackageHistory() {
        historyPages++;
        return { items: [], nextBefore: null };
      },
      readPackageHistoryProfile: catalogue.packageHistoryProfile,
    });
    overlay.setPipelineCatalogue([
      {
        id: "enc",
        name: "ENC",
        workspaces: [
          { pipelineId: "enc", workspaceId: "east", name: "East" },
          { pipelineId: "enc", workspaceId: "west", name: "West" },
        ],
      },
    ]);
    const { element } = overlay;
    const click = (node) => node.dispatchEvent(new Event("click"));
    const next = findByTag(element, "button").find(({ title }) => title === "Next page");
    const previous = findByTag(element, "button").find(({ title }) => title === "Previous page");
    const [compilationMode, qcMode] = findByTag(element, "input").filter(
      (node) => node.name === "dc-package-work-mode"
    );
    const mode = (radio) => {
      compilationMode.checked = radio === compilationMode;
      qcMode.checked = radio === qcMode;
      radio.dispatchEvent(new Event("change"));
    };
    const status = (value) => {
      const select = findByTag(element, "select")[0];
      select.value = value;
      select.dispatchEvent(new Event("change"));
    };
    const group = () => findByClass(element, "job-list__package-group")[0];
    const toggle = (open) => {
      const current = group();
      current.open = open;
      current.isConnected = true;
      current.dispatchEvent(new Event("toggle"));
    };
    const firstAttribution = () => findByClass(element, "job-qc-compiler")[0];
    try {
      mode(qcMode);
      toggle(false);
      await new Promise(setImmediate);
      assert.equal(calls.length, 0, "The panel starts closed");

      overlay.setPanelOpen(true);
      const compiler = firstAttribution();
      const action = findByClass(element, "job-status-button")[0];
      action.focus();
      element.scrollTop = 137;
      const before = { emissions, scopeChanges };
      assert.match(elementText(compiler), /No update by B100/);
      await new Promise(setImmediate);
      assert.equal(calls.length, 2, "Only the two visible uncached accounts on page 1");
      assert.equal(
        calls[0].path,
        `/v1/packages/opaque%2Fpackage%201/history/${compilationEvent(1)}/profile`
      );
      releaseFirst();
      await new Promise(setImmediate);
      assert.equal(firstAttribution(), compiler);
      assert.equal(document.activeElement, action);
      assert.equal(element.scrollTop, 137);
      assert.deepEqual({ emissions, scopeChanges }, before);
      assert.match(elementText(compiler), /No update by <Compiler 100> \(B100\)/);
      assert.equal(findByTag(compiler, "b").length, 0);
      assert.equal(findByTag(compiler, "time")[0].dateTime, compilationUtc);
      assert.equal(
        findByTag(compiler, "img")[0].getAttribute("src"),
        "data:image/jpeg;base64,/9j/AA=="
      );
      assert.equal(historyPages, 0);

      toggle(true);
      await new Promise(setImmediate);
      assert.equal(calls.length, 4, "Expanding one group adds its two distinct accounts");
      click(next);
      await new Promise(setImmediate);
      assert.equal(calls.length, 5);
      assert.ok(calls[4].path.includes("package%2026/"));
      click(next);
      await new Promise(setImmediate);
      assert.equal(calls.length, 6);
      assert.ok(calls[5].path.includes("package%2051/"));
      click(previous);
      click(previous);
      await overlay.refreshJobs({ automatic: true });
      await new Promise(setImmediate);
      assert.equal(loads, 2);
      assert.equal(calls.length, 6, "Cached current-page profiles survive refresh and paging");
      assert.equal(historyPages, 0);

      status("approved");
      await new Promise(setImmediate);
      assert.equal(calls.length, 7);
      assert.ok(calls[6].path.includes("package%2052/"));
      assert.match(elementText(firstAttribution()), /Compiled by <Compiler 700> \(B700\)/);
      assert.doesNotMatch(elementText(firstAttribution()), /B900/);
      mode(compilationMode);
      await new Promise(setImmediate);
      assert.equal(calls.length, 7, "Compilation does not enrich list rows");
      mode(qcMode);
      await overlay.showJobDetails({ jobId: rows.at(-2).id });
      await new Promise(setImmediate);
      assert.equal(historyPages, 1, "Only opening Details reads a History page");
      assert.equal(calls.length, 7);
      click(findByClass(element, "data-catalogue-overlay-panel__back")[0]);
      assert.match(elementText(firstAttribution()), /<Compiler 700>/);
      t.diagnostic(
        "51 pending Package groups: 2 initial profile reads; 2 on expansion; 1 per next page; 0 on cache hits, refresh, or Compilation. Zero History page reads until Details."
      );
    } finally {
      overlay.destroy();
      unsubscribe();
      store.destroy();
    }
  });
});

test("QC compiler work retires on reference, scope, panel, navigation and view changes", async () => {
  await withAsyncDocument(async () => {
    const { job } = fixture("live");
    let row = compilerJob(job, 1, compilerAccount(100));
    const store = createJobStore({
      service: {
        async loadJobs() {
          return { ok: true, data: { jobs: [row] } };
        },
      },
    });
    await store.loadJobs();
    const reads = [];
    const list = createJobList({
      store,
      sourceMode: "live",
      async readPackageHistory() {
        return { items: [], nextBefore: null };
      },
      readPackageHistoryProfile(packageId, event, { actor, signal }) {
        return new Promise((resolve) => reads.push({ packageId, event, actor, signal, resolve }));
      },
    });
    const scope = (workspaceId) =>
      list.setPackageScope({
        mode: "qc",
        pipelineIds: ["enc"],
        workspaceKeys: [JSON.stringify(["enc", workspaceId])],
      });
    const compiler = () => findByClass(list.element, "job-qc-compiler")[0];
    let lastAttribution;
    try {
      scope("east");
      list.setPanelOpen(true);
      await new Promise(setImmediate);
      const original = compiler();
      assert.equal(reads.length, 1);

      row = compilerJob(job, 1, compilerAccount(100), { event: 2 });
      await store.loadJobs();
      assert.equal(reads[0].signal.aborted, true);
      assert.equal(reads.length, 1, "A new event waits for the old transport to settle");
      reads[0].resolve({ displayName: "Retired" });
      await new Promise(setImmediate);
      assert.equal(reads[1].event, compilationEvent(2));
      assert.doesNotMatch(elementText(original), /Retired/);
      assert.doesNotMatch(elementText(compiler()), /Retired/);

      list.setPanelOpen(false);
      await new Promise(setImmediate);
      assert.equal(reads[1].signal.aborted, true);
      reads[1].resolve(null);
      scope("west");
      list.setPanelOpen(true);
      await new Promise(setImmediate);
      assert.equal(reads.length, 2);
      assert.equal(compiler(), undefined);

      scope("east");
      await new Promise(setImmediate);
      assert.equal(reads.length, 3);
      await list.showJobDetails({ jobId: row.id });
      await new Promise(setImmediate);
      assert.equal(reads[2].signal.aborted, true);
      reads[2].resolve(null);
      list.showJobListFromDetails();
      await new Promise(setImmediate);
      assert.equal(reads.length, 4);

      list.setMainMapActive(false);
      await new Promise(setImmediate);
      assert.equal(reads[3].signal.aborted, true);
      reads[3].resolve(null);
      row = compilerJob(job, 1, compilerAccount(200), { event: 3 });
      await store.loadJobs();
      assert.equal(reads.length, 4, "Inactive Main Map does not start a lookup after refresh");
      list.setMainMapActive(true);
      await new Promise(setImmediate);
      assert.equal(reads.length, 5);
      assert.equal(reads[4].actor, compilerAccount(200));
      assert.equal(reads[4].event, compilationEvent(3));
      lastAttribution = compiler();
    } finally {
      list.destroy();
      store.destroy();
    }
    assert.equal(reads[4].signal.aborted, true);
    reads[4].resolve({ displayName: "After disposal" });
    await new Promise(setImmediate);
    assert.doesNotMatch(elementText(lastAttribution), /After disposal/);
  });
});
