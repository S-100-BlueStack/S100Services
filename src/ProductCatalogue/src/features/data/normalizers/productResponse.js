import { normalizeProductExportMetadata } from "./productExportMetadata.js";
import { normalizeWorkUnitMetadata } from "./workUnitMetadata.js";
import { normalizeEncPackageStatus } from "../../dataSources/domain/encPackageStatus.js";
import { normalizeElectronicProductStatus } from "../../dataSources/domain/electronicProductStatus.js";
import { normalizePackageStatusMessage } from "../../dataSources/domain/encPackageStatusObservation.js";

const ENC_MEMBERS = [
  { key: "s101", field: "S101", specification: 1 },
  { key: "s57", field: "S57", specification: 0 },
];

// The current detail DTO uses catalogue specification strings, which may include
// a hyphen. Map only the two supported ENC member types, not generic export aliases.
const ENC_DETAIL_MEMBER_KEYS = new Map([
  ["S101", "s101"],
  ["S-101", "s101"],
  ["S57", "s57"],
  ["S-57", "s57"],
]);

export function normalizeElectronicProductResponse(data, requestedDatasetName) {
  const payload = findElectronicProductPayload(data);
  const product = payload && adaptCurrentProduct(payload, requestedDatasetName);

  if (!product) {
    return {};
  }
  const packagePayload = readFirstDefined(product, ["package", "Package"]);
  const packageStatus = normalizeEncPackageStatus(
    packagePayload
      ? readFirstDefined(packagePayload, ["status", "Status"])
      : product.packageStatusObservation?.status
  );
  const packageStatusObservation = packagePayload
    ? normalizePackageDetailStatus(packagePayload, packageStatus)
    : product.packageStatusObservation;
  return {
    ...(packageStatus !== undefined ? { packageStatus } : {}),
    ...(packageStatusObservation ? { packageStatusObservation } : {}),
    datasetName: readFirstDefined(product, ["datasetName", "DatasetName", "name", "Name"]),
    edition: readFirstDefined(product, ["edition", "Edition"]),
    update: readFirstDefined(product, ["update", "Update", "updateNumber", "UpdateNumber"]),
    issueDate: readFirstDefined(product, ["issueDate", "IssueDate"]),
    usageBand: readFirstDefined(product, ["usageBand", "UsageBand"]),
    aoi: readFirstDefined(product, ["aoi", "Aoi"]),
    status: readFirstDefined(product, ["status", "Status", "productState", "ProductState"]),
    displayScale: readFirstDefined(product, [
      "displayScale",
      "DisplayScale",
      "optimumDisplayScale",
      "OptimumDisplayScale",
    ]),
    errorMessage: readFirstDefined(product, ["errorMessage", "ErrorMessage"]),
    workUnitMetadata: normalizeWorkUnitMetadata(product, [
      { key: "s101", field: "s101" },
      { key: "s57", field: "s57" },
    ]),
    exportMetadata: normalizeProductExportMetadata(
      readFirstDefined(product, ["exports", "Exports"])
    ),
  };
}

// The API returns one package with independently owned members. Select the requested
// member for scalar values while retaining both members for Review and Analyze.
function adaptCurrentProduct(product, requestedDatasetName) {
  const members = product.Members ?? product.members;
  if (!Array.isArray(members)) return product;
  const read = (object, key) => object?.[key] ?? object?.[key[0].toLowerCase() + key.slice(1)];
  const source = read(product, "Name");
  const requested = requestedDatasetName ?? source;
  const selected = members.find(
    (member) => read(member, "DatasetName")?.toUpperCase() === requested?.toUpperCase()
  );
  if (!selected) return null;
  const normalized = {
    ...product,
    datasetName: read(selected, "DatasetName"),
    edition: read(selected, "CurrentEdition"),
    update: read(selected, "CurrentUpdate"),
    issueDate: read(selected, "IssueDate"),
    status: read(selected, "Status"),
    errorMessage: read(selected, "ErrorMessage"),
    exports: [],
  };
  const observations = {};
  for (const member of members) {
    const datasetName = read(member, "DatasetName");
    const specification = read(member, "ProductSpecification");
    const key = ENC_DETAIL_MEMBER_KEYS.get(specification);
    if (!key || !datasetName) continue;
    normalized[key] = {
      name: datasetName,
      edition: read(member, "CurrentEdition"),
      update: read(member, "CurrentUpdate"),
      issueDate: read(member, "IssueDate"),
    };
    observations[key] = {
      datasetName,
      status: normalizeElectronicProductStatus(read(member, "Status")),
      errorMessage: readStatusMessage(member),
    };
    if (read(member, "CandidateEdition") != null && !read(member, "Discarded")) {
      normalized.exports.push({
        type: specification,
        datasetName,
        edition: read(member, "CandidateEdition"),
        update: read(member, "CandidateUpdate"),
        status: read(member, "Status"),
        date: read(member, "UpdatedAtUtc"),
        errorMessage: read(member, "ErrorMessage"),
        validationArtifacts: bindCurrentMemberArtifacts(
          read(member, "ValidationArtifacts"),
          datasetName
        ),
      });
    }
  }
  if (observations.s101 && observations.s57) {
    const status = { 1: 0, 5: 5, 6: 3, 8: 8, 11: 2, 15: 4 }[read(product, "Status")];
    normalized.packageStatusObservation = {
      sourceDatasetName: source,
      status,
      errorMessage: readStatusMessage(product),
      members: observations,
    };
  }
  return normalized;
}

// ProductDetailMemberResponse owns links for its current candidate revision.
// Link DTOs omit the owner; carry the enclosing member's verified identity forward
// without guessing a revision ID or artifact kind from its filename.
function bindCurrentMemberArtifacts(artifacts, datasetName) {
  if (!Array.isArray(artifacts) || typeof datasetName !== "string" || !datasetName.trim()) {
    return [];
  }
  const owner = datasetName.trim().toUpperCase();
  return artifacts.flatMap((artifact) => {
    if (!artifact || typeof artifact !== "object" || Array.isArray(artifact)) return [];
    // Future DTOs may carry explicit ownership. Never overwrite conflicting evidence.
    const claimedOwners = [artifact.DatasetName, artifact.datasetName].filter(
      (value) => value != null
    );
    if (
      claimedOwners.some(
        (value) => typeof value !== "string" || value.trim().toUpperCase() !== owner
      )
    ) {
      return [];
    }
    return [{ ...artifact, datasetName }];
  });
}

function normalizePackageDetailStatus(payload, status) {
  if (typeof payload !== "object" || Array.isArray(payload)) return null;

  const layer = readFirstDefined(payload, ["layer", "Layer"]);
  if (layer !== undefined && layer !== 1 && layer !== "ENC") return null;

  const members = {};
  for (const { key, field, specification } of ENC_MEMBERS) {
    const member = readFirstDefined(payload, [key, field]);
    if (!member || typeof member !== "object" || Array.isArray(member)) continue;
    const observedSpecification = readFirstDefined(member, [
      "productSpecification",
      "ProductSpecification",
    ]);
    if (observedSpecification !== undefined && observedSpecification !== specification) {
      return null;
    }
    members[key] = {
      datasetName: readFirstDefined(member, ["datasetName", "DatasetName"]),
      status: normalizeElectronicProductStatus(readFirstDefined(member, ["status", "Status"])),
      errorMessage: readStatusMessage(member),
    };
  }
  return {
    sourceDatasetName: readFirstDefined(payload, ["sourceDatasetName", "SourceDatasetName"]),
    status,
    errorMessage: readStatusMessage(payload),
    members,
  };
}

function readStatusMessage(payload) {
  // A nullable message is evidence of clearing. An omitted field is no observation.
  const value = Object.hasOwn(payload, "errorMessage")
    ? payload.errorMessage
    : payload.ErrorMessage;
  return normalizePackageStatusMessage(value);
}

function findElectronicProductPayload(value) {
  if (!value) {
    return null;
  }
  if (Array.isArray(value)) {
    return value.map(findElectronicProductPayload).find(Boolean) ?? null;
  }
  if (typeof value !== "object") {
    return null;
  }
  if (hasProductPayloadShape(value)) {
    return value;
  }
  return (
    findElectronicProductPayload(value.data) ??
    findElectronicProductPayload(value.Data) ??
    findElectronicProductPayload(value.result) ??
    findElectronicProductPayload(value.Result) ??
    findElectronicProductPayload(value.product) ??
    findElectronicProductPayload(value.Product) ??
    findElectronicProductPayload(value.electronicProduct) ??
    findElectronicProductPayload(value.ElectronicProduct) ??
    findElectronicProductPayload(value.item) ??
    findElectronicProductPayload(value.Item) ??
    findElectronicProductPayload(value.value) ??
    findElectronicProductPayload(value.Value)
  );
}

function hasProductPayloadShape(value) {
  if (!value || typeof value !== "object") {
    return false;
  }
  return (
    Object.hasOwn(value, "datasetName") ||
    Object.hasOwn(value, "DatasetName") ||
    Object.hasOwn(value, "name") ||
    Object.hasOwn(value, "Name") ||
    Object.hasOwn(value, "status") ||
    Object.hasOwn(value, "Status") ||
    Object.hasOwn(value, "productState") ||
    Object.hasOwn(value, "ProductState")
  );
}

function readFirstDefined(source, keys) {
  for (const key of keys) {
    if (Object.hasOwn(source, key) && source[key] !== undefined && source[key] !== null) {
      return source[key];
    }
  }

  return undefined;
}
