export const WORK_ZONE = Object.freeze({
  id: "WorkZone",
  label: "WorkZone",
  extension: ".zip",
  limit: 16 * 1024 * 1024,
  guidance:
    "Use a DataCatalogue WorkZone ZIP with workzone.json and aoi.geojson at the root. " +
    "Declare optional documents/ files in the manifest. Maximum compressed size is 16 MiB. " +
    "The server validates contents during Package creation.",
});

export function archiveAvailable(categories) {
  return Boolean(categories?.some(({ id }) => id === WORK_ZONE.id));
}

export function archiveError(file) {
  if (!file) return "Choose a ZIP archive.";
  if (!file.name?.toLowerCase().endsWith(WORK_ZONE.extension)) return "Choose a .zip file.";
  if (!Number.isSafeInteger(file.size) || file.size <= 0) return "The ZIP must not be empty.";
  if (file.size > WORK_ZONE.limit) return "The compressed ZIP exceeds 16 MiB.";
  return "";
}

export function canImport(state, categories) {
  return (
    state.archive &&
    ["draft", "rejected"].includes(state.status) &&
    !state.unavailable &&
    archiveAvailable(categories) &&
    !archiveError(state.file)
  );
}

export function archiveMessage(state) {
  const { status, stage, message, unavailable, knownId, checking, acknowledged } = state;
  const upload = stage === "upload";
  if (status === "pending") return upload ? "Uploading archive…" : "Creating Package from archive…";
  if (status === "rejected") {
    if (upload) return `Upload rejected. ${message}`;
    const action = unavailable
      ? "The upload is unavailable. Clear the selection and choose a replacement."
      : "Replace invalid archive contents. If access or server conditions change, retry creation with the stored upload.";
    return `Package creation rejected. ${message} ${action}`;
  }
  if (status === "unknown") {
    if (upload)
      return `Upload outcome unknown. ${message} An attachment may exist. No Package creation was sent.`;
    const result = acknowledged
      ? "Package creation acknowledged. Metadata verification incomplete."
      : "Creation outcome unknown. A Package may already exist.";
    const identity = knownId ? `Package ID: ${knownId}.` : "No trusted Package ID is available.";
    return `${result} ${identity} ${checking ? "Checking Package…" : state.readError || message}`;
  }
  return state.file ? archiveError(state.file) : "";
}
