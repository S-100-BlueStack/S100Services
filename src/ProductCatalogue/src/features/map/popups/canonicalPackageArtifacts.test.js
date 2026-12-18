import assert from "node:assert/strict";
import test from "node:test";
import { createCanonicalPackageArtifacts } from "./canonicalPackageArtifacts.js";
import { fetchCandidateArtifacts } from "../../data/api/productArtifactApi.js";

const settled = () => new Promise((resolve) => setImmediate(resolve));
const id = (n) => `00000000-0000-0000-0000-${String(n).padStart(12, "0")}`;
const member = {
  productId: id(1),
  datasetName: "PRIMARY",
  productSpecification: "S-101",
  candidateId: id(2),
  status: "Exported",
  validationPassed: null,
};
const artifact = (candidateId) => ({
  id: id(9),
  candidateId,
  datasetName: "PRIMARY",
});

test("canonical artifact API uses the exact Product endpoint and a cancellable read", async () => {
  const signal = new AbortController().signal;
  const calls = [];
  const result = await fetchCandidateArtifacts("A/B", {
    signal,
    get: async (...args) => {
      calls.push(args);
      return [];
    },
  });
  assert.deepEqual(result, []);
  assert.equal(calls[0][0], "products/A%2FB/artifacts");
  assert.equal(calls[0][2].signal, signal);
  assert.equal(calls[0][2].cache, "no-store");
});

test("candidate observation filters past files and deduplicates unchanged detail", async () => {
  const reads = [];
  const session = createCanonicalPackageArtifacts({
    isCurrent: () => true,
    onChange() {},
    load: async (name) => {
      reads.push(name);
      return [artifact(id(2)), artifact(id(3))];
    },
  });
  session.observe([member]);
  session.observe([member]);
  await settled();
  assert.deepEqual(session.projection()[0].artifacts, [artifact(id(2))]);
  session.observe([member]);
  assert.deepEqual(reads, ["PRIMARY"]);
  session.observe([{ ...member, status: "ReadyForDistribution", validationPassed: true }]);
  await settled();
  assert.equal(reads.length, 2);
  session.observe([{ ...member, candidateId: null }]);
  assert.deepEqual(session.projection(), []);
  session.destroy();
});

test("candidate replacement and disposal suppress late files and abort obsolete requests", async () => {
  const reads = [];
  let changes = 0;
  const session = createCanonicalPackageArtifacts({
    isCurrent: () => true,
    onChange: () => changes++,
    load: (_name, { signal }) => {
      const deferred = Promise.withResolvers();
      reads.push({ ...deferred, signal });
      return deferred.promise;
    },
  });
  session.observe([member]);
  session.observe([{ ...member, candidateId: id(3) }]);
  assert.equal(reads[0].signal.aborted, true);
  reads[0].resolve([artifact(id(2))]);
  await settled();
  assert.equal(changes, 0);
  assert.equal(session.projection()[0].state, "loading");
  session.destroy();
  assert.equal(reads[1].signal.aborted, true);
  reads[1].resolve([artifact(id(3))]);
  await settled();
  assert.equal(changes, 0);
  assert.deepEqual(session.projection(), []);
});

test("unavailable list remains distinct from empty and retries on verified detail", async () => {
  let calls = 0;
  const session = createCanonicalPackageArtifacts({
    isCurrent: () => true,
    onChange() {},
    load: async () => {
      if (++calls === 1) throw new Error("unavailable");
      return [];
    },
  });
  session.observe([member]);
  await settled();
  assert.equal(session.projection()[0].state, "unavailable");
  session.observe([member]);
  await settled();
  assert.equal(session.projection()[0].state, "ready");
  assert.deepEqual(session.projection()[0].artifacts, []);
  session.observe(null);
  assert.deepEqual(session.projection(), []);
  session.destroy();
});
