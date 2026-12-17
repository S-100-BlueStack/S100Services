import { normalizePackageMapEntry, readPackageMapFeatures } from "./packageMapNormalizer.js";
import { readBathymetricSurfaceAoiFeatures } from "./bathymetricSurfaceAoi.js";
import { normalizeWorkUnitMetadata } from "../../data/normalizers/workUnitMetadata.js";
import { normalizeElectronicProductStatus } from "../domain/electronicProductStatus.js";
import { normalizeEncPackageStatus } from "../domain/encPackageStatus.js";
import { normalizePackageStatusMessage } from "../domain/encPackageStatusObservation.js";
import {
  assertUniqueProductIdentities,
  createSourceAwareProductIdentity,
  resolveStableProductKey,
  serializeProductIdentity,
} from "../domain/productIdentity.js";

// Main Map uses its own transport; targeted workspace AOIs retain their existing contract.
export function normalizeMapSourcePayload(rawPayload, source) {
  return source?.loader?.contract === "package-map"
    ? normalizeEsriFeatures(readPackageMapFeatures(rawPayload, source), source)
    : normalizeDataSourcePayload(rawPayload, source);
}

export function normalizeDataSourcePayload(rawPayload, source) {
  if (source?.normalizer?.type === "electronic-aoi") {
    return normalizeElectronicAois(rawPayload, source);
  }
  if (source?.normalizer?.type === "bathymetric-surface-aoi") {
    return normalizeEsriFeatures(readBathymetricSurfaceAoiFeatures(rawPayload), source);
  }
  if (source?.normalizer?.type !== "geojson-products") {
    throw new Error(
      `Unsupported normalizer type for data source "${source?.label ?? source?.id ?? "unknown"}".`
    );
  }

  const features = readGeoJsonFeatures(rawPayload, source);
  const identities = [];
  const normalizedFeatures = features.map((feature, featureIndex) => {
    const productKey = resolveStableProductKey(feature, source.identityStrategy, {
      sourceId: source.id,
      sourceLabel: source.label,
      featureIndex,
    });
    const identity = createSourceAwareProductIdentity(source.id, productKey);
    const productIdentityKey = serializeProductIdentity(identity);
    const rawProperties = readProperties(feature);
    const datasetName = resolveDatasetName({
      rawProperties,
      productKey,
      featureIndex,
      source,
    });

    identities.push(identity);
    return {
      ...feature,
      type: "Feature",
      properties: compactUndefinedValues({
        ...rawProperties,
        sourceId: source.id,
        sourceLabel: source.label,
        productType: source.productType,
        productKey,
        productIdentityKey,
        featureKey: productIdentityKey,
        datasetName,
        edition: readFirstDefined(rawProperties, ["edition"]),
        update: readFirstDefined(rawProperties, ["update"]),
        status: readFirstDefined(rawProperties, ["status", "productState"]),
        displayScale: readFirstDefined(rawProperties, ["displayScale"]),
      }),
    };
  });

  assertUniqueProductIdentities(identities, {
    sourceId: source.id,
    sourceLabel: source.label,
  });

  const data = {
    ...(isFeatureCollection(rawPayload) ? rawPayload : {}),
    type: "FeatureCollection",
    features: normalizedFeatures,
  };
  const layerDefinitions = Array.isArray(source.layerDefinitions) ? source.layerDefinitions : [];
  if (layerDefinitions.length === 0) {
    throw new Error(`Data source "${source.label}" does not define any runtime layers.`);
  }

  return {
    sourceId: source.id,
    identities,
    products: normalizedFeatures.map((feature) => feature.properties),
    layers: layerDefinitions.map((definition) => ({
      layerId: definition.id,
      data,
    })),
  };
}

function resolveDatasetName({ rawProperties, productKey, featureIndex, source }) {
  const rawDatasetName =
    normalizeText(readFirstDefined(rawProperties, ["datasetName", "productName", "name"])) ??
    productKey;
  const strategy = source?.normalizer?.datasetNameStrategy;

  if (!strategy) {
    return rawDatasetName;
  }

  const identitySeed = stripDevelopmentDisplaySuffix(rawDatasetName ?? productKey);
  switch (strategy.type) {
    case "replace-leading-product-code":
      return replaceLeadingProductCode(identitySeed, productKey, strategy, featureIndex);
    case "synthetic-prefix":
      return createSyntheticDatasetName(identitySeed ?? productKey, strategy.prefix, featureIndex);
    default:
      throw new Error(
        `Unsupported dataset name strategy "${strategy.type ?? "unknown"}" for data source "${
          source?.label ?? source?.id ?? "unknown"
        }".`
      );
  }
}

function replaceLeadingProductCode(identitySeed, productKey, strategy, featureIndex) {
  const productCode = normalizeText(strategy.productCode);
  if (!productCode) {
    throw new Error("A replace-leading-product-code strategy requires productCode.");
  }

  if (/^\d{3}/.test(identitySeed ?? "")) {
    return `${productCode}${identitySeed.slice(3)}`;
  }

  return createSyntheticDatasetName(
    productKey,
    normalizeText(strategy.fallbackPrefix) ?? `${productCode}-MOCK`,
    featureIndex
  );
}

function createSyntheticDatasetName(value, prefix, featureIndex) {
  const normalizedPrefix = normalizeText(prefix);
  if (!normalizedPrefix) {
    throw new Error("A synthetic-prefix dataset name strategy requires prefix.");
  }

  const token = createSyntheticDatasetToken(value) ?? String(featureIndex + 1).padStart(4, "0");
  return `${normalizedPrefix}-${token}`;
}

function createSyntheticDatasetToken(value) {
  const normalized = stripDevelopmentDisplaySuffix(normalizeText(value));
  if (!normalized) {
    return null;
  }

  const token = normalized
    .normalize("NFKD")
    .replace(/[^A-Za-z0-9]+/g, "-")
    .replace(/^-+|-+$/g, "")
    .toUpperCase();
  return token || null;
}

function stripDevelopmentDisplaySuffix(value) {
  const normalized = normalizeText(value);
  if (!normalized) {
    return null;
  }

  // The legacy Development fixtures used parenthesized source labels for visual
  // disambiguation. Dataset identity must stay independent of those UI labels.
  return normalized.replace(/\s+\((?:S-?102|Paper Charts)\)\s*$/i, "").trim();
}

function readGeoJsonFeatures(rawPayload, source) {
  if (Array.isArray(rawPayload)) {
    return rawPayload;
  }

  if (Array.isArray(rawPayload?.features)) {
    return rawPayload.features;
  }

  const sourceLabel = source?.label ?? source?.id ?? "unknown";
  throw new Error(
    `Data source "${sourceLabel}" returned an invalid GeoJSON payload. ` +
      "Expected a FeatureCollection."
  );
}

function isFeatureCollection(value) {
  return value?.type === "FeatureCollection" && Array.isArray(value.features);
}

function readProperties(feature) {
  const properties = feature?.properties ?? feature?.attributes ?? {};
  return properties && typeof properties === "object" ? properties : {};
}

function readFirstDefined(source, names, { includeNull = false } = {}) {
  const normalizedNames = new Set(names.map(normalizePropertyName));

  for (const [name, value] of Object.entries(source ?? {})) {
    if (
      normalizedNames.has(normalizePropertyName(name)) &&
      value !== undefined &&
      (includeNull || value !== null)
    ) {
      return value;
    }
  }

  return undefined;
}

function normalizePropertyName(value) {
  return String(value ?? "")
    .trim()
    .replace(/[_\-\s]/g, "")
    .toLowerCase();
}

function compactUndefinedValues(source) {
  return Object.fromEntries(Object.entries(source).filter(([, value]) => value !== undefined));
}

function normalizeText(value) {
  const normalized = String(value ?? "").trim();
  return normalized || null;
}

function normalizeElectronicAois(payload, source) {
  if (!Array.isArray(payload)) throw new Error(`${source.label} returned an invalid AOI response.`);
  const features = payload.map((item) => {
    const raw = item?.Attributes ?? item?.attributes;
    const datasetName = normalizeText(raw?.DatasetName ?? raw?.datasetName);
    if (!datasetName) throw new Error(`${source.label} returned an AOI without dataset identity.`);
    const value = item.Geometry ?? item.geometry;
    const geometry = typeof value === "string" ? JSON.parse(value) : value;
    if (
      !geometry ||
      (!Array.isArray(geometry.rings) &&
        !Array.isArray(geometry.paths) &&
        !(Number.isFinite(geometry.x) && Number.isFinite(geometry.y)))
    ) {
      throw new Error(`${source.label} returned invalid Esri geometry.`);
    }
    return {
      type: "Feature",
      geometry,
      properties: {
        datasetName,
        productKey: datasetName,
        productSpecification: source.normalizer.specification,
        status:
          normalizeElectronicProductStatus(raw.Status ?? raw.status) ?? raw.Status ?? raw.status,
        workUnitStatus: normalizeElectronicPackage(raw, source, datasetName),
        hasActivePackage: readActivePackagePresence(raw),
        workUnitMetadata:
          source.workUnit?.kind === "package" && source.normalizer?.packageMembers
            ? normalizeWorkUnitMetadata(
                readFirstDefined(raw, ["package"]),
                source.workUnit.members.map(({ key }) => ({
                  key,
                  field: source.normalizer.packageMembers[key]?.field ?? key,
                })),
                { aoi: true }
              )
            : undefined,
        displayScale: raw.DisplayScale ?? raw.displayScale,
        usageBand: raw.UsageBand ?? raw.usageBand,
        errorMessage: raw.ErrorMessage ?? raw.errorMessage,
      },
    };
  });
  return normalizeEsriFeatures(features, source);
}

function normalizeEsriFeatures(features, source) {
  const result = normalizeDataSourcePayload(
    { type: "FeatureCollection", features },
    { ...source, normalizer: { type: "geojson-products" } }
  );
  return {
    ...result,
    layers: result.layers.map((layer) => ({
      ...layer,
      data: {
        features: layer.data.features.map((feature) => ({
          geometry: feature.geometry,
          attributes: feature.properties,
        })),
      },
    })),
  };
}

function normalizeElectronicPackage(attributes, source, datasetName) {
  if (source.workUnit?.kind !== "package" || !source.normalizer?.packageMembers) return undefined;
  const pkg = readFirstDefined(attributes, ["package"]);
  if (!pkg || typeof pkg !== "object" || Array.isArray(pkg)) return undefined;

  const sourceDatasetName = normalizeText(readFirstDefined(pkg, ["sourceDatasetName"]));
  const layer = readFirstDefined(pkg, ["layer"]);
  if (
    (sourceDatasetName && sourceDatasetName !== datasetName) ||
    (layer !== undefined && layer !== 1 && layer !== "ENC")
  ) {
    throw new Error(`${source.label} returned contradictory package identity.`);
  }

  const members = (source.workUnit.members ?? []).flatMap((declaration) => {
    const transport = source.normalizer.packageMembers[declaration.key];
    const member = transport
      ? readFirstDefined(pkg, [transport.field], { includeNull: true })
      : undefined;
    // An explicit null secondary member is a valid S-101-only package, not an incomplete response.
    if (member === null && declaration.key !== source.workUnit.primaryMemberKey) return [];
    const memberDatasetName = normalizeText(readFirstDefined(member, ["datasetName"]));
    const specification = readFirstDefined(member, ["productSpecification"]);
    if (
      (declaration.key === source.workUnit.primaryMemberKey &&
        memberDatasetName &&
        memberDatasetName !== datasetName) ||
      (declaration.key !== source.workUnit.primaryMemberKey && memberDatasetName === datasetName) ||
      (specification !== undefined && specification !== transport?.specification)
    ) {
      throw new Error(`${source.label} returned contradictory package member identity.`);
    }
    return [
      {
        key: declaration.key,
        datasetName: memberDatasetName,
        status: normalizeElectronicProductStatus(readFirstDefined(member, ["status"])),
        errorMessage: readPackageStatusMessage(member),
      },
    ];
  });

  // Package.Status is authoritative even when a member track is incomplete.
  // Preserve truthful partial member state for display; targeted mutations still
  // reject incomplete membership before publication.
  const errorMessage = readPackageStatusMessage(pkg);
  return {
    packageStatus: normalizeEncPackageStatus(readFirstDefined(pkg, ["status"])),
    ...(errorMessage !== undefined ? { errorMessage } : {}),
    workflowStatus: normalizeElectronicProductStatus(readFirstDefined(attributes, ["status"])),
    members,
  };
}

function readPackageStatusMessage(payload) {
  return normalizePackageStatusMessage(
    readFirstDefined(payload, ["errorMessage"], { includeNull: true })
  );
}

// The targeted endpoint returns the same AOI status attributes without geometry.
// Require a complete, coherent package projection before publishing any member state.
export function normalizeTargetedElectronicStatus(payload, source, requestedDatasetName) {
  if (source?.targetedStatus?.type === "package-detail") {
    return normalizePackageMapEntry(payload, source, requestedDatasetName).attributes;
  }
  if (source?.normalizer?.type !== "electronic-aoi" || source?.workUnit?.kind !== "package") {
    throw new Error("The source does not support targeted package status.");
  }
  const datasetName = normalizeText(readFirstDefined(payload, ["datasetName"]));
  const requested = normalizeText(requestedDatasetName);
  if (!requested || datasetName?.toUpperCase() !== requested.toUpperCase()) {
    throw new Error("Targeted package status returned a different Product identity.");
  }
  const status = normalizeElectronicProductStatus(readFirstDefined(payload, ["status"]));
  const workUnitStatus = normalizeElectronicPackage(payload, source, datasetName);
  const hasActivePackage = readActivePackagePresence(payload);
  const pkg = readFirstDefined(payload, ["package"]);
  const workUnitMetadata = normalizeWorkUnitMetadata(
    pkg,
    source.workUnit.members.map(({ key }) => ({
      key,
      field: source.normalizer.packageMembers[key]?.field ?? key,
    })),
    { aoi: true }
  );
  const names = workUnitMetadata.members ?? {};
  const requiredMembers = source.workUnit.members.filter(
    ({ key }) =>
      key === source.workUnit.primaryMemberKey ||
      readFirstDefined(pkg, [source.normalizer.packageMembers[key]?.field ?? key], {
        includeNull: true,
      }) !== null
  );
  if (
    status === undefined ||
    !workUnitStatus ||
    typeof hasActivePackage !== "boolean" ||
    workUnitStatus.members.length !== requiredMembers.length ||
    workUnitStatus.members.some((member) => !member.datasetName || member.status === undefined) ||
    requiredMembers.some(({ key }) => !names[key]?.datasetName) ||
    names[source.workUnit.primaryMemberKey]?.datasetName?.toUpperCase() !==
      datasetName.toUpperCase()
  ) {
    throw new Error("Targeted package status is incomplete or invalid.");
  }
  for (const member of workUnitStatus.members) {
    if (names[member.key]?.datasetName?.toUpperCase() !== member.datasetName.toUpperCase()) {
      throw new Error("Targeted package status has inconsistent member identities.");
    }
  }
  return {
    status,
    workUnitStatus,
    workUnitMetadata,
    hasActivePackage,
    errorMessage: readFirstDefined(payload, ["errorMessage"]) ?? null,
  };
}

function readActivePackagePresence(attributes) {
  const pkg = readFirstDefined(attributes, ["package"]);
  const value = readFirstDefined(pkg, ["hasActivePackage"]);
  return typeof value === "boolean" ? value : undefined;
}
