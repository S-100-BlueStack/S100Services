export function bindPackageEditorBackdrop(dialog, allowClose) {
  let pointer;
  function outside(event) {
    if (event.target !== dialog) return false;
    const rect = dialog.getBoundingClientRect();
    return (
      event.clientX < rect.left ||
      event.clientX >= rect.right ||
      event.clientY < rect.top ||
      event.clientY >= rect.bottom
    );
  }

  dialog.addEventListener(
    "pointerdown",
    (event) => {
      if (event.isPrimary && event.button === 0 && outside(event)) {
        pointer = { id: event.pointerId, x: event.clientX, y: event.clientY };
        // Preserve the focused field if the close confirmation is declined.
        event.preventDefault();
      } else {
        pointer = undefined;
      }
    },
    { capture: true }
  );
  dialog.addEventListener(
    "pointerup",
    (event) => {
      const intentional =
        pointer?.id === event.pointerId &&
        event.button === 0 &&
        outside(event) &&
        Math.hypot(event.clientX - pointer.x, event.clientY - pointer.y) <= 8;
      pointer = undefined;
      if (intentional) {
        event.preventDefault();
        allowClose();
      }
    },
    { capture: true }
  );
  const reset = () => {
    pointer = undefined;
  };
  dialog.addEventListener("pointercancel", reset, { capture: true });
  dialog.addEventListener("close", reset);
}
