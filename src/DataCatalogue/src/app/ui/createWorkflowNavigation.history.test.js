import test from "node:test";
import assert from "node:assert/strict";
import { createWorkflowNavigation, assignmentPath } from "./createWorkflowNavigation.js";

class Element extends EventTarget {
  hidden = false;
  attributes = new Map();
  children = [];
  focusCount = 0;
  focus() {
    this.focusCount++;
  }
  setAttribute(name, value) {
    this.attributes.set(name, value);
  }
  removeAttribute(name) {
    this.attributes.delete(name);
  }
  append(...children) {
    this.children.push(...children);
  }
  contains(node) {
    return this === node || this.children.some((child) => child.contains?.(node));
  }
}

function deferred() {
  let resolve;
  const promise = new Promise((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

function fixture({ initialPath = "/", creator } = {}) {
  const locationRef = { pathname: initialPath };
  const historyChanges = [];
  const historyRef = {
    pushState(_state, _unused, path) {
      locationRef.pathname = path;
      historyChanges.push({ type: "push", path });
    },
    replaceState(_state, _unused, path) {
      locationRef.pathname = path;
      historyChanges.push({ type: "replace", path });
    },
  };
  const windowRef = new EventTarget();
  const documentRef = { title: "", activeElement: null };
  const button = new Element();
  const home = new Element();
  const creatorButton = new Element();
  creatorButton.hidden = true;
  const lastUpdated = new Element();
  const navbar = {
    element: {
      querySelector(selector) {
        return {
          "#feature-assignment-toggle": button,
          "#package-creator-toggle": creatorButton,
          ".navbar-title-link": home,
          "#last-updated": lastUpdated,
        }[selector];
      },
    },
    jobsButton: new Element(),
    filtersButton: new Element(),
    filtersPopover: new Element(),
  };
  const jobsWorkflowHost = new Element();
  const shellElement = new Element();
  const page = {
    element: new Element(),
    allowLeave: async () => true,
    activate() {},
    selectPackage: async (id) => {
      selectedPackageIds.push(id);
      return true;
    },
    destroy() {},
  };
  let jobsOpens = 0;
  const selectedPackageIds = [];
  let onPackageSelected;
  const navigation = createWorkflowNavigation({
    locationRef,
    historyRef,
    windowRef,
    documentRef,
    navbar,
    shellElement,
    jobsWorkflowHost,
    createCreator: creator ? () => creator : undefined,
    createPage(options) {
      onPackageSelected = options.onPackageSelected;
      return page;
    },
    onOpenJobs() {
      jobsOpens++;
    },
  });
  return {
    navigation,
    page,
    navbar,
    button,
    home,
    creatorButton,
    jobsWorkflowHost,
    documentRef,
    locationRef,
    historyChanges,
    getJobsOpens: () => jobsOpens,
    getSelectedPackageIds: () => [...selectedPackageIds],
    async selectPackage(id) {
      onPackageSelected(id);
    },
    pop(path) {
      locationRef.pathname = path;
      windowRef.dispatchEvent(new Event("popstate"));
    },
  };
}

const flush = async () => {
  await new Promise((resolve) => setImmediate(resolve));
};

async function openPackage(f, id = "A") {
  assert.equal(await f.navigation.openAssignment(), true);
  await f.selectPackage(id);
  assert.equal(f.locationRef.pathname, assignmentPath(id));
}

test("Back then Forward while leave decision is pending cannot hide the accepted Package route", async () => {
  const f = fixture();
  await openPackage(f);
  const leave = deferred();
  let decisions = 0;
  f.page.allowLeave = () => {
    decisions++;
    return leave.promise;
  };

  f.pop("/");
  await flush();
  f.pop("/assignments/packages/A");
  await flush();
  leave.resolve(true);
  await flush();
  await flush();

  assert.equal(decisions, 1);
  assert.equal(f.locationRef.pathname, "/assignments/packages/A");
  assert.equal(f.jobsWorkflowHost.hidden, true);
  assert.equal(f.page.element.hidden, false);
  assert.equal(f.button.attributes.get("aria-current"), "page");
  assert.equal(f.getJobsOpens(), 0);
  assert.equal(
    f.historyChanges.some(({ type }) => type === "replace"),
    false
  );
  f.navigation.destroy();
});

test("Latest Back intent wins over older history decisions without a duplicate confirmation", async () => {
  const f = fixture();
  await openPackage(f);
  const leave = deferred();
  let decisions = 0;
  f.page.allowLeave = () => {
    decisions++;
    return leave.promise;
  };

  f.pop("/");
  f.pop("/assignments/packages/A");
  f.pop("/");
  leave.resolve(true);
  await flush();
  await flush();

  assert.equal(decisions, 1);
  assert.equal(f.locationRef.pathname, "/");
  assert.equal(f.jobsWorkflowHost.hidden, false);
  assert.equal(f.page.element.hidden, true);
  assert.equal(f.home.attributes.get("aria-current"), "page");
  assert.equal(f.getJobsOpens(), 1);
  f.navigation.destroy();
});

test("A canceled leave restores the accepted Package URL without opening Jobs", async () => {
  const f = fixture();
  await openPackage(f);
  const leave = deferred();
  f.page.allowLeave = () => leave.promise;
  f.pop("/");
  leave.resolve(false);
  await flush();

  assert.equal(f.locationRef.pathname, "/assignments/packages/A");
  assert.equal(f.jobsWorkflowHost.hidden, true);
  assert.deepEqual(f.historyChanges.at(-1), {
    type: "replace",
    path: "/assignments/packages/A",
  });
  assert.equal(f.getJobsOpens(), 0);
  f.navigation.destroy();
});

test("Button navigation supersedes pending history without stale Jobs visibility", async () => {
  const f = fixture();
  await openPackage(f);
  const leave = deferred();
  f.page.allowLeave = () => leave.promise;
  f.pop("/");
  const assignment = f.navigation.openAssignment();
  leave.resolve(true);
  assert.equal(await assignment, true);

  assert.equal(f.jobsWorkflowHost.hidden, true);
  assert.equal(f.locationRef.pathname, "/assignments/packages/A");
  assert.equal(f.getJobsOpens(), 0);
  f.navigation.destroy();
});

test("Destroy prevents deferred decisions from publishing or reopening the Jobs host", async () => {
  const f = fixture();
  await openPackage(f);
  const leave = deferred();
  f.page.allowLeave = () => leave.promise;
  f.pop("/");
  f.pop("/assignments/packages/A");
  f.navigation.destroy();
  leave.resolve(true);
  await flush();
  assert.equal(f.jobsWorkflowHost.hidden, true);
  assert.equal(f.getJobsOpens(), 0);
});

test("Cancel applies to the newest Back intent without opening another leave dialog", async () => {
  const f = fixture();
  await openPackage(f);
  const leave = deferred();
  let decisions = 0;
  f.page.allowLeave = () => {
    decisions++;
    return leave.promise;
  };
  f.pop("/");
  f.pop("/assignments/packages/A");
  f.pop("/");
  leave.resolve(false);
  await flush();
  await flush();

  assert.equal(decisions, 1);
  assert.equal(f.locationRef.pathname, "/assignments/packages/A");
  assert.equal(f.jobsWorkflowHost.hidden, true);
  assert.equal(f.getJobsOpens(), 0);
  f.navigation.destroy();
});

test("A superseded deep-link selection cannot accept an older URL", async () => {
  const f = fixture();
  await f.navigation.openAssignment();
  const firstSelection = deferred();
  const selected = [];
  f.page.selectPackage = (id) => {
    selected.push(id);
    return id === "A" ? firstSelection.promise : Promise.resolve(true);
  };
  f.pop("/assignments/packages/A");
  await flush();
  f.pop("/assignments/packages/B");
  firstSelection.resolve(true);
  await flush();
  await flush();

  assert.deepEqual(selected, ["A", "B"]);
  assert.equal(f.locationRef.pathname, "/assignments/packages/B");
  assert.equal(f.jobsWorkflowHost.hidden, true);
  assert.equal(f.page.element.hidden, false);
  f.navigation.destroy();
});

test("Direct assignment URLs do not focus their navbar link on initialization", async () => {
  const f = fixture({ initialPath: "/assignments" });
  try {
    await flush();
    assert.equal(f.button.attributes.get("aria-current"), "page");
    assert.equal(f.button.focusCount, 0);
    assert.equal(f.home.focusCount, 0);
  } finally {
    f.navigation.destroy();
  }
});

test("Navigation moves focus only when the active element is inside the hidden workflow", async () => {
  const f = fixture();
  try {
    const oldJobsControl = new Element();
    f.jobsWorkflowHost.append(oldJobsControl);
    f.documentRef.activeElement = oldJobsControl;
    assert.equal(await f.navigation.openAssignment(), true);
    assert.equal(f.button.focusCount, 1);

    f.documentRef.activeElement = f.button;
    assert.equal(await f.navigation.openJobs(), true);
    assert.equal(f.home.focusCount, 0);

    f.documentRef.activeElement = f.jobsWorkflowHost;
    assert.equal(await f.navigation.openAssignment(), true);
    f.documentRef.activeElement = f.page.element;
    assert.equal(await f.navigation.openJobs(), true);
    assert.equal(f.home.focusCount, 1);
  } finally {
    f.navigation.destroy();
  }
});

test("IIS subapplication routes open the selected Package and return to the local main map", async () => {
  const f = fixture({ initialPath: "/catalogue/" });
  assert.equal(await f.navigation.openAssignment(), true);
  assert.equal(f.locationRef.pathname, "/catalogue/assignments");
  await f.selectPackage("pkg/100");
  assert.equal(f.locationRef.pathname, "/catalogue/assignments/packages/pkg%2F100");
  assert.equal(await f.navigation.openJobs(), true);
  assert.equal(f.locationRef.pathname, "/catalogue/");
  f.navigation.destroy();
});

test("IIS Package deep links open directly and preserve their mount path", async () => {
  const f = fixture({ initialPath: "/catalogue/assignments/packages/pkg%2F100" });
  await flush();
  assert.equal(f.jobsWorkflowHost.hidden, true);
  assert.equal(f.locationRef.pathname, "/catalogue/assignments/packages/pkg%2F100");
  assert.deepEqual(f.getSelectedPackageIds(), ["pkg/100"]);
  assert.equal(f.button.attributes.get("aria-current"), "page");
  f.navigation.destroy();
});

test("Creator uses the shared IIS route and guards Back and cross-workflow navigation", async () => {
  let active = false;
  let leave = false;
  let checks = 0;
  const creator = {
    element: new Element(),
    activate() {
      active = true;
    },
    deactivate() {
      active = false;
    },
    allowLeave() {
      checks++;
      return leave;
    },
    destroy() {},
  };
  const f = fixture({ initialPath: "/catalogue/packages/create", creator });
  assert.equal(active, true);
  assert.equal(f.documentRef.title, "Package Creator");
  assert.equal(f.creatorButton.hidden, false);
  assert.equal(f.creatorButton.attributes.get("href"), "/catalogue/packages/create");

  f.pop("/catalogue/");
  await flush();
  assert.equal(active, true);
  assert.equal(f.locationRef.pathname, "/catalogue/packages/create");
  assert.equal(await f.navigation.openAssignment(), false);
  assert.equal(checks, 2);

  leave = true;
  f.documentRef.activeElement = creator.element;
  assert.equal(await f.navigation.openAssignment(), true);
  assert.equal(active, false);
  assert.equal(f.button.focusCount, 1);
  assert.equal(f.locationRef.pathname, "/catalogue/assignments");
  f.pop("/catalogue/packages/create");
  await flush();
  assert.equal(active, true);
  assert.equal(f.documentRef.title, "Package Creator");
  f.navigation.destroy();
});

test("Creator stays unavailable in the legacy workflow", async () => {
  const f = fixture({ initialPath: "/catalogue/packages/create" });
  assert.equal(f.creatorButton.hidden, true);
  assert.equal(f.jobsWorkflowHost.hidden, false);
  assert.equal(await f.navigation.openCreator(), false);
  f.navigation.destroy();
});

test("failed browser Package selection restores the committed route without pushing history", async () => {
  const f = fixture();
  try {
    await openPackage(f);
    f.page.getSelectedPackageShortId = () => "A";
    f.page.selectPackage = async () => false;
    f.pop("/assignments/packages/unavailable");
    await flush();
    assert.equal(f.locationRef.pathname, assignmentPath("A"));
    assert.deepEqual(f.historyChanges.at(-1), { type: "replace", path: assignmentPath("A") });
  } finally {
    f.navigation.destroy();
  }
});
