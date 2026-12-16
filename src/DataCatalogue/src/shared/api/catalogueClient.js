import { packageReferenceRequest } from "./packageReferences.js";
import { serializePackageEdit } from "./packageEditor.js";
import { normalizeSeverity } from "../domain/severity.js";

export class CatalogueApiError extends Error {
  constructor(message, { status = 0, errors = null, kind = "http", problemMessage, reason } = {}) {
    super(message);
    this.name = "CatalogueApiError";
    this.status = status;
    this.errors = errors;
    this.kind = kind;
    this.problemMessage = problemMessage;
    this.reason = reason;
  }
}

export function parseExactJson(text) {
  // Validate the original grammar before replacing integer tokens. Quoted content is untouched.
  const original = JSON.parse(text);
  const parsed = JSON.parse(
    text.replace(/"(?:[^"\\]|\\.)*"|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?/g, (token) => {
      if (/^-?\d+$/.test(token) && !Number.isSafeInteger(Number(token))) {
        return JSON.stringify(token);
      }
      return token;
    })
  );
  // Reference identities must retain their JSON types, even for unsafe integer tokens.
  const restoreReferences = (target, source) => {
    if (source && Object.hasOwn(source, "referencedPackageIds")) {
      target.referencedPackageIds = source.referencedPackageIds;
    }
  };
  restoreReferences(parsed, original);
  if (Array.isArray(original?.items)) {
    original.items.forEach((item, index) => restoreReferences(parsed.items[index], item));
  }
  return parsed;
}

function parseSeverityJson(text, { allowStrings = false } = {}) {
  // Only Severity needs exact integer tokens here. Other numeric fields must
  // retain their JSON type so strict metadata validation cannot accept them as text.
  return JSON.parse(text, (key, value, context) => {
    if (key !== "severity" || value === null) return value;
    if (allowStrings && typeof value === "string") return normalizeSeverity(value);
    const token = context?.source ?? "";
    if (!/^(0|[1-9]\d{0,19})$/.test(token)) throw new Error("Invalid Severity token.");
    return normalizeSeverity(token);
  });
}

function parseEditorJson(text) {
  const envelope = JSON.parse(text);
  if (!Object.hasOwn(envelope ?? {}, "editContext")) return parseExactJson(text);
  return parseSeverityJson(text);
}

export function createCatalogueClient({
  baseUrl = "",
  credentials = "same-origin",
  fetchImpl = globalThis.fetch,
} = {}) {
  if (!["same-origin", "include", "omit"].includes(credentials)) {
    throw new Error("Invalid API credentials policy.");
  }
  if (typeof fetchImpl !== "function") throw new Error("Fetch is unavailable.");
  const base = baseUrl.replace(/\/+$/, "");
  if (/\s|\\/.test(base))
    throw new Error("API base URL must not contain whitespace or backslashes.");
  if (base && !base.startsWith("/")) {
    const url = new URL(base);
    if (
      !["http:", "https:"].includes(url.protocol) ||
      url.username ||
      url.password ||
      url.search ||
      url.hash
    ) {
      throw new Error(
        "API base URL must be an HTTP(S) origin/path without credentials, query or fragment."
      );
    }
  } else if (base.startsWith("//") || /[?#]/.test(base)) {
    throw new Error("Invalid API base path.");
  }

  async function request(
    path,
    {
      query = {},
      method = "GET",
      json,
      form,
      signal,
      onResponse,
      includeEmptyQuery = [],
      editResponse = false,
      exactSeverityResponse = false,
      strictJsonTypes = false,
      cache,
    } = {}
  ) {
    if (!path.startsWith("/v1/")) throw new Error("Only DataCatalogue v1 routes are supported.");
    const params = new URLSearchParams();
    for (const [key, value] of Object.entries(query)) {
      if (value != null && (value !== "" || includeEmptyQuery.includes(key))) {
        params.set(key, String(value));
      }
    }
    const url = `${base}${path}${params.size ? `?${params}` : ""}`;
    let response;
    try {
      response = await fetchImpl(url, {
        method,
        credentials,
        signal,
        redirect: "error",
        ...(cache && { cache }),
        headers: {
          Accept: "application/json",
          ...(json === undefined ? {} : { "Content-Type": "application/json" }),
        },
        ...(form ? { body: form } : json === undefined ? {} : { body: json }),
      });
    } catch (error) {
      if (signal?.aborted || error.name === "AbortError") throw error;
      throw new CatalogueApiError(
        "DataCatalogue API is unavailable. Check its origin, authentication and browser access.",
        { kind: "network" }
      );
    }
    onResponse?.(response.status, response.headers.get("location"), response.url || url);
    if (response.status === 204) return null;
    const text = await response.text();
    const isJson = /(?:application\/json|\+json)(?:\s*;|$)/i.test(
      response.headers.get("content-type") ?? ""
    );
    let data = null;
    if (text && isJson) {
      try {
        if (editResponse && response.ok) {
          data = parseEditorJson(text);
        } else if (exactSeverityResponse && response.ok) {
          data = parseSeverityJson(text, { allowStrings: true });
        } else {
          data = strictJsonTypes ? JSON.parse(text) : parseExactJson(text);
        }
      } catch {
        throw new CatalogueApiError("API returned invalid JSON.", {
          status: response.status,
          kind: "contract",
        });
      }
    }
    if (!response.ok) {
      const fallback =
        response.status === 401
          ? "Authentication required."
          : response.status === 403
            ? "Access denied."
            : `API request failed (HTTP ${response.status}).`;
      const errors = data?.errors ?? null;
      const validation =
        errors && typeof errors === "object" ? Object.values(errors).flat().join(" ") : "";
      const problemMessage = [data?.title || fallback, data?.detail].filter(Boolean).join(" ");
      throw new CatalogueApiError([problemMessage, validation].filter(Boolean).join(" "), {
        status: response.status,
        errors,
        problemMessage,
        reason: typeof data?.reason === "string" ? data.reason : undefined,
      });
    }
    if (!text) return null;
    if (!isJson) return text;
    return data;
  }

  return {
    async request(
      path,
      {
        query,
        method,
        body,
        signal,
        includeEmptyQuery,
        editResponse,
        exactSeverityResponse,
        strictJsonTypes,
        cache,
      } = {}
    ) {
      return request(path, {
        query,
        method,
        signal,
        includeEmptyQuery,
        editResponse,
        exactSeverityResponse,
        strictJsonTypes,
        cache,
        json: JSON.stringify(body),
      });
    },
    patchPackage(path, item, changes, { signal } = {}) {
      return request(path, {
        method: "PATCH",
        query: { contractVersion: 2 },
        json: serializePackageEdit(item, changes),
        signal,
        editResponse: true,
      });
    },
    uploadPackageArchive(file, { signal, onResponse }) {
      const form = new FormData();
      form.append("File", file, file.name);
      return request("/v1/packages/repository", { method: "POST", form, signal, onResponse });
    },
    postArchivePackage({ category, absoluteUri, referencedPackageIds }, { signal, onResponse }) {
      const json = JSON.stringify({
        category,
        absoluteUri,
        importFromArchive: true,
        ...packageReferenceRequest(referencedPackageIds),
      });
      return request("/v1/packages", { method: "POST", json, signal, onResponse });
    },
    postManualPackage({ severity, referencedPackageIds, ...body }, { signal, onResponse } = {}) {
      let json = JSON.stringify({ ...body, ...packageReferenceRequest(referencedPackageIds) });
      if (severity !== undefined) {
        const exact = normalizeSeverity(severity);
        if (exact === null) throw new Error("Create Severity cannot be null.");
        // Append only the validated decimal token. User text is always JSON-escaped.
        json = `${json.slice(0, -1)},"severity":${exact}}`;
      }
      return request("/v1/packages", { method: "POST", json, signal, onResponse });
    },
  };
}
