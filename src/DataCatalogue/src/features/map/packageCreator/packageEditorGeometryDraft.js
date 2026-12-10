import { GEOMETRY_FIELDS } from "../../../shared/api/packageGeometryEvidence.js";
import { sameGeometryValue } from "../../../shared/api/packageGeometryEditor.js";

const TOOLS = [
  ["rectangle", "polygon", "circle"],
  ["point"],
  ["polyline"],
  ["polygon", "rectangle", "circle"],
];

export const editorScopeGroups = (scope) => (scope === "aoi" ? [0] : [1, 2, 3]);
export const emptyEditorGroup = (index) => (index === 1 ? [] : null);
export const coordinateGroup = (type) => ({ point: 1, polyline: 2, polygon: 3 })[type];

export function editorGroupForShape(scope, type) {
  return scope === "aoi" && type === "polygon"
    ? 0
    : scope === "detailed"
      ? { multipoint: 1, point: 1, polyline: 2, polygon: 3 }[type]
      : undefined;
}

export function editorTools(groups) {
  return groups.flatMap((index) => TOOLS[index]);
}

export function editorGroupHasGeometry(value, index) {
  return index === 1 ? Boolean(value?.length) : Boolean(value);
}

export function editorWorkingGroups(base, operations) {
  return base.groups.map((group, index) => {
    const operation = operations[GEOMETRY_FIELDS[index]];
    if (operation?.mode === "replace") return operation.geometry ?? operation.geometries;
    if (operation?.mode === "clear") return emptyEditorGroup(index);
    return group;
  });
}

export function editorWritableGroups(base, operations, scope) {
  return editorScopeGroups(scope).filter((index) => {
    const mode = operations[GEOMETRY_FIELDS[index]]?.mode;
    return (
      base.context.fields[index].allowedModes.includes("replace") &&
      (!mode || mode === "replace" || mode === "clear")
    );
  });
}

export function editorGroupChanges(base, before, after, scope) {
  const changes = {};
  for (const index of editorScopeGroups(scope)) {
    if (sameGeometryValue(before[index], after[index])) continue;
    const value = after[index];
    const field = GEOMETRY_FIELDS[index];
    if (sameGeometryValue(base.groups[index], value)) {
      changes[field] = null;
    } else if (!editorGroupHasGeometry(value, index)) {
      if (!base.context.fields[index].allowedModes.includes("clear")) {
        throw new Error("This geometry group must retain its last geometry.");
      }
      changes[field] = { mode: "clear" };
    } else {
      changes[field] =
        index === 1 ? { mode: "replace", geometries: value } : { mode: "replace", geometry: value };
    }
  }
  return changes;
}
