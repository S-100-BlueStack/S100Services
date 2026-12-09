const UTC_TIMESTAMP = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)$/;

export function isUtcTimestamp(value) {
  if (typeof value !== "string" || !UTC_TIMESTAMP.test(value)) return false;
  const time = new Date(value);
  return Number.isFinite(time.getTime()) && time.toISOString().slice(0, 19) === value.slice(0, 19);
}

const TIME = new Intl.DateTimeFormat("en-GB", {
  dateStyle: "medium",
  timeStyle: "short",
  timeZone: "UTC",
});

export function historyUtcKey(timestamp) {
  // Retain every fractional digit for event order and operation correlation.
  return timestamp
    .replace(/(?:Z|\+00:00)$/, "")
    .replace(/(\.\d*?)0+$/, "$1")
    .replace(/\.$/, "");
}

export function historyTimeLabel(occurredAtUtc) {
  return `${TIME.format(new Date(occurredAtUtc))} UTC`;
}

const LOCAL_TIME = new Intl.DateTimeFormat("en-GB", {
  day: "numeric",
  month: "short",
  year: "numeric",
  hour: "2-digit",
  minute: "2-digit",
  hourCycle: "h23",
});

export function localHistoryTimeLabel(timestamp) {
  if (typeof timestamp !== "string") return "Date unavailable";
  const date = new Date(timestamp);
  if (!Number.isFinite(date.getTime())) return "Date unavailable";
  const parts = Object.fromEntries(
    LOCAL_TIME.formatToParts(date).map(({ type, value }) => [type, value])
  );
  return `${parts.day} ${parts.month} ${parts.year}, ${parts.hour}:${parts.minute}`;
}

export function historyActorLabel(actor) {
  return actor?.match(/^[^\\]+\\([^\\]+)$/)?.[1] ?? actor ?? "Actor not recorded";
}
