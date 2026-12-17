import { readBathymetricSurfaceFootprint } from "./bathymetricSurfaceAoi.js";
import {
  lifecyclePackageStatus,
  lifecycleProductStatus,
  packageLifecycleLabel,
} from "../domain/packageLifecycle.js";

const guid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;

function isIdentity(value) {
  return typeof value === "string" && guid.test(value) && !/^0{8}(?:-0{4}){3}-0{12}$/.test(value);
}

function isName(value) {
  return typeof value === "string" && value.trim() === value && value.length > 0;
}

function isVersion(value) {
  return Number.isInteger(value) && value >= 0;
}

export function normalizePackageMapEntry(pkg, source, requestedName) {
  if (
    !isIdentity(pkg?.packageId) ||
    !isName(pkg.packageName) ||
    (requestedName && pkg.packageName.toUpperCase() !== requestedName.toUpperCase()) ||
    typeof pkg.held !== "boolean" ||
    typeof pkg.catalogueConflict !== "boolean" ||
    typeof pkg.status !== "string" ||
    !Array.isArray(pkg.products)
  ) {
    throw new Error("Invalid package map identity or lifecycle.");
  }

  const metadata = {};
  const members = [];
  const ids = new Set();
  const names = new Set();
  let primary;
  for (const product of pkg.products) {
    const declaration = source.workUnit.members.find(
      ({ key }) =>
        source.normalizer.packageMembers[key]?.wireSpecification === product?.productSpecification
    );
    if (
      !declaration ||
      Object.hasOwn(metadata, declaration.key) ||
      !isIdentity(product.productId) ||
      ids.has(product.productId.toLowerCase()) ||
      !isName(product.datasetName) ||
      names.has(product.datasetName.toUpperCase()) ||
      !isVersion(product.publishedEdition) ||
      !isVersion(product.publishedUpdate) ||
      typeof product.status !== "string"
    ) {
      throw new Error("Invalid or ambiguous package map member.");
    }
    const isPrimary = declaration.key === source.workUnit.primaryMemberKey;
    if (isPrimary !== (product.datasetName === pkg.packageName)) {
      throw new Error("Contradictory package map membership.");
    }
    if (isPrimary) primary = product;
    ids.add(product.productId.toLowerCase());
    names.add(product.datasetName.toUpperCase());
    metadata[declaration.key] = {
      datasetName: product.datasetName,
      productId: product.productId,
      edition: product.publishedEdition,
      update: product.publishedUpdate,
    };
    members.push({
      key: declaration.key,
      datasetName: product.datasetName,
      status: lifecycleProductStatus(product.status),
      lifecycleStatus: product.status,
    });
  }
  if (!primary) throw new Error("Missing primary package map member.");
  members.sort(
    (a, b) =>
      source.workUnit.members.findIndex(({ key }) => key === a.key) -
      source.workUnit.members.findIndex(({ key }) => key === b.key)
  );

  const workUnitStatus = {
    lifecycleStatus: pkg.status,
    held: pkg.held,
    catalogueConflict: pkg.catalogueConflict,
    packageStatus: lifecyclePackageStatus(pkg.status, pkg.held),
    members,
  };
  return {
    primary,
    attributes: {
      packageId: pkg.packageId,
      edition: primary.publishedEdition,
      update: primary.publishedUpdate,
      // Header-only sources retain their neutral map footprint.
      status: source.normalizer.packageStatusOnly
        ? undefined
        : lifecycleProductStatus(primary.status),
      ...(source.normalizer.packageStatusOnly
        ? {
            packageLifecycleLabel: packageLifecycleLabel(workUnitStatus),
            candidateEdition: readCandidateEdition(primary, pkg.packageId),
          }
        : {}),
      workUnitStatus,
      workUnitMetadata: { members: metadata },
      errorMessage: null,
    },
  };
}

function readCandidateEdition(product, packageId) {
  const candidate = product.currentCandidate;
  if (candidate == null) return null;
  if (
    !isIdentity(candidate.candidateId) ||
    candidate.productId !== product.productId ||
    candidate.packageId !== packageId ||
    !isVersion(candidate.edition) ||
    candidate.edition === 0
  ) {
    throw new Error("Invalid current candidate identity or edition.");
  }
  return candidate.edition;
}

export function readPackageMapFeatures(payload, source) {
  if (!Array.isArray(payload)) throw new Error("Invalid package map response.");
  const packageIds = new Set();
  const productIds = new Set();
  const names = new Set();
  return payload.map((pkg) => {
    const { primary, attributes } = normalizePackageMapEntry(pkg, source);
    if (packageIds.has(pkg.packageId.toLowerCase()))
      throw new Error("Duplicate package map identity.");
    packageIds.add(pkg.packageId.toLowerCase());
    for (const product of pkg.products) {
      const id = product.productId.toLowerCase();
      const name = product.datasetName.toUpperCase();
      if (productIds.has(id) || names.has(name)) throw new Error("Duplicate product map identity.");
      productIds.add(id);
      names.add(name);
    }
    const geometry =
      source.normalizer.geometry === "wgs84-rectangle"
        ? readBathymetricSurfaceFootprint(primary.aoi)
        : typeof primary.aoi === "string"
          ? JSON.parse(primary.aoi)
          : null;
    if (!Array.isArray(geometry?.rings) || !geometry.rings.length) {
      throw new Error("Invalid package map geometry.");
    }
    return {
      type: "Feature",
      geometry,
      properties: {
        ...attributes,
        datasetName: primary.datasetName,
        productKey: source.normalizer.uppercaseProductKey
          ? primary.datasetName.toUpperCase()
          : primary.datasetName,
        productSpecification: source.normalizer.specification,
        displayScale: primary.optimumDisplayScale ?? undefined,
        usageBand: primary.specificUsage ?? undefined,
      },
    };
  });
}
