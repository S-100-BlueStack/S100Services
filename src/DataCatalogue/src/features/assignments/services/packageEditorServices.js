import {
  createPackageMetadataGuard,
  mergePackageMetadata,
  samePackageMetadata,
} from "../../../shared/domain/packageMetadataProjection.js";

export function createPackageEditorServices(catalogue, request) {
  const guard = createPackageMetadataGuard();
  const read = (id, { signal, forDisplay = false } = {}) =>
    request(
      "Package edit context",
      (options) => catalogue.packageEditContext(id, { ...options, forDisplay }),
      signal
    );

  return {
    read,
    ...(typeof catalogue.packageGeometryEditContext === "function" &&
    typeof catalogue.savePackageGeometryEdit === "function"
      ? {
          readGeometry: (id, { signal, original } = {}) =>
            request(
              "Package geometry edit context",
              (options) => catalogue.packageGeometryEditContext(id, { ...options, original }),
              signal
            ),
          saveGeometry: (base, operations) =>
            request("Package geometry edit", (options) =>
              catalogue.savePackageGeometryEdit(base, operations, options)
            ),
        }
      : {}),
    async readSelection(id, options) {
      const accept = guard.beginAuthoritativeRead(id);
      const item = await read(id, { ...options, forDisplay: true });
      // Display fallback may populate a new selection, but cannot supersede a
      // confirmed edit while the authoritative guard is active.
      return {
        item,
        acceptMetadata:
          accept && (() => accept(item, { authoritative: Boolean(item.editContext) })),
      };
    },
    save: (item, changes) =>
      request("Package edit", (options) => catalogue.savePackageEdit(item, changes, options)),
    confirm: guard.confirm,
    isGuarded: guard.pending,
    async reconcilePage(result, { signal, selected, reuse } = {}) {
      let current = null;
      let error = null;
      const items = [...result.items];
      // The server still owns the rows, order and count. Only guarded IDs
      // already on this page and the current selection are candidates.
      let index = 0;
      await Promise.all(
        Array.from({ length: Math.min(4, items.length) }, async () => {
          while (index < items.length) {
            signal?.throwIfAborted();
            const position = index++;
            const item = items[position];
            if (guard.pending(item.id)) {
              const reconciled = await guard.reconcile(item, {
                signal,
                read,
                reuse: reuse === item.id,
              });
              items[position] = { ...reconciled.item, type: item.type };
              if (item.id === selected?.id) current = reconciled.current ?? current;
              error ??= reconciled.error;
            } else if (
              item.id === selected?.id &&
              selected.editContext &&
              !samePackageMetadata(item, selected)
            ) {
              try {
                current = await read(item.id, { signal });
                items[position] = { ...mergePackageMetadata(item, current), type: item.type };
              } catch (failure) {
                signal?.throwIfAborted();
                items[position] = { ...mergePackageMetadata(item, selected), type: item.type };
                error ??= failure;
              }
            }
          }
        })
      );
      return { result: { ...result, items }, current, error };
    },
  };
}
