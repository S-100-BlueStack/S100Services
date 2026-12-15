import assert from "node:assert/strict";
import test from "node:test";
import { createDataSourceRegistry } from "../../dataSources/config/dataSourceRegistry.js";
import { resolveProductContext } from "../../products/domain/productContext.js";
import { createPackagePopupPresentation } from "./packagePopupPresentation.js";
import { createPopupActionGroups } from "./popupActionConfig.js";
import { createActionConfigSignature } from "./popupActionConfigSignature.js";

function selection() {
  const source = createDataSourceRegistry().byId.get("s101");
  const graphic = {
    attributes: {
      sourceId: source.id,
      productKey: "PRIMARY",
      productIdentityKey: JSON.stringify([source.id, "PRIMARY"]),
      productType: source.productType,
      datasetName: "PRIMARY",
      workUnitMetadata: {
        members: { s101: { datasetName: "PRIMARY" }, s57: { datasetName: "SECONDARY" } },
      },
      workUnitStatus: { workflowStatus: 11, members: [{ key: "s101", status: 11 }] },
    },
    layer: {
      appSourceDefinition: source,
      appSourceId: source.id,
      appProductType: source.productType,
      customId: source.layerDefinitions[0].id,
    },
  };
  graphic.layer.graphics = [graphic];
  return {
    graphic,
    attributes: graphic.attributes,
    productContext: resolveProductContext({ graphic }),
  };
}

function projection(context, overrides = {}) {
  return {
    verified: true,
    identityKey: context.identityKey,
    paused: false,
    primaryAction: "send",
    eligibleMembers: [{ key: "s101", datasetName: "PRIMARY" }],
    actionEligibility: { pause: true, resume: false, send: true, accept: false, discard: true },
    ...overrides,
  };
}

test("registry package exposes isolated disabled controls and unchanged Tools navigation", () => {
  const options = selection();
  const actions = createPopupActionGroups(options).flat();
  assert.deepEqual(
    actions.map((action) => action.id),
    ["package-pause-resume", "package-discard-export", "package-send-accept", "tools"]
  );
  assert.deepEqual(
    actions.at(-1).items.map((item) => item.id),
    ["analyze", "review", "history"]
  );
  for (const action of actions.slice(0, -1)) {
    assert.equal(action.disabled, true);
    assert.equal(action.onClick, undefined);
    assert.deepEqual(action.availability, {
      frontendSupported: true,
      backendAuthorized: null,
      dispatchImplemented: false,
    });
  }
  assert.equal(createPopupActionGroups(options).length, 1);
  const model = createPackagePopupPresentation(options);
  assert.equal(model.actions.length, 3);
  assert.equal(
    model.actions.every((action) => action.textEnabled === false),
    true
  );
  assert.equal(
    model.actions.every((action) => action.ariaLabel === action.label),
    true
  );
  assert.equal(model.actions[1].label, "Discard");
  assert.equal(
    model.actions.some((action) => action.label === "Accept"),
    false
  );
  assert.equal(model.actions[0].label, "Pause");
  assert.match(model.actions[0].helpText, /Pause delivery/);
  assert.equal(model.actions[2].label, "Send");
  assert.equal(model.summary.pausedText, null);
  assert.equal(model.summary.scheduledSendAt, null);
  assert.equal(model.summary.unavailableText, null);
});

test("presentation fixtures support Resume, exact eligible Send counts and Accept without dispatch", () => {
  const options = selection();
  const first = createPackagePopupPresentation({
    ...options,
    workflowPresentation: projection(options.productContext),
  });
  assert.equal(first.actions[2].label, "Send (1)");
  assert.equal(first.actions[2].helpText, "Send the package to IC-ENC.");
  const paused = createPackagePopupPresentation({
    ...options,
    workflowPresentation: projection(options.productContext, {
      paused: true,
      scheduledSendAt: "2026-10-09T10:00:00Z",
      eligibleMembers: [
        { key: "s101", datasetName: "PRIMARY" },
        { key: "s57", datasetName: "SECONDARY" },
      ],
      dispatchImplemented: true,
    }),
  });
  assert.equal(paused.actions[0].label, "Resume");
  assert.equal(paused.actions[0].id, first.actions[0].id);
  assert.equal(paused.actions[2].label, "Send (2)");
  assert.equal(paused.summary.scheduledSendAt, "2026-10-09T10:00:00Z");
  assert.equal(paused.summary.pausedText, "Delivery paused.");
  assert.notEqual(
    createActionConfigSignature(paused.actions[0]),
    createActionConfigSignature(first.actions[0])
  );
  const accept = createPackagePopupPresentation({
    ...options,
    workflowPresentation: projection(options.productContext, {
      primaryAction: "accept",
      actionEligibility: { accept: true },
      outcomeText: "S-101 will be committed; the failed S-57 candidate will not be committed.",
    }),
  });
  assert.equal(
    accept.actions[2].helpText,
    "Acknowledge rejected candidates without retiring accepted peers."
  );
  assert.equal(accept.actions[2].id, first.actions[2].id);
  assert.equal(accept.actions[2].label, "Accept");
  assert.equal(accept.actions[2].icon, "check");
  assert.equal(accept.actions.length, 3);
  assert.equal(
    accept.actions.some((action) => action.operation === "send"),
    false
  );
  assert.match(accept.summary.outcomeText, /will not be committed/);
  for (const model of [first, paused, accept]) {
    assert.equal(
      model.actions.every((action) => action.disabled && !action.onClick && !action.loading),
      true
    );
    assert.equal(
      model.actions.every((action) => action.availability.dispatchImplemented === false),
      true
    );
  }
});

test("untrusted Graphic fields and Product state never become workflow authorization or Send count", () => {
  const options = selection();
  for (const status of [1, 2, 5, 11, 15]) {
    const attributes = {
      ...options.attributes,
      status,
      paused: true,
      scheduledSendAt: "2026-10-09T10:00:00Z",
      workflowPresentation: projection(options.productContext),
      packageActions: { send: true, accept: true, dispatchImplemented: true },
      primaryAction: "accept",
      icEncResponse: { approved: true, acknowledgementRequired: true },
      exportMetadata: {
        items: [
          { type: "S100", status: 11 },
          { type: "S57", status: 11 },
        ],
      },
    };
    const model = createPackagePopupPresentation({ ...options, attributes });
    assert.equal(model.actions[2].label, "Send");
    assert.equal(model.summary.scheduledSendAt, null);
    assert.equal(model.summary.pausedText, null);
    assert.equal(
      model.actions.every((action) => action.onClick === undefined),
      true
    );
    assert.equal(createPopupActionGroups({ ...options, attributes }).flat().length, 4);
  }
});

test("unknown, mismatched and contradictory presentation fixtures fail closed", () => {
  const options = selection();
  for (const input of [
    {},
    { verified: "true" },
    { identityKey: "foreign" },
    { paused: "false" },
    { primaryAction: "unknown" },
    { eligibleMembers: [{ key: "s101", datasetName: "FOREIGN" }] },
    { eligibleMembers: [{ key: "foreign", datasetName: "SECRET" }] },
    {
      eligibleMembers: [
        { key: "s101", datasetName: "PRIMARY" },
        { key: "s101", datasetName: "PRIMARY" },
      ],
    },
  ]) {
    const fixture = Object.keys(input).length ? projection(options.productContext, input) : {};
    const model = createPackagePopupPresentation({ ...options, workflowPresentation: fixture });
    assert.equal(model.actions[2].label, "Send");
    assert.equal(
      model.actions.every((action) => action.disabled && !action.onClick),
      true
    );
    assert.doesNotMatch(JSON.stringify(model), /SECRET|FOREIGN/);
  }
  for (const time of [
    null,
    123,
    "tomorrow",
    "2026-10-09",
    "2026-10-09T10:00:00",
    "2026-13-09T10:00:00Z",
    "2026-02-30T10:00:00Z",
    "2026-10-09T24:00:00Z",
  ]) {
    const model = createPackagePopupPresentation({
      ...options,
      workflowPresentation: projection(options.productContext, { scheduledSendAt: time }),
    });
    assert.equal(model.summary.scheduledSendAt, null);
  }
});

test("invalid source/member identity and removed Graphics expose no package member data", () => {
  assert.equal(createPackagePopupPresentation(), null);
  const options = selection();
  assert.equal(createPackagePopupPresentation({ attributes: options.attributes }), null);
  assert.equal(createPackagePopupPresentation({ ...options, attributes: null }), null);
  assert.equal(
    createPackagePopupPresentation({
      ...options,
      attributes: { ...options.attributes, workUnitStatus: { members: {} } },
    }),
    null
  );
  assert.equal(
    createPackagePopupPresentation({
      ...options,
      attributes: { ...options.attributes, sourceId: "foreign" },
    }),
    null
  );
  for (const metadata of [
    { s101: { datasetName: "FOREIGN" } },
    { s57: { datasetName: "PRIMARY" } },
    { s101: { datasetName: "PRIMARY" }, s57: { datasetName: "PRIMARY" } },
  ]) {
    assert.equal(
      createPackagePopupPresentation({
        ...options,
        attributes: { ...options.attributes, workUnitMetadata: { members: metadata } },
      }),
      null
    );
  }
  options.graphic.layer.graphics = [];
  assert.equal(createPackagePopupPresentation(options), null);
  options.graphic.layer.graphics = [options.graphic];
  options.graphic.layer.visible = false;
  assert.equal(createPackagePopupPresentation(options), null);
  options.graphic.layer.visible = true;
  options.graphic.layer.appSourceDefinition = {
    ...options.graphic.layer.appSourceDefinition,
    workUnit: null,
  };
  assert.equal(createPackagePopupPresentation(options), null);
  assert.deepEqual(createPopupActionGroups(options), []);
});

test("known source-owned workflow status is text only and unknown status has no invented label", () => {
  const options = { ...selection(), workflowStatusLabels: { 11: "Ready for distribution" } };
  const model = createPackagePopupPresentation(options);
  assert.equal(model.summary.workflowText, "Package workflow: Ready for distribution");
  assert.equal(model.actions[2].label, "Send");
  for (const value of [999, "package-paused", {}, null, undefined]) {
    options.attributes.workUnitStatus.workflowStatus = value;
    assert.equal(createPackagePopupPresentation(options).summary.workflowText, null);
  }
});

test("package presentation follows a declaration rather than source name or dataset prefix", () => {
  const options = selection();
  const source = {
    ...options.graphic.layer.appSourceDefinition,
    workUnit: structuredClone(options.graphic.layer.appSourceDefinition.workUnit),
  };
  source.id = "another-provider";
  source.workUnit.members[0].sourceId = source.id;
  options.graphic.layer.appSourceDefinition = source;
  options.graphic.layer.appSourceId = source.id;
  options.attributes.sourceId = source.id;
  options.attributes.productIdentityKey = JSON.stringify([source.id, "PRIMARY"]);
  options.productContext = resolveProductContext({ graphic: options.graphic });
  assert.equal(createPackagePopupPresentation(options).actions[0].label, "Pause");
  assert.equal(createPopupActionGroups(options).flat().at(-1).id, "tools");
});

test("verified live Pause and Discard dispatch only through the package session", async () => {
  const options = selection();
  const calls = [];
  const state = projection(options.productContext, {
    liveVerified: true,
    actionEligibility: { pause: true, resume: false, discard: true, send: false, accept: false },
  });
  const controls = createPopupActionGroups({
    ...options,
    confirmDiscard: async () => true,
    packageActions: {
      projection: () => state,
      invoke: async (operation) => {
        calls.push(operation);
        return true;
      },
    },
  }).flat();
  assert.equal(controls[0].controlKind, "live-package");
  assert.equal(controls[1].controlKind, "live-package");
  assert.equal(controls[2].disabled, true);
  assert.equal(controls[2].onClick, undefined);
  assert.equal(controls[0].label, "Pause");
  await controls[0].onClick();
  await controls[1].onClick();
  assert.deepEqual(calls, ["pause", "discard"]);
});

test("incomplete member processing explains disabled live controls without implementation language", () => {
  const options = selection();
  const state = projection(options.productContext, {
    liveVerified: true,
    restrictionCode: "MEMBER_TRACK_MISSING",
    actionEligibility: { pause: false, resume: false, discard: false, send: true, accept: false },
  });
  const actions = createPopupActionGroups({
    ...options,
    packageActions: {
      projection: () => state,
      invoke: async () => assert.fail("Disabled action dispatched"),
    },
  }).flat();
  assert.equal(actions[0].disabledReason, "This package is not ready to pause.");
  assert.equal(actions[1].disabledReason, "This package is not ready to discard.");
  assert.doesNotMatch(actions[1].disabledReason, /\bdemo\b|\blive\b|not connected/i);
  assert.equal(actions[0].disabled, true);
  assert.equal(actions[1].disabled, true);
  assert.equal(actions[2].disabled, false);
});

test("demo-only Send has no fabricated delivery Pause state or live mutation", async () => {
  const options = selection();
  const calls = [];
  const state = projection(options.productContext, {
    liveVerified: false,
    actionEligibility: { pause: false, resume: false, discard: false, send: true, accept: false },
  });
  const model = createPackagePopupPresentation({ ...options, workflowPresentation: state });
  assert.equal(model.summary.pausedText, null);
  assert.equal(model.summary.unavailableText, null);
  const controls = createPopupActionGroups({
    ...options,
    packageActions: {
      projection: () => state,
      invoke: async (operation) => {
        calls.push(operation);
        return true;
      },
    },
  }).flat();
  assert.equal(controls[0].disabled, true);
  assert.equal(controls[1].disabled, true);
  assert.equal(controls[2].controlKind, "live-package");
  await controls[2].onClick();
  assert.deepEqual(calls, ["send"]);
});

test("Idle and unavailable workflow states do not produce a footer", () => {
  const options = selection();
  const idle = createPackagePopupPresentation({
    ...options,
    workflowStatusLabels: { 11: "Idle" },
  });
  assert.equal(idle.summary.workflowText, null);
  assert.equal(idle.summary.unavailableText, null);
  assert.equal(idle.summary.pausedText, null);
  const nonIdle = createPackagePopupPresentation({
    ...options,
    workflowStatusLabels: { 11: "Error" },
  });
  assert.equal(nonIdle.summary.workflowText, "Package workflow: Error");
});

test("unavailable package tooltips are specific without exposing backend details", () => {
  const options = selection();
  const state = projection(options.productContext, {
    liveVerified: false,
    restrictionCode: "PACKAGE_NOT_FOUND",
    actionEligibility: { pause: false, resume: false, discard: false, send: true, accept: false },
  });
  const actions = createPopupActionGroups({
    ...options,
    packageActions: { projection: () => state, invoke: () => assert.fail("Should not dispatch") },
  }).flat();
  assert.equal(actions[0].disabledReason, "No ENC package is available to pause.");
  assert.equal(actions[1].disabledReason, "No ENC package is available to discard.");
  assert.equal(actions[1].onClick, undefined);
  assert.equal(actions[1].disabled, true);
  assert.equal(actions[2].disabled, false);
});

test("known aggregate Package status suppresses the old Product workflow summary", () => {
  const options = selection();
  options.attributes.workUnitStatus.packageStatus = 5;
  const model = createPackagePopupPresentation({
    ...options,
    workflowStatusLabels: { 11: "Ready for distribution" },
  });
  assert.equal(model.summary.workflowText, null);
  assert.equal(model.actions[0].label, "Pause");
  assert.equal(model.actions[2].label, "Send");
});
test("the existing Accept slot requires verified backend permission and current context", async () => {
  const options = selection();
  const calls = [];
  const confirmations = [];
  const state = projection(options.productContext, {
    primaryAction: "accept",
    liveVerified: true,
    actionEligibility: {
      pause: false,
      resume: false,
      discard: false,
      send: false,
      accept: true,
    },
  });
  const actions = createPopupActionGroups({
    ...options,
    confirmAcknowledge: async (request) => {
      confirmations.push(request);
      return true;
    },
    packageActions: {
      projection: () => state,
      invoke: async (operation) => {
        calls.push(operation);
        return true;
      },
    },
  }).flat();
  assert.deepEqual(
    actions.map((action) => action.id),
    ["package-pause-resume", "package-discard-export", "package-send-accept", "tools"]
  );
  const accept = actions[2];
  assert.equal(accept.controlKind, "live-package");
  assert.equal(accept.disabled, false);
  assert.equal(await accept.onClick(), true);
  assert.deepEqual(calls, ["accept"]);
  assert.equal(confirmations[0].title, "Accept IC-ENC results?");
  assert.equal(confirmations[0].confirmText, "Accept");
  assert.match(
    confirmations[0].message,
    /Rejected candidates will be retired; accepted and delivered peers remain protected/
  );
  state.actionEligibility.accept = false;
  assert.equal(await accept.onClick(), false);
  assert.deepEqual(calls, ["accept"]);
});
