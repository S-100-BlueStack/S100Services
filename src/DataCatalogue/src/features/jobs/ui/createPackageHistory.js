import {
  GEOMETRY_FIELDS,
  GEOMETRY_LABELS,
  geometrySummaryLabel,
} from "../../../shared/api/packageGeometryEvidence.js";
import { createDescriptionEvidence } from "../../../shared/ui/createDescriptionEvidence.js";
import { PACKAGE_FIELD_LABELS, packageValueLabel } from "../../../shared/domain/packageMetadata.js";

export function createPackageHistory({
  snapshot,
  onRefresh,
  onLoadOlder,
  onRetry,
  showTitle = true,
  readingPosition,
}) {
  const element = document.createElement("section");
  element.className = "job-details__section package-history";
  element.setAttribute("aria-label", "Package history");

  const header = document.createElement("div");
  header.className = "package-history__header";
  const refresh = document.createElement("button");
  refresh.type = "button";
  refresh.className = "package-history__refresh";
  refresh.dataset.jobFocus = "history-refresh";
  refresh.title = "Refresh history";
  refresh.setAttribute("aria-label", "Refresh history");
  const icon = document.createElement("calcite-icon");
  icon.icon = "refresh";
  icon.scale = "s";
  icon.setAttribute("aria-hidden", "true");
  refresh.append(icon);
  refresh.addEventListener("click", () => {
    if (!current.isLoading) onRefresh();
  });
  if (showTitle) header.append(createTextElement("h4", "job-details__section-title", "History"));
  header.append(refresh);

  const status = createTextElement("p", "package-history__notice", "");
  status.setAttribute("role", "status");
  const scrollElement = createPackageHistoryList([], { label: "Package history, newest first" });
  scrollElement.dataset.jobFocus = "history";
  const action = document.createElement("calcite-button");
  action.scale = "s";
  action.kind = "neutral";
  action.appearance = "outline";
  action.className = "package-history__more";
  action.dataset.jobFocus = "history-more";
  let current = snapshot;
  let renderedEntries = null;
  let disclosures = new Map();
  action.addEventListener("click", () => {
    if (current.isLoading) return;
    if (current.error) onRetry();
    else if (current.nextBefore) onLoadOlder();
  });
  element.append(header, status, scrollElement, action);

  function captureReadingPosition() {
    const evidence = new Map();
    for (const [key, { disclosure, contents }] of disclosures) {
      if (disclosure.open) {
        evidence.set(key, {
          top: contents?.scrollTop ?? 0,
          left: contents?.scrollLeft ?? 0,
        });
      }
    }
    return {
      evidence,
      top: scrollElement.scrollTop ?? 0,
      left: scrollElement.scrollLeft ?? 0,
    };
  }

  function restoreScroll(position) {
    if (!position) return;
    for (const [key, offset] of position.evidence) {
      const contents = disclosures.get(key)?.contents;
      if (contents) {
        contents.scrollTop = offset.top;
        contents.scrollLeft = offset.left;
      }
    }
    scrollElement.scrollTop = position.top;
    scrollElement.scrollLeft = position.left;
  }

  function update(next, position = captureReadingPosition()) {
    current = next;
    const hasEntries = next.entries.length > 0;
    let focused;
    let focusContents = false;
    const renderEntries = renderedEntries !== next.entries;
    if (renderEntries) {
      const active = document.activeElement;
      focused = [...disclosures].find(([, { disclosure }]) => disclosure.contains(active));
      focusContents = Boolean(focused && active === focused[1].contents);
      disclosures = new Map();
      scrollElement.replaceChildren(
        createHistoryEntries(next.entries, {
          disclosures,
          openEvidence: position.evidence,
          packageId: next.packageId,
        })
      );
      renderedEntries = next.entries;
    }
    const message = next.isLoading
      ? "Loading Package history..."
      : next.error
        ? `Could not load Package history. ${next.error}${hasEntries ? " Showing previously loaded events." : ""}`
        : next.hasLoaded && !hasEntries
          ? "No history recorded for this Package."
          : "";
    status.textContent = message;
    status.hidden = !message;
    scrollElement.hidden = !hasEntries;
    scrollElement.setAttribute("aria-busy", String(next.isLoading));
    // Keep focused controls mounted while a request runs; do not move focus
    // to the map when the final page removes the continuation control.
    const showAction = next.available && Boolean(next.error || next.nextBefore);
    refresh.hidden = !next.available;
    if (hasEntries) scrollElement.dataset.jobFocus = "history";
    else delete scrollElement.dataset.jobFocus;
    if (showAction) action.dataset.jobFocus = "history-more";
    else delete action.dataset.jobFocus;
    if (!showAction && document.activeElement === action) {
      (hasEntries ? scrollElement : refresh).focus({ preventScroll: true });
    }
    action.hidden = !showAction;
    action.setAttribute("aria-disabled", String(next.isLoading));
    action.textContent = next.error ? "Retry" : "Load older events";
    refresh.setAttribute("aria-disabled", String(next.isLoading));
    if (renderEntries) {
      restoreScroll(position);
      if (focused) {
        const match = disclosures.get(focused[0]);
        const target = (focusContents && match?.contents) || match?.summary;
        (target ?? (hasEntries ? scrollElement : refresh)).focus({ preventScroll: true });
      }
    }
  }
  update(snapshot, readingPosition);
  return {
    element,
    scrollElement,
    update,
    captureReadingPosition,
    restoreScroll,
    packageId: snapshot.packageId,
  };
}

// Display-ready entries are provided by the owning service, never raw event payloads.
export function createPackageHistoryList(entries, { label }) {
  const scrollElement = document.createElement("div");
  scrollElement.className = "package-history__scroll";
  scrollElement.tabIndex = 0;
  scrollElement.setAttribute("role", "region");
  scrollElement.setAttribute("aria-label", label);

  scrollElement.append(createHistoryEntries(entries));
  return scrollElement;
}

function createHistoryEntries(entries, { disclosures, openEvidence, packageId } = {}) {
  const list = document.createElement("ol");
  list.className = "package-history__list";
  for (const entry of entries) {
    const item = document.createElement("li");
    item.className = "package-history__entry";

    const time = createTextElement("time", "package-history__time", entry.timeLabel);
    time.dateTime = entry.dateTime;
    const actorRow = document.createElement("div");
    actorRow.className = "package-history__actor-row";
    const actor = createTextElement(
      "p",
      "package-history__actor",
      entry.profile?.displayName ? `${entry.profile.displayName} (${entry.actor})` : entry.actor
    );
    if (entry.actorIdentity && entry.actorIdentity !== entry.actor) {
      actor.title = entry.actorIdentity;
    }
    if (entry.actorIdentity && entry.actorIdentity !== "System") {
      const avatar = document.createElement("span");
      avatar.className = "package-history__avatar";
      avatar.setAttribute("aria-hidden", "true");
      const fallback = document.createElement("calcite-icon");
      fallback.icon = "user";
      fallback.scale = "s";
      avatar.append(fallback);
      if (entry.profile?.photoSrc) {
        const image = document.createElement("img");
        image.alt = "";
        image.hidden = true;
        image.addEventListener("load", () => {
          image.hidden = false;
        });
        image.addEventListener("error", () => {
          image.hidden = true;
        });
        image.src = entry.profile.photoSrc;
        avatar.append(image);
      }
      actorRow.append(avatar);
    }
    actorRow.append(actor);
    item.append(time, createTextElement("p", "package-history__event", entry.title), actorRow);
    if (entry.context) {
      item.append(createTextElement("p", "package-history__context", entry.context));
    }
    if (entry.related) {
      item.append(
        createTextElement("p", "package-history__context", "Part of the same edit operation")
      );
    }
    if (entry.changes?.length) {
      const changes = document.createElement("dl");
      changes.className = "package-history__changes";
      for (const { field, before, after, previousValueAvailable } of entry.changes) {
        const previous = previousValueAvailable ? packageValueLabel(field, before) : "Unavailable";
        const current = after === null ? "Cleared" : packageValueLabel(field, after);
        changes.append(
          createTextElement("dt", "", PACKAGE_FIELD_LABELS[field]),
          createTextElement("dd", "", `Before: ${previous}`),
          createTextElement("dd", "", `After: ${current}`)
        );
      }
      item.append(changes);
    }
    if (entry.geometryChange) {
      const groups = document.createElement("dl");
      groups.className = "package-history__changes";
      const names = {
        replace: "Replace",
        clear: "Clear",
        calculate: "Calculate AOI",
        restoreOriginal: "Restore original",
      };
      for (const { field, mode, before, after } of entry.geometryChange.groups) {
        const label = GEOMETRY_LABELS[GEOMETRY_FIELDS.indexOf(field)];
        groups.append(
          createTextElement("dt", "", `${label} · ${names[mode]}`),
          createTextElement("dd", "", `Before: ${geometrySummaryLabel(before)}`),
          createTextElement("dd", "", `After: ${geometrySummaryLabel(after)}`)
        );
      }
      item.append(groups);
    }
    if (entry.descriptionChange) {
      const { before, after, previousValueAvailable } = entry.descriptionChange;
      for (const [label, snapshot] of [
        ["Before", previousValueAvailable ? before : undefined],
        ["After", after],
      ]) {
        if (!disclosures || !snapshot?.length) {
          item.append(createDescriptionEvidence(label, snapshot));
          continue;
        }
        const key = JSON.stringify([packageId, entry.id.toLowerCase(), label]);
        const controls = {};
        const evidence = createDescriptionEvidence(label, snapshot, {
          open: openEvidence.has(key),
          onListCreated(contents) {
            controls.contents = contents;
            contents.dataset.jobFocus = `history-evidence:${key}:contents`;
          },
        });
        controls.disclosure = evidence.firstElementChild;
        controls.summary = controls.disclosure.firstElementChild;
        controls.summary.dataset.jobFocus = `history-evidence:${key}:summary`;
        disclosures.set(key, controls);
        item.append(evidence);
      }
    }
    if (entry.qcOutcome) {
      item.append(createTextElement("p", "package-history__context", entry.qcOutcome));
    }
    if (entry.qcReason) {
      item.append(createTextElement("p", "package-history__qc-reason", entry.qcReason));
    }
    if (entry.commentText) {
      item.append(createTextElement("p", "package-history__comment", entry.commentText));
    }
    list.append(item);
  }

  return list;
}

function createTextElement(tagName, className, text) {
  const element = document.createElement(tagName);
  element.className = className;
  element.textContent = text;
  return element;
}
