import { sameGeometryValue } from "../../../shared/api/packageGeometryEditor.js";

export function createEditorGeometryDisplay({ ready, renderer, publish, onError }) {
  let alive = true;
  let available = false;
  let fitted = false;
  let generation = 0;
  let navigation = 0;
  let frame;
  let requested;

  const current = (version) => alive && version === generation;

  async function render() {
    if (!available || !alive || !frame || sameGeometryValue(frame, requested)) return;
    const target = frame;
    requested = target;
    const version = ++generation;
    const movement = ++navigation;
    const shouldApply = () => current(version);
    const shouldNavigate = () => shouldApply() && movement === navigation;
    renderer.stop();
    try {
      const prepared = await renderer.prepare(target.geometry, { shouldApply });
      if (!shouldApply()) return;
      publish(prepared, target);
      onError("");
      if (!fitted && !target.original && target.initialAoi && shouldNavigate()) {
        try {
          const aoi = sameGeometryValue(target.initialAoi, target.geometry.aoi)
            ? prepared
            : await renderer.prepare(
                { aoi: target.initialAoi, detailedGeometry: null },
                { shouldApply: shouldNavigate }
              );
          if (!shouldNavigate()) return;
          const moved = await renderer.focus(aoi, { shouldApply: shouldNavigate });
          if (shouldNavigate()) {
            if (moved) fitted = true;
            else requested = undefined;
          }
        } catch (error) {
          if (!shouldNavigate()) return;
          requested = undefined;
          onError(error.message);
        }
      }
    } catch (error) {
      if (!shouldApply()) return;
      requested = undefined;
      onError(error.message);
    }
  }

  void ready
    .then(() => {
      if (!alive) return;
      available = true;
      void render();
    })
    .catch((error) => {
      if (alive) onError(error.message);
    });

  return {
    show(next) {
      frame = next;
      void render();
    },
    async fit(geometry, positions) {
      if (!alive || !available) return;
      const movement = ++navigation;
      const fitFrame = frame;
      const shouldApply = () => alive && movement === navigation;
      // Explicit Fit can supersede an automatic Fit while the current draw
      // continues. It has no effect on the publication generation.
      renderer.stop();
      try {
        let moved;
        if (positions.length) {
          await renderer.focusCoordinates(positions);
          moved = true;
        } else {
          const prepared = await renderer.prepare(geometry, { shouldApply });
          if (shouldApply()) moved = await renderer.focus(prepared, { shouldApply });
        }
        if (shouldApply() && moved && !fitFrame?.original) fitted = true;
      } catch {
        if (shouldApply()) onError("The geometry could not be focused.");
      }
      if (shouldApply() && !fitted) requested = undefined;
    },
    destroy() {
      alive = false;
      generation++;
      renderer.stop();
    },
  };
}
