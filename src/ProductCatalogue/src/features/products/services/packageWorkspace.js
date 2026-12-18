import { apiGet } from "../../../shared/api/apiClient.js";
import {
  createDataSourceRegistry,
  isWorkspaceAvailableDataSource,
} from "../../dataSources/config/dataSourceRegistry.js";
import { normalizePackageMapEntry } from "../../dataSources/services/packageMapNormalizer.js";
import {
  lifecycleLabel,
  packageLifecycleLabel,
} from "../../dataSources/domain/packageLifecycle.js";
import { fetchCandidateArtifacts } from "../../data/api/productArtifactApi.js";
import { fetchCanonicalProductHistory } from "../../timeline/api/canonicalProductHistory.js";
import { createWorkspaceProductService } from "./workspaceProductService.js";
import { createWorkspaceProductContext } from "../domain/productContext.js";
import { partitionValidationArtifacts } from "../domain/validationArtifactKinds.js";
import { validId } from "../domain/schedulerJob.js";

const key = (name) => name.trim().toUpperCase();
const options = { cache: "no-store", timeoutMs: 15000 };

function check(condition) {
  if (!condition)
    throw new Error("Package identity changed or could not be verified. Refresh the workspace.");
}

// Scope the catalogue and exact boundary cache to one route. Detail and file
// responses must never acquire the lifetime of the picker catalogue.
export function createPackageWorkspace({
  registry = createDataSourceRegistry(),
  get = apiGet,
  geometry = false,
} = {}) {
  let index;

  async function buildIndex() {
    const packages = new Map();
    const providers = createWorkspaceProductService({
      registry,
      loadTargetedProduct: null,
      loadCompatibilityCatalog: async () => {
        const owners = registry.definitions.filter(
          (source) =>
            isWorkspaceAvailableDataSource(source) &&
            source.targetedStatus?.type === "package-detail" &&
            source.loader?.contract === "package-map" &&
            source.workUnit?.kind === "package"
        );
        const names = [];
        const packageIds = new Set();
        const productIds = new Set();
        for (const source of owners) {
          const payload = await get(source.loader.path, source.loader.errorMessage, options);
          check(Array.isArray(payload));
          for (const item of payload) {
            // Map rectangles are neither identity evidence nor the exact Analyze boundary.
            const { attributes, primary } = normalizePackageMapEntry(item, source);
            const properties = {
              ...attributes,
              datasetName: primary.datasetName,
              usageBand: primary.specificUsage,
            };
            const id = item.packageId.toLowerCase();
            check(!packageIds.has(id));
            packageIds.add(id);
            const metadata = properties.workUnitMetadata.members;
            const members = source.workUnit.members
              .filter((member) => metadata[member.key])
              .map((member) => ({
                ...member,
                ...metadata[member.key],
                specification: source.normalizer.packageMembers[member.key].wireSpecification,
              }));
            const entry = { source, properties, members };
            for (const member of members) {
              const productId = member.productId.toLowerCase();
              check(!packages.has(key(member.datasetName)) && !productIds.has(productId));
              productIds.add(productId);
              packages.set(key(member.datasetName), entry);
              names.push(member.datasetName);
            }
          }
        }
        return names;
      },
    });
    const catalog = await providers.loadCatalog();
    return { providers, catalog, packages };
  }

  function current() {
    if (!index) {
      const pending = buildIndex();
      index = pending;
      pending.catch(() => {
        if (index === pending) index = null;
      });
    }
    return index;
  }

  async function resolveWorkUnit(requestedDatasetName) {
    try {
      const pending = current();
      const snapshot = await pending;
      const resolved = await snapshot.providers.resolveProduct(requestedDatasetName);
      check(pending === index);
      if (resolved.status !== "resolved") return resolved;
      const entry = snapshot.packages.get(key(requestedDatasetName));
      if (!entry) return resolved;
      const { source, properties, members } = entry;
      const datasetName = properties.datasetName;
      const definitions = members.map((m) => registry.byId.get(m.sourceId));
      const assertCurrent = () => {
        check(pending === index && registry.byId.get(source.id) === source);
        members.forEach((member, i) => {
          const definition = definitions[i];
          check(
            isWorkspaceAvailableDataSource(definition) &&
              registry.byId.get(member.sourceId) === definition &&
              definition.normalizer.specification === member.specification.replace("-", "") &&
              (definition === source || definition.workspace.workUnitSourceId === source.id)
          );
        });
      };
      assertCurrent();
      for (const m of members) {
        check((await snapshot.providers.resolveProduct(m.datasetName)).status === "resolved");
      }
      let boundary;
      if (geometry) {
        entry.boundary ??= get(
          `products/${encodeURIComponent(datasetName)}/aoi`,
          "Package boundary unavailable.",
          options
        );
        try {
          boundary = await entry.boundary;
          check(Array.isArray(boundary?.rings) && boundary.rings.length > 0);
        } catch (error) {
          entry.boundary = null;
          throw error;
        }
      }
      assertCurrent();
      const memberProducts = members.map((member, i) => {
        const definition = definitions[i];
        return createWorkspaceProductContext({
          sourceId: definition.id,
          sourceLabel: definition.label,
          productType: definition.productType,
          productKey: member.datasetName,
          datasetName: member.datasetName,
          workUnit: definition.workUnit,
          capabilities: definition.capabilities,
          contentConfiguration: definition.contentConfiguration,
          exportConfiguration: definition.exportConfiguration,
          data: {
            geometry: boundary,
            attributes: {
              ...properties,
              ...member,
              productKey: member.datasetName,
              productSpecification: definition.normalizer.specification,
              status: properties.workUnitStatus.members.find((m) => m.key === member.key).status,
            },
          },
        });
      });
      const workUnit = {
        kind: "package",
        primaryMemberKey: source.workUnit.primaryMemberKey,
        members,
        identityKey: JSON.stringify([
          "package",
          source.id,
          properties.packageId,
          ...members.map((member) => member.productId),
        ]),
      };
      return {
        status: "resolved",
        requestedDatasetName,
        datasetName,
        workUnit,
        memberProducts,
        product: memberProducts[0],
        assertCurrent,
        loadPackage: () => loadContent(entry, memberProducts, get, assertCurrent),
      };
    } catch (error) {
      return { status: "failed", requestedDatasetName, product: null, error: error.message };
    }
  }

  async function fetchFreshness(names) {
    if (!names.length) return [];
    const { packages } = await current();
    const reads = new Map();
    for (const name of names) {
      const entry = packages.get(key(name));
      if (entry) reads.set(entry, null);
    }
    // Bound traffic for large collections. One failed read must not starve other Packages.
    const queue = [...reads.keys()];
    async function worker() {
      while (queue.length) {
        const entry = queue.shift();
        try {
          const { detail } = await readDetail(entry, get);
          reads.set(entry, JSON.stringify(detail));
        } catch {
          reads.set(entry, null);
        }
      }
    }
    await Promise.all(Array.from({ length: Math.min(4, queue.length) }, worker));
    return names.map((datasetName) => {
      const revision = reads.get(packages.get(key(datasetName))) ?? null;
      return { datasetName, revision, available: revision !== null };
    });
  }

  return {
    catalog: async () => (await current()).catalog,
    invalidate() {
      index = null;
    },
    resolveWorkUnit,
    fetchFreshness,
  };
}

async function readDetail({ properties, source, members }, get) {
  const name = properties.datasetName;
  const detail = await get(
    `packages/${encodeURIComponent(name)}`,
    "Package detail unavailable.",
    options
  );
  const { attributes } = normalizePackageMapEntry(detail, source, name);
  check(detail.packageId === properties.packageId && detail.products.length === members.length);
  const candidates = new Set();
  for (const m of members) {
    const product = detail.products.find((p) => p.productId === m.productId);
    check(
      product &&
        product.datasetName === m.datasetName &&
        product.productSpecification === m.specification &&
        Object.hasOwn(product, "currentCandidate")
    );
    const c = product.currentCandidate;
    if (c === null) continue;
    check(
      validId(c?.candidateId) &&
        !candidates.has(c.candidateId.toLowerCase()) &&
        c.productId === product.productId &&
        c.packageId === detail.packageId &&
        Number.isSafeInteger(c.edition) &&
        c.edition >= 0 &&
        Number.isSafeInteger(c.update) &&
        c.update >= 0
    );
    candidates.add(c.candidateId.toLowerCase());
  }
  return { detail, attributes };
}

function supports(context, type, loader) {
  const config = context.contentConfiguration?.[type];
  return (
    context.capabilities[type] === true &&
    config?.visible &&
    config.implemented &&
    config.loaderId === loader
  );
}

async function loadMember(member, context, get) {
  const { datasetName, productId, specification } = member;
  const validation = supports(context, "internalValidation", "electronic-artifacts");
  const reports = supports(context, "icEncReports", "electronic-artifacts");
  check(supports(context, "history", "electronic-history"));
  const [events, artifacts] = await Promise.allSettled([
    fetchCanonicalProductHistory(datasetName, { productId, specification, get }),
    validation || reports ? fetchCandidateArtifacts(datasetName, { get }) : [],
  ]);
  const history = events.value ?? null;
  const files = (artifacts.value ?? []).filter(
    (file) =>
      file.datasetName === datasetName && (file.kind === "IcEncReport" ? reports : validation)
  );
  for (const file of files) {
    file.productSpecificationLabel = specification;
    file.productSpecification = specification;
  }
  const attempts = new Map(history?.attempts.map((a) => [a.candidateId, a]) ?? []);
  for (const file of files) attempts.get(file.candidateId.toLowerCase())?.files.push(file);
  return {
    history,
    files,
    historyError: events.status === "rejected" ? "Product history could not be loaded." : null,
    artifactError:
      artifacts.status === "rejected" ? "Product artifacts could not be loaded." : null,
  };
}

async function loadContent(entry, contexts, get, assertCurrent) {
  assertCurrent();
  const content = await Promise.all(entry.members.map((m, i) => loadMember(m, contexts[i], get)));
  assertCurrent();
  // Recheck the map identity after the independently loaded member responses.
  const { attributes, detail } = await readDetail(entry, get);
  assertCurrent();
  const candidateOwners = new Map();
  const artifactIds = new Set();
  const members = entry.members.map((m, i) => {
    const p = detail.products.find((product) => product.productId === m.productId);
    const c = p.currentCandidate;
    const { history, files, historyError, artifactError } = content[i];
    // Candidate and artifact GUIDs cannot be shared between members.
    const claims = [...(history?.attempts ?? []), ...files, ...(c ? [c] : [])];
    for (const claim of claims) {
      const id = claim.candidateId.toLowerCase();
      check(!candidateOwners.has(id) || candidateOwners.get(id) === p.productId);
      candidateOwners.set(id, p.productId);
    }
    for (const file of files) {
      check(!artifactIds.has(file.id.toLowerCase()));
      artifactIds.add(file.id.toLowerCase());
    }
    const currentId = c?.candidateId.toLowerCase();
    const currentFiles = files.filter((file) => file.candidateId.toLowerCase() === currentId);
    const attempt = history?.attempts.find((row) => row.candidateId === currentId);
    if (attempt) {
      check(
        attempt.packageId === detail.packageId.toLowerCase() &&
          attempt.edition === c.edition &&
          attempt.update === c.update
      );
    }
    const partition = partitionValidationArtifacts(currentFiles);
    const status = attributes.workUnitStatus.members.find((row) => row.key === m.key);
    return {
      datasetName: p.datasetName,
      productContext: contexts[i],
      memberKey: m.key,
      memberLabel: m.label,
      productSpecification: m.specification,
      sourceId: m.sourceId,
      memberStatusObservation: status,
      status: status.status,
      lifecycleLabel: lifecycleLabel(p.status),
      edition: c?.edition ?? p.publishedEdition,
      update: c?.update ?? p.publishedUpdate,
      usageBand: entry.properties.usageBand,
      history,
      historyError,
      artifactError,
      validationArtifacts: partition.internalValidation,
      icEncArtifacts: partition.icEncReports,
      // History normally owns the download group. A failed or delayed History
      // read must not hide verified current files such as an exchange set.
      extraDownloads: attempt ? [] : partition.unknown,
    };
  });
  return {
    members,
    packageDetail: detail,
    workUnitStatus: attributes.workUnitStatus,
    async readPackageDetail() {
      assertCurrent();
      const result = await readDetail(entry, get);
      assertCurrent();
      return result.detail;
    },
    displayPackageStatus: attributes.workUnitStatus.packageStatus,
    packageLabel: packageLifecycleLabel(attributes.workUnitStatus),
  };
}
