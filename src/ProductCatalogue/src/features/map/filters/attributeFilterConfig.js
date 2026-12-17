import { PRODUCT_CORRECTIONS_LAYER_ID } from "../../../shared/config/layerIds.js";

export const ATTRIBUTE_FILTER_FIELD_DEFINITIONS = Object.freeze([
  Object.freeze({
    fieldName: "displayScale",
    label: "Display scale",
    mode: "range",
    aliases: Object.freeze(["displayScale", "DisplayScale"]),
  }),
  Object.freeze({
    fieldName: "status",
    label: "Status",
    mode: "values",
    optionSource: "productStates",
    aliases: Object.freeze(["status", "Status"]),
  }),
  Object.freeze({
    fieldName: "packageStatus",
    label: "Package status",
    mode: "values",
    optionSource: "packageStatuses",
    aliases: Object.freeze(["packageStatus", "PackageStatus"]),
  }),
  Object.freeze({
    fieldName: "usageBand",
    label: "Usage band",
    mode: "values",
    aliases: Object.freeze(["usageBand", "UsageBand"]),
  }),
]);

export const ATTRIBUTE_FILTER_CONFIG = Object.freeze({
  storageKey: "pc.attributeFilters.v3",
  stateVersion: 2,
  // Baseline fetchAOI() read S101 exclusively; this is a one-time provider migration.
  providerAliases: Object.freeze({ [PRODUCT_CORRECTIONS_LAYER_ID]: "s101" }),
  compatibilityProvider: Object.freeze({
    // Version 1 persisted only this compatibility layer/provider identity.
    legacySnapshotProviderId: PRODUCT_CORRECTIONS_LAYER_ID,
    filterDefinitions: Object.freeze(["status", "displayScale", "usageBand"]),
    useLookupOptions: true,
    // Preserve the established compatibility default until FI-016 supplies an
    // authoritative semantic classification of Product error states.
    defaultExcludedValues: Object.freeze([
      Object.freeze({
        fieldName: "status",
        values: Object.freeze(["1"]),
      }),
    ]),
    errorOnlyStatusClassifier: null,
  }),
  global: Object.freeze({
    rangeFilterFields: new Set(["displayScale"]),
    defaultExcludedValues: Object.freeze([
      Object.freeze({
        fieldName: "status",
        values: Object.freeze(["1"]),
      }),
    ]),
  }),
  layers: Object.freeze({}),
});

// Source-only fields are accepted in snapshots and facets without joining the
// shared Main Map field catalogue.
const sourceFieldDefinitions = [
  Object.freeze({
    fieldName: "packageLifecycleMapState",
    label: "Package status",
    mode: "values",
  }),
  Object.freeze({
    fieldName: "packageMapState",
    label: "Package status / activity",
    mode: "values",
  }),
  Object.freeze({
    fieldName: "bathymetricSurfaceStatus",
    label: "Status",
    mode: "values",
  }),
];

const definitionsByKey = new Map(
  [...ATTRIBUTE_FILTER_FIELD_DEFINITIONS, ...sourceFieldDefinitions].map((definition) => [
    normalizeAttributeFilterFieldKey(definition.fieldName),
    definition,
  ])
);
for (const definition of ATTRIBUTE_FILTER_FIELD_DEFINITIONS) {
  for (const alias of definition.aliases ?? []) {
    definitionsByKey.set(normalizeAttributeFilterFieldKey(alias), definition);
  }
}

export function getAttributeFilterFieldDefinitions() {
  return ATTRIBUTE_FILTER_FIELD_DEFINITIONS;
}

export function getAttributeFilterFieldDefinition(fieldName) {
  return definitionsByKey.get(normalizeAttributeFilterFieldKey(fieldName)) ?? null;
}

export function getCanonicalAttributeFilterFieldName(fieldName) {
  return getAttributeFilterFieldDefinition(fieldName)?.fieldName ?? null;
}

export function getAttributeFilterFieldLabel(fieldName) {
  return getAttributeFilterFieldDefinition(fieldName)?.label ?? String(fieldName ?? "");
}

export function isConfiguredAttributeFilterField(fieldName) {
  return Boolean(getAttributeFilterFieldDefinition(fieldName));
}

export function normalizeAttributeFilterFieldKey(fieldName) {
  return String(fieldName ?? "")
    .trim()
    .replace(/[_\-\s]/g, "")
    .toLowerCase();
}
