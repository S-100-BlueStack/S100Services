import assert from "node:assert/strict";
import test from "node:test";
import { setImmediate as flush } from "node:timers/promises";
import { createCatalogueService } from "../../../shared/api/catalogueService.js";
import { createMainMapActorProfiles } from "./createMainMapActorProfiles.js";

const eventId = (id) => `00000000-0000-4000-8000-${String(id).padStart(12, "0")}`;
const compiler = "GST\\B123456";

function row(id, actor = compiler) {
  return {
    packageId: `package-${id}`,
    eventId: eventId(id),
    actor,
    isVisible: () => true,
    showProfile(profile) {
      this.profile = profile;
    },
  };
}

function fixture() {
  const calls = [];
  let time = 0;
  const profiles = createMainMapActorProfiles(
    (packageId, event, { actor, signal }) =>
      new Promise((resolve, reject) => {
        calls.push({ packageId, event, actor, signal, resolve, reject });
      }),
    { now: () => time }
  );
  return {
    calls,
    profiles,
    advance(delta) {
      time += delta;
    },
  };
}

test("Main Map consumers share requests and cancel independently", async () => {
  const { calls, profiles } = fixture();
  const first = row(1);
  const same = row(2, compiler.toLowerCase());
  const otherDomain = row(3, "OTHER\\B123456");
  const invalid = row(4, "B123456");
  const legacy = { ...row(5), eventId: undefined };
  profiles.setVisibleCompilers([first, same, otherDomain, invalid, legacy]);
  assert.equal(calls.length, 0, "The list renders before any directory calls");
  await flush();
  assert.deepEqual(
    calls.map(({ event }) => event),
    [first.eventId, otherDomain.eventId]
  );

  const history = new AbortController();
  const feedback = new AbortController();
  const historyRead = profiles.read(same.packageId, same.eventId, {
    actor: same.actor,
    signal: history.signal,
  });
  const feedbackRead = profiles.read(first.packageId, first.eventId, {
    actor: first.actor,
    signal: feedback.signal,
  });
  history.abort();
  profiles.setVisibleCompilers([]);
  await flush();
  assert.equal(await historyRead, null);
  assert.equal(calls.length, 2);
  assert.equal(calls[0].signal.aborted, false, "Feedback still subscribes");
  assert.equal(calls[1].signal.aborted, true, "No view still needs the other compiler");

  const partial = { displayName: null, photoSrc: "data:image/jpeg;base64,/9j/AA==" };
  calls[0].resolve(partial);
  calls[1].resolve({ displayName: "Late result" });
  assert.equal(await feedbackRead, partial);
  assert.equal(profiles.getProfile(otherDomain.actor), undefined);
  assert.equal(first.profile, undefined, "Removed list rows never receive results");
  profiles.setVisibleCompilers([first, same, legacy]);
  await flush();
  assert.equal(first.profile, partial);
  assert.equal(same.profile, partial);
  assert.equal(legacy.profile, partial, "An older backend row can reuse validated evidence");
  assert.equal(calls.length, 2);
  profiles.destroy();
});

test("An event-specific failure permits a second visible event for the same compiler", async () => {
  const { calls, profiles, advance } = fixture();
  const invalid = row(1);
  const alternative = row(2);
  profiles.setVisibleCompilers([invalid, alternative]);
  await flush();
  assert.equal(calls.length, 1);
  calls[0].reject(new Error("Event could not provide a profile"));
  await flush();
  assert.deepEqual(
    calls.map(({ event }) => event),
    [invalid.eventId, alternative.eventId]
  );
  calls[1].resolve(null);
  await flush();

  profiles.setVisibleCompilers([row(1), row(2)]);
  await flush();
  assert.equal(calls.length, 2, "Unchanged references do not retry during the failure TTL");
  advance(120_000);
  profiles.setVisibleCompilers([invalid, alternative]);
  await flush();
  assert.equal(calls.length, 3);
  const data = { displayName: "Recovered compiler" };
  calls[2].resolve(data);
  await flush();
  assert.equal(invalid.profile, data);
  assert.equal(alternative.profile, data);
  assert.equal(calls.length, 3);
  advance(30 * 60_000);
  assert.equal(profiles.getProfile(compiler), undefined);
  profiles.destroy();
});

test("Cancelled transport retains its slot and can be retried after it settles", async () => {
  const { calls, profiles } = fixture();
  const rows = Array.from({ length: 10 }, (_, index) => row(index + 1, `GST\\B${index}`));
  profiles.setVisibleCompilers(rows);
  await flush();
  assert.equal(calls.length, 4);
  profiles.setVisibleCompilers([]);
  await flush();
  assert.ok(calls.every(({ signal }) => signal.aborted));
  profiles.setVisibleCompilers(rows.slice(0, 1));
  await flush();
  assert.equal(calls.length, 4);
  calls[0].resolve({ displayName: "Discarded" });
  await flush();
  assert.equal(calls.length, 5);
  assert.equal(rows[0].profile, undefined);
  assert.equal(calls[4].event, rows[0].eventId);
  profiles.destroy();
  assert.ok(calls.every(({ signal }) => signal.aborted));
  calls[4].resolve({ displayName: "After disposal" });
  await flush();
  assert.equal(rows[0].profile, undefined);
  assert.equal(profiles.getProfile(rows[0].actor), undefined);
});

test("Positive and event failure caches evict at their bounds", async () => {
  const calls = [];
  const profiles = createMainMapActorProfiles(async (packageId, event, { actor }) => {
    calls.push(event);
    return actor.startsWith("OK") ? { displayName: actor } : null;
  });
  for (const prefix of ["OK", "MISS"]) {
    for (let index = 1; index <= 257; index++) {
      const current = row(index, `${prefix}\\B${index}`);
      await profiles.read(current.packageId, current.eventId, { actor: current.actor });
    }
  }
  assert.equal(profiles.getProfile("OK\\B1"), undefined);
  assert.deepEqual(profiles.getProfile("OK\\B2"), { displayName: "OK\\B2" });
  const evicted = row(1, "MISS\\B1");
  const cached = row(257, "MISS\\B257");
  await profiles.read(cached.packageId, cached.eventId, { actor: cached.actor });
  assert.equal(calls.length, 514);
  await profiles.read(evicted.packageId, evicted.eventId, { actor: evicted.actor });
  assert.equal(calls.length, 515);
  profiles.destroy();
});

test("An explicit refresh retries an unavailable event in the same pool", async () => {
  const { calls, profiles } = fixture();
  const current = row(1);
  profiles.setVisibleCompilers([current]);
  await flush();
  calls[0].resolve(null);
  await flush();
  assert.equal(await profiles.read(current.packageId, current.eventId, { actor: compiler }), null);
  assert.equal(calls.length, 1);

  const retry = profiles.read(current.packageId, current.eventId, { actor: compiler, retry: true });
  await flush();
  assert.equal(calls.length, 2);
  calls[1].resolve({ displayName: "From History refresh" });
  assert.equal((await retry).displayName, "From History refresh");
  await flush();
  assert.equal(current.profile.displayName, "From History refresh");
  profiles.destroy();
});

test("An already mounted compiler row can revalidate expired evidence when reopened", async () => {
  const { calls, profiles, advance } = fixture();
  const current = row(1);
  profiles.setVisibleCompilers([current]);
  await flush();
  calls[0].resolve({ displayName: "Original display name" });
  await flush();
  assert.equal(current.profile.displayName, "Original display name");
  profiles.setVisibleCompilers([]);
  advance(30 * 60_000);
  profiles.setVisibleCompilers([current]);
  await flush();
  assert.equal(current.profile, null);
  assert.equal(calls.length, 2);
  calls[1].resolve({ displayName: "Updated display name" });
  await flush();
  assert.equal(current.profile.displayName, "Updated display name");
  profiles.destroy();
});

test("An event with a mismatched response actor cannot poison a valid alternate", async () => {
  const calls = [];
  const invalid = row(1);
  const alternate = row(2);
  const catalogue = createCatalogueService({
    async request(path) {
      calls.push(path);
      const isAlternate = path.includes(alternate.eventId);
      return {
        actor: isAlternate ? compiler : "GST\\B654321",
        displayName: isAlternate ? "Recorded compiler" : "Reviewer",
        photoMediaType: null,
        photoBase64: null,
      };
    },
  });
  const profiles = createMainMapActorProfiles(catalogue.packageHistoryProfile);
  profiles.setVisibleCompilers([invalid, alternate]);
  await flush();
  assert.deepEqual(calls, [
    `/v1/packages/${invalid.packageId}/history/${invalid.eventId}/profile`,
    `/v1/packages/${alternate.packageId}/history/${alternate.eventId}/profile`,
  ]);
  assert.equal(profiles.getProfile(compiler).displayName, "Recorded compiler");
  assert.equal(invalid.profile.displayName, "Recorded compiler");
  assert.equal(alternate.profile.displayName, "Recorded compiler");
  assert.equal(profiles.getProfile("GST\\B654321"), undefined);
  profiles.destroy();
});
