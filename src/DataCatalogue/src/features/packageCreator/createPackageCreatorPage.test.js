import assert from "node:assert/strict";
import test from "node:test";
import { createPackageCreatorPage } from "./createPackageCreatorPage.js";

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
    for (const input of Object.values(inputs)) input.value = "";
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
  let expectedMode = "aoi";
  let mode = "detailed";
  let drafts = {};
  let drawingEnabled;
  const previews = [];
  let resolve;
  let confirmationsAllowed = false;
  let creates = 0;
  let reads = 0;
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
        assert.equal(Object.hasOwn(request, "detailedGeometry"), expectedMode === "detailed");
        if (expectedMode === "detailed") {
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
          count: 0,
          drawing: false,
          ...drafts[mode],
          hasDraft: Object.values(drafts).some(({ count }) => count > 0),
          inactiveCount: drafts[mode === "detailed" ? "aoi" : "detailed"]?.count ?? 0,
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
          drawingEnabled = value;
        },
        setMode(next) {
          mode = next;
          publish();
        },
        clear({ all } = {}) {
          if (all) {
            drafts = {};
            mode = "detailed";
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
  assert.equal(get("mode").value, "detailed");
  assert.match(root.innerHTML, /General submission/);
  assert.doesNotMatch(root.innerHTML, /name="category"/);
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
    drawing: false,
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
  }
  edit("descriptionLanguage", "");
  assert.equal(inputs.language.required, false);
  assert.equal(inputs.description.required, false);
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
  assert.match(get("geometryError").textContent, /Draw at least one valid AOI/);
  assert.equal(get("geometryError").focused, true);
  assert.equal(page.allowLeave(), false);
  assert.match(confirmMessages.at(-1), /Discard this Package draft/);
  assert.equal(inputs.refId.value, "42");
  assert.equal(get("severityField").hidden, false);
  assert.equal(get("languageField").hidden, false);
  sketch(drawn);
  assert.match(get("submissionGeometry").textContent, /Will submit: AOI only \(1 area\)/);
  sketch({ ...drawn, drawing: true });
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 0);
  assert.equal(get("clear").disabled, true);
  assert.equal(get("mode").disabled, true);
  sketch(drawn);

  form.dispatchEvent(new Event("submit"));
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 1);
  assert.equal(page.allowLeave(), false);
  assert.equal(get("fields").disabled, true);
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
  submit();
  assert.equal(creates, 2);
  assert.equal(get("absoluteUriError").textContent, "");
  resolve({ status: "unknown", message: "Lost response." });
  await new Promise((done) => setImmediate(done));
  assert.match(get("status").textContent, /Creation outcome unknown/);
  assert.equal(page.allowLeave(), false);
  assert.equal(get("reconcile").hidden, true);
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
  assert.equal(get("mode").value, "detailed");
  assert.equal(inputs.absoluteUri.focused, true);
  fill();
  selectMode("aoi");
  sketch(drawn);
  function selectMode(value) {
    get("mode").value = value;
    get("mode").dispatchEvent(new Event("change"));
    assert.equal(get("mode").value, value);
  }
  selectMode("detailed");
  assert.equal(get("submit").textContent, "Create with detailed geometry");
  assert.equal(get("clear").attributes.get("aria-label"), "Clear detailed geometry draft");
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 2);
  assert.match(get("geometryError").textContent, /Draw at least one valid point/);
  assert.match(get("submissionGeometry").textContent, /AOI-only draft is kept and excluded/);
  sketch({
    count: 2,
    counts: { point: 2, polyline: 0, polygon: 0 },
    detailedGeometry: {
      aoi: drawn.aoi,
      points: {
        points: [
          [13, 56],
          [12, 55],
        ],
        spatialReference: { wkid: 4326 },
      },
    },
  });
  selectMode("aoi");
  assert.match(get("submissionGeometry").textContent, /Will submit: AOI only \(1 area\)/);
  assert.match(
    get("submissionGeometry").textContent,
    /Detailed geometry draft is kept and excluded/
  );
  get("clear").click();
  selectMode("detailed");
  confirmationsAllowed = false;
  get("reset").click();
  assert.match(confirmMessages.at(-1), /including both geometry modes/);
  assert.match(
    get("submissionGeometry").textContent,
    /Detailed geometry \(2 points, 0 lines, 0 surfaces\)/
  );
  expectedMode = "detailed";
  form.dispatchEvent(new Event("submit"));
  assert.equal(get("mode").disabled, true);
  assert.match(get("submissionGeometry").textContent, /Submitted geometry: Detailed geometry/);
  resolve({
    status: "confirmed",
    item: { id: "created", shortId: "GS-001-26", pipelineIds: [], descriptionEntries: [] },
  });
  await new Promise((done) => setImmediate(done));
  assert.equal(drawingEnabled, false);
  assert.equal(get("clear").disabled, true);
  assert.equal(get("result").hidden, false);
  assert.equal(get("fit").attributes.get("aria-label"), "Fit stored Package geometry");
  assert.equal(previews.at(-1), "created");
  form.dispatchEvent(new Event("submit"));
  assert.equal(creates, 3);
  get("another").click();
  assert.equal(drawingEnabled, true);
  assert.equal(get("mode").value, "detailed");
  assert.equal(page.allowLeave(), true);
  assert.equal(reads, 3);
});
