import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { createPackageCreatorPage } from "./createPackageCreatorPage.js";

test("Creator reserves the enlarged Sketch widths and lets adjacent actions wrap", async () => {
  const css = await readFile(new URL("../../styles/packageCreator.css", import.meta.url), "utf8");
  const simple = css.match(/\.dc-creator-map-tools\s*\{([^}]+)\}/)?.[1];
  const detailed = css.match(
    /\.dc-creator-map-tools\[data-geometry-mode="detailed"\]\s*\{([^}]+)\}/
  )?.[1];
  assert.match(simple, /--dc-creator-sketch-width:\s*16rem;/);
  assert.match(simple, /flex-wrap:\s*wrap;/);
  assert.match(detailed, /--dc-creator-sketch-width:\s*22rem;/);
  assert.match(css, /flex: 0 1 var\(--dc-creator-sketch-width\)/);
});

class Control extends EventTarget {
  value = "";
  hidden = false;
  disabled = false;
  style = {};
  children = [];
  textContent = "";
  attributes = new Map();
  focused = false;
  setAttribute(name, value) {
    this.attributes.set(name, value);
  }
  removeAttribute(name) {
    this.attributes.delete(name);
  }
  focus() {
    this.focused = true;
  }
  remove() {}
  append(...children) {
    this.children.push(...children);
  }
  replaceChildren(...children) {
    this.children = children;
  }
  click() {
    if (!this.disabled) this.dispatchEvent(new Event("click"));
  }
}

test("the Creator guards drafts, pending writes and explicit unknown abandonment", async (t) => {
  const window = new EventTarget();
  const controls = new Map();
  const names = [
    "title",
    "absoluteUri",
    "refId",
    "priority",
    "severity",
    "descriptionLanguage",
    "language",
    "description",
  ];
  const inputs = Object.fromEntries(
    names.map((name) => [name, Object.assign(new Control(), { name })])
  );
  const historyCalls = [];
  let previousState;
  const confirmMessages = [];
  const get = (name) => {
    if (!controls.has(name)) controls.set(name, new Control());
    return controls.get(name);
  };
  const root = new Control();
  root.querySelector = (selector) => get(selector.match(/="([^"]+)"/)[1]);
  const form = get("form");
  form.elements = { namedItem: (name) => inputs[name] };
  form.reset = () => {
    for (const input of Object.values(inputs)) {
      input.value = "";
    }
  };

  t.mock.method(globalThis, "FormData", function () {
    return {
      entries: () =>
        Object.entries(inputs)
          .filter(([, input]) => !input.disabled)
          .map(([name, input]) => [name, input.value]),
      values() {
        return this.entries().map(([, value]) => value);
      },
      [Symbol.iterator]() {
        return this.entries()[Symbol.iterator]();
      },
    };
  });
  const original = Object.fromEntries(["document", "window"].map((key) => [key, globalThis[key]]));
  Object.assign(globalThis, {
    document: { createElement: (tag) => (tag === "section" ? root : new Control()) },
    window,
  });
  let sketch;
  let expectDetails = false;
  let expectCalculated = false;
  let calculatedPreview;
  let mode = "aoi";
  let showInactive = true;
  let drafts = {};
  let drawingEnabled;
  const previews = [];
  let resolve;
  let confirmationsAllowed = false;
  let creates = 0;
  let reads = 0;
  let coordinateOwner;
  let coordinatePreview;
  let coordinateAdds = 0;
  let coordinatePreviews = 0;
  let rejectCoordinateBatch = false;
  const page = createPackageCreatorPage({
    readCategories: async () => {
      reads++;
      if (reads === 1) throw new Error("Read failed.");
      if (reads === 2) return [{ id: "generalsubmission", name: "Wrong case" }];
      return [{ id: "GeneralSubmission", name: "General Submissions" }];
    },
    service: {
      create(request) {
        creates++;
        assert.equal(request.category, "GeneralSubmission");
        assert.equal(Object.hasOwn(request, "detailedGeometry"), expectDetails);
        assert.equal(Object.hasOwn(request, "esriJSON"), !expectCalculated);
        assert.equal(request.calculateSimplifiedAoiIfMissing, expectCalculated ? true : undefined);
        if (!expectCalculated) assert.deepEqual(JSON.parse(request.esriJSON), drawn.aoi);
        if (expectDetails) {
          assert.equal(
            request.detailedGeometry.aoi,
            expectCalculated ? JSON.stringify(fallback) : request.esriJSON
          );
          assert.deepEqual(JSON.parse(request.detailedGeometry.points).points, [
            [13, 56],
            [12, 55],
          ]);
        }
        assert.equal(request.absoluteUri, "urn:example:approved");
        assert.equal(request.metaData.refId, "42");
        assert.equal(request.severity, "9007199254740993");
        assert.deepEqual(request.descriptions, [{ description: "Draft", language: "de" }]);
        return new Promise((done) => {
          resolve = done;
        });
      },
    },
    createMap({ onReady, onSketchState }) {
      function publish() {
        onSketchState({
          mode,
          drawing: drafts[mode]?.drawing ?? false,
          coordinateEntryOpen: Boolean(coordinateOwner),
          canEnterCoordinates:
            drawingEnabled && mode === "detailed" && !coordinateOwner && !drafts[mode]?.drawing,
          nativeHistory: drafts[mode]?.nativeHistory ?? false,
          canUndo: drafts[mode]?.canUndo ?? false,
          canRedo: drafts[mode]?.canRedo ?? false,
          aoi: drafts.aoi?.aoi,
          aoiCount: drafts.aoi?.count ?? 0,
          counts: drafts.detailed?.counts,
          detailedGeometry: drafts.detailed?.detailedGeometry,
          detailError: drafts.detailed?.detailError,
          activeCount: drafts[mode]?.count ?? 0,
          activeError: drafts[mode]?.detailError,
          visibleCount: showInactive
            ? (drafts.aoi?.count ?? 0) + (drafts.detailed?.count ?? 0)
            : (drafts[mode]?.count ?? 0),
          hasDraft: Object.values(drafts).some(
            ({ count, detailError }) => count > 0 || detailError
          ),
          showInactive,
        });
      }
      sketch = (state) => {
        drafts[mode] = state;
        publish();
      };
      onReady(true);
      return {
        view: null,
        setEditing(value) {
          if (drawingEnabled === value) return;
          drawingEnabled = value;
          if (!value) {
            coordinateOwner = undefined;
            coordinatePreview = undefined;
          }
          publish();
        },
        beginCoordinateEntry(owner) {
          if (!drawingEnabled || mode !== "detailed" || drafts[mode]?.drawing || coordinateOwner)
            return false;
          coordinateOwner = owner;
          publish();
          return true;
        },
        endCoordinateEntry(owner) {
          if (coordinateOwner !== owner) return;
          coordinateOwner = undefined;
          coordinatePreview = undefined;
          publish();
        },
        clearCoordinatePreview(owner) {
          if (owner === coordinateOwner) coordinatePreview = undefined;
        },
        previewCoordinates(owner, batch) {
          assert.equal(owner, coordinateOwner);
          if (rejectCoordinateBatch)
            return { ok: false, message: "Cannot combine detailed areas." };
          coordinatePreviews++;
          coordinatePreview = batch;
          return { ok: true };
        },
        addCoordinates(owner, batch) {
          assert.equal(owner, coordinateOwner);
          if (rejectCoordinateBatch)
            return { ok: false, message: "Cannot combine detailed areas." };
          coordinateAdds++;
          const points = batch.rows.map(({ position }) => position);
          drafts.detailed = {
            count: points.length,
            canUndo: true,
            counts: { point: points.length, polyline: 0, polygon: 0 },
            detailedGeometry: {
              aoi: fallback,
              points: { points, spatialReference: { wkid: 4326 } },
            },
          };
          publish();
          return { ok: true };
        },
        setMode(next) {
          mode = next;
          publish();
        },
        undo() {
          if (drafts[mode]?.nativeHistory) return;
          historyCalls.push("undo");
          previousState = drafts[mode];
          drafts[mode] = { count: 0, canRedo: true };
          publish();
        },
        redo() {
          historyCalls.push("redo");
          drafts[mode] = previousState;
          publish();
        },
        setCalculatedPreview(aoi) {
          calculatedPreview = aoi;
        },
        setInactiveVisible(value) {
          showInactive = value;
          publish();
        },
        clear({ all } = {}) {
          if (all) {
            coordinateOwner = undefined;
            coordinatePreview = undefined;
            drafts = {};
            mode = "aoi";
            showInactive = true;
          } else delete drafts[mode];
          publish();
        },
        showPackage(id) {
          previews.push(id);
        },
        destroy() {},
      };
    },
    basemapSettings: {
      getValue() {},
      getThemeMode() {},
      subscribe: () => () => {},
    },
    onCatalogueChange() {},
    confirm(message) {
      confirmMessages.push(message);
      return confirmationsAllowed;
    },
  });
  t.after(() => {
    page.destroy();
    Object.assign(globalThis, original);
  });
  const settle = () => new Promise((done) => setImmediate(done));
  page.activate();
  assert.equal(get("editAoi").attributes.get("aria-pressed"), "true");
  assert.equal(get("inactiveVisible").attributes.get("aria-pressed"), "true");
  const ids = [...root.innerHTML.matchAll(/\bid="([^"]+)"/g)].map((match) => match[1]);
  assert.equal(new Set(ids).size, ids.length);
  for (const [, references] of root.innerHTML.matchAll(
    /aria-(?:describedby|controls)="([^"]+)"/g
  )) {
    for (const id of references.split(" ")) assert.ok(ids.includes(id), id);
  }
  const category = root.innerHTML.match(/<label>Category\s*(<input[^>]+>)/)?.[1];
  assert.ok(category);
  assert.match(category, /\breadonly\b/);
  assert.match(category, /value="General submission"/);
  assert.match(category, /aria-describedby="dc-creator-category-error dc-creator-category-status"/);
  assert.doesNotMatch(category, /\b(?:name|disabled)\b/);
  assert.match(root.innerHTML, /aria-describedby="dc-manual-help">Create manually/);
  assert.match(root.innerHTML, /aria-describedby="dc-import-help">Import archive/);
  assert.match(root.innerHTML, /aria-describedby="dc-link-help dc-creator-uri-error"/);
  assert.match(root.innerHTML, /id="dc-link-help">Enter a full link/);
  assert.equal(get("editHelp").textContent, "");
  assert.match(root.innerHTML, /Leave AOI \(Simple\) empty .*AOI \(Detailed\)/);
  assert.doesNotMatch(root.innerHTML, /New buoy|Description text|Leave other fields blank/);
  assert.match(root.innerHTML, /<label for="dc-description">Description /);
  assert.match(
    root.innerHTML,
    /<textarea id="dc-description"[^>]+aria-describedby="dc-creator-description-error"/
  );
  for (const example of ["Hydrographic Survey Team", "Harbour survey", "SAMPLE-2026-001"]) {
    assert.ok(root.innerHTML.includes(`placeholder="e.g. ${example}"`));
  }
  for (const link of [
    "https://nautiskinformation.soefartsstyrelsen.dk/",
    "https://api.raastofindvinding.dk/v1/extraction-sites",
    "K:\\Data\\Eksempel",
    "K:\\Data\\HarbourSurveySubmission.zip",
  ]) {
    assert.ok(root.innerHTML.includes(link));
    assert.ok(!root.innerHTML.includes(`href="${link}"`));
  }
  assert.equal(get("inactiveVisible").title, "Hide AOI (Detailed)");
  assert.doesNotMatch(root.innerHTML, /name="category"|Creation mode/);
  assert.doesNotMatch(
    root.innerHTML,
    /Category can automatically bind|Use an absolute URI|Describe the originating dataset|dc-creator-source-help|dc-creator-provenance/
  );
  assert.match(root.innerHTML, /<button[^>]+data-creator="submit">Create Package<\/button>/);
  assert.match(get("categoryStatus").textContent, /Loading categories/);
  await settle();
  assert.match(get("categoryStatus").textContent, /Categories unavailable: Read failed/);
  assert.equal(get("reloadCategories").hidden, false);
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 0);
  get("reloadCategories").click();
  get("reloadCategories").click();
  await settle();
  assert.equal(reads, 2);
  assert.match(get("categoryStatus").textContent, /General submission is missing/);
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 0);
  get("reloadCategories").click();
  await settle();
  assert.equal(reads, 3);
  assert.equal(get("reloadCategories").hidden, true);
  assert.equal(get("categoryStatus").textContent, "");
  assert.equal(page.allowLeave(), true);
  assert.equal(drawingEnabled, true);
  assert.equal(inputs.severity.disabled, true);
  assert.equal(inputs.language.disabled, true);
  assert.equal(get("coordinateOpen").hidden, true);
  selectMode("detailed");
  assert.equal(get("editHelp").textContent, "");
  assert.equal(get("coordinateOpen").hidden, false);
  assert.equal(get("coordinateOpen").disabled, false);
  sketch({ drawing: true });
  assert.match(get("editHelp").textContent, /Finish the edit or press Escape/);
  assert.equal(get("coordinateOpen").disabled, true);
  sketch({ drawing: false });
  get("coordinateOpen").click();
  assert.equal(get("coordinatePanel").hidden, false);
  assert.equal(get("coordinateText").focused, true);
  assert.equal(get("coordinateGuide").hidden, false);
  assert.equal(get("coordinateAdd").attributes.get("aria-describedby"), "dc-coordinate-guide");
  assert.match(get("editHelp").textContent, /Add coordinates or cancel/);
  assert.equal(reads, 3);
  assert.equal(creates, 0);
  assert.equal(get("coordinateType").value, "point");
  assert.equal(get("coordinateFormat").value, "dd");
  assert.match(get("coordinateHelp").textContent, /55.7246167, 12.6333833.*tab or semicolon/);
  assert.equal(get("coordinateOrder").value, "lat-lon");
  assert.equal(get("editAoi").disabled, true);
  assert.equal(get("clear").disabled, true);
  assert.equal(get("undoDraft").disabled, true);
  assert.equal(get("redoDraft").disabled, true);
  assert.equal(get("inactiveVisible").disabled, true);
  assert.equal(get("submit").disabled, true);
  function enterCoordinates(value) {
    get("coordinateText").value = value;
    get("coordinateText").dispatchEvent(new Event("input"));
  }
  enterCoordinates("55,12\n\ninvalid");
  get("coordinatePreview").click();
  get("coordinateAdd").click();
  assert.match(get("coordinateError").textContent, /Line 3:/);
  assert.equal(get("coordinateText").attributes.get("aria-invalid"), "true");
  assert.equal(coordinateAdds, 0);
  assert.equal(coordinatePreviews, 0);
  assert.equal(page.allowLeave(), false);
  const unload = new Event("beforeunload", { cancelable: true });
  Object.defineProperty(unload, "returnValue", { writable: true, value: true });
  window.dispatchEvent(unload);
  assert.equal(unload.defaultPrevented, true);
  enterCoordinates("55,12");
  rejectCoordinateBatch = true;
  get("coordinatePreview").click();
  get("coordinateAdd").click();
  assert.match(get("coordinateError").textContent, /Cannot combine detailed areas/);
  assert.equal(get("coordinateText").value, "55,12");
  assert.equal(get("coordinatePanel").hidden, false);
  assert.equal(coordinateAdds, 0);
  rejectCoordinateBatch = false;
  get("coordinatePreview").click();
  assert.equal(coordinatePreviews, 1);
  assert.equal(coordinatePreview.rows.length, 1);
  assert.equal(calculatedPreview, null);
  assert.match(get("detailStatus").textContent, /0 points/);
  assert.equal(get("fit").disabled, false);
  assert.equal(get("fit").attributes.get("aria-label"), "Fit coordinate preview");
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 0);
  enterCoordinates("56,13");
  assert.equal(coordinatePreview, undefined);
  assert.equal(get("coordinateStatus").textContent, "");
  get("coordinatePreview").click();
  assert.equal(coordinatePreviews, 2);
  get("coordinateFormat").value = "ddm";
  get("coordinateFormat").dispatchEvent(new Event("change"));
  assert.equal(get("coordinateOrderField").hidden, true);
  assert.match(get("coordinateHelp").textContent, /N\/S and E\/W in either order/);
  assert.equal(get("coordinateOrder").disabled, true);
  assert.equal(coordinatePreview, undefined);
  enterCoordinates("55° 43,477'N - 012° 38,003'E");
  get("coordinatePreview").click();
  assert.equal(coordinatePreviews, 3);
  const escape = new Event("keydown", { cancelable: true });
  Object.defineProperty(escape, "key", { value: "Escape" });
  root.dispatchEvent(escape);
  assert.equal(escape.defaultPrevented, true);
  assert.equal(get("coordinateOpen").focused, true);
  assert.equal(get("coordinatePanel").hidden, true);
  assert.equal(coordinatePreview, undefined);
  assert.equal(coordinateOwner, undefined);
  assert.equal(get("coordinateText").value, "");
  assert.equal(page.allowLeave(), true);
  get("coordinateOpen").click();
  enterCoordinates("55,12");
  get("coordinatePreview").click();
  confirmationsAllowed = true;
  get("reset").click();
  confirmationsAllowed = false;
  assert.equal(get("coordinatePanel").hidden, true);
  assert.equal(coordinateOwner, undefined);
  assert.equal(coordinatePreview, undefined);
  assert.equal(get("coordinateText").value, "");
  assert.equal(get("editAoi").attributes.get("aria-pressed"), "true");
  assert.equal(creates, 0);
  assert.equal(reads, 3);
  selectMode("detailed");
  get("coordinateOpen").click();
  enterCoordinates("55,12");
  get("coordinatePreview").click();
  page.deactivate();
  assert.equal(coordinateOwner, undefined);
  assert.equal(coordinatePreview, undefined);
  assert.equal(get("coordinateText").value, "");
  page.activate();
  assert.equal(get("coordinatePanel").hidden, true);
  const fields = {
    priority: "custom",
    severity: "9007199254740993",
    descriptionLanguage: "other",
    language: "de",
    description: "Draft",
    absoluteUri: "urn:example:approved",
    refId: "42",
  };
  function fill() {
    for (const [name, value] of Object.entries(fields)) inputs[name].value = value;
    form.dispatchEvent(new Event("input"));
  }
  const drawn = {
    aoi: {
      rings: [
        [
          [12, 55],
          [12, 56],
          [13, 56],
          [13, 55],
          [12, 55],
        ],
      ],
      spatialReference: { wkid: 4326 },
    },
    count: 1,
    canUndo: true,
    drawing: false,
  };
  const fallback = {
    ...drawn.aoi,
    rings: [
      [
        [12, 55],
        [12, 56],
        [14, 56],
        [14, 55],
        [12, 55],
      ],
    ],
  };
  function edit(name, value) {
    inputs[name].value = value;
    const event = new Event("input");
    Object.defineProperty(event, "target", { value: inputs[name] });
    form.dispatchEvent(event);
  }
  const submit = () => form.dispatchEvent(new Event("submit"));
  submit();
  assert.equal(creates, 0);
  assert.equal(inputs.absoluteUri.focused, true);
  edit("absoluteUri", fields.absoluteUri);

  for (const language of ["da", "en", "other"]) {
    edit("descriptionLanguage", language);
    assert.equal(inputs.description.required, true);
    assert.equal(get("descriptionRequired").hidden, false);
    if (language === "other") {
      assert.equal(inputs.language.required, true);
      submit();
      assert.match(get("languageError").textContent, /Enter a language code/);
      edit("language", fields.language);
    }
    submit();
    assert.equal(creates, 0);
    assert.match(get("descriptionError").textContent, /Enter a description/);
    assert.equal(inputs.description.focused, true);
    assert.equal(inputs.description.attributes.get("aria-invalid"), "true");
    inputs.description.focused = false;
  }
  edit("descriptionLanguage", "");
  assert.equal(inputs.language.required, false);
  assert.equal(inputs.description.required, false);
  assert.equal(inputs.description.attributes.has("aria-invalid"), false);
  assert.equal(get("descriptionRequired").hidden, true);
  assert.equal(get("descriptionError").textContent, "");

  edit("priority", "custom");
  assert.equal(inputs.severity.required, true);
  submit();
  assert.equal(creates, 0);
  assert.match(get("severityError").textContent, /Severity must contain decimal digits/);
  fill();
  selectMode("aoi");
  submit();
  assert.equal(creates, 0);
  assert.match(
    get("geometryError").textContent,
    /Draw AOI \(Simple\) or add valid AOI \(Detailed\)/
  );
  assert.match(
    get("aoiStatus").textContent,
    /AOI \(Simple\) · Automatic · Needs valid AOI \(Detailed\)/
  );
  assert.match(get("detailStatus").textContent, /Required · 0 points/);
  assert.doesNotMatch(root.innerHTML, /type="checkbox" name="calculateSimplifiedAoiIfMissing"/);
  assert.equal(get("geometryError").focused, true);
  assert.equal(page.allowLeave(), false);
  assert.match(confirmMessages.at(-1), /Discard this Package draft/);
  assert.equal(inputs.refId.value, "42");
  assert.equal(get("severityField").hidden, false);
  assert.equal(get("languageField").hidden, false);
  submit();
  assert.equal(creates, 0);
  assert.match(
    get("geometryError").textContent,
    /Draw AOI \(Simple\) or add valid AOI \(Detailed\)/
  );
  assert.equal(calculatedPreview, null);
  sketch(drawn);
  assert.equal(calculatedPreview, null);
  assert.match(get("aoiStatus").textContent, /AOI \(Simple\) · Manual · 1 area/);
  sketch({ ...drawn, drawing: true, nativeHistory: true, canUndo: false });
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 0);
  assert.equal(get("clear").disabled, true);
  assert.equal(get("editDetails").disabled, true);
  assert.equal(get("draftHistory").hidden, false);
  assert.equal(get("undoDraft").disabled, true);
  assert.equal(get("undoDraftTooltip").hidden, true);
  get("undoDraft").click();
  assert.deepEqual(historyCalls, []);
  const sameAction = get("undoDraft");
  sketch({ ...drawn, drawing: true, nativeHistory: true, canUndo: true });
  assert.equal(get("undoDraft"), sameAction);
  assert.equal(get("draftHistory").hidden, false);
  assert.equal(get("undoDraft").disabled, false);
  assert.match(get("undoDraft").attributes.get("label"), /active Sketch operation/);
  get("undoDraft").click();
  assert.deepEqual(historyCalls, []);
  sketch(drawn);
  assert.equal(get("undoDraft"), sameAction);
  assert.equal(get("mapTools").attributes.get("data-geometry-mode"), "aoi");
  assert.equal(get("undoDraft").disabled, false);
  assert.match(get("undoDraft").attributes.get("label"), /completed.*AOI \(Simple\)/);
  assert.equal(get("undoDraftTooltip").referenceElement, get("undoDraft"));
  assert.match(get("undoDraftTooltip").textContent, /completed.*AOI \(Simple\)/);
  assert.equal(get("undoDraftTooltip").hidden, false);
  assert.equal(get("redoDraftTooltip").hidden, true);
  assert.match(root.innerHTML, /<calcite-action icon="undo" text="Undo" scale="l"/);
  assert.match(root.innerHTML, /<calcite-action icon="redo" text="Redo" scale="l"/);

  form.dispatchEvent(new Event("submit"));
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 1);
  assert.equal(page.allowLeave(), false);
  assert.equal(get("fields").disabled, true);
  assert.equal(get("draftHistory").hidden, true);
  get("undoDraft").click();
  assert.deepEqual(historyCalls, []);
  assert.equal(drawingEnabled, false);
  assert.equal(get("clear").disabled, true);
  resolve({
    status: "rejected",
    message: "Check the supplied values.",
    fieldErrors: {
      description: ["Use plain text such as <example>."],
      absoluteUri: ["Check URI."],
    },
  });
  await settle();
  assert.equal(creates, 1);
  assert.match(get("status").textContent, /Check the supplied values/);
  assert.equal(get("descriptionError").textContent, "Use plain text such as <example>.");
  assert.equal(inputs.description.attributes.get("aria-invalid"), "true");
  assert.equal(inputs.description.focused, true);
  assert.equal(inputs.absoluteUri.value, fields.absoluteUri);
  assert.equal(inputs.description.value, "Draft");
  edit("description", "Draft");
  assert.equal(get("descriptionError").textContent, "");
  assert.equal(get("absoluteUriError").textContent, "Check URI.");
  selectMode("detailed");
  assert.equal(get("fit").disabled, false);
  submit();
  assert.equal(creates, 2);
  assert.equal(get("absoluteUriError").textContent, "");
  resolve({ status: "unknown", message: "Lost response." });
  await new Promise((done) => setImmediate(done));
  assert.match(get("status").textContent, /Creation outcome unknown/);
  assert.equal(page.allowLeave(), false);
  assert.equal(get("reconcile").hidden, true);
  assert.equal(get("draftHistory").hidden, true);
  assert.equal(drawingEnabled, false);
  get("abandon").click();
  assert.equal(inputs.refId.value, "42");
  confirmationsAllowed = true;
  get("abandon").click();
  assert.match(confirmMessages.at(-1), /may have been created/);
  assert.equal(page.allowLeave(), true);
  assert.equal(inputs.refId.value, "");
  assert.equal(inputs.severity.disabled, true);
  assert.equal(inputs.language.disabled, true);
  assert.equal(drawingEnabled, true);
  page.deactivate();
  page.activate();
  assert.equal(reads, 3);
  assert.equal(get("editAoi").attributes.get("aria-pressed"), "true");
  assert.equal(get("inactiveVisible").attributes.get("aria-pressed"), "true");
  assert.equal(inputs.absoluteUri.focused, true);
  fill();
  selectMode("aoi");
  sketch(drawn);
  function selectMode(value) {
    const button = get(value === "aoi" ? "editAoi" : "editDetails");
    button.click();
    assert.equal(button.attributes.get("aria-pressed"), "true");
  }
  selectMode("detailed");
  assert.equal(get("clear").attributes.get("aria-label"), "Clear AOI (Detailed) draft");
  assert.match(get("detailStatus").textContent, /Optional · 0 points/);
  sketch({ count: 0, detailError: "Invalid point." });
  selectMode("aoi");
  get("inactiveVisible").click();
  assert.equal(get("inactiveVisible").attributes.get("aria-pressed"), "false");
  assert.equal(get("inactiveIcon").attributes.get("icon"), "view-hide");
  submit();
  assert.equal(creates, 2);
  assert.match(get("geometryError").textContent, /Invalid point. Edit or clear/);
  selectMode("detailed");
  assert.equal(get("fit").disabled, true);
  assert.equal(get("clear").disabled, false);
  get("clear").click();
  assert.equal(get("geometryError").textContent, "");
  get("coordinateOpen").click();
  enterCoordinates("56,13\n55,12");
  get("coordinatePreview").click();
  assert.match(get("detailStatus").textContent, /0 points/);
  assert.equal(calculatedPreview, null);
  enterCoordinates("56,13\n55,12");
  assert.equal(coordinatePreview, undefined);
  get("coordinateAdd").click();
  get("coordinateAdd").click();
  assert.equal(coordinateAdds, 1);
  assert.equal(coordinatePreview, undefined);
  assert.equal(coordinateOwner, undefined);
  assert.equal(get("coordinatePanel").hidden, true);
  assert.match(get("mapStatus").textContent, /Added 2 positions/);
  assert.equal(creates, 2);
  assert.equal(reads, 3);
  assert.equal(get("fit").disabled, false);
  selectMode("aoi");
  sketch({ ...drawn, aoi: fallback });
  assert.equal(calculatedPreview, null);
  assert.match(get("aoiStatus").textContent, /AOI \(Simple\) · Manual · 1 area/);
  sketch({ count: 0 });
  assert.equal(calculatedPreview, fallback);
  assert.match(get("aoiStatus").textContent, /AOI \(Simple\) · Automatic · Dashed preview only/);
  sketch(drawn);
  assert.equal(calculatedPreview, null);
  get("undoDraft").click();
  assert.deepEqual(historyCalls, ["undo"]);
  assert.equal(get("undoDraftTooltip").hidden, true);
  assert.equal(get("redoDraftTooltip").hidden, false);
  assert.equal(get("redoDraftTooltip").referenceElement, get("redoDraft"));
  assert.equal(calculatedPreview, fallback);
  assert.equal(get("fit").disabled, false);
  get("redoDraft").click();
  assert.deepEqual(historyCalls, ["undo", "redo"]);
  assert.equal(calculatedPreview, null);
  get("clear").click();
  assert.equal(calculatedPreview, fallback);
  assert.equal(calculatedPreview, fallback);
  assert.match(get("aoiStatus").textContent, /AOI \(Simple\) · Automatic · Dashed preview only/);
  assert.equal(get("fit").disabled, false);
  selectMode("detailed");
  get("undoDraft").click();
  assert.equal(calculatedPreview, null);
  assert.match(
    get("aoiStatus").textContent,
    /AOI \(Simple\) · Automatic · Needs valid AOI \(Detailed\)/
  );
  submit();
  assert.equal(creates, 2);
  get("redoDraft").click();
  assert.equal(calculatedPreview, fallback);
  const beforeEdit = drafts.detailed;
  sketch({ ...beforeEdit, detailedGeometry: { ...beforeEdit.detailedGeometry, aoi: drawn.aoi } });
  assert.equal(calculatedPreview, drawn.aoi);
  sketch(beforeEdit);
  assert.equal(calculatedPreview, fallback);
  selectMode("aoi");
  assert.equal(get("clear").disabled, true);
  confirmationsAllowed = false;
  get("reset").click();
  assert.match(confirmMessages.at(-1), /including both geometry layers/);
  expectDetails = true;
  expectCalculated = true;
  submit();
  assert.equal(creates, 3);
  assert.equal(get("editDetails").disabled, true);
  assert.equal(get("coordinateOpen").disabled, true);
  resolve({ status: "rejected", message: "Retry with the same geometry." });
  await settle();
  sketch(drawn);
  assert.equal(calculatedPreview, null);
  assert.match(get("aoiStatus").textContent, /AOI \(Simple\) · Manual · 1 area/);
  expectCalculated = false;
  selectMode("detailed");
  submit();
  assert.equal(creates, 4);
  assert.equal(get("editAoi").disabled, true);
  assert.equal(get("inactiveVisible").attributes.get("aria-pressed"), "false");
  resolve({
    status: "confirmed",
    item: { id: "created", shortId: "GS-001-26", pipelineIds: [], descriptionEntries: [] },
  });
  await new Promise((done) => setImmediate(done));
  assert.equal(drawingEnabled, false);
  assert.equal(get("clear").disabled, true);
  assert.equal(get("result").hidden, false);
  assert.equal(get("draftHistory").hidden, true);
  assert.equal(get("fit").attributes.get("aria-label"), "Fit stored Package geometry");
  assert.equal(get("coordinateOpen").hidden, true);
  assert.equal(previews.at(-1), "created");
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 4);
  get("another").click();
  assert.equal(drawingEnabled, true);
  assert.equal(get("editAoi").attributes.get("aria-pressed"), "true");
  assert.equal(get("inactiveVisible").attributes.get("aria-pressed"), "true");
  assert.equal(page.allowLeave(), true);
  assert.equal(calculatedPreview, null);
  assert.match(
    get("aoiStatus").textContent,
    /AOI \(Simple\) · Automatic · Needs valid AOI \(Detailed\)/
  );
  assert.equal(reads, 3);
});
