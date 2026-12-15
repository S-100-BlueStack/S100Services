import assert from "node:assert/strict";
import test from "node:test";
import { createPackageRequest } from "./createPackageRequest.js";

const categories = [{ id: "GeneralSubmission", name: "General Submissions" }, { id: "WorkZone" }];
const aoi = {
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
};

test("Creator requires the exact catalogue ID and ignores the caller's category", () => {
  const fields = { category: "WorkZone", absoluteUri: "urn:example:item" };
  assert.equal(createPackageRequest(fields, categories, aoi).category, "GeneralSubmission");
  for (const unavailable of [null, [], [{ id: "generalsubmission" }, { id: "WorkZone" }]]) {
    assert.throws(() => createPackageRequest(fields, unavailable, aoi), {
      field: "category",
      message: /General submission is unavailable/,
    });
  }
});

test("absolute source reference is preserved and unset optionals are omitted", () => {
  for (const absoluteUri of [
    "https://example.invalid/a%20b?x=1#reference",
    "urn:example:item",
    "file:///C:/examples/shape",
    String.raw`C:\source files\shape.zip`,
    String.raw`\\example.invalid\share\shape.zip`,
    "database://e5c5898f-55b0-46b5-91e6-18031613b873",
  ]) {
    assert.deepEqual(createPackageRequest({ category: "WorkZone", absoluteUri }, categories, aoi), {
      category: "GeneralSubmission",
      absoluteUri,
      esriJSON: JSON.stringify(aoi),
    });
  }
  for (const absoluteUri of [
    "",
    "109097",
    "../file",
    " https://example.invalid",
    "http:missing-slashes",
    "https:///",
  ]) {
    assert.throws(
      () =>
        createPackageRequest(
          { category: "WorkZone", absoluteUri, refId: "109097" },
          categories,
          aoi
        ),
      /absolute Source link/
    );
  }
});

test("metadata text is preserved and descriptions are encoded as literal text", () => {
  const fields = {
    category: "WorkZone",
    absoluteUri: "mailto:source@example.invalid",
    refId: "001234",
    title: "  Original title  ",
    type: "",
    source: "Source label",
    description: "<img onerror=alert(1)> & original\nNext line",
    descriptionLanguage: "da",
    priority: "custom",
    severity: "0009007199254740993",
  };
  const request = createPackageRequest(fields, categories, aoi);
  assert.deepEqual(request.metaData, {
    refId: fields.refId,
    title: fields.title,
    source: fields.source,
  });
  assert.deepEqual(request.descriptions, [
    {
      language: "da",
      description: "&lt;img onerror=alert(1)&gt; &amp; original\nNext line",
    },
  ]);
  assert.equal(request.severity, "9007199254740993");
  for (const severity of ["18446744073709551616", "-1", "1e4", "0.1", " 0"]) {
    assert.throws(() => createPackageRequest({ ...fields, severity }, categories, aoi), /Severity/);
  }
  assert.throws(() => createPackageRequest(fields, categories, null), /valid AOI \(Simple\) area/);
});

test("priority presets omit or encode exact Severity and never submit stale custom content", () => {
  const fields = { category: "WorkZone", absoluteUri: "urn:example:item", severity: "unselected" };
  assert.equal(Object.hasOwn(createPackageRequest(fields, categories, aoi), "severity"), false);
  assert.equal(
    createPackageRequest({ ...fields, priority: "highest" }, categories, aoi).severity,
    "0"
  );
  const custom = (severity) =>
    createPackageRequest({ ...fields, priority: "custom", severity }, categories, aoi);
  assert.equal(custom("18446744073709551615").severity, "18446744073709551615");
  assert.equal(custom("9007199254740993").severity, "9007199254740993");
  assert.throws(() => custom(""), /Severity/);
});

test("description language choices preserve the optional contract", () => {
  const fields = {
    category: "WorkZone",
    absoluteUri: "urn:example:item",
    description: "Example",
    language: " de ",
  };
  const description = (descriptionLanguage) =>
    createPackageRequest({ ...fields, descriptionLanguage }, categories, aoi).descriptions[0];
  assert.deepEqual(description(""), { description: "Example" });
  assert.equal(description("da").language, "da");
  assert.equal(description("en").language, "en");
  assert.equal(description("other").language, "de");
  assert.throws(
    () =>
      createPackageRequest(
        { ...fields, descriptionLanguage: "other", language: "" },
        categories,
        aoi
      ),
    /Enter a language code/
  );
});

test("blank description is valid without a language and rejected when a language is selected", () => {
  const fields = { absoluteUri: "urn:example:item", description: " ", language: "de" };
  assert.equal(Object.hasOwn(createPackageRequest(fields, categories, aoi), "descriptions"), false);
  for (const descriptionLanguage of ["da", "en", "other"]) {
    assert.throws(() => createPackageRequest({ ...fields, descriptionLanguage }, categories, aoi), {
      field: "description",
      message: /Enter a description for the selected description language/,
    });
  }
});

test("ordered details use the supplied multipart coverage even if a different fallback exists", () => {
  const coverage = {
    ...aoi,
    rings: [
      ...aoi.rings,
      [
        [15, 55],
        [15, 56],
        [16, 56],
        [16, 55],
        [15, 55],
      ],
    ],
  };
  const details = {
    aoi,
    points: {
      points: [
        [12.2, 55.2],
        [12.3, 55.3],
        [12.2, 55.2],
      ],
      spatialReference: aoi.spatialReference,
    },
    curves: {
      paths: [
        [
          [12.2, 55.2],
          [12.3, 55.3],
        ],
      ],
      spatialReference: aoi.spatialReference,
    },
    surfaces: aoi,
  };
  const request = createPackageRequest(
    { absoluteUri: "urn:example:item" },
    categories,
    coverage,
    details
  );
  assert.notEqual(request.esriJSON, JSON.stringify(details.aoi));
  assert.equal(request.esriJSON, JSON.stringify(coverage));
  assert.deepEqual(request.detailedGeometry, {
    aoi: request.esriJSON,
    points: JSON.stringify(details.points),
    curves: JSON.stringify(details.curves),
    surfaces: JSON.stringify(details.surfaces),
  });
  assert.equal(Object.hasOwn(request, "calculateSimplifiedAoiIfMissing"), false);
});

test("detailed-only, invalid supplied groups and rejected edits cannot submit", () => {
  const fields = { absoluteUri: "urn:example:item" };
  const valid = { points: { points: [[12, 55]], spatialReference: aoi.spatialReference } };
  assert.throws(
    () => createPackageRequest(fields, categories, null, valid),
    /valid AOI \(Simple\) area/
  );
  for (const invalid of [
    {},
    { ...valid, curves: { paths: [] } },
    { points: { points: "invalid" } },
  ]) {
    assert.throws(
      () => createPackageRequest(fields, categories, aoi, invalid),
      /invalid AOI \(Detailed\)/
    );
  }
  assert.throws(
    () => createPackageRequest(fields, categories, aoi, valid, "Invalid line."),
    /Invalid line. Edit or clear/
  );
  assert.equal(
    Object.hasOwn(createPackageRequest(fields, categories, aoi, null), "detailedGeometry"),
    false
  );
});

test("explicit calculation submits only grouped details and the fallback if coverage is absent", () => {
  const fields = { absoluteUri: "urn:example:item", calculateSimplifiedAoiIfMissing: true };
  const points = { points: [[12.2, 55.2]], spatialReference: aoi.spatialReference };
  const details = { aoi, points };
  assert.deepEqual(createPackageRequest(fields, categories, null, details), {
    category: "GeneralSubmission",
    absoluteUri: fields.absoluteUri,
    calculateSimplifiedAoiIfMissing: true,
    detailedGeometry: { aoi: JSON.stringify(aoi), points: JSON.stringify(points) },
  });
  for (const invalid of [null, { aoi }, { points }]) {
    assert.throws(() => createPackageRequest(fields, categories, null, invalid), {
      field: "geometry",
    });
  }
  for (const flag of [false, undefined, "true"]) {
    assert.throws(
      () =>
        createPackageRequest(
          { ...fields, calculateSimplifiedAoiIfMissing: flag },
          categories,
          null,
          details
        ),
      { field: "geometry" }
    );
  }
  assert.throws(
    () => createPackageRequest(fields, categories, { rings: [] }, details),
    /invalid AOI \(Simple\)/
  );
  const manual = createPackageRequest(fields, categories, aoi, details);
  assert.equal(manual.esriJSON, JSON.stringify(aoi));
  assert.equal(Object.hasOwn(manual, "calculateSimplifiedAoiIfMissing"), false);
  assert.equal(manual.detailedGeometry.aoi, manual.esriJSON);
});
