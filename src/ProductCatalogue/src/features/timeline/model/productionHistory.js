const labels = new Map([
  ["CatalogueObserved", "Catalogue updated"],
  ["DevelopmentExport", "Export requested"],
  ["Export", "Export requested"],
  ["Validate", "Validation requested"],
  ["Hold", "Production paused"],
  ["Release", "Production resumed"],
  ["Discard", "Export discarded"],
  ["ChangesDetected", "Changes detected"],
  ["SupportingFileAdded", "Supporting file added"],
  ["SupportingFileRemoved", "Supporting file removed"],
  ["Publish", "Distribution requested"],
  ["Cancel", "Cancellation requested"],
  ["Acknowledge", "Decision recorded"],
  ["CatalogueDataset", "Registration requested"],
]);

function present(event, specification) {
  const operation = event.rawType;
  const job =
    /^(ExportDataset|ValidateDataset|PublishDataset|CatalogueDataset)\.(Succeeded|Failed|Pending|Cancelled)$/.exec(
      operation
    );
  const production = job?.[1] === "ExportDataset" || job?.[1] === "ValidateDataset";
  const status = event.rawStatus;
  const failure = job?.[2] === "Failed" || job?.[2] === "Cancelled";
  let title = labels.get(operation) ?? event.title;
  if (job) {
    const stage = {
      ExportDataset: "Export",
      ValidateDataset: "Validation",
      PublishDataset: "Distribution",
      CatalogueDataset: "Registration",
    }[job[1]];
    title =
      stage +
      " " +
      {
        Succeeded: "completed",
        Pending: "retry pending",
        Failed: "failed",
        Cancelled: "cancelled",
      }[job[2]];
    if (production && job[2] === "Succeeded") {
      if (status === "Exporting") title = "Export in progress";
      if (status === "Exported") title = "Dataset exported";
      if (status === "Validating") title = "Validation in progress";
      if (status === "Error")
        title = job[1] === "ValidateDataset" ? "Validation failed" : "Production error";
      if (job[1] === "ValidateDataset" && status === "ReadyForDistribution")
        title = "Ready for distribution";
    }
  }
  // Package-wide job records also occur on members that do not run validation.
  if (job?.[1] === "ValidateDataset" && specification === "S-57") {
    title = failure ? "Package validation interrupted" : "Package validation update";
  }
  if (failure && status !== "Error" && production) title = "Package " + title.toLowerCase();
  return {
    ...event,
    title,
    actor: /^S-\d+(?:-\d+)+$/i.test(event.actor ?? "") ? null : event.actor,
    production: production || ["DevelopmentExport", "Export", "Validate"].includes(operation),
    expanded: failure || (production && status === "Error"),
    terminal:
      failure ||
      status === "Error" ||
      (job?.[1] === "ValidateDataset" && status === "ReadyForDistribution"),
  };
}

export function projectProductionHistory(history, specification) {
  const rawEvents = history.events;
  const attempts = new Map(history.attempts.map((a) => [a.candidateId, a]));
  const runs = new Map();
  const rows = [];
  // Event IDs define persistence order, including events with identical timestamps.
  for (const raw of [...rawEvents].sort((a, b) => Number(a.id) - Number(b.id))) {
    const step = present(raw, specification);
    const key = step.candidateId;
    if (!key || !step.production) {
      rows.push(step);
      continue;
    }
    let run = runs.get(key);
    if (!run || ["Export", "DevelopmentExport"].includes(step.rawType)) {
      run = { steps: [] };
      runs.set(key, run);
      rows.push(run);
    }
    run.steps.push(step);
    Object.assign(run, step);
    if (step.terminal) runs.delete(key);
  }
  rows.sort(
    (a, b) => Date.parse(b.timestamp) - Date.parse(a.timestamp) || Number(b.id) - Number(a.id)
  );
  for (const row of rows) {
    if (!row.steps) continue;
    const attempt = attempts.get(row.candidateId);
    if (
      specification !== "S-57" &&
      row.rawType === "ValidateDataset.Succeeded" &&
      row.rawStatus === "ReadyForDistribution" &&
      attempt?.validationPassed !== false &&
      (attempt?.validationPassed === true ||
        row.steps.some((step) => step.rawStatus === "Validating"))
    ) {
      row.title = row.steps.some((step) => step.rawType === "ExportDataset.Succeeded")
        ? "Export and validation completed"
        : "Validation completed";
    }
    if (
      specification === "S-57" &&
      row.rawStatus === "ReadyForDistribution" &&
      row.steps.some((step) => step.rawType === "ExportDataset.Succeeded") &&
      !row.expanded
    ) {
      row.title = "Dataset exported";
    }
    if (attempt && row.steps.some((step) => /^(Export|Validate)Dataset\./.test(step.rawType))) {
      row.attempt = attempt;
      attempts.delete(row.candidateId);
    }
  }
  return { ...history, rawEvents, events: rows, unmatched: [...attempts.values()] };
}
