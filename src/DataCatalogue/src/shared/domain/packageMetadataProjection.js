import { isDescriptionSnapshot, sameDescriptionSnapshot } from "./packageDescriptions.js";

const DISPLAY_FIELDS = ["title", "sourceId", "references", "publication", "severity"];

export function mergePackageMetadata(item, confirmed) {
  const values = Object.fromEntries(DISPLAY_FIELDS.map((field) => [field, confirmed[field]]));
  return {
    ...item,
    ...values,
    lastUpdatedUtc: confirmed.lastUpdatedUtc,
    ...(Object.hasOwn(confirmed, "descriptionEntries")
      ? {
          descriptionEntries: confirmed.descriptionEntries,
          descriptionProjection: confirmed.descriptionProjection,
          details: confirmed.details,
        }
      : {}),
    ...(Object.hasOwn(confirmed, "editContext") ? { editContext: confirmed.editContext } : {}),
    type: confirmed.type,
    ...(Object.hasOwn(confirmed, "metadataValues")
      ? { metadataValues: confirmed.metadataValues }
      : {}),
  };
}

function sameDescriptionProjection(left, right) {
  if (isDescriptionSnapshot(left) && isDescriptionSnapshot(right)) {
    return sameDescriptionSnapshot(left, right);
  }
  return JSON.stringify(left) === JSON.stringify(right);
}

export function samePackageMetadata(left, right) {
  return (
    DISPLAY_FIELDS.every((field) => left[field] === right[field]) &&
    JSON.stringify(left.metadataValues) === JSON.stringify(right.metadataValues) &&
    sameDescriptionSnapshot(left.descriptionEntries, right.descriptionEntries) &&
    sameDescriptionProjection(left.descriptionProjection, right.descriptionProjection)
  );
}

function sameMetadataProjection(left, right) {
  return left.lastUpdatedUtc === right.lastUpdatedUtc && samePackageMetadata(left, right);
}

// One guard per catalogue consumer. Reads begun before an accepted receipt
// cannot publish through the enclosing list generation.
export function createPackageMetadataGuard() {
  const guards = new Map();

  function confirm(item) {
    guards.set(item.id, { confirmed: item, issued: 0, accepted: 0 });
  }

  function beginAuthoritativeRead(id) {
    const guard = guards.get(id);
    if (!guard) return undefined;
    const order = ++guard.issued;

    // The selection owns this reference until it settles. If reconciliation
    // retires the guard, an outstanding selection can still use its latest detail.
    return (item, { authoritative = true } = {}) => {
      if (item.id !== id) return;
      const activeGuard = guards.get(id);
      if (activeGuard && activeGuard !== guard) return activeGuard.confirmed;
      if (!authoritative || order <= guard.accepted) return guard.confirmed;
      if (activeGuard) {
        guard.accepted = order;
        guard.confirmed = item;
      }
    };
  }

  return {
    confirm,
    beginAuthoritativeRead,
    pending: (id) => guards.has(id),
    async reconcile(item, { signal, read, authoritative = false, reuse = false } = {}) {
      const guard = guards.get(item.id);
      if (!guard) return { item };
      if (reuse) return { item: mergePackageMetadata(item, guard.confirmed) };
      const order = ++guard.issued;
      let current;
      try {
        current = authoritative ? item : await read(item.id, { signal });
        signal?.throwIfAborted();
        if (current?.id !== item.id) throw new Error("Package metadata identity changed.");
      } catch (error) {
        signal?.throwIfAborted();
        return {
          item: mergePackageMetadata(item, (guards.get(item.id) ?? guard).confirmed),
          error,
        };
      }

      const latest = guards.get(item.id);
      if (latest && latest !== guard) return { item: mergePackageMetadata(item, latest.confirmed) };
      if (order < guard.accepted) return { item: mergePackageMetadata(item, guard.confirmed) };
      guard.accepted = order;
      guard.confirmed = current;
      // Exact field and wire timestamp agreement with a detail read made
      // after the list. A timestamp comparison alone cannot establish order.
      if (!authoritative && latest === guard && sameMetadataProjection(item, current)) {
        guards.delete(item.id);
      }
      return { item: mergePackageMetadata(item, current), current };
    },
  };
}

export function mergeJobPackageMetadata(job, item) {
  const { editContext: _editorContext, ...updated } = mergePackageMetadata(job, item);
  return {
    ...updated,
    packageTitle: item.title,
    title: `${job.shortId || job.name} · ${item.title}`,
  };
}
