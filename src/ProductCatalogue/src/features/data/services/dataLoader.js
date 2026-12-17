import { dataLayerSources } from "../config/dataLayerSources.js";
import { loadCapabilities } from "../stores/capabilityStore.js";

export async function loadAppData() {
  await loadCapabilities();

  const layers = await Promise.all(
    dataLayerSources.map(async (source) => {
      const { fetch, ...layerConfig } = source;
      const data = await fetch();

      return {
        ...layerConfig,
        data,
      };
    })
  );
  return { layers };
}
