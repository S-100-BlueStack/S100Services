// Each Workstream owns one complete set of graphics in this transient layer.
export function createProspectiveWorkspaceOverlay({ layer, labels, prepare, onFailure, detach }) {
  const displayed = new Map();
  let alive = true;
  let failed = false;

  function syncLabels() {
    if (!labels) return;
    try {
      labels.replace(
        failed
          ? []
          : [...displayed].flatMap(([pipelineId, { graphics, workspaces }]) =>
              workspaces.map(({ id, displayName }, index) => ({
                id: JSON.stringify([pipelineId, id]),
                text: displayName,
                geometry: graphics[index].geometry,
              }))
            )
      );
    } catch (error) {
      // Expected-match polygons and Save outlive an optional label-rendering failure.
      console.warn("Expected Workspace labels could not be updated.", error);
    }
  }

  function removeGraphics(pipelineId) {
    const entry = displayed.get(pipelineId);
    if (!entry) return false;
    displayed.delete(pipelineId);
    const { graphics } = entry;
    try {
      if (graphics.length) layer.removeMany(graphics);
    } catch {
      // Hide the layer if a failed removal could leave obsolete graphics visible.
      if (!failed) queueMicrotask(() => alive && onFailure?.());
      failed = true;
      layer.visible = false;
    }
    return true;
  }

  return {
    async set(pipelineId, workspaces, { signal }) {
      if (!alive || failed) throw new Error("Expected Workspace layer is unavailable.");
      const graphics = [];
      for (const workspace of workspaces) {
        signal.throwIfAborted();
        graphics.push(await prepare(pipelineId, workspace, signal));
      }
      signal.throwIfAborted();
      if (!alive || failed) throw new Error("Expected Workspace layer is unavailable.");
      try {
        removeGraphics(pipelineId);
        if (failed) throw new Error("Expected Workspace layer is unavailable.");
        displayed.set(pipelineId, { graphics, workspaces });
        if (graphics.length) layer.addMany(graphics);
      } catch (error) {
        removeGraphics(pipelineId);
        throw error;
      } finally {
        syncLabels();
      }
    },
    remove(pipelineId) {
      if (removeGraphics(pipelineId)) syncLabels();
    },
    fail() {
      failed = true;
      layer.visible = false;
      for (const pipelineId of displayed.keys()) removeGraphics(pipelineId);
      syncLabels();
    },
    destroy() {
      alive = false;
      layer.visible = false;
      for (const pipelineId of displayed.keys()) removeGraphics(pipelineId);
      try {
        labels?.destroy();
      } catch (error) {
        console.warn("Expected Workspace labels could not be destroyed.", error);
      }
      detach?.();
      layer.destroy();
    },
  };
}
