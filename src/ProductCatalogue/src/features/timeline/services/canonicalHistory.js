import { isWorkspaceAvailableDataSource } from "../../dataSources/config/dataSourceRegistry.js";
import { apiGet } from "../../../shared/api/apiClient.js";
import { fetchCandidateArtifacts } from "../../data/api/productArtifactApi.js";
import { normalizePackageMapEntry } from "../../dataSources/services/packageMapNormalizer.js";
import { fetchCanonicalProductHistory } from "../api/canonicalProductHistory.js";

function check(condition) {
  if (!condition) throw new Error("Package membership could not be verified. Reopen History.");
}

export async function loadCanonicalHistory(
  datasetName,
  {
    source,
    attributes,
    registry,
    assertCurrent,
    signal,
    get = apiGet,
    files = fetchCandidateArtifacts,
  }
) {
  const { packageId, workUnitMetadata } = attributes;
  check(
    registry.byId.get(source.id) === source && source.targetedStatus?.type === "package-detail"
  );
  check(workUnitMetadata?.members && source.workUnit?.kind === "package");
  const declarations = source.workUnit.members;
  check(
    Object.keys(workUnitMetadata.members).every((key) => declarations.some((m) => m.key === key))
  );
  const signature = (members) =>
    JSON.stringify(
      declarations.map(({ key }) => [key, members[key]?.productId, members[key]?.datasetName])
    );
  const expected = signature(workUnitMetadata.members);
  const verify = async () => {
    assertCurrent();
    const detail = await get(
      `packages/${encodeURIComponent(datasetName)}`,
      "Package membership could not be loaded.",
      { signal, timeoutMs: 15000, cache: "no-store" }
    );
    assertCurrent();
    const { attributes: current } = normalizePackageMapEntry(detail, source, datasetName);
    const members = current.workUnitMetadata.members;
    check(current.packageId === packageId && signature(members) === expected);
    return members;
  };
  const membership = await verify();
  const active = declarations.filter(({ key }) => membership[key]);
  for (const member of active) {
    const definition = registry.byId.get(member.sourceId);
    const config = definition?.contentConfiguration?.history;
    check(isWorkspaceAvailableDataSource(definition));
    check(config?.visible && config.implemented && config.loaderId === "electronic-history");
  }
  const members = await Promise.all(
    active.map(async (member) => {
      const { datasetName: name, productId } = membership[member.key];
      const info = { ...member, datasetName: name };
      try {
        const history = await fetchCanonicalProductHistory(name, {
          productId,
          get,
          signal,
          specification: source.normalizer.packageMembers[member.key].wireSpecification,
        });
        assertCurrent();
        const definition = registry.byId.get(member.sourceId);
        const { internalValidation: validation, icEncReports } = definition.contentConfiguration;
        const allowReports =
          definition.capabilities?.icEncReports === true &&
          icEncReports?.visible &&
          icEncReports.implemented &&
          icEncReports.loaderId === "electronic-artifacts";
        if (
          history.attempts.length &&
          validation?.visible &&
          validation.implemented &&
          validation.loaderId === "electronic-artifacts"
        ) {
          try {
            const byId = new Map(history.attempts.map((a) => [a.candidateId, a]));
            for (const file of await files(name, { get, signal })) {
              if (file.kind === "IcEncReport" && (!allowReports || file.datasetName !== name))
                continue;
              byId.get(file.candidateId.toLowerCase())?.files.push(file);
            }
          } catch {
            history.warnings.push("Historical artifacts could not be loaded.");
          }
        }
        return { ...info, history, error: null };
      } catch (error) {
        assertCurrent();
        return {
          ...info,
          history: null,
          error: error.message || "Product History could not be loaded.",
        };
      }
    })
  );
  // A membership reassignment during the parallel reads invalidates the entire result.
  await verify();
  return { datasetName, workUnit: source.workUnit, members };
}
