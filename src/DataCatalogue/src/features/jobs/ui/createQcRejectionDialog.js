import { isQcReason, MAX_QC_REASON_LENGTH } from "../../../shared/api/jobStatusEvidence.js";
import { getJobStatusLabel } from "../domain/jobStatus.js";
import { getLiveJobPresentation } from "./liveJobPresentation.js";

export function createQcRejectionDialog({
  host,
  getPendingJob,
  isBlocked,
  reject,
  restoreFocus,
  onRetired,
}) {
  const dialog = document.createElement("dialog");
  dialog.className = "dc-qc-rejection";
  dialog.setAttribute("aria-labelledby", "dc-qc-reject-title");
  dialog.setAttribute("aria-describedby", "dc-qc-reject-context dc-qc-reject-impact");
  const title = document.createElement("h2");
  title.id = "dc-qc-reject-title";
  title.textContent = "Reject QC";
  const context = document.createElement("p");
  context.id = "dc-qc-reject-context";
  const impact = document.createElement("p");
  impact.id = "dc-qc-reject-impact";
  impact.textContent = "This Package returns to Open in this Workspace only.";
  const label = document.createElement("label");
  label.textContent = "Rejection reason";
  const reason = document.createElement("textarea");
  reason.rows = 4;
  reason.required = true;
  reason.maxLength = MAX_QC_REASON_LENGTH;
  reason.autofocus = true;
  reason.setAttribute("aria-describedby", "dc-qc-reject-feedback");
  label.append(reason);
  const feedback = document.createElement("p");
  feedback.id = "dc-qc-reject-feedback";
  feedback.setAttribute("role", "status");
  const actions = document.createElement("div");
  actions.className = "dc-qc-rejection__actions";
  const cancel = button("Cancel");
  const confirm = document.createElement("calcite-button");
  confirm.type = "button";
  confirm.scale = "s";
  confirm.textContent = "Reject";
  actions.append(cancel, confirm);
  dialog.append(title, context, impact, label, feedback, actions);

  let draft = null;
  let alive = true;

  function close({ focus = true } = {}) {
    if (!draft) return;
    const { id } = draft;
    draft = null;
    dialog.close();
    dialog.remove();
    reason.value = "";
    if (focus) restoreFocus(id);
  }

  function sync() {
    if (!draft) return;
    const job = getPendingJob(draft.id);
    // A reconciled or rejected row may disappear before the write promise settles.
    if (!job && !draft.writing) {
      close();
      onRetired();
      return;
    }
    const blocked = !job || draft.writing || isBlocked(job);
    const changed = job && job.jobStatus.revision !== draft.revision;
    confirm.disabled = blocked;
    confirm.kind = changed && !draft.writing ? "neutral" : "danger";
    confirm.appearance = changed && !draft.writing ? "outline" : "solid";
    confirm.textContent = draft.writing
      ? "Rejecting…"
      : changed
        ? "Review latest status"
        : "Reject";
    if (job) {
      const { shortId, packageTitle, context: scope } = getLiveJobPresentation(job);
      context.textContent = [shortId, packageTitle, scope, getJobStatusLabel(job.status)]
        .filter(Boolean)
        .join(" · ");
    }
    if (changed && !draft.writing) {
      feedback.textContent =
        "The work status changed. Review the current outcome before confirming again.";
    }
  }

  cancel.addEventListener("click", () => close());
  dialog.addEventListener("cancel", (event) => {
    event.preventDefault();
    event.stopPropagation();
    close();
  });
  dialog.addEventListener("keydown", (event) => {
    if (event.key === "Escape") event.stopPropagation();
  });
  confirm.addEventListener("click", async () => {
    const current = draft;
    if (!current || confirm.disabled) return;
    const job = getPendingJob(current.id);
    if (!job || isBlocked(job)) return;
    if (job.jobStatus.revision !== current.revision) {
      current.revision = job.jobStatus.revision;
      feedback.textContent = "Latest status reviewed. Confirm Reject to save this reason.";
      sync();
      return;
    }
    if (!isQcReason(reason.value)) {
      reason.setAttribute("aria-invalid", "true");
      feedback.textContent = "Enter a nonblank reason of at most 4000 characters.";
      reason.focus();
      return;
    }
    reason.removeAttribute("aria-invalid");
    current.writing = true;
    feedback.textContent = "Saving QC rejection…";
    sync();
    const result = await reject(current.id, current.revision, reason.value);
    if (draft !== current) return;
    current.writing = false;
    if (result.ok || !getPendingJob(current.id)) {
      close();
      if (!result.ok && result.stale) onRetired();
      return;
    }
    feedback.textContent =
      result.error?.message ?? "The work status changed. Review the current outcome.";
    sync();
  });

  return {
    open(job) {
      if (
        !alive ||
        draft ||
        isBlocked(job) ||
        getPendingJob(job.id)?.jobStatus.revision !== job.jobStatus.revision
      ) {
        return;
      }
      draft = { id: job.id, revision: job.jobStatus.revision, writing: false };
      reason.removeAttribute("aria-invalid");
      feedback.textContent = "";
      host.append(dialog);
      sync();
      dialog.showModal();
      reason.focus();
    },
    sync,
    close,
    destroy() {
      alive = false;
      close({ focus: false });
    },
  };
}

function button(label) {
  const control = document.createElement("button");
  control.type = "button";
  control.textContent = label;
  return control;
}
