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

class Element {
  children = [];
  attributes = new Map();
  isConnected = true;
  hidden = false;
  value = "";
  constructor(tagName) {
    this.tagName = tagName;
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
    this.parent.children = this.parent.children.filter((node) => node !== this);
  }
  contains(node) {
    return node === this || this.children.some((child) => child.contains(node));
  }
  focus() {
    document.activeElement = this;
  }
}

async function withDocument(callback) {
  const prior = globalThis.document;
  globalThis.document = { createElement: (tag) => new Element(tag), activeElement: null };
  try {
    await callback();
  } finally {
    if (prior === undefined) delete globalThis.document;
    else globalThis.document = prior;
  }
}

function createPopup(service) {
  const lock =
    service &&
    createWorkspaceLockController({
      service,
      schedule: () => 1,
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
    .at(-1)
    .children[1].children.map((row) => row.children.map((cell) => cell.textContent));
}

function actions(content) {
  const [take, owner] = content.children[0].children;
  const [status, retry] = content.children[1].children;
  const prompt = content.children[2];
  const [question, confirm, cancel] = prompt.children;
  return { take, owner, status, retry, prompt, question, confirm, cancel };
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
    const { take, owner, prompt, question, confirm, cancel } = actions(current);
    resolve({ owner: "b23", isOwnedByCurrentUser: false });
    await flush();
    assert.equal(reads, 1);
    assert.equal(take.textContent, "Take over");
    assert.equal(owner.children[1].textContent, profileName);
    assert.equal(owner.children[1].children.length, 0);
    const photo = owner.children.at(-1);
    assert.equal(photo.tagName, "img");
    photo.onerror();
    assert.equal(owner.children[1].textContent, profileName);
    assert.equal(owner.children.length, 2);
    first.take.onclick();
    assert.equal(prompt.hidden, true);
    take.onclick();
    assert.equal(prompt.hidden, false);
    assert.match(question.textContent, /<Example Owner>/);
    assert.equal(document.activeElement, confirm);
    let consumed = 0;
    current.onkeydown({
      key: "Escape",
      preventDefault() {
        consumed++;
      },
      stopPropagation() {
        consumed++;
      },
    });
    assert.equal(consumed, 2);
    assert.equal(prompt.hidden, true);
    assert.equal(document.activeElement, take);
    take.onclick();
    cancel.focus();
    cancel.onclick();
    assert.equal(prompt.hidden, true);
    assert.deepEqual(claims, []);
    take.onclick();
    confirm.onclick();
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
    assert.equal(owner.children[1].textContent, "Unassigned");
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
    assert.equal(take.textContent, "Take over");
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
    overlay.destroy();
    popup.lock.refresh();
    assert.equal(calls.length, 7);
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
    take.onclick();
    assert.equal(releases, 0);
    retry.onclick();
    await flush();
    assert.equal(owner.children[1].textContent, "You");
    assert.match(owner.textContent, /b23/);
    assert.equal(take.textContent, "Release workspace");
    take.onclick();
    take.onclick();
    assert.equal(releases, 1);
    await flush();
    assert.equal(calls, 3);
    assert.equal(owner.children[1].textContent, "Unassigned");
    assert.equal(take.textContent, "Take workspace");
    popup.destroy();
  }));
