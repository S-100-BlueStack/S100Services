import { createPackageReferenceDetails } from "./createPackageReferenceDetails.js";
import { createBindingPreviewOwner } from "../../assignments/state/createBindingPreviewOwner.js";
import { createPackageGeometryReceipts } from "../../map/packages/createPackageGeometryReceipts.js";
import {
  geometryFromGroups,
  sameGeometryValue,
} from "../../../shared/api/packageGeometryEditor.js";
import { createPackageEditorDialog } from "../../packageEditor/createPackageEditorDialog.js";
import {
  hasPackageModifications,
  packageComparisonHint,
  packageEditDisabledReason,
  textElement,
} from "../../packageEditor/packageEditorPresentation.js";
import { mountPackageCommentControls } from "./createPackageCommentControls.js";
import { assignmentMapLegendMarkup } from "./assignmentMapLegend.js";
import { formatLastRefreshedTime } from "./formatLastRefreshedTime.js";
import { createBasemapSelector } from "../../map/basemaps/createBasemapSelector.js";
import {
  getLivePackageInformation,
  renderInformationFields,
  renderLivePackageInformation,
} from "./renderInformationFields.js";
import { createPipelineRow } from "./createPipelineRow.js";
import { createAssignmentInformationTabs } from "./createAssignmentInformationTabs.js";
import { createQueryLifecycle } from "../state/createQueryLifecycle.js";
import {
  WORK_STREAM_LIST_MODE,
  normalizeWorkStreamListMode,
  toggleWorkStreamListMode,
  workStreamIdsForMode,
  workStreamModeButtonLabel,
} from "../state/workStreamListMode.js";
import { createAssignmentSession } from "../../assignments/state/createAssignmentSession.js";
import { assignmentStatus } from "../../assignments/domain/assignmentDraft.js";
import { matchesFeature } from "../../features/domain/featureQuery.js";
import { createDraftNavigation } from "./confirmDraftNavigation.js";
import { createRequiredTargetGetter } from "./assignmentPageContract.js";
import { createWorkStreamRow } from "./createWorkStreamRow.js";

export function createAssignmentPage({
  services,
  createMap,
  runtimeConfig,
  onPackageSelected,
  onPackageMetadataInvalidated,
  onPackageGeometryInvalidated,
  onPackageGeometryReadback,
  packageGeometryReceipts = createPackageGeometryReceipts(),
  createGeometryMap,
  getPackageListRevision = () => 0,
  basemapSettings,
}) {
  const live = services.source === "live";
  const readPreview = live ? services.assignments?.readPreview : null;
  const editService = live ? services.editor : null;
  const entityName = live ? "Package" : "Feature";
  // Live workStreams lists backend Pipelines, not the historical mock Workspace concept.
  const assignmentName = live ? "Process" : "Work stream";
  const assignmentPlural = live ? "Processes" : "Work streams";
  const element = document.createElement("main");
  element.className = "dc-assignment-page";
  element.id = "data-catalogue-feature-assignment";
  element.setAttribute(
    "aria-label",
    live ? "Package Process assignment" : "Feature assignment prototype"
  );
  const packageNameHeading = '<h2 class="dc-information-panel__name" data-package-name></h2>';
  const showReferenceNavigation = live && Boolean(services.readPackageReferences);
  const packageHeader =
    editService || showReferenceNavigation
      ? `<div class="dc-information-panel__header" data-package-header hidden>
        ${packageNameHeading}
        <div class="dc-information-panel__actions" data-package-editor-actions></div>
      </div>
      ${editService ? '<p class="dc-assignment-muted" data-package-edit-status role="status"></p>' : ""}`
      : packageNameHeading;
  const markup = `
    <div class="dc-assignment-column dc-assignment-column--left">
      <section class="dc-assignment-panel dc-feature-panel" aria-label="Feature assignment">
        <form class="dc-assignment-toolbar" data-filter-form>
          <label>Type<select data-type><option value="">All types</option><option>NM</option><option>KP</option></select></label>
          <label>Status<select data-status><option value="">All statuses</option><option>Assigned</option><option>Not assigned</option></select></label>
          <label class="dc-assignment-grow">Feature name<input type="search" data-search placeholder="Search NM / KP" autocomplete="off"></label>
        </form>
        <p data-category-status role="status"></p>
        <p data-list-status role="status"></p>
        <div class="dc-assignment-scroll" data-features></div>
        <footer class="dc-assignment-toolbar"><button type="button" data-feature-prev>Previous</button><span data-feature-page></span><button type="button" data-feature-next>Next</button><span class="dc-feature-list-refresh-group"><button class="dc-assignment-icon-action dc-feature-list-refresh" type="button" data-feature-retry aria-label="Refresh Packages" title="Refresh Packages"><calcite-icon icon="refresh" scale="s" aria-hidden="true"></calcite-icon></button><time class="dc-feature-list-last-refreshed" data-feature-last-refreshed></time></span></footer>
      </section>
      <section class="dc-assignment-panel dc-work-stream-panel" data-work-stream-panel aria-label="${assignmentName} assignments">
        <div class="dc-assignment-toolbar dc-assignment-panel-toolbar">
          <span class="dc-assignment-muted" data-active-count></span>
          <button type="button" data-work-stream-mode aria-pressed="false">Show active</button>
          <button type="button" data-reconcile hidden>Check saved bindings</button>
          <button type="button" data-abandon hidden>Discard local draft</button>
          <span class="dc-assignment-toolbar-spacer"></span>
          <span data-draft-status role="status"></span>
          <button class="dc-assignment-icon-action dc-binding-save" type="button" data-save disabled aria-label="Save bindings" title="Save bindings"><calcite-icon data-save-icon icon="save" scale="m" aria-hidden="true"></calcite-icon></button>
        </div>
        <p data-save-error role="alert"></p>
        <p data-work-stream-status role="status">Select a Feature to edit assignments.</p>
        <div class="dc-assignment-scroll" data-work-streams></div>
        <div class="dc-assignment-toolbar dc-work-stream-reload">
          <button type="button" data-work-stream-retry hidden>Retry ${live ? "processes" : "Work streams"}</button>
        </div>
      </section>
    </div>
    <div class="dc-assignment-column dc-assignment-column--right">
      <section class="dc-assignment-panel dc-information-panel" aria-label="Feature information">
        ${packageHeader}
        <div class="dc-information-panel__bindings" data-saved-bindings></div>
        <p data-selection-status role="status">Select a Feature to view its information.</p>
        <button type="button" data-selection-retry hidden>Retry Feature</button>
        ${live ? '<div class="dc-information-tabs" data-information-tabs hidden></div>' : ""}
        <div class="dc-assignment-scroll" data-information></div>
        ${editService ? '<div class="dc-assignment-scroll dc-information-original" data-package-original hidden></div>' : ""}
        ${live ? '<div class="dc-assignment-scroll dc-information-history" data-package-history hidden></div>' : ""}
      </section>
      <section class="dc-assignment-panel dc-assignment-map-panel" aria-label="Assignment map">
        <p data-map-empty>Select a Feature to focus its geometry.</p>
        <div class="dc-assignment-map-stage">
          <div class="dc-assignment-map" data-map></div>
          <div class="dc-basemap-control dc-basemap-control--assignment" data-basemap-host></div>
          <button class="dc-assignment-map-retry" type="button" data-map-retry aria-label="Retry map" title="Retry map">
            <calcite-icon icon="refresh" scale="s" aria-hidden="true"></calcite-icon>
          </button>
        </div>
        <p data-map-status role="status"></p>
        ${assignmentMapLegendMarkup(live, Boolean(readPreview))}
      </section>
    </div>
    <footer class="dc-prototype-toolbar dc-assignment-toolbar"><span>Mock data · Prototype user · Saved comments are immutable</span><button type="button" data-fail-load>Fail next load</button><button type="button" data-fail-save>Fail next save</button><button type="button" data-reset>Reset mock data</button><span data-test-status role="status"></span></footer>`;

  element.innerHTML = live ? markup.replaceAll("Feature", "Package") : markup;
  if (live) element.className += " dc-assignment-page--live";

  const get = createRequiredTargetGetter((name) => element.querySelector(`[data-${name}]`));
  get("feature-last-refreshed").textContent = "Last refreshed: —";
  get("feature-last-refreshed").hidden = !live;
  if (live) {
    get("search").placeholder = "Search packages";
    get("search").setAttribute("aria-label", "Search Packages");
    get("search").previousSibling.textContent = "";
    get("type").previousSibling.textContent = "";
    get("type").setAttribute("aria-label", "Package category");
    get("status").previousSibling.textContent = "";
    get("status").setAttribute("aria-label", "Package assignment status");
    get("status").append(new Option("Discarded", "Discarded"));
    get("type").replaceChildren(new Option("All categories", ""));
    get("map-empty").textContent = "Select a Package to view geography.";
    get("work-stream-mode").hidden = true;
    for (const name of ["fail-load", "fail-save", "reset"]) get(name).hidden = true;
  }
  const basemapSelector = basemapSettings
    ? createBasemapSelector({ container: get("basemap-host"), settings: basemapSettings })
    : null;
  const abort = new AbortController();
  const listen = (node, name, handler) =>
    node.addEventListener(name, handler, { signal: abort.signal });
  const session = createAssignmentSession({ services });
  const informationTabs = live
    ? createAssignmentInformationTabs({
        tablist: element.querySelector("[data-information-tabs]"),
        details: get("information"),
        originalPanel: editService ? element.querySelector("[data-package-original]") : null,
        historyPanel: element.querySelector("[data-package-history]"),
        fallback: get("search"),
        read: services.readPackageHistory,
        readProfile: services.readPackageHistoryProfile,
      })
    : null;
  const editorHeader =
    editService || showReferenceNavigation ? element.querySelector("[data-package-header]") : null;
  const editAction = editService ? document.createElement("button") : null;
  const comparisonStatus = editService
    ? textElement("span", "", "dc-information-panel__comparison")
    : null;
  const editStatus = editService ? element.querySelector("[data-package-edit-status]") : null;
  const editHint = editService ? textElement("span", "Edit package") : null;
  const comparisonHint = editService ? textElement("span", "") : null;

  function editorTooltip(anchor, hint) {
    const tooltip = document.createElement("calcite-tooltip");
    tooltip.referenceElement = anchor;
    tooltip.scale = "s";
    tooltip.overlayPositioning = "fixed";
    tooltip.closeOnClick = true;
    tooltip.append(hint);
    return tooltip;
  }

  let editorOpen = false;
  const editTooltip = editService ? editorTooltip(editAction, editHint) : null;
  const comparisonTooltip = editService ? editorTooltip(comparisonStatus, comparisonHint) : null;
  const metadataEditor = editService
    ? createPackageEditorDialog({
        host: element,
        service: editService,
        createGeometryMap,
        onGeometryPreviewUncertain(id, uncertain) {
          previews?.setGeometryUncertain(id, uncertain);
        },
        captureGeometryReadback(id) {
          const access = packageGeometryReceipts.capture(id);
          const generation = mapGeneration;
          const observation = mapAoiObservation;
          // A paired Editor read must not replace a later map read or access decision.
          // Completion of a map read already in flight does not supersede it.
          return () =>
            alive &&
            active &&
            displayedId === id &&
            generation === mapGeneration &&
            observation === mapAoiObservation &&
            access === packageGeometryReceipts.capture(id);
        },
        onGeometryReadback(current, evidence = {}) {
          const { id } = current;
          if (!alive || !active || displayedId !== id || evidence.canPublish?.() === false) return;
          const access = packageGeometryReceipts.capture(id);
          const previous = access?.receipt;
          const geometry = geometryFromGroups(current.groups);
          const needsPublication = previews?.stageGeometryReadback(id, geometry.aoi);
          if (!previous && !access?.denied && evidence.recoveryKind !== "geometry") {
            if (needsPublication) map?.publishPackageGeometry?.(id, geometry);
            return;
          }
          if (sameGeometryValue(previous, geometry)) {
            if (needsPublication) map?.publishPackageGeometry?.(id, geometry);
            if (evidence.recoveryKind === "geometry" && !evidence.recoveryAttempt)
              previews?.setGeometryUncertain(id, false);
            return;
          }
          packageGeometryReceipts.remember(id, geometry);
          map?.publishPackageGeometry?.(id, geometry);
          if (evidence.recoveryKind === "geometry" && !evidence.recoveryAttempt)
            previews?.setGeometryUncertain(id, false);
          const spatialReadback =
            evidence.recoveryKind === "geometry" &&
            !evidence.recoveryAttempt &&
            evidence.aoiChanged;
          if (spatialReadback) {
            pendingMatches.set(id, { uncertain: true, current });
            refreshGeometryMatches(id);
          }
          onPackageGeometryReadback?.(id, geometry, { spatialReadback });
        },
        onGeometryOutcome(outcome) {
          if (!alive) return;
          const { id, receipt, aoiChanged } = outcome;
          const geometry = receipt && geometryFromGroups(receipt.groups);
          if (geometry && aoiChanged) {
            previews?.observe(id, "unavailable");
            previews?.setGeometryUncertain(id, false);
          }
          if (geometry) {
            packageGeometryReceipts.remember(id, geometry);
            map?.publishPackageGeometry?.(id, geometry);
          }
          if (session.snapshot().feature?.id === id) informationTabs.invalidateHistory();
          if (aoiChanged) {
            pendingMatches.set(id, outcome);
            refreshGeometryMatches(id);
          }
          onPackageGeometryInvalidated?.(outcome, geometry);
        },
        onOpenChange(open) {
          editorOpen = open;
          session.setMetadataEditing(open);
          get("work-stream-panel").inert = open;
          syncPackageNavigation();
          if (!open && listNeedsRead && !featureRead) void loadFeatures();
        },
        onReview(item, reason) {
          if (!alive || !active) return;
          editStatus.textContent =
            reason === "uncertain"
              ? "A Package edit response was interrupted. Verify the saved state."
              : "Review the current Package before editing again.";
          if (reason === "uncertain") {
            // Until readback succeeds, retain the last observed values as stale.
            editService.confirm(item);
            onPackageMetadataInvalidated?.(item);
          }
        },
        onReadback(item, review, recoveryKind) {
          if (recoveryKind === "geometry") return;
          if (!alive || !active || !session.publishMetadata(item)) return;
          if (review || editService.isGuarded(item.id)) editService.confirm(item);
          if (review) {
            onPackageMetadataInvalidated?.(item);
            informationTabs.invalidateHistory();
            if (review === "uncertain") {
              editStatus.textContent =
                "A Package edit response was interrupted. Verify the saved state.";
            }
          }
        },
        onConfirmed(item) {
          if (!alive || !active) return;
          editService.confirm(item);
          onPackageMetadataInvalidated?.(item);
          if (!session.publishMetadata(item)) return;
          editStatus.textContent = "Package changes saved.";
          informationTabs.invalidateHistory();
          retireFeatureRead();
          listNeedsRead = true;
          void loadFeatures({ reuseMetadata: item.id });
        },
      })
    : null;
  if (editService) {
    const pencil = document.createElement("calcite-icon");
    pencil.setAttribute("icon", "pencil");
    pencil.setAttribute("scale", "s");
    pencil.setAttribute("aria-hidden", "true");
    editAction.type = "button";
    editAction.className = "dc-assignment-icon-action dc-information-panel__edit";
    editAction.setAttribute("aria-label", "Edit package");
    editAction.append(pencil);
    editHint.id = "assignment-package-edit-hint";
    comparisonHint.id = "assignment-package-modified-hint";
    element.querySelector("[data-package-editor-actions]").append(comparisonStatus, editAction);
    element.append(editTooltip, comparisonTooltip);
    listen(editAction, "click", () => {
      if (!active || editAction.getAttribute("aria-disabled") === "true") return;
      const { feature } = session.snapshot();
      editStatus.textContent = "";
      if (featureRead) retireFeatureRead();
      metadataEditor.open(feature, editAction);
    });
  }
  const packageControls = mountPackageCommentControls({
    live,
    firstExistingControl: get("active-count"),
    session,
    read: services.assignments?.packageComments,
    readProfile: services.assignments?.packageProfile,
    onDecisionSettled: () => {
      refreshAfterMutation();
    },
  });
  const mapRetryControl = get("map-retry");
  let alive = true;
  let active = true;
  const referenceDetails = showReferenceNavigation
    ? createPackageReferenceDetails({
        read: services.readPackageReferences,
        navigate: (id, fromId) => navigateFromDetails(id, { fromId }),
      })
    : null;
  let trail = [];
  let trailIndex = -1;
  let detailsIntent = null;
  let selectionGeneration = 0;
  let selectionLifecycle = 0;
  let requestedNavigation = {};
  const historyControls = [];
  if (referenceDetails) {
    const actions = element.querySelector("[data-package-editor-actions]");
    for (const [direction, label, icon] of [
      [-1, "Back to previous Package", "chevron-left"],
      [1, "Forward to next Package", "chevron-right"],
    ]) {
      const button = document.createElement("button");
      button.type = "button";
      button.className = "dc-assignment-icon-action dc-package-navigation";
      button.setAttribute("aria-label", label);
      button.title = label;
      button.disabled = true;
      const symbol = document.createElement("calcite-icon");
      symbol.setAttribute("icon", icon);
      symbol.setAttribute("scale", "s");
      symbol.setAttribute("aria-hidden", "true");
      button.append(symbol);
      actions.insertBefore(button, editAction ?? null);
      historyControls.push({ direction, button });
      listen(button, "click", () => {
        if (button.disabled) return;
        const index = trailIndex + direction;
        void navigateFromDetails(trail[index], {
          fromId: trail[trailIndex],
          historyIndex: index,
        });
      });
    }
  }

  function syncPackageNavigation(state = session.snapshot()) {
    if (!referenceDetails) return;
    if (!state.feature && !state.loading) {
      trail = [];
      trailIndex = -1;
    }
    const blocked =
      !active ||
      !alive ||
      Boolean(detailsIntent) ||
      state.loading ||
      state.saving ||
      state.reconciliationRequired ||
      state.pendingDecision ||
      editorOpen;
    for (const { direction, button } of historyControls) {
      const index = trailIndex + direction;
      button.disabled = Boolean(
        blocked || state.feature?.id !== trail[trailIndex] || index < 0 || index >= trail.length
      );
    }
    const hidden = state.loading || !state.feature;
    if (hidden && editorHeader.contains(document.activeElement)) {
      get("search").focus({ preventScroll: true });
    }
    editorHeader.hidden = hidden;
  }

  function recordPackageNavigation(id, { notify, historyIndex }) {
    if (!referenceDetails || trail[trailIndex] === id) return;
    if (Number.isInteger(historyIndex) && trail[historyIndex] === id) {
      trailIndex = historyIndex;
      return;
    }
    // Browser popstate continues to be owned by workflow navigation; synchronize the
    // Package-only trail to an already visited selection without writing history here.
    if (!notify) {
      const matching = trail
        .map((value, index) => ({ value, index }))
        .filter(({ value }) => value === id)
        .sort((a, b) => Math.abs(a.index - trailIndex) - Math.abs(b.index - trailIndex))[0];
      if (matching) {
        trailIndex = matching.index;
        return;
      }
    }
    trail = [...trail.slice(0, trailIndex + 1), id];
    trailIndex = trail.length - 1;
  }

  async function navigateFromDetails(id, options) {
    const state = session.snapshot();
    if (detailsIntent || !active || !alive || state.loading || state.feature?.id !== options.fromId)
      return false;
    const intent = {};
    detailsIntent = intent;
    syncPackageNavigation();
    try {
      return await selectFeature(id, options);
    } finally {
      if (detailsIntent === intent) {
        detailsIntent = null;
        if (alive) syncPackageNavigation();
      }
    }
  }
  const categoryRequests = createQueryLifecycle();
  const featureRequests = createQueryLifecycle();
  let featureRead = null;
  let listNeedsRead = true;
  let acceptedPackageListRevision = live ? null : 0;
  const packageSummaries = new Map();
  const workStreamRequests = createQueryLifecycle();
  let featurePage = 0;
  let workStreamMode = WORK_STREAM_LIST_MODE.ALL;
  let currentQuery = {};
  let acceptedListKey = null;
  let displayedId = null;
  let requestedId = null;
  let rows = [];
  let loadedPage = null;
  const pipelineNames = new Map();
  let pipelineNamesRequest = null;
  let rowsFeatureId = null;
  let workStreamsRequestPending = false;
  const featureRows = new Map();
  const workStreamRows = new Map();
  let map = null;
  const previews = readPreview
    ? createBindingPreviewOwner({
        read: readPreview,
        onStatus(pipelineId, status) {
          workStreamRows.get(pipelineId)?.updatePreview(status);
        },
      })
    : null;
  const pendingMatches = new Map();
  let membershipRead;
  let membershipMessage = "";
  let mapGeneration = 0;
  let mapAoiObservation = 0;
  let lastAssignmentKey = "";
  let lastScopeKey = "";
  let searchTimer;
  let resetting = false;
  const guard = createDraftNavigation({
    session,
    host: element,
    entityName,
    onSaved: () => {
      if (!live) void loadFeatures();
    },
    onSaveAttempt: () => {
      if (live) refreshAfterMutation();
    },
  });

  function busy() {
    return resetting || session.snapshot().saving || metadataEditor?.isOpen();
  }

  function makeMap({ retryPreviews = false } = {}) {
    const current = ++mapGeneration;
    previews?.setRenderer(null);
    map?.view?.ui?.remove?.(mapRetryControl);
    get("map").parentElement?.append(mapRetryControl);
    basemapSelector?.setView(null);
    map?.destroy();
    map = null;
    lastAssignmentKey = "";

    try {
      map = createMap({
        container: get("map"),
        runtimeConfig,
        basemapSettings,
        workStreams: services.workStreams,
        packageGeometryReceipts,
        ...(previews && {
          onAoiEvidence(id, status, aoi) {
            if (!alive || current !== mapGeneration) return;
            if (status !== "ready") mapAoiObservation++;
            previews.observe(id, status, aoi);
            if (retryPreviews && status === "ready") {
              retryPreviews = false;
              previews.setGeometryUncertain(id, false);
            }
          },
          onProspectiveLayerError() {
            if (alive && current === mapGeneration) previews.rendererFailed();
          },
        }),
        onReceiptReconciled(id, _receipt, currentGeometry) {
          if (!alive || current !== mapGeneration) return;
          onPackageGeometryReadback?.(id, currentGeometry, { reconciled: true });
        },
        onStatus(message) {
          if (alive && current === mapGeneration) {
            mapMessage = message;
            publishMapMessage();
          }
        },
      });
      basemapSelector?.setView(map.view ?? null);
      map.view?.ui?.add?.(mapRetryControl, { position: "top-right", index: 2 });
      previews?.setRenderer(map.prospective, { retry: retryPreviews });
      syncMap(session.snapshot());
    } catch {
      const id = session.snapshot().feature?.id;
      previews?.observe(id, "unavailable");
      get("map-status").textContent = "Map initialization failed. Retry map when ready.";
    }
  }

  let mapMessage = "";
  function publishMapMessage() {
    get("map-status").textContent = [mapMessage, membershipMessage].filter(Boolean).join(" ");
  }

  function refreshGeometryMatches(id) {
    const expected = pendingMatches.get(id);
    if (
      !expected ||
      !active ||
      !alive ||
      !services.assignments.readGeometryMatches ||
      session.snapshot().feature?.id !== id
    )
      return;
    membershipRead?.abort();
    const controller = new AbortController();
    membershipRead = controller;
    membershipMessage = "Checking saved Workspace matches…";
    publishMapMessage();
    void services.assignments
      .readGeometryMatches(id, { signal: controller.signal })
      .then((record) => {
        if (
          controller.signal.aborted ||
          !alive ||
          !active ||
          pendingMatches.get(id) !== expected ||
          session.snapshot().feature?.id !== id
        )
          return;
        if (!session.publishWorkspaceMatches(id, record)) {
          membershipMessage =
            "Workspace matches are unverified. Reload the selected Package to reconcile saved bindings.";
        } else {
          membershipMessage = expected.uncertain
            ? "Workspace matches were read, but the geometry Save outcome is unconfirmed."
            : "";
          if (!expected.uncertain) pendingMatches.delete(id);
        }
        publishMapMessage();
      })
      .catch(() => {
        if (controller.signal.aborted || !alive || !active || session.snapshot().feature?.id !== id)
          return;
        membershipMessage = "Workspace matches could not be verified. Retry the Assignment map.";
        publishMapMessage();
      })
      .finally(() => {
        if (membershipRead === controller) membershipRead = null;
      });
  }

  function syncMap(state) {
    if (live) {
      map?.selectContext(state.feature, state.record);
      return;
    }
    void map?.selectFeature(state.feature);
    const ids = state.draft?.activeIds ?? [];
    const key = JSON.stringify(ids);
    if (key !== lastAssignmentKey) {
      lastAssignmentKey = key;
      map?.setAssigned(ids);
    }
  }

  function filterQuery() {
    return {
      type: get("type").value,
      status: get("status").value,
      search: get("search").value,
      page: featurePage,
      pageSize: 25,
    };
  }

  function ensurePipelineNames() {
    if (!live || pipelineNamesRequest || !services.workStreams?.list) return pipelineNamesRequest;
    // Only assigned pages need names; do not introduce an extra catalogue read for
    // unassigned or legacy list pages. Never issue per-Package binding reads.
    pipelineNamesRequest = services.workStreams
      .list({ ids: null, signal: abort.signal })
      .then((result) => {
        if (!alive || abort.signal.aborted) return;
        for (const item of result.items) pipelineNames.set(String(item.id), item.name);
        if (active) for (const row of featureRows.values()) updateFeatureRowSummary(row);
      })
      .catch(() => {
        // The row still has an authoritative Pipeline ID if name lookup fails.
        pipelineNamesRequest = null;
      });
    return pipelineNamesRequest;
  }

  function retireFeatureRead() {
    clearTimeout(searchTimer);
    featureRequests.invalidate();
    featureRead?.controller.abort();
    featureRead = null;
  }

  function showFeatureLoading() {
    get("list-status").textContent = `Loading ${entityName}s…`;
    get("feature-prev").disabled = true;
    get("feature-next").disabled = true;
    get("features").setAttribute("aria-busy", "true");
    if (live) {
      if (get("features").contains(document.activeElement)) {
        get("search").focus({ preventScroll: true });
      }
      get("features").inert = true;
      get("feature-page").textContent = "";
      syncSelection(session.snapshot());
    }
  }

  function changeLiveList(page) {
    retireFeatureRead();
    listNeedsRead = true;
    featurePage = page;
    loadedPage = null;
    acceptedListKey = null;
    const refreshed = get("feature-last-refreshed");
    refreshed.textContent = "Last refreshed: —";
    refreshed.dateTime = "";
    refreshed.title = "";
    reconcileRows(get("features"), [], get("search"));
    showFeatureLoading();
  }

  function refreshAfterMutation() {
    if (!alive) return;
    if (live) {
      // A request sent before the write settled cannot establish the latest list.
      retireFeatureRead();
      listNeedsRead = true;
    }
    void loadFeatures();
  }

  async function loadFeatures({ submit = false, reuseMetadata = null } = {}) {
    clearTimeout(searchTimer);
    if (!alive || (live && !active)) return;
    const filters = filterQuery();
    const revision = getPackageListRevision();
    const key = JSON.stringify([filters, revision]);
    if (
      live &&
      (featureRead?.key === key || (submit && !listNeedsRead && acceptedListKey === key))
    ) {
      return;
    }
    retireFeatureRead();
    const controller = new AbortController();
    featureRead = { controller, key, revision };
    const isCurrent = featureRequests.begin();
    const query = { ...filters, signal: controller.signal };
    currentQuery = query;
    listNeedsRead = true;
    showFeatureLoading();

    try {
      let result = await services.features.search(query);
      if (!isCurrent()) return;
      let staleMetadata = false;
      if (editService) {
        const selected = session.snapshot().feature;
        const reconciled = await editService.reconcilePage(result, {
          signal: controller.signal,
          selected,
          reuse: reuseMetadata,
        });
        if (!isCurrent()) return;
        result = reconciled.result;
        if (reconciled.current && !metadataEditor.isOpen()) {
          session.publishMetadata(reconciled.current);
        }
        staleMetadata = Boolean(reconciled.error);
      }
      featurePage = result.page;
      loadedPage = result;
      // Fresh page summaries supersede previously inspected rows. Keep uncertain
      // selections unavailable until their explicit read-only reconciliation.
      if (live) {
        const selected = session.snapshot();
        for (const item of result.items) {
          if (
            item.status != null &&
            (item.id !== selected.feature?.id || !selected.reconciliationRequired)
          ) {
            packageSummaries.delete(item.id);
          }
        }
      }
      renderFeatureRows(result, query);
      if (staleMetadata) {
        get("list-status").textContent +=
          " · Package metadata may be stale. Use Refresh Packages to check again.";
      }
      acceptedPackageListRevision = revision;
      acceptedListKey = key;
      listNeedsRead = false;
      if (live && result.items.some((item) => item.pipelineIds?.length)) {
        void ensurePipelineNames();
      }
      if (live && !staleMetadata) {
        const refreshed = new Date();
        const display = get("feature-last-refreshed");
        display.dateTime = refreshed.toISOString();
        const localTime = formatLastRefreshedTime(refreshed);
        display.textContent = `Last refreshed: ${localTime}`;
        display.title = `Package list fetched at ${localTime} local time. This is not the server's modification time.`;
      }
    } catch (error) {
      if (isCurrent()) {
        loadedPage = null;
        get("list-status").textContent = error.message;
        reconcileRows(get("features"), [], get("search"));
      }
    } finally {
      if (isCurrent()) {
        featureRead = null;
        get("features").setAttribute("aria-busy", "false");
        if (live) {
          get("features").inert = false;
          syncSelection(session.snapshot());
        }
      }
    }
  }

  function rememberSavedBindings(state) {
    if (!live || !state.feature?.id || state.loading || state.saving || state.selectionError)
      return;
    if (state.reconciliationRequired) {
      // A timed-out write may have committed; previously read bindings are not authoritative.
      packageSummaries.set(state.feature.id, { status: null, pipelineIds: null });
      return;
    }
    if (!state.record?.relations) return;
    const pipelineIds = Object.entries(state.record.relations)
      .filter(([, binding]) => binding?.active)
      .map(([pipelineId]) => pipelineId);
    packageSummaries.set(state.feature.id, {
      status: assignmentStatus(state.record),
      pipelineIds,
    });
  }

  function updateFeatureRowSummary(button) {
    const feature = loadedPage?.items.find((item) => item.id === button.dataset.featureId);
    const summary = packageSummaries.get(button.dataset.featureId) ?? feature;
    const status = summary?.status ?? (live ? "Unknown" : "");
    const badge = button.children[0]?.children[1];
    if (badge) {
      badge.textContent = status;
      badge.hidden = !status;
      badge.className = `dc-assignment-status ${status === "Assigned" ? "is-assigned" : status === "Not assigned" ? "is-unassigned" : status === "Discarded" ? "is-discarded" : ""}`;
    }
    if (!live) return;
    const pipelineSummary = button.children[0]?.children[0]?.children[1];
    if (!pipelineSummary) return;
    const pipelineIds = Array.isArray(summary?.pipelineIds) ? summary.pipelineIds : [];
    const savedPipelines = pipelineIds.map((id) => pipelineNames.get(id) ?? id);
    pipelineSummary.textContent = savedPipelines.join(", ");
    pipelineSummary.title = pipelineSummary.textContent;
    pipelineSummary.hidden = !savedPipelines.length;
  }

  function renderFeatureRows(result, query) {
    const nextRows = [];

    for (const feature of result.items) {
      let button = featureRows.get(feature.id);
      if (!button) {
        button = document.createElement("button");
        featureRows.set(feature.id, button);
      }
      button.type = "button";
      button.className = "dc-feature-row";
      button.dataset.featureId = feature.id;
      if (editService) button.title = feature.title ?? "";
      const top = document.createElement("span");
      top.className = "dc-feature-row__primary";
      const name = document.createElement("span");
      name.textContent = feature.name;
      const status = document.createElement("span");
      status.className = "dc-assignment-status";
      if (live) {
        const identity = document.createElement("span");
        identity.className = "dc-feature-row__identity";
        const pipelines = document.createElement("span");
        pipelines.className = "dc-feature-row__pipelines";
        identity.append(name, pipelines);
        top.append(identity, status);
      } else {
        top.append(name, status);
      }
      button.replaceChildren(top);
      updateFeatureRowSummary(button);
      nextRows.push(button);
    }

    reconcileRows(get("features"), nextRows, get("search"));
    const visibleIds = new Set(result.items.map((item) => item.id));
    for (const id of featureRows.keys()) {
      if (!visibleIds.has(id)) featureRows.delete(id);
    }

    const outOfRange = live && result.page > 0 && result.items.length === 0;
    if (!live) {
      get("list-status").textContent =
        `${result.total} Features${result.total ? "" : " — no matches"}`;
    } else {
      const filtered = Boolean((result.appliedQuery ?? query.search) || query.type || query.status);
      const count = `${result.total} ${filtered ? "matching " : ""}${result.total === 1 ? "Package" : "Packages"}`;
      get("list-status").textContent = outOfRange
        ? `${count} · This page is empty. Use Previous.`
        : result.total
          ? count
          : filtered
            ? "No Packages match the current search and filters."
            : "No Packages are available.";
    }
    get("feature-page").textContent = outOfRange
      ? `Page ${result.page + 1}`
      : result.total
        ? `Page ${result.page + 1} of ${Math.ceil(result.total / result.pageSize)}`
        : "No results";
    get("feature-prev").disabled = !result.page;
    get("feature-next").disabled =
      outOfRange || (result.page + 1) * result.pageSize >= result.total;
    syncSelection(session.snapshot());
  }

  function workStreamIds(state) {
    return workStreamIdsForMode(state.draft, workStreamMode);
  }

  function syncWorkStreamMode(state) {
    if (state.draft) {
      const nextMode = normalizeWorkStreamListMode(workStreamMode, state.draft.activeIds.length);
      if (nextMode !== workStreamMode) {
        workStreamMode = nextMode;
        workStreamRequests.invalidate();
        lastScopeKey = "";
      }
    }

    get("work-stream-mode").textContent = workStreamModeButtonLabel(workStreamMode);
    get("work-stream-mode").setAttribute(
      "aria-pressed",
      String(workStreamMode === WORK_STREAM_LIST_MODE.ACTIVE)
    );
  }

  function setWorkStreamsBusy(value) {
    // The retained rows belong to the previous fully loaded context until replacement finishes.
    get("work-streams").inert = value;
    get("work-streams").setAttribute("aria-busy", String(value));
  }

  async function loadWorkStreams() {
    const isCurrent = workStreamRequests.begin();
    const state = session.snapshot();
    if (!state.feature) return;

    const scopedIds = workStreamIds(state);
    lastScopeKey = JSON.stringify([state.feature.id, workStreamMode, scopedIds]);
    get("work-stream-status").textContent = `Loading ${assignmentPlural}…`;
    get("work-stream-retry").hidden = true;
    workStreamsRequestPending = true;
    setWorkStreamsBusy(true);

    try {
      const result = await services.workStreams.list({ ids: scopedIds });
      if (!isCurrent() || state.feature.id !== session.snapshot().feature?.id) return;

      for (const workStream of result.items) {
        pipelineNames.set(String(workStream.id), workStream.name);
      }
      rows = result.items.map((workStream) => {
        if (!workStreamRows.has(workStream.id)) {
          workStreamRows.set(
            workStream.id,
            live
              ? createPipelineRow(
                  workStream,
                  session,
                  previews ? () => previews.retry(workStream.id) : null
                )
              : createWorkStreamRow(workStream, session)
          );
        }
        return workStreamRows.get(workStream.id);
      });

      const latest = session.snapshot();
      for (const workStream of result.items) {
        const row = workStreamRows.get(workStream.id);
        row.update(latest);
        if (previews) row.updatePreview(previews.status(workStream.id));
      }
      rowsFeatureId = state.feature.id;
      reconcileRows(
        get("work-streams"),
        rows.map((row) => row.element),
        get("work-stream-mode")
      );

      const visibleIds = new Set(result.items.map((item) => item.id));
      for (const [id, row] of workStreamRows) {
        if (!visibleIds.has(id)) {
          row.destroy?.();
          workStreamRows.delete(id);
        }
      }

      get("work-stream-status").textContent = result.total
        ? live
          ? ""
          : `${result.total} Work streams. Any Work stream may be assigned.`
        : workStreamMode === WORK_STREAM_LIST_MODE.ACTIVE
          ? `No active ${assignmentName} assignments.`
          : `No ${assignmentPlural} are available.`;
      get("work-stream-retry").hidden = true;
      if (live) {
        const current = session.snapshot();
        renderSavedBindings(current);
        // Resolved Pipeline names also update previously visited Package rows.
        for (const row of featureRows.values()) updateFeatureRowSummary(row);
      }
    } catch (error) {
      if (isCurrent()) {
        get("work-stream-status").textContent = error.message;
        get("work-stream-retry").hidden = false;
        // Old rows must not be mistaken for bindings of a newly selected Package.
        if (rowsFeatureId !== state.feature.id) {
          rows = [];
          for (const row of workStreamRows.values()) row.destroy?.();
          workStreamRows.clear();
          get("work-streams").replaceChildren();
          rowsFeatureId = null;
        }
      }
    } finally {
      if (isCurrent()) {
        workStreamsRequestPending = false;
        setWorkStreamsBusy(false);
      }
    }
  }

  function syncSelection(state) {
    for (const button of get("features").querySelectorAll("[data-feature-id]")) {
      button.setAttribute("aria-pressed", String(button.dataset.featureId === state.feature?.id));
    }

    if (state.loading || state.selectionError) return;
    if (state.feature) {
      if (live) {
        get("selection-status").textContent =
          loadedPage &&
          !get("features").inert &&
          !loadedPage.items.some(({ id }) => id === state.feature.id)
            ? "Selected Package is not on this results page."
            : "";
      } else {
        const status = assignmentStatus(state.record);
        const matches = matchesFeature({ ...state.feature, status }, currentQuery);
        get("selection-status").textContent =
          `${state.feature.name} · ${status}${matches ? "" : " · Outside the current filter; your editing context remains open."}`;
      }
    }
  }

  function renderSavedBindings(state) {
    if (!live) return;
    get("package-name").textContent = state.feature?.shortId || state.feature?.name || "";
    const container = get("saved-bindings");
    container.replaceChildren();
    if (!state.feature) return;

    for (const [pipelineId, binding] of Object.entries(state.record?.relations ?? {})) {
      if (!binding?.active) continue;
      const line = document.createElement("div");
      line.className = "dc-information-panel__binding";
      const name = document.createElement("strong");
      name.textContent = pipelineNames.get(pipelineId) ?? pipelineId;
      const workspaces = Array.isArray(binding.workspaces) ? binding.workspaces : [];
      const workspaceNames = workspaces.map((item) => item.name).filter(Boolean);
      line.append(name);
      if (workspaceNames.length) {
        const details = document.createElement("span");
        details.textContent = ` · ${workspaceNames.join(", ")}`;
        line.append(details);
      }
      container.append(line);
    }
  }

  function renderInformation(feature) {
    if (!feature) {
      get("information").replaceChildren();
      return;
    }

    if (live) {
      renderLivePackageInformation(get("information"), {
        ...getLivePackageInformation(feature),
        referenceContent: referenceDetails?.element,
      });
      return;
    }

    renderInformationFields(get("information"), [
      ["ID", feature.sourceId],
      ["Title", feature.title],
      ["References", feature.references],
      ["Details", feature.details],
      ["Nautical charts", feature.nauticalCharts],
      ["Publication", feature.publication],
    ]);
  }

  const unsubscribe = session.subscribe((state, change) => {
    referenceDetails?.update(active && !state.loading ? state.feature : null);
    syncPackageNavigation(state);
    previews?.sync(state);
    packageControls?.update(state);
    informationTabs?.update(state);
    if (editAction) {
      editorHeader.hidden = state.loading || !state.feature;
      const context = state.feature?.editContext;
      const disabledReason = packageEditDisabledReason(state);
      editAction.setAttribute(
        "aria-disabled",
        String(editorHeader.hidden || Boolean(disabledReason))
      );
      editHint.textContent = disabledReason ? `Edit package. ${disabledReason}` : "Edit package";
      editTooltip.hidden = editorHeader.hidden;
      if (disabledReason) editAction.setAttribute("aria-describedby", editHint.id);
      else editAction.removeAttribute("aria-describedby");

      const modified = hasPackageModifications(state.feature);
      const moveFocus = !modified && document.activeElement === comparisonStatus;
      comparisonStatus.textContent = modified
        ? "Modified"
        : Array.isArray(context?.modifiedFields)
          ? ""
          : "Comparison unavailable";
      comparisonStatus.hidden = !comparisonStatus.textContent;
      comparisonStatus.tabIndex = modified ? 0 : -1;
      comparisonTooltip.hidden = editorHeader.hidden || !modified;
      if (modified) comparisonHint.textContent = packageComparisonHint(context);
      if (modified) comparisonStatus.setAttribute("aria-describedby", comparisonHint.id);
      else comparisonStatus.removeAttribute("aria-describedby");
      if (moveFocus)
        (editorHeader.hidden ? get("search") : editAction).focus({ preventScroll: true });
      if (displayedId !== state.feature?.id) editStatus.textContent = "";
    }
    if (change?.metadataOnly) {
      const row = featureRows.get(state.feature.id);
      if (row) row.title = state.feature.title ?? "";
      renderInformation(state.feature);
      return;
    }
    const save = get("save");
    const saveIcon = get("save-icon");
    const saved = live && state.saveConfirmed;
    save.disabled =
      !state.dirty ||
      state.loading ||
      state.saving ||
      state.reconciliationRequired ||
      state.pendingDecision ||
      resetting ||
      Boolean(state.validationError);
    save.classList.toggle("is-actionable", !save.disabled);
    save.classList.toggle("is-saved", saved);
    const icon = saved ? "check" : "save";
    if (saveIcon.getAttribute("icon") !== icon) saveIcon.setAttribute("icon", icon);
    get("reconcile").hidden = !state.reconciliationRequired && !state.pendingDecision;
    get("reconcile").disabled = state.saving || state.loading || resetting;
    get("abandon").hidden = !state.reconciliationRequired && !state.pendingDecision;
    get("abandon").disabled = state.saving || state.loading || resetting;
    const hasCommentDrafts =
      live &&
      Boolean(state.draft?.comments.length || state.draft?.decision || state.pendingDecision);
    get("reconcile").textContent =
      state.saving && state.reconciliationRequired
        ? "Checking…"
        : hasCommentDrafts
          ? "Check saved changes"
          : "Check saved bindings";
    const saveLabel = saved
      ? "Changes saved"
      : hasCommentDrafts
        ? state.saving
          ? "Saving assignment changes"
          : "Save assignment changes"
        : state.saving
          ? "Saving bindings"
          : "Save bindings";
    if (save.title !== saveLabel) {
      save.title = saveLabel;
      save.setAttribute("aria-label", saveLabel);
    }
    const draftStatus = get("draft-status");
    const statusText = state.feature
      ? state.reconciliationRequired
        ? hasCommentDrafts
          ? "Verify saved changes"
          : "Verify saved bindings"
        : state.validationError
          ? "Draft needs attention"
          : state.dirty
            ? "Unsaved changes"
            : live
              ? saved
                ? saveLabel
                : ""
              : "Saved state"
      : "";
    draftStatus.classList.toggle("visually-hidden", saved);
    if (draftStatus.textContent !== statusText) draftStatus.textContent = statusText;
    get("save-error").textContent =
      state.feature && !state.selectionError
        ? state.error || state.validationError || (live ? "" : state.record?.saveMessage) || ""
        : "";
    get("selection-status").textContent = state.loading
      ? `Loading ${entityName}…`
      : state.selectionError || state.error || `Select a ${entityName} to view its information.`;
    get("selection-retry").hidden = !state.selectionError || !requestedId;
    get("work-stream-panel").setAttribute(
      "aria-label",
      state.feature && !state.loading
        ? `${assignmentName} assignments for ${state.feature.name}`
        : `${assignmentName} assignments`
    );
    get("active-count").textContent =
      state.draft && !live
        ? `${state.draft.activeIds.length} active · ${state.draft.comments.length} draft comments`
        : "";
    get("map-empty").hidden = state.loading || Boolean(state.feature);
    get("information").setAttribute("aria-busy", String(state.loading));
    get("work-stream-mode").disabled = !state.feature || state.loading || resetting;
    get("work-stream-retry").disabled = !state.feature || state.loading || resetting;
    get("reset").disabled = state.loading || state.saving || resetting;

    syncWorkStreamMode(state);
    syncSelection(state);
    if (!state.loading) {
      rememberSavedBindings(state);
      renderSavedBindings(state);
      const selectedRow = featureRows.get(state.feature?.id);
      if (selectedRow) {
        updateFeatureRowSummary(selectedRow);
      }
    }
    // A pending selection still refers to the previous committed Package, not an empty one.
    if (!state.loading && !state.selectionError) syncMap(state);

    const id = state.feature?.id ?? null;
    if (state.loading) {
      // The session retains the previous committed Package during a selection request,
      // but its details and bindings must not look like the pending Package's data.
      const focused = document.activeElement;
      if (get("information").contains(focused) || get("work-streams").contains(focused)) {
        get("search").focus({ preventScroll: true });
      }
      get("package-name").textContent = "";
      get("saved-bindings").replaceChildren();
      get("information").replaceChildren();
      get("work-streams").replaceChildren();
      get("work-stream-status").textContent = `Loading ${assignmentPlural}…`;
      get("work-stream-retry").hidden = true;
      if (workStreamsRequestPending) lastScopeKey = "";
      workStreamRequests.invalidate();
      workStreamsRequestPending = false;
      setWorkStreamsBusy(true);
    } else if (state.selectionError && state.feature) {
      // A failed selection leaves the previous committed context intact and retryable.
      renderInformation(state.feature);
      if (rowsFeatureId === state.feature.id) {
        reconcileRows(
          get("work-streams"),
          rows.map((row) => row.element),
          get("work-stream-mode")
        );
        get("work-stream-status").textContent = "";
      }
      setWorkStreamsBusy(false);
    }
    const selectionChanged = displayedId !== id;
    if (selectionChanged) {
      displayedId = id;
      workStreamRequests.invalidate();
      lastScopeKey = "";
      renderInformation(state.feature);
      if (!state.feature) {
        rows = [];
        rowsFeatureId = null;
        for (const row of workStreamRows.values()) row.destroy?.();
        workStreamRows.clear();
        get("work-streams").replaceChildren();
        get("work-stream-status").textContent = `Select a ${entityName} to edit assignments.`;
        get("work-stream-retry").hidden = true;
        setWorkStreamsBusy(false);
      } else {
        // Retain previous rows until the new Pipeline catalogue has loaded; never flash
        // the unselected Package placeholder between two valid selections.
        get("work-stream-status").textContent = `Loading ${assignmentPlural}…`;
      }
    }

    if (state.feature && !state.loading && (!live || active)) {
      // Rows belonging to another Package remain inert until their replacement is ready.
      if (rowsFeatureId === id) for (const row of rows) row.update(state);
      const scope = JSON.stringify([state.feature.id, workStreamMode, workStreamIds(state)]);
      if (scope !== lastScopeKey) {
        lastScopeKey = scope;
        void loadWorkStreams();
      } else if (state.selectionError) {
        setWorkStreamsBusy(false);
      }
    }
  });

  async function selectFeature(id, { notify = true, fromId = null, historyIndex } = {}) {
    const current = session.snapshot();
    const lifecycle = selectionLifecycle;
    if (!alive) return false;
    if (fromId !== null && (!active || current.loading || current.feature?.id !== fromId))
      return false;
    if (id === current.feature?.id && !current.loading && !current.selectionError) return true;
    if (busy() || !(await guard.allow()) || !alive || lifecycle !== selectionLifecycle || busy())
      return false;
    const accepted = session.snapshot();
    if (fromId !== null && (!active || accepted.loading || accepted.feature?.id !== fromId))
      return false;
    const generation = ++selectionGeneration;
    requestedId = id;
    requestedNavigation = { fromId, historyIndex };
    if (live && id !== accepted.feature?.id) {
      membershipRead?.abort();
      membershipRead = null;
      membershipMessage = "";
      publishMapMessage();
    }
    const selected = await session.select(id);
    if (
      !selected ||
      !alive ||
      lifecycle !== selectionLifecycle ||
      generation !== selectionGeneration ||
      session.snapshot().feature?.id !== id
    )
      return false;
    if (pendingMatches.has(id)) {
      if (pendingMatches.get(id).uncertain) {
        membershipMessage =
          "Workspace matches were read, but the geometry Save outcome is unconfirmed.";
      } else {
        pendingMatches.delete(id);
      }
      publishMapMessage();
    }
    if (live) {
      recordPackageNavigation(id, { notify, historyIndex });
      syncPackageNavigation();
      if (notify && active) onPackageSelected?.(id);
    }
    return true;
  }

  listen(get("features"), "click", (event) => {
    if (live && (!active || get("features").inert || !loadedPage)) return;
    const id = event.target.closest("[data-feature-id]")?.dataset.featureId;
    if (id) void selectFeature(id);
  });
  listen(get("selection-retry"), "click", () => {
    if (!requestedId) return;
    if (requestedNavigation.fromId) void navigateFromDetails(requestedId, requestedNavigation);
    else void selectFeature(requestedId);
  });
  listen(get("filter-form"), "submit", (event) => {
    event.preventDefault();
    if (live) {
      if (featurePage !== 0) changeLiveList(0);
      void loadFeatures({ submit: true });
    }
  });

  for (const field of ["type", "status", "search"]) {
    listen(get(field), field === "search" ? "input" : "change", () => {
      if (live) {
        changeLiveList(0);
        if (field !== "search") {
          void loadFeatures();
          return;
        }
      } else {
        retireFeatureRead();
        featurePage = 0;
      }
      searchTimer = setTimeout(() => void loadFeatures(), field === "search" ? 180 : 0);
    });
  }

  for (const [name, direction] of [
    ["feature-prev", -1],
    ["feature-next", 1],
  ]) {
    listen(get(name), "click", () => {
      if (live) {
        if (get(name).disabled || !active) return;
        changeLiveList(featurePage + direction);
      } else featurePage += direction;
      void loadFeatures();
    });
  }
  listen(get("feature-retry"), "click", () => void loadFeatures());

  listen(get("work-stream-mode"), "click", () => {
    if (!session.snapshot().feature) return;
    workStreamMode = toggleWorkStreamListMode(workStreamMode);
    workStreamRequests.invalidate();
    lastScopeKey = "";
    syncWorkStreamMode(session.snapshot());
    void loadWorkStreams();
  });

  listen(get("work-stream-retry"), "click", () => void loadWorkStreams());
  listen(get("abandon"), "click", () => {
    if (
      busy() ||
      (!session.snapshot().reconciliationRequired && !session.snapshot().pendingDecision)
    )
      return;
    if (
      window.confirm(
        "Discard this local draft and clear the Package selection? A timed-out Save may still complete on the server. This will not undo server changes."
      )
    ) {
      session.abandonUncertainDraft();
    }
  });
  listen(get("reconcile"), "click", async () => {
    if (busy()) return;
    await session.reconcile();
    refreshAfterMutation();
  });
  listen(get("save"), "click", async () => {
    if (busy()) return;
    const saved = await session.save();
    if (saved || live) refreshAfterMutation();
  });
  listen(
    mapRetryControl,
    "click",
    createMapRetryHandler(() => {
      makeMap({ retryPreviews: true });
      refreshGeometryMatches(session.snapshot().feature?.id);
    })
  );
  listen(get("fail-load"), "click", () => {
    services.testing.failNext("load");
    get("test-status").textContent = "The next mock load will fail once.";
  });
  listen(get("fail-save"), "click", () => {
    services.testing.failNext("save");
    get("test-status").textContent = "The next Save will fail once.";
  });
  listen(get("reset"), "click", async () => {
    if (
      busy() ||
      !(await guard.allow()) ||
      !alive ||
      !window.confirm(
        "Reset this prototype's saved assignments and comments? Packages and preferences will be kept."
      )
    ) {
      return;
    }

    resetting = true;
    get("reset").disabled = true;
    session.clear();
    workStreamRequests.invalidate();
    featureRequests.invalidate();

    try {
      await services.assignments.reset();
      if (alive) {
        get("test-status").textContent = "Mock data reset.";
        void loadFeatures();
      }
    } catch (error) {
      if (alive) get("test-status").textContent = error.message;
    } finally {
      resetting = false;
      if (alive) get("reset").disabled = false;
    }
  });
  listen(window, "beforeunload", (event) => {
    if (
      metadataEditor?.hasUnresolvedDraft() ||
      session.snapshot().dirty ||
      session.snapshot().saving ||
      session.snapshot().reconciliationRequired ||
      session.snapshot().pendingDecision
    ) {
      event.preventDefault();
      event.returnValue = "";
    }
  });

  async function loadCategories() {
    if (!live) return;
    const isCurrent = categoryRequests.begin();
    try {
      const categories = await services.categories({ signal: abort.signal });
      if (!isCurrent()) return;
      get("category-status").textContent = "";
      const selected = get("type").value;
      get("type").replaceChildren(
        new Option("All categories", ""),
        ...categories.map((item) => new Option(item.name, item.id))
      );
      get("type").value = selected;
      get("type").title = "";
    } catch (error) {
      if (isCurrent())
        get("category-status").textContent = `Category filters unavailable: ${error.message}`;
    }
  }
  listen(get("feature-retry"), "click", () => void loadCategories());
  void loadCategories();
  void loadFeatures();

  return {
    element,
    activate() {
      active = true;
      informationTabs?.setActive(true);
      const state = session.snapshot();
      referenceDetails?.update(state.loading ? null : state.feature);
      if (referenceDetails && state.feature && !state.loading) renderInformation(state.feature);
      syncPackageNavigation(state);
      if (live && state.feature && !state.loading && !lastScopeKey) void loadWorkStreams();
      if (state.commentHistory?.loading) void session.refreshComments();
      if (!map) makeMap();
      previews?.setActive(true);
      const revision = getPackageListRevision();
      if (
        (live && listNeedsRead) ||
        (revision !== acceptedPackageListRevision && revision !== featureRead?.revision)
      ) {
        void loadFeatures();
      } else if (live) {
        for (const row of featureRows.values()) updateFeatureRowSummary(row);
      }
    },
    deactivate() {
      if (live) {
        membershipRead?.abort();
        membershipRead = null;
        active = false;
        selectionGeneration++;
        selectionLifecycle++;
        detailsIntent = null;
        syncPackageNavigation();
        previews?.setActive(false);
        retireFeatureRead();
        informationTabs.setActive(false);
        referenceDetails?.clear();
        if (session.snapshot().loading) {
          displayedId = null;
          lastScopeKey = "";
          session.cancelSelection();
        }
      }
      packageControls?.close();
      session.clearSaveConfirmation();
    },
    invalidatePackageHistory(id) {
      if (active && session.snapshot().feature?.id === id) informationTabs?.invalidateHistory();
    },
    selectPackage(id, { notify = true } = {}) {
      return live ? selectFeature(id, { notify }) : Promise.resolve(false);
    },
    getSelectedPackageShortId(expectedId = null) {
      const feature = session.snapshot().feature;
      if (!live || !feature || (expectedId && feature.id !== expectedId)) return null;
      return typeof feature.shortId === "string" && feature.shortId.trim() ? feature.shortId : null;
    },
    hasUnsavedDraft() {
      return Boolean(metadataEditor?.hasUnresolvedDraft() || session.snapshot().dirty);
    },
    async allowLeave() {
      return (
        !resetting && (!metadataEditor || metadataEditor.allowClose()) && (await guard.allow())
      );
    },
    destroy() {
      alive = false;
      selectionGeneration++;
      selectionLifecycle++;
      detailsIntent = null;
      previews?.destroy();
      membershipRead?.abort();
      categoryRequests.destroy();
      retireFeatureRead();
      featureRequests.destroy();
      packageSummaries.clear();
      workStreamRequests.destroy();
      mapGeneration++;
      abort.abort();
      guard.destroy();
      metadataEditor?.destroy();
      packageControls?.destroy();
      informationTabs?.destroy();
      referenceDetails?.destroy();
      unsubscribe();
      for (const row of workStreamRows.values()) row.destroy?.();
      workStreamRows.clear();
      session.destroy();
      map?.view?.ui?.remove?.(mapRetryControl);
      map?.destroy();
      basemapSelector?.destroy();
      element.remove();
    },
  };
}

function reconcileRows(container, nextRows, fallback) {
  const retained = new Set(nextRows);
  for (const child of [...container.children]) {
    if (!retained.has(child)) {
      // Move focus before removal so browser keyboard interaction is not interrupted by rerendering.
      if (child.contains(document.activeElement)) fallback.focus({ preventScroll: true });
      child.remove();
    }
  }

  nextRows.forEach((row, index) => {
    const existing = container.children[index];
    if (existing !== row) container.insertBefore(row, existing ?? null);
  });
}

export function createMapRetryHandler(retry) {
  return () => retry();
}
