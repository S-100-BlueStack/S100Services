import { DESCRIPTION_SCOPE } from "../../shared/domain/packageDescriptions.js";
import { createDescriptionEvidence } from "../../shared/ui/createDescriptionEvidence.js";
import {
  METADATA_FIELDS,
  PACKAGE_EDIT_FIELDS,
  PACKAGE_FIELD_LABELS,
  packageValueLabel,
} from "../../shared/domain/packageMetadata.js";
import { getLivePackageInformation } from "../assignmentPage/ui/renderInformationFields.js";
import { historyTimeLabel } from "../../shared/domain/historyPresentation.js";
import { renderPackageDescriptions } from "../assignmentPage/ui/renderPackageDescriptions.js";

export function textElement(tag, text, className = "") {
  const element = document.createElement(tag);
  element.textContent = text;
  if (className) element.className = className;
  return element;
}

export function editReadOnlyMessage(reason) {
  switch (reason) {
    case "discarded":
      return "This Package is discarded. Use the existing Reopen workflow to make it eligible.";
    case "unsupportedCategory":
      return "This Package category is read-only.";
    case "originalUnavailable":
      return "The retained creation events do not establish an editable Package revision.";
    default:
      return "";
  }
}

export function packageEditDisabledReason({
  feature,
  record,
  saving,
  reconciliationRequired,
  pendingDecision,
}) {
  if (saving) return "Wait for assignment changes to finish.";
  if (reconciliationRequired || pendingDecision) return "Resolve pending assignment changes first.";
  const context = feature?.editContext;
  const status = record?.assignmentStatus ?? feature?.assignmentStatus;
  if (status === "discarded") return editReadOnlyMessage("discarded");

  // A confirmed Reopen can supersede an earlier discarded edit context.
  // Opening the dialog still requires the existing authoritative edit-context read.
  if (
    feature?.assignmentStatus === "discarded" &&
    context?.readOnlyReason === "discarded" &&
    (status === "assigned" || status === "notAssigned")
  ) {
    return "";
  }
  return (
    editReadOnlyMessage(context?.readOnlyReason) ||
    (!context?.editRevision || context.readOnlyReason !== null || !context.editableFields?.length
      ? "Editing is unavailable for this Package."
      : "")
  );
}

export function hasPackageModifications(item) {
  const fields = item?.editContext?.modifiedFields;
  return Array.isArray(fields) && fields.length > 0;
}

export function renderPackageEditorContext(
  container,
  item,
  { createControl, descriptionControl, reviewedFields = [] }
) {
  const {
    current,
    currentDescriptions,
    descriptionReadOnlyReason,
    editableFields,
    original,
    source,
  } = item.editContext;
  const { fields, descriptionEntries } = getLivePackageInformation(item);
  const fileName = source?.fileName;
  // Show the projected file name only. The Editor does not present source paths or URIs.
  const sourceName = typeof fileName === "string" && !/[:/\\?#]/.test(fileName) ? fileName : null;
  const values = new Map(fields);
  const list = document.createElement("dl");
  list.className = "dc-information-fields dc-package-editor__details";

  function add(label, value, field, fullWidth = false) {
    if (field && reviewedFields.includes(field)) return;
    const editable = field && createControl && editableFields.includes(field);
    if (!editable && (value == null || value === "")) return;
    const term = textElement("dt", label);
    const definition = document.createElement("dd");
    if (fullWidth) {
      term.className = "dc-package-editor__description-heading";
      definition.className = "dc-package-editor__description-wide";
    }
    if (editable) definition.append(...createControl(field, label));
    else if (typeof value === "string") definition.textContent = value;
    else definition.append(value);
    list.append(term, definition);
  }

  add("Title", values.get("Title"), "metaData.title");
  add("Category", values.get("Category"));
  add("Severity", values.get("Severity"), "severity");
  add(
    "Details",
    descriptionControl ??
      readOnlyDescriptions({
        reason: descriptionReadOnlyReason,
        entries: descriptionEntries,
        raw: currentDescriptions,
        fallback: item.details,
        reviewed: reviewedFields.includes("descriptions"),
        scrollTables: item.category !== "GeneralSubmission",
      }),
    undefined,
    !descriptionControl && item.category !== "GeneralSubmission"
  );
  add("Nautical charts", values.get("Nautical charts"));
  add("Publication", values.get("Publication") ?? current["metaData.source"], "metaData.source");
  for (const field of METADATA_FIELDS.filter(
    (field) => field !== "metaData.title" && field !== "metaData.source"
  ))
    add(PACKAGE_FIELD_LABELS[field], current[field], field);
  add("Created", original ? historyTimeLabel(original.createdAtUtc) : null);
  add("Source file", sourceName);
  container.append(list);
}

function readOnlyDescriptions({ reason, entries, raw, fallback, reviewed, scrollTables }) {
  if (reviewed) return null;
  const section = document.createElement("div");
  const messages = {
    descriptionDataUnavailable: "These descriptions are unavailable for editing.",
    descriptionLimitExceeded: "These descriptions are too long to edit here.",
  };
  if (Object.hasOwn(messages, reason)) {
    section.append(textElement("p", messages[reason], "dc-package-editor__note"));
  }
  // Large legacy content stays behind a disclosure, with the exact source available separately.
  if (
    entries?.length &&
    (reason === "descriptionLimitExceeded" ||
      entries.length > 16 ||
      entries.some(({ description }) => description?.length > 8192))
  ) {
    const preview = document.createElement("details");
    const content = document.createElement("div");
    preview.append(textElement("summary", "Show descriptions"), content);
    preview.addEventListener("toggle", () => {
      if (preview.open && !content.childNodes.length) {
        renderPackageDescriptions(content, entries, fallback, { scrollTables });
      }
    });
    section.append(preview);
    if (raw?.length) section.append(createDescriptionEvidence("Stored descriptions", raw));
  } else {
    const content = document.createElement("div");
    renderPackageDescriptions(content, entries, fallback, { scrollTables });
    section.append(content);
  }
  return section;
}

export function packageComparisonHint(context) {
  return context.comparisonScope === DESCRIPTION_SCOPE
    ? "Metadata, Severity or descriptions differ from the original Package"
    : "Metadata or Severity differs from the original Package";
}

function packageComparisonTitle(context) {
  if (!Array.isArray(context?.modifiedFields)) return "Comparison unavailable";
  return context.comparisonScope === DESCRIPTION_SCOPE
    ? "Metadata, Severity and descriptions comparison"
    : "Metadata and Severity comparison";
}

export function comparisonTable(headings, rows) {
  const table = document.createElement("table");
  table.className = "dc-package-comparison";
  const head = document.createElement("thead");
  const header = document.createElement("tr");
  for (const name of ["Field", ...headings]) {
    const cell = textElement("th", name);
    cell.setAttribute("scope", "col");
    header.append(cell);
  }
  head.append(header);
  const body = document.createElement("tbody");
  for (const { field, values, changed } of rows) {
    const row = document.createElement("tr");
    const label = textElement("th", PACKAGE_FIELD_LABELS[field]);
    label.setAttribute("scope", "row");
    if (changed) label.append(textElement("small", "Changed"));
    row.append(label, ...values.map((value) => textElement("td", value)));
    body.append(row);
  }
  table.append(head, body);
  return table;
}

export function renderOriginalPackage(panel, item) {
  const context = item?.editContext;
  panel.replaceChildren(textElement("h3", packageComparisonTitle(context)));
  if (!Array.isArray(context?.modifiedFields)) return;
  const { original, current } = context;
  panel.append(
    comparisonTable(
      ["Original", "Current"],
      PACKAGE_EDIT_FIELDS.map((field) => ({
        field,
        changed: context.modifiedFields?.includes(field),
        values: [
          original && (field !== "severity" || original.severityAvailable)
            ? packageValueLabel(field, original.values[field])
            : "Unavailable",
          packageValueLabel(field, current[field]),
        ],
      }))
    )
  );
  if (context.comparisonScope === DESCRIPTION_SCOPE) {
    const descriptions = document.createElement("section");
    const modified = context.modifiedFields.includes("descriptions");
    descriptions.append(
      textElement("h4", modified ? "Descriptions changed" : "Descriptions"),
      createDescriptionEvidence("Original stored descriptions", original?.descriptions),
      createDescriptionEvidence("Current stored descriptions", context.currentDescriptions)
    );
    if (context.descriptionReadOnlyReason === "descriptionLimitExceeded") {
      descriptions.append(textElement("p", "Stored descriptions exceed the editing limit."));
    }
    panel.append(descriptions);
  }
  if (original) {
    const facts = document.createElement("dl");
    facts.className = "dc-information-fields";
    for (const [label, value] of [
      ["Original source name", original.source.fileName],
      ["Original source reference", original.source.absoluteUri],
      ["Package created", historyTimeLabel(original.createdAtUtc)],
    ]) {
      facts.append(textElement("dt", label), textElement("dd", value || "Not recorded"));
    }
    panel.append(facts);
  }
}
