import {
  getDataSourceDefinition,
  getDefaultEnabledSourceIds,
  getRuntimeSelectableDataSources,
  isRuntimeSelectableDataSource,
} from "../config/dataSourceRegistry.js";
import { resolveStartupDataSourceSelection } from "../domain/dataSourceStartupSelection.js";

export function createDataSourceController({
  registry,
  persistence,
  loadSource,
  normalizeSource,
  loadTargetedStatus,
  normalizeTargetedStatus,
  mapAdapter,
  lifecycle,
  noticeError = () => {},
  onLayersChanged = () => {},
} = {}) {
  const sourceStates = new Map(
    registry.definitions.map((source) => [source.id, createInitialState(source.id)])
  );
  const operationContexts = new Map();
  const listeners = new Set();
  let initialized = false;
  let initializationPromise = null;
  let destroyed = false;
  let selectionRevision = 0;

  function initialize() {
    assertNotDestroyed();
    if (initialized) {
      return Promise.resolve(createSummary("already-initialized", []));
    }
    if (initializationPromise) {
      return initializationPromise;
    }

    initializationPromise = initializeController().finally(() => {
      if (!initialized) {
        initializationPromise = null;
      }
    });
    return initializationPromise;
  }

  async function initializeController() {
    const initializationSelectionRevision = selectionRevision;
    const persistedSelection = persistence.read(registry);
    const startupSelection = resolveStartupDataSourceSelection({
      persistedSelection,
      runtimeSelectableSources: getRuntimeSelectableDataSources(registry),
      defaultEnabledSourceIds: getDefaultEnabledSourceIds(registry),
    });
    const targetIds = new Set(startupSelection.enabledSourceIds);
    const results = await Promise.all(
      getRuntimeSelectableDataSources(registry).map((source) => {
        if (!targetIds.has(source.id)) {
          return Promise.resolve({ sourceId: source.id, success: true, skipped: true });
        }

        return activateSource(source.id, {
          persist: false,
          reason: "initialization",
          silent: false,
        });
      })
    );

    if (destroyed) return createSummary("initialization-disposed", results);
    initialized = true;

    // Persist startup intent only when restoration or fallback changed stored
    // state. A newer user mutation owns persistence and must not be overwritten
    // when an older startup activation settles.
    if (
      selectionRevision === initializationSelectionRevision &&
      (persistedSelection.shouldPersist || startupSelection.recoveredFromEmpty)
    ) {
      persistence.write(registry, startupSelection.enabledSourceIds);
    }
    emitStateChanged({ type: "initialized", persistedSelection, startupSelection });
    return createSummary("initialized", results);
  }

  async function setSourceEnabled(sourceId, enabled, options = {}) {
    return enabled ? activateSource(sourceId, options) : deactivateSource(sourceId, options);
  }

  async function activateSource(
    sourceId,
    { persist = true, reason = "user-activation", silent = false } = {}
  ) {
    assertNotDestroyed();
    const source = requireRuntimeSource(sourceId);
    if (persist) {
      selectionRevision += 1;
    }
    const state = sourceStates.get(source.id);
    const operation = beginOperation(source.id);
    const wasEnabled = state.enabled;

    updateState(source.id, {
      requestedEnabled: true,
      loading: true,
      error: null,
      generation: operation.generation,
    });

    let candidate = null;
    try {
      const rawPayload = await loadSource(source, { signal: operation.abortController.signal });
      if (!isCurrentOperation(source.id, operation.generation, true)) {
        return createStaleResult(source.id, operation.generation);
      }

      const normalized = await normalizeSource(rawPayload, source);
      if (!isCurrentOperation(source.id, operation.generation, true)) {
        return createStaleResult(source.id, operation.generation);
      }

      candidate = await mapAdapter.prepareSource({
        source,
        normalized,
        generation: operation.generation,
      });

      if (!isCurrentOperation(source.id, operation.generation, true)) {
        mapAdapter.discardCandidate(candidate);
        candidate = null;
        return createStaleResult(source.id, operation.generation);
      }

      const commitResult = mapAdapter.commitSource(candidate, {
        isCurrent: () => isCurrentOperation(source.id, operation.generation, true),
      });

      if (!commitResult.committed) {
        mapAdapter.discardCandidate(candidate);
        candidate = null;
        return createStaleResult(source.id, operation.generation);
      }

      candidate = null;
      updateState(source.id, {
        requestedEnabled: true,
        enabled: true,
        loading: false,
        error: null,
        loadedAt: new Date().toISOString(),
        generation: operation.generation,
      });
      onLayersChanged({ sourceId: source.id, type: wasEnabled ? "refreshed" : "activated" });
      lifecycle?.emit?.(wasEnabled ? "refreshed" : "activated", {
        sourceId: source.id,
        source,
        reason,
        generation: operation.generation,
        layers: commitResult.layers,
      });
      if (persist) {
        persistCurrentState();
      }

      void commitResult.hoverReady;
      return {
        sourceId: source.id,
        success: true,
        stale: false,
        generation: operation.generation,
        refreshed: wasEnabled,
      };
    } catch (error) {
      if (candidate) {
        mapAdapter.discardCandidate(candidate);
      }

      if (!isCurrentOperation(source.id, operation.generation, true)) {
        return createStaleResult(source.id, operation.generation);
      }

      if (!wasEnabled) {
        lifecycle?.emit?.("deactivating", {
          sourceId: source.id,
          source,
          reason: "activation-failed",
        });
        mapAdapter.removeSource(source.id);
      }

      updateState(source.id, {
        requestedEnabled: wasEnabled,
        enabled: wasEnabled,
        loading: false,
        error: normalizeErrorMessage(error),
        generation: operation.generation,
      });

      if (persist) {
        persistCurrentState();
      }

      if (!silent) {
        noticeError(
          wasEnabled ? `${source.label} refresh failed` : `${source.label} could not be enabled`,
          normalizeErrorMessage(error),
          {
            source: "data-sources",
            dedupeKey: `data-source:${source.id}:${wasEnabled ? "refresh" : "activation"}`,
          }
        );
      } else {
        console.warn(`[Data sources] ${source.label} refresh failed.`, error);
      }

      return {
        sourceId: source.id,
        success: false,
        stale: false,
        generation: operation.generation,
        error,
        retainedPreviousRepresentation: wasEnabled,
      };
    }
  }

  async function deactivateSource(sourceId, { persist = true, reason = "user-deactivation" } = {}) {
    assertNotDestroyed();
    const source = getDataSourceDefinition(registry, sourceId);
    if (!source) {
      return { sourceId, success: false, skipped: true, reason: "unknown-source" };
    }
    if (persist) {
      selectionRevision += 1;
    }

    const operation = invalidateOperation(source.id);
    lifecycle?.emit?.("deactivating", {
      sourceId: source.id,
      source,
      reason,
      generation: operation.generation,
      layers: mapAdapter.getSourceLayers(source.id),
    });
    mapAdapter.removeSource(source.id);
    updateState(source.id, {
      requestedEnabled: false,
      enabled: false,
      loading: false,
      error: null,
      loadedAt: null,
      generation: operation.generation,
    });
    lifecycle?.emit?.("deactivated", {
      sourceId: source.id,
      source,
      reason,
      generation: operation.generation,
    });
    onLayersChanged({ sourceId: source.id, type: "deactivated" });

    if (persist) {
      persistCurrentState();
    }

    return {
      sourceId: source.id,
      success: true,
      stale: false,
      generation: operation.generation,
    };
  }

  async function refreshActive({ reason = "manual-refresh", silent = false } = {}) {
    assertNotDestroyed();
    const activeSourceIds = getActiveSourceIds();
    const results = await Promise.all(
      activeSourceIds.map((sourceId) =>
        activateSource(sourceId, {
          persist: false,
          reason,
          silent,
        })
      )
    );
    if (!destroyed) persistCurrentState();

    return createSummary("refresh", results);
  }

  async function refreshProductStatus(sourceId, datasetName) {
    if (destroyed) return { success: false, skipped: true, reason: "destroyed" };
    const source = getDataSourceDefinition(registry, sourceId);
    const name = String(datasetName ?? "").trim();
    const state = sourceStates.get(sourceId);
    const context = operationContexts.get(sourceId);
    if (!source?.targetedStatus || !name || !loadTargetedStatus || !normalizeTargetedStatus) {
      return { success: false, skipped: true, reason: "unsupported" };
    }
    if (
      !state?.enabled ||
      !state.requestedEnabled ||
      state.loading ||
      !context ||
      context.abortController.signal.aborted
    ) {
      return { success: false, skipped: true, reason: "inactive-or-loading" };
    }
    const generation = state.generation;
    // A targeted status publication advances the visible source generation but
    // does not replace its loaded representation. Concurrent Products must keep
    // the same source-operation ownership until a full reload/disable/reset
    // replaces this context and aborts its outstanding reads.
    const isCurrent = () => {
      const currentState = sourceStates.get(sourceId);
      return Boolean(
        !destroyed &&
        operationContexts.get(sourceId) === context &&
        currentState?.enabled &&
        currentState.requestedEnabled &&
        !currentState.loading &&
        !context.abortController.signal.aborted
      );
    };
    try {
      const response = await loadTargetedStatus(source, name, {
        signal: context.abortController.signal,
      });
      if (!isCurrent()) return createStaleResult(sourceId, generation);
      const attributes = normalizeTargetedStatus(response, source, name);
      if (!isCurrent()) return createStaleResult(sourceId, generation);
      const publication = mapAdapter.publishProductStatus({
        source,
        datasetName: name,
        attributes,
        isCurrent,
      });
      if (!publication.published) {
        return { sourceId, success: false, skipped: true, reason: publication.reason };
      }
      if (publication.changed) {
        // Each accepted Product publication advances the current generation,
        // including when another Product completed first under this context.
        const publishedGeneration = sourceStates.get(sourceId).generation + 1;
        updateState(sourceId, { generation: publishedGeneration });
        onLayersChanged({ sourceId, type: "refreshed" });
        lifecycle?.emit?.("refreshed", {
          sourceId,
          source,
          reason: "targeted-product-status",
          generation: publishedGeneration,
          layers: publication.layers,
        });
      }
      return {
        sourceId,
        success: true,
        changed: publication.changed,
        ...(source.targetedStatus.type === "package-detail" ? { packageDetail: response } : {}),
      };
    } catch (error) {
      if (!isCurrent()) return createStaleResult(sourceId, generation);
      // The last complete AOI remains authoritative when a targeted read fails.
      console.warn("[Data sources] Targeted Product status refresh failed", error);
      return { sourceId, success: false, error };
    }
  }

  async function resetToDefaults({ reason = "local-reset", silent = false } = {}) {
    assertNotDestroyed();
    selectionRevision += 1;
    const defaultIds = new Set(getDefaultEnabledSourceIds(registry));
    const selectableSources = getRuntimeSelectableDataSources(registry);

    // Invalidate every source before any asynchronous default activation starts.
    // This is the transaction boundary that prevents old activation or refresh
    // work from publishing after either local or global reset.
    for (const source of registry.definitions) {
      await deactivateSource(source.id, {
        persist: false,
        reason,
      });
    }

    const results = await Promise.all(
      selectableSources
        .filter((source) => defaultIds.has(source.id))
        .map((source) =>
          activateSource(source.id, {
            persist: false,
            reason,
            silent,
          })
        )
    );

    // Reset records the deployment defaults as selection intent even when a
    // loader is temporarily unavailable. With zero selectable sources the
    // persistence boundary intentionally performs no write.
    persistence.write(registry, [...defaultIds]);
    emitStateChanged({ type: "reset", reason });
    return createSummary("reset", results);
  }

  function getState(sourceId) {
    const state = sourceStates.get(sourceId);
    return state ? { ...state } : null;
  }

  function getStates() {
    return registry.definitions.map((source) => ({
      source,
      state: getState(source.id),
    }));
  }

  function getActiveSourceIds() {
    return registry.definitions
      .filter((source) => sourceStates.get(source.id)?.enabled)
      .map((source) => source.id);
  }

  function subscribe(listener) {
    if (typeof listener !== "function") {
      return () => {};
    }

    listeners.add(listener);
    return () => listeners.delete(listener);
  }

  function destroy({ removeLayers = true } = {}) {
    if (destroyed) {
      return;
    }

    destroyed = true;
    for (const context of operationContexts.values()) {
      context.abortController.abort();
    }
    operationContexts.clear();

    if (removeLayers) {
      for (const source of registry.definitions) {
        mapAdapter.removeSource(source.id);
      }
    }

    listeners.clear();
  }

  function beginOperation(sourceId) {
    const previousContext = operationContexts.get(sourceId);
    previousContext?.abortController.abort();
    const previousGeneration = sourceStates.get(sourceId)?.generation ?? 0;
    const context = {
      generation: previousGeneration + 1,
      abortController: new AbortController(),
    };
    operationContexts.set(sourceId, context);
    return context;
  }

  function invalidateOperation(sourceId) {
    const context = beginOperation(sourceId);
    context.abortController.abort();
    return context;
  }

  function isCurrentOperation(sourceId, generation, requestedEnabled) {
    const state = sourceStates.get(sourceId);
    return Boolean(
      !destroyed && state?.generation === generation && state.requestedEnabled === requestedEnabled
    );
  }

  function updateState(sourceId, patch) {
    const currentState = sourceStates.get(sourceId) ?? createInitialState(sourceId);
    sourceStates.set(sourceId, {
      ...currentState,
      ...patch,
    });
    emitStateChanged({ type: "state-changed", sourceId });
  }

  function emitStateChanged(detail) {
    const snapshot = getStates();
    for (const listener of listeners) {
      listener(snapshot, detail);
    }
  }

  function persistCurrentState() {
    const requestedSourceIds = registry.definitions
      .filter((source) => sourceStates.get(source.id)?.requestedEnabled)
      .map((source) => source.id);
    persistence.write(registry, requestedSourceIds);
  }

  function requireRuntimeSource(sourceId) {
    const source = getDataSourceDefinition(registry, sourceId);
    if (!source) {
      throw new Error(`Unknown data source: ${sourceId}.`);
    }
    if (!isRuntimeSelectableDataSource(source)) {
      throw new Error(`Data source "${source.label}" is not available in this deployment.`);
    }

    return source;
  }

  function assertNotDestroyed() {
    if (destroyed) {
      throw new Error("The data source controller has been destroyed.");
    }
  }

  return {
    initialize,
    setSourceEnabled,
    activateSource,
    deactivateSource,
    refreshActive,
    refreshProductStatus,
    resetToDefaults,
    getState,
    getStates,
    getActiveSourceIds,
    subscribe,
    destroy,
  };
}

function createInitialState(sourceId) {
  return {
    sourceId,
    requestedEnabled: false,
    enabled: false,
    loading: false,
    error: null,
    generation: 0,
    loadedAt: null,
  };
}

function createStaleResult(sourceId, generation) {
  return {
    sourceId,
    success: false,
    stale: true,
    skipped: true,
    generation,
    reason: "superseded",
  };
}

function createSummary(type, results) {
  const normalizedResults = Array.isArray(results) ? results : [];
  return {
    type,
    results: normalizedResults,
    success: normalizedResults.every((result) => result.success || result.skipped || result.stale),
    failedSourceIds: normalizedResults
      .filter((result) => !result.success && !result.skipped && !result.stale)
      .map((result) => result.sourceId),
  };
}

function normalizeErrorMessage(error) {
  return error instanceof Error ? error.message : String(error ?? "Unknown data source error.");
}
