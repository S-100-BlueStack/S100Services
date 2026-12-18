import { fetchCandidateArtifacts } from "../../data/api/productArtifactApi.js";

// Owns only the read-side files for the currently verified candidates.
export function createCanonicalPackageArtifacts({
  isCurrent,
  onChange,
  load = fetchCandidateArtifacts,
}) {
  const members = new Map();
  let disposed = false;
  let order = [];
  const current = () => !disposed && isCurrent();

  function remove(key) {
    members.get(key)?.controller.abort();
    members.delete(key);
  }

  function clear() {
    for (const key of members.keys()) remove(key);
  }

  function observe(observation, { refresh = false } = {}) {
    if (!current()) return;
    const active = (observation ?? []).filter((member) => member.candidateId);
    order = active.map((member) => member.productId);
    const keys = new Set(order);
    for (const key of members.keys()) {
      if (!keys.has(key)) remove(key);
    }
    for (const member of active) {
      const key = member.productId;
      const signature = JSON.stringify(member);
      const previous = members.get(key);
      if (!refresh && previous?.signature === signature && previous.state !== "unavailable")
        continue;
      remove(key);
      const controller = new AbortController();
      const entry = { member, signature, controller, state: "loading", artifacts: [] };
      members.set(key, entry);
      void read(key, entry);
    }
  }

  async function read(key, entry) {
    const owns = () => current() && members.get(key) === entry;
    try {
      const artifacts = await load(entry.member.datasetName, { signal: entry.controller.signal });
      if (!owns()) return;
      entry.artifacts = artifacts.filter(
        (artifact) => artifact.candidateId.toLowerCase() === entry.member.candidateId.toLowerCase()
      );
      entry.state = "ready";
    } catch {
      if (!owns()) return;
      entry.state = "unavailable";
    }
    onChange();
  }

  return {
    observe,
    retain(sourceMembers) {
      for (const [key, { member }] of members) {
        if (
          !sourceMembers.some(
            (item) => item.productId === key && item.datasetName === member.datasetName
          )
        )
          remove(key);
      }
      order = order.filter((key) => members.has(key));
    },
    projection: () =>
      current()
        ? order.map((key) => {
            const { member, state, artifacts } = members.get(key);
            return { member, state, artifacts };
          })
        : [],
    destroy() {
      disposed = true;
      clear();
      order = [];
    },
  };
}
