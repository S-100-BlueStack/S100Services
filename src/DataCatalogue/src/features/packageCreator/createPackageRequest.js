import { normalizeSeverity } from "../../shared/domain/severity.js";

const ARCHIVE_ONLY = new Set(["ENC", "Landdata", "CoastAndRock"]);
const HTML_ENTITIES = { "&": "&amp;", "<": "&lt;", ">": "&gt;" };

export function manualPackageCategories(categories) {
  // Mirrors ChartSubmissionArchive.Supports, which compares exact category IDs.
  return categories.filter(({ id }) => !ARCHIVE_ONLY.has(id));
}

function isAbsoluteUri(value) {
  if (!value || /^\s|\s$|\p{Cc}/u.test(value)) return false;
  // System.Uri also accepts rooted DOS and UNC paths as absolute file references.
  if (/^(?:[a-z]:[\\/][^\\/]|\\\\[^\\]+\\[^\\])/i.test(value)) return true;
  try {
    const uri = new URL(value);
    return (
      !["http:", "https:", "ftp:"].includes(uri.protocol) ||
      (/^[a-z]+:\/\/[^/\\\s]/i.test(value) && !value.includes("\\"))
    );
  } catch {
    return false;
  }
}

export class PackageDraftError extends Error {
  constructor(field, message) {
    super(message);
    this.field = field;
  }
}

export function createPackageRequest(fields, categories, aoi, details) {
  if (!categories.some(({ id }) => id === fields.category)) {
    throw new PackageDraftError("category", "Select a category that accepts manual creation.");
  }
  if (!isAbsoluteUri(fields.absoluteUri)) {
    throw new PackageDraftError(
      "absoluteUri",
      "Enter a real absolute Source URI. Enter the case or reference number separately."
    );
  }
  const request = {
    category: fields.category,
    absoluteUri: fields.absoluteUri,
  };
  if (fields.priority === "highest") request.severity = "0";
  if (fields.priority === "custom") {
    if (!/^\d+$/.test(fields.severity ?? "")) {
      throw new PackageDraftError("severity", "Severity must contain decimal digits only.");
    }
    try {
      request.severity = normalizeSeverity(fields.severity.replace(/^0+(?=\d)/, ""));
    } catch (error) {
      throw new PackageDraftError("severity", error.message);
    }
  }
  const metaData = {};
  for (const key of ["title", "type", "source", "refId"]) {
    if (fields[key]?.trim()) metaData[key] = fields[key];
  }
  if (Object.keys(metaData).length) request.metaData = metaData;
  const language =
    fields.descriptionLanguage === "other" ? fields.language?.trim() : fields.descriptionLanguage;
  if (fields.descriptionLanguage === "other" && !language) {
    throw new PackageDraftError("language", "Enter a language code for Other.");
  }
  if (language && !fields.description?.trim()) {
    throw new PackageDraftError(
      "description",
      "Enter a description for the selected description language."
    );
  }
  if (fields.description?.trim()) {
    // Descriptions are HTML in the API. Encode plain text for existing readers.
    request.descriptions = [
      {
        ...(language ? { language } : {}),
        description: fields.description.replace(/[&<>]/g, (character) => HTML_ENTITIES[character]),
      },
    ];
  }
  if (fields.geometryMode === "detailed") {
    const groups = [
      ["points", details?.points, "points"],
      ["curves", details?.curves, "paths"],
      ["surfaces", details?.surfaces, "rings"],
    ];
    const supplied = groups.filter(([, group]) => group != null);
    if (
      !details?.aoi ||
      !supplied.length ||
      supplied.some(([, group, key]) => !group[key]?.length)
    ) {
      throw new PackageDraftError("geometry", "Draw at least one valid point, line or surface.");
    }
    request.esriJSON = JSON.stringify(details.aoi);
    request.detailedGeometry = { aoi: request.esriJSON };
    for (const [name, group] of supplied) request.detailedGeometry[name] = JSON.stringify(group);
  } else {
    if (!aoi) {
      throw new PackageDraftError(
        "geometry",
        "Draw at least one valid AOI area before creating the Package."
      );
    }
    request.esriJSON = JSON.stringify(aoi);
  }
  return request;
}
