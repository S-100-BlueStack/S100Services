import { createLayer } from "../../map/core/layerFactory.js";
import {
  resolveCorrectionSymbol,
  WORK_UNIT_PACKAGE_STATUS_SYMBOLIZATION,
} from "../../map/symbology/correctionSymbolResolver.js";
import {
  createCompatibilityAnalyzeEntry,
  createProductContextLookup,
  createSourceAnalyzeEntry,
  registerAnalyzeGraphicProductContexts,
} from "./analyzeGraphicProductContext.js";

export async function createAnalyzeLayers(map, products, { onProgress, popupActions } = {}) {
  const ordinaryProducts = products.filter((product) => product.workUnit?.kind !== "package");
  const packageProducts = products.filter((product) => product.workUnit?.kind === "package");
  const compatibilityEntries = ordinaryProducts
    .map((product, index) => createCompatibilityAnalyzeEntry(product, index))
    .filter(Boolean);
  const sourceEntries = ordinaryProducts
    .map((product, index) => createSourceAnalyzeEntry(product, index))
    .filter(Boolean);
  const definitions = [];

  addGeometryDefinition(definitions, compatibilityEntries, {
    id: "analyze-products",
    title: "Analyze products",
  });
  for (const product of packageProducts) {
    const entry = createPackageEntry(product);
    if (!entry) continue;
    addGeometryDefinition(definitions, [entry], {
      id: `analyze-package:${product.workUnit.identityKey}`,
      title: product.datasetName,
      appAnalyzeWorkUnitKey: product.workUnit.identityKey,
      symbolization: WORK_UNIT_PACKAGE_STATUS_SYMBOLIZATION,
    });
  }

  if (sourceEntries.length > 0) {
    const productContextByIdentityKey = createProductContextLookup(sourceEntries);
    const registrableEntries = getRegistrableEntries(sourceEntries, productContextByIdentityKey);
    if (registrableEntries.length > 0) {
      definitions.push({
        id: "analyze-source-products",
        title: "Analyze source products",
        type: "graphics",
        dataFormat: "geojson",
        data: {
          type: "FeatureCollection",
          features: registrableEntries.map((entry) => entry.feature),
        },
        productContextByIdentityKey,
      });
    }
  }

  const layers = [];
  try {
    for (const [index, definition] of definitions.entries()) {
      // Aggregate each layer's progress into the single initial loading session.
      // Reporting raw per-layer fractions would make the bar jump backwards.
      const reportLayerProgress = onProgress
        ? ({ progress, stage, layerTitle }) =>
            onProgress({
              progress:
                (index + Math.min(1, Math.max(0, Number(progress) || 0))) / definitions.length,
              stage,
              layerTitle,
            })
        : undefined;
      const layer = await createLayer(
        map,
        {
          ...definition,
          popupReadOnly: true,
          ...(popupActions ? { popupReadOnlyActions: popupActions } : {}),
        },
        { onProgress: reportLayerProgress }
      );
      if (layer) {
        layer.appAnalyzeWorkUnitKey = definition.appAnalyzeWorkUnitKey ?? null;
        registerAnalyzeGraphicProductContexts(layer, definition.productContextByIdentityKey);
        layers.push(layer);
      }
    }
  } catch (error) {
    for (const layer of layers) map.remove(layer);
    throw error;
  }
  return layers;
}

function getRegistrableEntries(entries, productContextByIdentityKey) {
  return entries.filter((entry) => {
    const identityKey = entry?.productContext?.identityKey;
    return productContextByIdentityKey.get(identityKey) === entry.productContext;
  });
}

function addGeometryDefinition(definitions, entries, identity) {
  if (!entries.length) return;
  const productContextByIdentityKey = createProductContextLookup(entries);
  const registrableEntries = getRegistrableEntries(entries, productContextByIdentityKey);
  if (!registrableEntries.length) return;
  definitions.push({
    ...identity,
    type: "graphics",
    dataFormat: "esri-json",
    data: { features: registrableEntries.map((entry) => entry.feature) },
    productContextByIdentityKey,
  });
}

function createPackageEntry(product) {
  const entry = createCompatibilityAnalyzeEntry(product, 0);
  if (!entry) return null;
  // The Product detail provides the authoritative Package status. Keep member
  // states as metadata, but never derive map colors from candidate status.
  if (product.packageDetail) entry.feature.attributes.packageId = product.packageDetail.packageId;
  entry.feature.attributes.workUnitStatus = product.workUnitStatus ?? {
    packageStatus: product.packageStatus,
    members: product.members.map((member) => ({
      key: member.memberKey,
      datasetName: member.datasetName,
      status: member.memberStatusObservation?.status,
      errorMessage: member.memberStatusObservation?.errorMessage,
    })),
  };
  // The shared popup table reads source-member details from the graphic.
  // Keep these display fields tied to validated Analyze member identities;
  // they do not grant any package mutation capability.
  const members = product.workUnit.members ?? [];
  entry.feature.attributes.workUnitMetadata = {
    members: Object.fromEntries(
      product.members
        .filter((member) =>
          members.some(
            (declared) =>
              declared.key === member.memberKey &&
              declared.datasetName?.trim().toUpperCase() ===
                member.datasetName?.trim().toUpperCase()
          )
        )
        .map((member) => [
          member.memberKey,
          {
            ...(product.packageDetail
              ? { productId: members.find((m) => m.key === member.memberKey).productId }
              : {}),
            datasetName: member.datasetName,
            edition: member.edition,
            update: member.update,
            issueDate: member.issueDate,
          },
        ])
    ),
  };
  return entry;
}

// A status change must not close the selected popup or retire its job observer.
// Prepare the complete batch before changing any live Graphic.
export function updatePackageGraphics(layers, previous, products) {
  const updates = [];
  for (const product of products) {
    const key = product.workUnit.identityKey;
    const old = previous.find((item) => item.workUnit?.identityKey === key);
    const layer = layers.find((item) => item.appAnalyzeWorkUnitKey === key);
    const graphics = layer?.graphics?.toArray?.() ?? layer?.graphics;
    const sameBoundary =
      old?.aoiGeometry === product.aoiGeometry ||
      JSON.stringify(old?.aoiGeometry) === JSON.stringify(product.aoiGeometry);
    if (!old?.packageDetail || !sameBoundary || graphics?.length !== 1) return false;
    const graphic = graphics[0];
    const entry = createPackageEntry(product);
    if (
      !entry ||
      graphic.attributes.productIdentityKey !== product.productContext.identityKey ||
      graphic.attributes.packageId !== product.packageDetail.packageId
    )
      return false;
    const attributes = { ...graphic.attributes, ...entry.feature.attributes };
    const symbol = resolveCorrectionSymbol({
      attributes,
      geometry: graphic.geometry,
      symbolization: WORK_UNIT_PACKAGE_STATUS_SYMBOLIZATION,
    });
    updates.push(() => {
      graphic.attributes = attributes;
      graphic.symbol = symbol;
      registerAnalyzeGraphicProductContexts(layer, createProductContextLookup([entry]));
    });
  }
  for (const update of updates) update();
  return true;
}
