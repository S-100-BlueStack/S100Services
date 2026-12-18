import { appendIcEncReportViewerAction } from "../../icEncReportViewer/ui/icEncReportViewerAction.js";
import { appendCandidateArtifactActions } from "../../validationViewer/ui/candidateArtifactActions.js";

export function createHistoryActions(attempt, datasetName) {
  if (!attempt.files.length) return null;
  const actions = document.createElement("div");
  actions.className = "popup-candidate-artifacts pc-history-files";
  appendCandidateArtifactActions(actions, attempt.files, datasetName);
  const reports = attempt.files.filter((file) => file.kind === "IcEncReport");
  reports.forEach((file, index) => {
    appendIcEncReportViewerAction(actions, file, datasetName, file.url, {
      label: reports.length === 1 ? "View IC-ENC report" : `View IC-ENC report ${index + 1}`,
    });
  });
  return actions;
}

// Keep unlinked files accessible without assigning them to an unrelated event.
export function createHistoryAttempts(history) {
  const section = document.createElement("div");
  for (const attempt of history.unmatched) {
    const group = document.createElement("details");
    const summary = document.createElement("summary");
    summary.textContent = [
      "Export record",
      `Edition ${attempt.edition}`,
      `Update ${attempt.update}`,
      attempt.outcome,
    ]
      .filter(Boolean)
      .join(" · ");
    group.appendChild(summary);
    const actions = createHistoryActions(attempt, history.datasetName);
    if (actions) group.appendChild(actions);
    section.appendChild(group);
  }
  return section;
}
