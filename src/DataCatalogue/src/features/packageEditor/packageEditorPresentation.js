import {
  METADATA_FIELDS,
  PACKAGE_EDIT_FIELDS,
  PACKAGE_FIELD_LABELS,
  packageValueLabel,
} from "../../shared/domain/packageMetadata.js";
import {
  getLivePackageInformation,
  renderLivePackageInformation,
} from "../assignmentPage/ui/renderInformationFields.js";
import { historyTimeLabel } from "../../shared/domain/historyPresentation.js";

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
  { createControl, reviewedFields = [] }
) {
  const { current, editableFields, original, source } = item.editContext;
  const { fields, descriptionEntries } = getLivePackageInformation(item);
  const hasDescription = descriptionEntries?.some(
    (entry) => typeof entry?.description === "string" && entry.description.trim()
  );
  const fileName = source?.fileName;
  // Show the projected file name only. The Editor does not present source paths or URIs.
  const sourceName = typeof fileName === "string" && !/[:/\\?#]/.test(fileName) ? fileName : null;
  const groups = [
    {
      title: "General",
      metadata: ["metaData.title", "severity"],
      facts: [
        ["Category", item.category],
        ["Created", original ? historyTimeLabel(original.createdAtUtc) : null],
      ],
    },
    {
      title: "Package details",
      facts: fields.filter(([label]) => label === "Details" || label === "Nautical charts"),
      descriptionEntries,
    },
    {
      title: "Source information",
      metadata: METADATA_FIELDS.filter((field) => field !== "metaData.title"),
      facts: [["Source file", sourceName]],
    },
  ];

  for (const { title, metadata = [], facts, descriptionEntries: descriptions } of groups) {
    const rows = facts.filter(
      ([label, value]) =>
        (typeof value === "string" && value.trim()) || (label === "Details" && hasDescription)
    );
    const controls = [];
    for (const field of metadata) {
      if (createControl && editableFields.includes(field)) {
        controls.push(...createControl(field));
      } else if (
        current[field] != null &&
        current[field] !== "" &&
        !reviewedFields.includes(field)
      ) {
        const value =
          field === "severity" ? packageValueLabel(field, current[field]) : current[field];
        rows.push([PACKAGE_FIELD_LABELS[field], value]);
      }
    }
    if (!rows.length && !controls.length) continue;
    const section = document.createElement("section");
    section.className = "dc-package-editor__section";
    section.append(textElement("h3", title));
    if (rows.length) {
      const details = document.createElement("div");
      renderLivePackageInformation(details, { fields: rows, descriptionEntries: descriptions });
      section.append(details);
    }
    section.append(...controls);
    container.append(section);
  }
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
  panel.replaceChildren(textElement("h3", "Metadata and Severity comparison"));
  if (!context?.modifiedFields) {
    panel.append(textElement("p", "Comparison unavailable."));
  }
  if (!context) return;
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
