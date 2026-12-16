import { packageReferenceRequest } from "../../shared/api/packageReferences.js";
import { normalizeSeverity } from "../../shared/domain/severity.js";

const GENERAL_SUBMISSION = "GeneralSubmission";
const HTML_ENTITIES = { "&": "&amp;", "<": "&lt;", ">": "&gt;" };

export function generalSubmissionCategory(categories) {
  return categories?.find(({ id }) => id === GENERAL_SUBMISSION);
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

export function createPackageRequest(fields, categories, aoi, details, detailError) {
  if (!generalSubmissionCategory(categories)) {
    throw new PackageDraftError(
      "category",
      "General submission is unavailable. Reload available categories."
    );
  }
  if (!isAbsoluteUri(fields.absoluteUri)) {
    throw new PackageDraftError(
      "absoluteUri",
      "Enter an absolute Source link. Put the case number in the separate reference field."
    );
  }
  const request = {
    category: GENERAL_SUBMISSION,
    absoluteUri: fields.absoluteUri,
    ...packageReferenceRequest(fields.referencedPackageIds),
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
  const manualCoverage = Array.isArray(aoi?.rings) && aoi.rings.length > 0;
  if (aoi != null && !manualCoverage) {
    throw new PackageDraftError("geometry", "Edit or clear the invalid AOI (Simple) draft.");
  }
  if (detailError) {
    throw new PackageDraftError(
      "geometry",
      `${detailError} Edit or clear the AOI (Detailed) draft.`
    );
  }
  if (manualCoverage) {
    request.esriJSON = JSON.stringify(aoi);
  } else if (fields.calculateSimplifiedAoiIfMissing !== true) {
    throw new PackageDraftError("geometry", "Draw at least one valid AOI (Simple) area.");
  } else if (!Array.isArray(details?.aoi?.rings) || !details.aoi.rings.length) {
    throw new PackageDraftError(
      "geometry",
      "Draw AOI (Simple) or add valid AOI (Detailed) shapes for automatic coverage."
    );
  } else {
    request.calculateSimplifiedAoiIfMissing = true;
  }
  if (details != null) {
    const groups = [
      ["points", details.points, "points"],
      ["curves", details.curves, "paths"],
      ["surfaces", details.surfaces, "rings"],
    ].filter(([, group]) => group != null);
    if (
      !groups.length ||
      groups.some(([, group, key]) => !Array.isArray(group[key]) || !group[key].length)
    ) {
      throw new PackageDraftError("geometry", "Edit or clear the invalid AOI (Detailed) draft.");
    }
    // Nested coverage is used as fallback only when the server calculates the AOI.
    request.detailedGeometry = { aoi: request.esriJSON ?? JSON.stringify(details.aoi) };
    for (const [name, group] of groups) request.detailedGeometry[name] = JSON.stringify(group);
  }
  return request;
}
