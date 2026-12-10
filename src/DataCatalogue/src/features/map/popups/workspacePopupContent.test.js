import assert from "node:assert/strict";
import test from "node:test";
import { createCatalogueService } from "../../../shared/api/catalogueService.js";
import { loadWorkspaceOverview } from "../../../shared/api/loadWorkspaceOverview.js";
import {
  createWorkspaceGeometrySource,
  hasSameWorkspaceOverviewGeometry,
} from "../workspaces/createWorkspaceGeometrySource.js";
import { createWorkspaceLockController } from "../workspaces/createWorkspaceLockController.js";
import { createWorkspaceOverlay } from "../workspaces/createWorkspaceOverlay.js";
import { createWorkspacePopup, watchWorkspacePopupSelection } from "./workspacePopupContent.js";

const pipelineId = "survey";
const workspaceId = "01ab2345-6789-4abc-9678-123456789abc";
const scope = { pipelineId, workspaceId };
const graphic = {
  attributes: { ...scope, workspaceName: "Example", pipelineName: "Survey", openJobs: 5 },
};
const lockPath = `/v1/pipelines/${pipelineId}/workspaces/${workspaceId}/lock`;
const esriJSON = JSON.stringify({
  rings: [
    [
      [0, 0],
      [0, 1],
      [1, 1],
      [0, 0],
    ],
  ],
  spatialReference: { wkid: 4326 },
});

const flush = () => new Promise(setImmediate);

class CustomContent {
  constructor(properties) {
    Object.assign(this, properties);
  }
}

class Element extends EventTarget {
  children = [];
  attributes = new Map();
  classList = { add: (value) => (this.className += ` ${value}`) };
  isConnected = true;
  hidden = false;
  value = "";
  constructor(tagName) {
    super();
    this.tagName = tagName;
  }
  get parentNode() {
    return this.parent;
  }
  get ownerDocument() {
    return document;
  }
  getRootNode() {
    return this.parent?.getRootNode() ?? this.root ?? document;
  }
  checkVisibility() {
    return !this.hidden;
  }
  get textContent() {
    return this.children.length
      ? this.children.map((node) => node.textContent).join("")
      : this.value;
  }
  set textContent(value) {
    this.children = [];
    this.value = value;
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
  append(...nodes) {
    this.children.push(...nodes);
    for (const node of nodes) node.parent = this;
  }
  prepend(node) {
    this.children.unshift(node);
    node.parent = this;
  }
  insertBefore(node, anchor) {
    this.children.splice(this.children.indexOf(anchor), 0, node);
    node.parent = this;
  }
  remove() {
    if (!this.parent) return;
    const root = this.getRootNode();
    if (this.contains(root.activeElement)) {
      root.activeElement = null;
      document.activeElement = null;
    }
    this.parent.children = this.parent.children.filter((node) => node !== this);
    this.isConnected = false;
    this.parent = null;
  }
  contains(node) {
    return node === this || this.children.some((child) => child.contains(node));
  }
  focus(options) {
    this.focusOptions = options;
    const root = this.getRootNode();
    document.activeElement = root.host ?? this;
    root.activeElement = this;
  }
}

async function withDocument(callback) {
  const prior = {
    document: globalThis.document,
    window: globalThis.window,
    MutationObserver: globalThis.MutationObserver,
    IntersectionObserver: globalThis.IntersectionObserver,
  };
  const mutationCallbacks = new Set();
  const intersectionCallbacks = new Set();
  globalThis.document = {
    createElement: (tag) => new Element(tag),
    activeElement: null,
    body: new Element("body"),
  };
  globalThis.IntersectionObserver = class {
    constructor(callback) {
      this.callback = callback;
    }
    observe() {
      intersectionCallbacks.add(this.callback);
    }
    disconnect() {
      intersectionCallbacks.delete(this.callback);
    }
  };
  globalThis.window = new EventTarget();
  globalThis.MutationObserver = class {
    constructor(callback) {
      this.callback = callback;
    }
    observe() {
      mutationCallbacks.add(this.callback);
    }
    disconnect() {
      mutationCallbacks.delete(this.callback);
    }
  };
  try {
    await callback(
      () => {
        for (const notify of mutationCallbacks) notify();
      },
      () => {
        for (const notify of intersectionCallbacks) notify([{ isIntersecting: false }]);
      }
    );
    assert.equal(document.body.children.length, 0);
    assert.equal(mutationCallbacks.size, 0);
    assert.equal(intersectionCallbacks.size, 0);
  } finally {
    for (const [key, value] of Object.entries(prior)) {
      if (value === undefined) delete globalThis[key];
      else globalThis[key] = value;
    }
  }
}

function escape() {
  const event = new Event("keydown", { cancelable: true });
  Object.defineProperty(event, "key", { value: "Escape" });
  window.dispatchEvent(event);
  return event.defaultPrevented;
}

function clickThrough(...path) {
  const event = new Event("click");
  Object.defineProperty(event, "composedPath", { value: () => path });
  window.dispatchEvent(event);
}

function createPopup(service, schedule = () => 1) {
  const lock =
    service &&
    createWorkspaceLockController({
      service,
      schedule,
      unschedule() {},
    });
  const popup = createWorkspacePopup({ CustomContent, lock });
  return {
    ...popup,
    lock,
    content(feature = graphic) {
      return popup.template.content[0].creator({ graphic: feature });
    },
    destroy() {
      lock?.setSelection(null);
      popup.destroy();
    },
  };
}

function details(content) {
  return content.children
    .find(({ tagName }) => tagName === "section")
    .children[1].children.map((row) => row.children.map((cell) => cell.textContent));
}

function actions(content) {
  const [take, owner] = content.children[0].children;
  const [status, retry] = content.children[1].children;
  return { take, owner, status, retry };
}

function confirmation(content) {
  const popover = document.body.children.find(
    (node) => node.tagName === "calcite-popover" && content.contains(node.referenceElement)
  );
  if (!popover) return null;
  const [question, controls] = popover.children[0].children;
  const [cancel, confirm] = controls.children;
  return { popover, question, confirm, cancel };
}

test("native title owns the header; facts preserve names and valid counts", () =>
  withDocument(() => {
    const popup = createPopup();
    const name = '<img src="x" onerror="alert(1)">';
    const feature = { attributes: { ...graphic.attributes, workspaceName: name } };
    assert.equal(
      popup.template.title({ graphic: feature }),
      "&lt;img src=&quot;x&quot; onerror=&quot;alert(1)&quot;&gt;"
    );
    assert.deepEqual(popup.template.actions, []);
    assert.equal(popup.template.overwriteActions, true);
    const content = popup.content(feature);
    assert.ok(!content.children.some(({ tagName }) => tagName === "header"));
    assert.deepEqual(details(content), [
      ["Workstream", "Survey"],
      ["Open packages", "5"],
    ]);
    const { take, owner } = actions(content);
    assert.equal(take.type, "button");
    assert.equal(take.getAttribute("aria-disabled"), "true");
    assert.equal(take.children[0].getAttribute("icon"), "hammer-lock");
    assert.equal(owner.children[1].textContent, "Unavailable");
    for (const openJobs of [null, undefined, -1, 2.5, "5", Number.MAX_SAFE_INTEGER + 1]) {
      assert.deepEqual(details(popup.content({ attributes: { ...scope, openJobs } })), [
        ["Workstream", "Unavailable"],
      ]);
    }
    assert.deepEqual(details(popup.content({ attributes: { ...scope, openJobs: 0 } })).at(-1), [
      "Open packages",
      "0",
    ]);
    const unnamed = {
      attributes: { ...scope, workspaceName: workspaceId, pipelineName: pipelineId },
    };
    assert.equal(popup.template.title({ graphic: unnamed }), "Workspace");
    assert.deepEqual(details(popup.content(unnamed)), [["Workstream", "Unavailable"]]);
    popup.destroy();
  }));

test("public watcher selects only the visible Workspace layer and native selection", () => {
  const layer = { visible: true };
  const selected = { ...graphic, layer, visible: true };
  const other = { ...graphic, layer: { visible: true } };
  const popup = { visible: false, selectedFeature: selected };
  const view = { popup };
  const scopes = [];
  let tick;
  let removed = false;
  const handle = watchWorkspacePopupSelection({
    view,
    layer,
    watch(expression, callback, options) {
      assert.deepEqual(options, { initial: true, sync: true });
      tick = () => callback(expression());
      tick();
      return {
        remove() {
          removed = true;
        },
      };
    },
    select: (value) => scopes.push(value),
  });
  popup.visible = true;
  tick();
  popup.selectedFeature = other;
  tick();
  popup.selectedFeature = selected;
  selected.visible = false;
  tick();
  selected.visible = true;
  layer.visible = false;
  tick();
  layer.visible = true;
  popup.selectedFeature = null;
  popup.viewModel = { selectedFeature: selected };
  tick();
  popup.collapsed = true;
  tick();
  popup.collapsed = false;
  popup.featureMenuOpen = true;
  tick();
  popup.featureMenuOpen = false;
  tick();
  view.popup = { visible: true, selectedFeature: selected };
  tick();
  view.popup.visible = false;
  tick();
  handle.remove();
  assert.deepEqual(scopes, [
    null,
    scope,
    null,
    null,
    null,
    scope,
    null,
    null,
    scope,
    null,
    scope,
    null,
  ]);
  assert.equal(removed, true);
});

test("recreated content shares reads and supports Escape, confirmation and profiles", () =>
  withDocument(async () => {
    const { promise, resolve } = Promise.withResolvers();
    const claims = [];
    let reads = 0;
    const profileName = "<Example Owner>";
    const popup = createPopup({
      read() {
        reads++;
        return promise;
      },
      async profile() {
        return { displayName: profileName, photoSrc: "data:image/png;base64,iVBORw0KGgo=" };
      },
      async claim(...args) {
        claims.push(args);
      },
    });
    const first = actions(popup.content());
    popup.lock.setSelection(scope);
    assert.match(first.status.textContent, /Checking/);
    const current = popup.content();
    const { take, owner } = actions(current);
    resolve({ owner: "b23", isOwnedByCurrentUser: false });
    await flush();
    assert.equal(reads, 1);
    assert.equal(take.textContent, "Claim workspace");
    assert.equal(owner.children[1].textContent, profileName);
    assert.equal(owner.children[1].children.length, 0);
    const photo = owner.children.at(-1);
    assert.equal(photo.tagName, "img");
    photo.onerror();
    assert.equal(owner.children[1].textContent, profileName);
    assert.equal(owner.children.length, 2);
    first.take.onclick();
    assert.equal(confirmation(current), null);
    take.onclick();
    const firstPrompt = confirmation(current);
    assert.equal(firstPrompt.popover.open, true);
    assert.equal(firstPrompt.popover.parentNode, document.body);
    assert.equal(current.contains(firstPrompt.popover), false);
    assert.equal(firstPrompt.popover.label, "Claim workspace?");
    assert.equal(take.getAttribute("data-appearance"), "primary");
    assert.equal(firstPrompt.cancel.getAttribute("data-appearance"), "secondary");
    assert.equal(firstPrompt.confirm.getAttribute("data-appearance"), "primary");
    clickThrough(firstPrompt.cancel, firstPrompt.popover, document.body);
    clickThrough(take.children[0], take, document.body);
    assert.equal(confirmation(current).popover, firstPrompt.popover);
    assert.equal(firstPrompt.popover.referenceElement, take);
    assert.equal(firstPrompt.popover.overlayPositioning, "fixed");
    assert.equal(firstPrompt.popover.triggerDisabled, true);
    assert.equal(take.getAttribute("aria-haspopup"), "dialog");
    assert.equal(take.getAttribute("aria-expanded"), "true");
    assert.equal(
      firstPrompt.question.textContent,
      "Claim workspace? Currently owned by <Example Owner> (b23)."
    );
    assert.deepEqual(details(current), [
      ["Workstream", "Survey"],
      ["Open packages", "5"],
    ]);
    firstPrompt.popover.dispatchEvent(new Event("calcitePopoverOpen"));
    assert.equal(document.activeElement, firstPrompt.cancel);

    let receivedByPopup = 0;
    window.addEventListener("keydown", () => receivedByPopup++);
    assert.equal(escape(), true);
    assert.equal(confirmation(current), null);
    assert.equal(take.getAttribute("aria-expanded"), "false");
    assert.equal(document.activeElement, take);
    assert.equal(receivedByPopup, 0);
    assert.equal(escape(), false);
    assert.equal(receivedByPopup, 1);

    take.onclick();
    const secondPrompt = confirmation(current);
    firstPrompt.popover.dispatchEvent(new Event("calcitePopoverBeforeClose"));
    firstPrompt.cancel.onclick();
    firstPrompt.confirm.onclick();
    assert.equal(confirmation(current).popover, secondPrompt.popover);
    secondPrompt.cancel.focus();
    secondPrompt.cancel.onclick();
    assert.equal(confirmation(current), null);
    assert.equal(document.activeElement, take);
    assert.deepEqual(claims, []);

    take.onclick();
    const invoked = confirmation(current);
    invoked.confirm.onclick();
    invoked.confirm.onclick();
    assert.deepEqual(claims, [[scope, "b23"]]);
    await flush();
    assert.equal(reads, 2);
    popup.destroy();
    assert.equal(popup.content(), null);
  }));

test("manual Overview refresh reuses geometry and preserves authoritative ownership", (t) =>
  withDocument(async () => {
    const calls = [];
    let overviewOwner = "b1";
    let lockOwner = null;
    const catalogue = createCatalogueService({
      async request(path) {
        calls.push(path);
        if (path === "/v1/pipelines")
          return { page: 1, pageSize: 20, totalCount: 1, items: [{ id: pipelineId }] };
        if (path === `/v1/pipelines/${pipelineId}/workspaces/overview`)
          return {
            page: 1,
            pageSize: 20,
            totalCount: 1,
            items: [
              { workspace: { id: workspaceId, owner: overviewOwner }, esriJSON, packages: null },
            ],
          };
        if (path === lockPath) return { ...scope, owner: lockOwner, isOwnedByCurrentUser: false };
        if (path === `${lockPath}/profile`) return null;
        assert.fail(`Unexpected request: ${path}`);
      },
    });
    const popup = createPopup(catalogue.workspaceLocks);
    let prepared = 0;
    let cleared = 0;
    let overview;
    const overlay = createWorkspaceOverlay({
      source: createWorkspaceGeometrySource({ catalogue, getOverview: () => overview }),
      renderer: {
        prepare(polygon) {
          prepared++;
          return polygon;
        },
        clear() {
          cleared++;
        },
        stop() {},
        replace() {},
        destroy: popup.destroy,
      },
    });
    async function refresh() {
      const snapshot = await loadWorkspaceOverview(catalogue);
      const reuse =
        overlay.getStatus() === "ready" &&
        hasSameWorkspaceOverviewGeometry(overview, snapshot.overview);
      overview = snapshot.overview;
      await overlay.setContext(
        { id: "workspace-catalog", workspaces: snapshot.workspaces },
        { reload: !reuse, autoFocus: false }
      );
    }

    await refresh();
    const content = popup.content();
    const { owner, take } = actions(content);
    assert.equal(owner.children[1].textContent, "Unavailable");
    popup.lock.setSelection(scope);
    await flush();
    overviewOwner = "b99";
    await refresh();
    assert.equal(owner.children[1].textContent, "Unlocked");
    assert.equal(take.getAttribute("aria-disabled"), "false");
    assert.deepEqual(details(content), [
      ["Workstream", "Survey"],
      ["Open packages", "5"],
    ]);
    assert.equal(prepared, 1);
    assert.equal(cleared, 1);
    const refreshCalls = ["/v1/pipelines", `/v1/pipelines/${pipelineId}/workspaces/overview`];
    assert.deepEqual(calls, [...refreshCalls, lockPath, ...refreshCalls]);

    lockOwner = "b13";
    popup.lock.refresh();
    popup.lock.refresh();
    await flush();
    assert.equal(owner.children[1].textContent, "b13");
    assert.equal(take.textContent, "Claim workspace");
    assert.deepEqual(calls, [
      ...refreshCalls,
      lockPath,
      ...refreshCalls,
      lockPath,
      `${lockPath}/profile`,
    ]);
    t.diagnostic(
      "Startup and manual Refresh: 2 Pipeline GETs, 2 Overview GETs, 2 lock GETs, 1 profile GET, 1 geometry preparation"
    );
    take.onclick();
    const prompt = confirmation(content);
    prompt.popover.dispatchEvent(new Event("calcitePopoverOpen"));
    const beforeAutomatic = calls.length;
    overviewOwner = "b100";
    await refresh();
    assert.equal(confirmation(content).popover, prompt.popover);
    assert.equal(document.activeElement, prompt.cancel);
    assert.equal(prepared, 1);
    assert.deepEqual(calls.slice(beforeAutomatic), refreshCalls);
    assert.equal(owner.children[1].textContent, "b13");
    t.diagnostic("Automatic Overview with an open claim prompt: 0 lock GETs, 0 profile GETs");
    overlay.destroy();
    popup.lock.refresh();
    assert.equal(calls.length, beforeAutomatic + 2);
  }));

test("failed read is unavailable; Retry can authorize release and refresh to unlocked", () =>
  withDocument(async () => {
    let calls = 0;
    let releases = 0;
    const popup = createPopup({
      async read() {
        calls++;
        if (calls === 1)
          throw Object.assign(new Error("Authentication required."), { status: 401 });
        return calls === 2
          ? { owner: "b23", isOwnedByCurrentUser: true }
          : { owner: null, isOwnedByCurrentUser: false };
      },
      async release(value) {
        assert.deepEqual(value, scope);
        releases++;
      },
      async profile() {
        return null;
      },
    });
    const { take, owner, retry, status } = actions(popup.content());
    popup.lock.setSelection(scope);
    await flush();
    assert.equal(owner.children[1].textContent, "Unavailable");
    assert.equal(take.getAttribute("aria-disabled"), "true");
    assert.match(status.textContent, /Sign in/);
    assert.equal(retry.hidden, false);
    assert.equal(retry.getAttribute("data-appearance"), "secondary");
    take.onclick();
    assert.equal(releases, 0);
    retry.onclick();
    await flush();
    assert.equal(owner.children[1].textContent, "You");
    assert.match(owner.textContent, /b23/);
    assert.equal(take.textContent, "Release workspace");
    assert.equal(take.getAttribute("data-appearance"), "secondary");
    assert.equal(take.getAttribute("data-slot-label"), "Release workspace");
    take.onclick();
    assert.equal(take.textContent, "Release workspace");
    assert.equal(take.getAttribute("aria-disabled"), "true");
    assert.match(status.textContent, /Updating ownership/);
    take.onclick();
    assert.equal(releases, 1);
    await flush();
    assert.equal(calls, 3);
    assert.equal(owner.children[1].textContent, "Unlocked");
    assert.equal(take.textContent, "Claim workspace");
    popup.destroy();
  }));

test("only the current anchored token can act through polls, recreation, and dismissal", (t) =>
  withDocument(async (notifyMutations) => {
    const calls = [];
    let owner = "b23";
    let shouldFail = false;
    const profile = Promise.withResolvers();
    let poll;
    const popup = createPopup(
      {
        async read() {
          calls.push("read");
          if (shouldFail) throw new Error("Offline");
          return { owner, isOwnedByCurrentUser: false };
        },
        async profile(_scope, account) {
          calls.push(`profile:${account}`);
          return account === "b23" ? profile.promise : null;
        },
        async claim() {
          calls.push("claim");
        },
      },
      (callback, delay) => {
        assert.equal(delay, 30_000);
        poll = callback;
        return 1;
      }
    );
    let content = popup.content();
    let { take } = actions(content);
    popup.lock.setSelection(scope);
    await flush();
    take.onclick();
    const original = confirmation(content);
    original.popover.dispatchEvent(new Event("calcitePopoverOpen"));
    assert.equal(document.activeElement, original.cancel);
    assert.match(original.question.textContent, /b23/);

    poll();
    profile.resolve({ displayName: "Example owner" });
    await flush();
    assert.equal(confirmation(content).popover, original.popover);
    assert.equal(document.activeElement, original.cancel);
    assert.match(original.question.textContent, /Example owner \(b23\)/);
    assert.deepEqual(calls, ["read", "profile:b23", "read"]);

    const next = popup.content();
    const nextTake = actions(next).take;
    assert.equal(confirmation(next), null);
    assert.equal(confirmation(content), null);
    assert.equal(document.activeElement, null);
    assert.equal(nextTake.getAttribute("aria-disabled"), "false");
    nextTake.onclick();
    original.confirm.onclick();
    original.popover.dispatchEvent(new Event("calcitePopoverClose"));
    const outside = document.createElement("button");
    outside.focus();
    clickThrough(outside, document.body);
    assert.equal(confirmation(next), null);
    assert.equal(document.activeElement, outside);

    nextTake.onclick();
    const outsideDismissal = confirmation(next);
    outsideDismissal.cancel.focus();
    clickThrough(outside, document.body);
    assert.equal(confirmation(next), null);
    assert.equal(document.activeElement, null);

    nextTake.onclick();
    const beforeOwnerChange = confirmation(next);
    owner = "b99";
    popup.lock.refresh();
    await flush();
    beforeOwnerChange.confirm.onclick();
    assert.equal(confirmation(next), null);

    nextTake.onclick();
    shouldFail = true;
    popup.lock.refresh();
    await flush();
    assert.equal(confirmation(next), null);
    assert.equal(nextTake.getAttribute("aria-disabled"), "true");
    shouldFail = false;
    popup.lock.refresh();
    await flush();

    nextTake.onclick();
    const detached = confirmation(next);
    nextTake.remove();
    outside.focus();
    notifyMutations();
    detached.confirm.onclick();
    assert.equal(confirmation(next), null);
    assert.equal(document.activeElement, outside);
    assert.equal(escape(), false);

    content = popup.content();
    take = actions(content).take;
    take.onclick();
    const deactivated = confirmation(content);
    deactivated.cancel.focus();
    popup.lock.setEnabled(false);
    assert.equal(document.activeElement, null);
    deactivated.confirm.onclick();
    assert.equal(confirmation(content), null);
    assert.equal(escape(), false);
    const beforeDestroy = calls.length;
    popup.destroy();
    assert.equal(calls.length, beforeDestroy);
    assert.deepEqual(calls, ["read", "profile:b23", "read", "read", "profile:b99", "read", "read"]);
    t.diagnostic(
      "5 ownership reads (selection, poll, refreshed reads), 2 profile reads, and 0 prompt writes"
    );
  }));

for (const invalidation of ["owner change", "read error"]) {
  test(`takeover focus follows the current binding after ${invalidation}`, () =>
    withDocument(async () => {
      let pendingRead;
      let writes = 0;
      const popup = createPopup({
        read() {
          pendingRead = Promise.withResolvers();
          return pendingRead.promise;
        },
        async profile() {
          return null;
        },
        async claim() {
          writes++;
        },
      });
      const content = popup.content();
      const { take } = actions(content);
      const shadowHost = document.createElement("arcgis-popup");
      const shadow = new Element("#shadow-root");
      shadow.host = shadowHost;
      shadow.root = shadow;
      shadow.append(content);
      const outside = document.createElement("button");
      popup.lock.setSelection(scope);

      for (const moveFocus of [false, true]) {
        pendingRead.resolve({ owner: "b23", isOwnedByCurrentUser: false });
        await flush();
        take.onclick();
        const prompt = confirmation(content);
        prompt.popover.dispatchEvent(new Event("calcitePopoverOpen"));
        assert.equal(document.activeElement, prompt.cancel);
        popup.lock.refresh();
        if (moveFocus) outside.focus();
        if (invalidation === "read error") pendingRead.reject(new Error("Offline"));
        else pendingRead.resolve({ owner: "b99", isOwnedByCurrentUser: false });
        await flush();

        assert.equal(confirmation(content), null);
        assert.equal(document.activeElement, moveFocus ? outside : shadowHost);
        if (!moveFocus) {
          assert.equal(shadow.activeElement, take);
          assert.deepEqual(take.focusOptions, { preventScroll: true });
        }
        prompt.confirm.onclick();
        assert.equal(writes, 0);
        if (!moveFocus) popup.lock.refresh();
      }
      popup.destroy();
    }));
}

test("hidden or clipped anchors and removed overlay hosts retire only their own prompt", () =>
  withDocument(async (notifyMutations, notifyClipped) => {
    let reads = 0;
    let writes = 0;
    const popup = createPopup({
      async read() {
        reads++;
        return { owner: "b23", isOwnedByCurrentUser: false };
      },
      async profile() {
        return null;
      },
      async claim() {
        writes++;
      },
    });
    const content = popup.content();
    const { take } = actions(content);
    popup.lock.setSelection(scope);
    await flush();

    for (const invalidate of [
      () => {
        take.hidden = true;
        notifyMutations();
      },
      notifyClipped,
      ({ popover }) => {
        popover.remove();
        notifyMutations();
      },
    ]) {
      take.onclick();
      const prompt = confirmation(content);
      prompt.popover.dispatchEvent(new Event("calcitePopoverOpen"));
      invalidate(prompt);
      assert.equal(confirmation(content), null);
      assert.equal(take.getAttribute("aria-expanded"), "false");
      assert.equal(escape(), false);
      take.hidden = false;
      take.onclick();
      const next = confirmation(content);
      prompt.confirm.onclick();
      assert.equal(confirmation(content).popover, next.popover);
      next.cancel.onclick();
    }
    assert.equal(reads, 1);
    assert.equal(writes, 0);
    popup.destroy();
  }));

test("Switching count meaning updates the mounted Workspace popup without restarting ownership", async () => {
  await withDocument(async () => {
    let calls = 0;
    let mode = "compilation";
    const lock = createWorkspaceLockController({
      service: {
        async read() {
          calls++;
          return { owner: null, isOwnedByCurrentUser: false };
        },
      },
      schedule: () => 1,
      unschedule() {},
    });
    const popup = createWorkspacePopup({
      CustomContent,
      lock,
      getCount: () => ({ count: 2, mode }),
    });
    try {
      const content = popup.template.content[0].creator({ graphic });
      const { take } = actions(content);
      lock.setSelection(scope);
      await Promise.resolve();
      const before = calls;
      assert.equal(before, 1);
      assert.deepEqual(details(content).at(-1), ["Open packages", "2"]);
      mode = "qc";
      popup.updateCount(scope);
      assert.deepEqual(details(content).at(-1), ["Packages pending QC", "2"]);
      assert.equal(actions(content).take, take);
      assert.equal(calls, before);
    } finally {
      lock.setSelection(null);
      popup.destroy();
    }
  });
});
