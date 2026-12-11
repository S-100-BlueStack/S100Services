import { PACKAGE_METADATA_BATCH_LIMIT } from "../../../shared/api/catalogueService.js";

// The Package list is a bounded metadata optimization, not a replacement for
// authoritative Workspace membership or for targeted reads in large catalogues.
const BULK_MIN_MEMBERS = 12;
const BULK_MAX_ITEMS = 200;
const BULK_MAX_OVERFETCH = 4;
const GUARDED_DETAIL_CONCURRENCY = 6;
const BATCH_CONCURRENCY = 2;

export async function loadLivePackageMetadata(
  catalogue,
  packageIds,
  { signal, metadataGuard } = {}
) {
  const ids = [...new Set(packageIds)];
  if (!ids.length) return new Map();
  signal?.throwIfAborted();

  if (
    ids.length >= BULK_MIN_MEMBERS &&
    ids.length <= BULK_MAX_ITEMS &&
    typeof catalogue.packages === "function"
  ) {
    // A one-item probe avoids downloading hundreds of unrelated descriptions
    // when the current catalogue cannot be efficiently covered by one page.
    const probe = await catalogue.packages({
      page: 0,
      pageSize: 1,
      hasPipeline: true,
      signal,
    });
    signal?.throwIfAborted();
    if (probe.page !== 0 || probe.items.length !== Math.min(probe.total, 1)) {
      throw new Error("Package summary paging returned an inconsistent first page.");
    }

    const maxItems = Math.min(BULK_MAX_ITEMS, ids.length * BULK_MAX_OVERFETCH);
    if (probe.total >= ids.length && probe.total <= maxItems) {
      const page = await catalogue.packages({
        page: 0,
        pageSize: probe.total,
        hasPipeline: true,
        signal,
      });
      signal?.throwIfAborted();
      if (page.page !== 0 || page.total !== probe.total || page.items.length !== page.total) {
        // Concurrent catalogue changes must not publish a partially joined view.
        return loadTargetedPackages(catalogue, ids, signal, metadataGuard);
      }
      const listed = new Map();
      for (const item of page.items) {
        if (!item?.id || listed.has(item.id)) {
          throw new Error("Package summary list returned an invalid or duplicate identifier.");
        }
        listed.set(item.id, item);
      }
      if (ids.every((id) => listed.has(id))) {
        const packages = new Map(ids.map((id) => [id, listed.get(id)]));
        if (metadataGuard) {
          const guarded = ids.filter(metadataGuard.pending);
          let index = 0;
          await Promise.all(
            Array.from(
              { length: Math.min(GUARDED_DETAIL_CONCURRENCY, guarded.length) },
              async () => {
                while (index < guarded.length) {
                  signal?.throwIfAborted();
                  const id = guarded[index++];
                  const { item, error } = await metadataGuard.reconcile(listed.get(id), {
                    signal,
                    read: catalogue.package,
                  });
                  if (error)
                    throw new Error("Could not verify changed Package metadata. Retry Packages.", {
                      cause: error,
                    });
                  packages.set(id, item);
                }
              }
            )
          );
        }
        signal?.throwIfAborted();
        return packages;
      }
      // The subscription projection may lag Workspace membership; do not mix
      // partial projection data and targeted Package detail reads.
    }
  }
  return loadTargetedPackages(catalogue, ids, signal, metadataGuard);
}

async function loadTargetedPackages(catalogue, ids, signal, metadataGuard) {
  signal?.throwIfAborted();
  if (ids.length === 1) {
    const [id] = ids;
    const read = metadataGuard?.beginMetadataRead(ids);
    try {
      const item = await catalogue.package(id, { signal });
      signal?.throwIfAborted();
      if (item?.id !== id) {
        throw new Error("Package identity does not match the Workspace member.");
      }
      return new Map([[id, read ? read.reconcile(item) : item]]);
    } finally {
      read?.dispose();
    }
  }

  const failed = new AbortController();
  const batchSignal = signal ? AbortSignal.any([signal, failed.signal]) : failed.signal;
  const results = [];
  let offset = 0;
  try {
    await Promise.all(
      Array.from({ length: BATCH_CONCURRENCY }, async () => {
        while (offset < ids.length && !batchSignal.aborted) {
          const start = offset;
          offset += PACKAGE_METADATA_BATCH_LIMIT;
          const batch = ids.slice(start, offset);
          const result = { read: metadataGuard?.beginMetadataRead(batch) };
          results[start / PACKAGE_METADATA_BATCH_LIMIT] = result;
          try {
            const response = await catalogue.packageMetadataBatch(batch, { signal: batchSignal });
            batchSignal.throwIfAborted();
            if (response.missingPackageIds.length) {
              throw new Error(
                "Could not load metadata for all Workspace Packages. Retry Packages."
              );
            }
            result.items = response.items;
          } catch (error) {
            batchSignal.throwIfAborted();
            failed.abort(error);
            throw error;
          }
        }
      })
    );
    batchSignal.throwIfAborted();
    // A validated batch cannot update any guard until every batch has succeeded.
    const packages = new Map();
    for (const { items, read } of results) {
      for (const item of items) {
        packages.set(item.id, read ? read.reconcile(item) : item);
      }
    }
    return packages;
  } finally {
    for (const { read } of results) read?.dispose();
  }
}
