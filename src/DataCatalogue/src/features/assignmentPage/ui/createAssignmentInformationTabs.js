import {
  hasPackageModifications,
  renderOriginalPackage,
} from "../../packageEditor/packageEditorPresentation.js";
import { createPackageHistoryLoader } from "../../jobs/services/createPackageHistoryLoader.js";
import { createPackageHistory } from "../../jobs/ui/createPackageHistory.js";

export function createAssignmentInformationTabs({
  tablist,
  details,
  originalPanel,
  historyPanel,
  fallback,
  read,
  readProfile,
}) {
  const events = new AbortController();
  const tabs = [
    { id: "details", label: "Details", panel: details },
    ...(originalPanel
      ? [
          {
            id: "original",
            label: "Original",
            panel: originalPanel,
            visible: hasPackageModifications,
          },
        ]
      : []),
    { id: "history", label: "History", panel: historyPanel },
  ];
  let feature = null;
  let active = true;
  let selected = tabs[0];
  let view = null;
  let saving = false;
  let stale = false;
  let refreshing = false;
  let comparison = null;
  const notice = document.createElement("p");
  notice.setAttribute("role", "status");

  const history = createPackageHistoryLoader({
    read,
    readProfile,
    onChange(snapshot) {
      if (!active || selected.id !== "history" || snapshot.packageId !== feature?.id) return;
      if (refreshing && snapshot.hasLoaded && !snapshot.isLoading && !snapshot.error) {
        refreshing = false;
        stale = false;
      }
      showNotice();
      if (view) view.update(snapshot);
      else {
        const current = () => active && view === rendered && feature?.id === snapshot.packageId;
        const rendered = createPackageHistory({
          snapshot,
          showTitle: false,
          onRefresh() {
            if (!current()) return;
            refreshing = !saving;
            void history.refresh();
          },
          onLoadOlder() {
            if (current()) void history.loadOlder();
          },
          onRetry() {
            if (current()) void history.retry();
          },
        });
        view = rendered;
        historyPanel.append(notice, view.element);
      }
    },
  });

  function showNotice() {
    const message = stale ? "History may have changed. Refresh when changes settle." : "";
    if (notice.textContent !== message) notice.textContent = message;
  }

  // Future category-specific descriptors can supply a predicate over the committed Package.
  function visibleTabs() {
    return active && feature?.id ? tabs.filter((tab) => !tab.visible || tab.visible(feature)) : [];
  }

  function reflectTabs(visible, focused = selected) {
    tablist.hidden = !visible.length;
    for (const tab of tabs) {
      const shown = visible.includes(tab);
      tab.button.hidden = !shown;
      tab.button.tabIndex = shown && tab === focused ? 0 : -1;
      tab.button.setAttribute("aria-selected", String(shown && tab === selected));
      tab.panel.hidden = !shown || tab !== selected;
      tab.panel.tabIndex = shown && tab === selected ? 0 : -1;
    }
  }

  function updateVisibleTabs() {
    const visible = visibleTabs();
    if (!visible.length) return;
    const focused = document.activeElement;
    const focusedTab = tabs.find((tab) => tab.button === focused);
    const hideSelected = !visible.includes(selected);
    const moveFocus =
      (hideSelected && selected.panel.contains(focused)) ||
      (focusedTab && !visible.includes(focusedTab));
    if (hideSelected) selected = tabs[0];
    const tabStop = visible.includes(focusedTab) ? focusedTab : selected;
    reflectTabs(visible, tabStop);
    if (moveFocus) tabStop.button.focus({ preventScroll: true });
  }

  function choose(tab) {
    const visible = visibleTabs();
    if (!visible.includes(tab)) return;
    if (selected !== tab) {
      retireHistory();
      selected = tab;
      reflectTabs(visible);
      if (selected.id === "history") {
        stale = saving;
        history.select(feature.id);
      }
    } else reflectTabs(visible);
    tab.button.focus({ preventScroll: true });
  }

  function retireHistory() {
    history.select(null);
    historyPanel.replaceChildren();
    view = null;
    refreshing = false;
    stale = false;
  }

  function reset() {
    if (
      tablist.contains(document.activeElement) ||
      historyPanel.contains(document.activeElement) ||
      originalPanel?.contains(document.activeElement)
    ) {
      fallback.focus({ preventScroll: true });
    }
    retireHistory();
    selected = tabs[0];
    reflectTabs(visibleTabs());
  }

  tablist.setAttribute("role", "tablist");
  tablist.setAttribute("aria-label", "Package information");
  for (const tab of tabs) {
    const panelId = `assignment-information-${tab.id}`;
    const button = document.createElement("button");
    button.id = `${panelId}-tab`;
    button.textContent = tab.label;
    button.type = "button";
    button.setAttribute("role", "tab");
    button.setAttribute("aria-controls", panelId);
    tab.panel.id = panelId;
    tab.panel.setAttribute("role", "tabpanel");
    tab.panel.setAttribute("aria-labelledby", button.id);
    tab.button = button;
    tablist.append(button);
    button.addEventListener("click", () => choose(tab), { signal: events.signal });
    button.addEventListener(
      "keydown",
      (event) => {
        const visible = visibleTabs();
        const index = visible.indexOf(tab);
        if (index < 0) return;
        let next;
        switch (event.key) {
          case "ArrowLeft":
            next = visible[(index + visible.length - 1) % visible.length];
            break;
          case "ArrowRight":
            next = visible[(index + 1) % visible.length];
            break;
          case "Home":
            next = visible[0];
            break;
          case "End":
            next = visible.at(-1);
            break;
          default:
            return;
        }
        event.preventDefault();
        reflectTabs(visible, next);
        next.button.focus({ preventScroll: true });
      },
      { signal: events.signal }
    );
  }
  tablist.addEventListener(
    "focusout",
    (event) => {
      if (!tablist.contains(event.relatedTarget)) reflectTabs(visibleTabs());
    },
    { signal: events.signal }
  );
  reflectTabs([]);

  return {
    update(state) {
      const committed = state.loading ? null : state.feature;
      const changed = feature?.id !== committed?.id || feature?.category !== committed?.category;
      feature = committed;
      saving = state.saving;
      if (changed) reset();
      else updateVisibleTabs();
      if (originalPanel && (changed || comparison !== (committed?.editContext ?? null))) {
        comparison = committed?.editContext ?? null;
        if (hasPackageModifications(committed)) renderOriginalPackage(originalPanel, committed);
        else originalPanel.replaceChildren();
      }
      // A settled readback, partial success or uncertain write can affect saved History.
      if (active && selected.id === "history" && saving) {
        stale = true;
        refreshing = false;
        showNotice();
      }
    },
    invalidateHistory() {
      if (!active || selected.id !== "history" || !feature) return;
      stale = true;
      refreshing = true;
      showNotice();
      void history.invalidate();
    },
    setActive(value) {
      if (active === value) return;
      active = value;
      reset();
    },
    destroy() {
      active = false;
      events.abort();
      history.destroy();
      historyPanel.replaceChildren();
    },
  };
}
