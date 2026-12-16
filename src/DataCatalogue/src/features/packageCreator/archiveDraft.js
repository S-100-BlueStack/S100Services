export const WORK_ZONE = Object.freeze({
  id: "WorkZone",
  extension: ".zip",
  limit: 16 * 1024 * 1024,
  examplePath: "samples/ExamplePackage.zip",
  guidance:
    "Import Package details, AOI and optional documents from a prepared ZIP archive (max. 16 MiB compressed).",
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
    if (upload) return `Upload rejected. ${message} Correct the issue before trying again.`;
    const action = unavailable
      ? "The upload is unavailable. Clear the selection and choose a replacement."
      : "Correct invalid Package references or server conditions before retrying creation with the stored upload. Replace invalid archive contents.";
    return `Package creation rejected. ${message} ${action}`;
  }
  if (status === "unknown") {
    if (upload)
      return `Upload outcome unknown. ${message} An attachment may exist. No Package creation was sent. Check with an operator before uploading again.`;
    const result = acknowledged
      ? "Package creation acknowledged. Metadata verification pending. Do not import again."
      : "Creation outcome unknown. A Package may already exist.";
    const identity = knownId ? `Package ID: ${knownId}.` : "No trusted Package ID is available.";
    const action = knownId
      ? "Check Package by ID reads metadata only."
      : "Ask an operator to verify the result before trying again.";
    return `${result} ${identity} ${checking ? "Checking Package…" : state.readError || message} ${action}`;
  }
  const error = state.file && archiveError(state.file);
  return error ? `${error} Clear the selection and choose another archive.` : "";
}
