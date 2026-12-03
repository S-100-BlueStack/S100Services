import {
  getProductCollectionSnapshot,
  subscribeProductCollection,
} from "../../productCollection/state/productCollectionStore.js";
import {
  createCommittedProductResolver,
  createMainMapProductNavigation,
} from "./mainMapProductNavigation.js";

export function bindMainMapProductNavigation({
  view,
  filterService,
  productSearchIndex,
  registry,
  controller,
  mapAdapter,
  onBegin,
  warn,
}) {
  const navigation = createMainMapProductNavigation({
    view,
    isGraphicAllowed: filterService.matchesGraphic,
    onBegin,
    warn,
  });
  const { resolveSearch, resolveCollection } = createCommittedProductResolver({
    productSearchIndex,
    registry,
    controller,
    mapAdapter,
  });
  let pendingCollection = null;
  const requestedSources = new Map(
    controller.getStates().map(({ source, state }) => [source.id, state.requestedEnabled])
  );

  const unsubscribe = [
    filterService.subscribe(navigation.cancelPending),
    controller.subscribe((states) => {
      for (const { source, state } of states) {
        if (requestedSources.get(source.id) !== state.requestedEnabled) {
          requestedSources.set(source.id, state.requestedEnabled);
          navigation.cancelPending();
        }
      }
    }),
    subscribeProductCollection(({ items }) => {
      if (
        pendingCollection?.intent.isPending() &&
        !items.some(({ id }) => id === pendingCollection.itemId)
      ) {
        navigation.cancel("collection");
      }
    }),
    productSearchIndex.subscribe(() => {
      if (
        pendingCollection?.intent.isPending() &&
        !resolveCollection(getItem(pendingCollection.itemId))
      ) {
        navigation.cancel("collection");
      }
    }),
  ];

  function getItem(itemId) {
    return getProductCollectionSnapshot().items.find(({ id }) => id === itemId);
  }

  return {
    ...navigation,
    resolveSearch,
    async locate(itemId) {
      const intent = navigation.begin("collection");
      const selection = { intent, itemId };
      pendingCollection = selection;
      try {
        await intent.select(() => resolveCollection(getItem(itemId)));
      } finally {
        if (pendingCollection === selection) pendingCollection = null;
      }
    },
    destroy() {
      navigation.destroy();
      unsubscribe.forEach((remove) => remove());
    },
  };
}
