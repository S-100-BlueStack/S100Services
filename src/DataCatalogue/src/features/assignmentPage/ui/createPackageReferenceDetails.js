import {
  assignmentPath,
  getApplicationBasePath,
} from "../../../shared/navigation/workflowRoutes.js";
import { validPackageReferences } from "../../../shared/api/packageReferences.js";

export function createPackageReferenceDetails({ read, navigate }) {
  const element = document.createElement("div");
  element.className = "dc-package-reference-details";
  element.setAttribute("aria-label", "Package references");
  let owner = null;
  let key = null;

  function clear() {
    owner?.abort();
    owner = null;
    key = null;
    element.replaceChildren();
    element.hidden = true;
  }

  function show(message) {
    element.replaceChildren();
    const status = document.createElement("p");
    status.setAttribute("role", "status");
    status.textContent = message;
    element.append(status);
    element.hidden = false;
  }

  async function load(feature) {
    const ids = feature.referencedPackageIds;
    show("Loading Package references…");
    const controller = new AbortController();
    owner = controller;
    try {
      const result = await read(ids, { signal: controller.signal });
      if (owner !== controller || controller.signal.aborted) return;
      const byId = new Map(result.items.map((item) => [item.id, item]));
      element.replaceChildren();
      for (const id of ids) {
        const item = byId.get(id);
        const row = document.createElement("div");
        row.className = "dc-package-reference-row";
        if (!item || typeof item.shortId !== "string" || !item.shortId.trim()) {
          row.textContent = "Referenced Package unavailable";
        } else {
          const link = document.createElement("a");
          link.href = assignmentPath(id, getApplicationBasePath(globalThis.location?.pathname));
          link.textContent = item.shortId;
          link.setAttribute("aria-label", `Open Package ${item.shortId}`);
          link.addEventListener("click", (event) => {
            if (
              event.defaultPrevented ||
              event.button !== 0 ||
              event.ctrlKey ||
              event.metaKey ||
              event.shiftKey ||
              event.altKey
            )
              return;
            event.preventDefault();
            if (owner === controller && !controller.signal.aborted) void navigate(id, feature.id);
          });
          row.append(link);
          if (item.title && item.title !== id) {
            const title = document.createElement("span");
            title.textContent = item.title;
            row.append(title);
          }
        }
        element.append(row);
      }
    } catch (error) {
      if (owner !== controller || controller.signal.aborted) return;
      show(`Package references could not be loaded: ${error.message}`);
      const retry = document.createElement("button");
      retry.type = "button";
      retry.textContent = "Retry references";
      retry.addEventListener("click", () => {
        if (owner !== controller || controller.signal.aborted) return;
        controller.abort();
        void load(feature);
      });
      element.append(retry);
    }
  }

  return {
    element,
    update(feature) {
      const ids = feature?.referencedPackageIds;
      const next = feature ? JSON.stringify([feature.id, ids === undefined, ids]) : null;
      if (next === key) return;
      clear();
      key = next;
      if (ids === undefined || !feature) return;
      if (!validPackageReferences(ids)) {
        show("Package references are unavailable.");
      } else if (ids.length) {
        void load(feature);
      }
    },
    clear,
    destroy() {
      clear();
      element.remove();
    },
  };
}
