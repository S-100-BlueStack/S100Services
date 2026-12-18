import { createValidationViewerAction } from "./validationViewerAction.js";

export function appendCandidateArtifactActions(cell, artifacts, datasetName) {
  const menu = document.createElement("div");
  menu.className = "popup-artifact-download";
  const trigger = document.createElement("button");
  trigger.type = "button";
  trigger.textContent = "Download";
  trigger.setAttribute("aria-label", `Download artifacts for ${datasetName}`);
  const panel = document.createElement("div");
  panel.className = "popup-artifact-list";
  panel.popover = "auto";
  trigger.popoverTargetElement = panel;
  menu.append(trigger, panel);
  panel.addEventListener("beforetoggle", (event) => {
    const opening = event.newState === "open";
    trigger.setAttribute("aria-expanded", String(opening));
    if (!opening) return;
    // The top layer escapes the ArcGIS scroll container without resizing the table.
    let previousBounds;
    const place = () => {
      const { left, top, bottom } = trigger.getBoundingClientRect();
      const bounds = [left, top, bottom, window.innerWidth, window.innerHeight];
      if (previousBounds?.every((value, i) => value === bounds[i])) return;
      previousBounds = bounds;
      const width = Math.min(352, window.innerWidth - 24);
      const below = window.innerHeight - bottom - 16;
      const above = top - 16;
      const up = below < 220 && above > below;
      panel.style.width = `${width}px`;
      panel.style.left = `${Math.max(12, Math.min(left, window.innerWidth - width - 12))}px`;
      panel.style.top = up ? "auto" : `${bottom + 4}px`;
      panel.style.bottom = up ? `${window.innerHeight - top + 4}px` : "auto";
      panel.style.maxHeight = `${Math.max(0, Math.min(320, up ? above : below))}px`;
    };
    place();
    const follow = () => {
      if (!panel.isConnected || !panel.matches(":popover-open")) return;
      place();
      window.requestAnimationFrame(follow);
    };
    window.requestAnimationFrame?.(follow);
  });
  menu.addEventListener("keydown", (event) => {
    if (event.key !== "Escape" || !panel.matches(":popover-open")) return;
    event.stopPropagation();
    event.preventDefault();
    panel.hidePopover();
    trigger.focus();
  });
  for (const artifact of artifacts) {
    const view = createValidationViewerAction(artifact, datasetName);
    if (view) {
      view.title = artifact.fileName;
      cell.appendChild(view);
      continue;
    }
    const link = document.createElement("a");
    link.className = "popup-validation-file__download";
    link.href = artifact.url;
    link.download = artifact.fileName;
    link.textContent = artifact.fileName;
    link.addEventListener("click", () => {
      panel.hidePopover();
      trigger.focus();
    });
    panel.appendChild(link);
  }
  if (panel.childElementCount) cell.appendChild(menu);
}
