// The API may return formatted text. Treat it as untrusted HTML; only a small
// document-oriented element/attribute allowlist is copied into the live DOM.
const ALLOWED_TAGS = new Set([
  "P",
  "BR",
  "STRONG",
  "B",
  "EM",
  "I",
  "U",
  "SPAN",
  "DIV",
  "TABLE",
  "THEAD",
  "TBODY",
  "TFOOT",
  "TR",
  "TH",
  "TD",
  "UL",
  "OL",
  "LI",
  "A",
  "H3",
  "H4",
  "SUP",
  "SUB",
]);
const BLOCKED_CONTENT = new Set([
  "SCRIPT",
  "STYLE",
  "SVG",
  "MATH",
  "IFRAME",
  "OBJECT",
  "EMBED",
  "FORM",
  "INPUT",
  "SELECT",
  "TEXTAREA",
  "BUTTON",
  "TEMPLATE",
  "LINK",
  "META",
  "BASE",
  "VIDEO",
  "AUDIO",
  "CANVAS",
  "NOSCRIPT",
]);
const ALLOWED_CLASSES = new Set(["position-table", "pos-index", "pos-col"]);

export function isSafeDescriptionUrl(href, base = "https://example.invalid/") {
  try {
    const url = new URL(href, base);
    return url.protocol === "https:" || url.protocol === "http:" || url.protocol === "mailto:";
  } catch {
    return false;
  }
}

function cleanNode(node, doc, scrollTables) {
  if (node.nodeType === 3) return doc.createTextNode(node.textContent ?? "");
  if (node.nodeType !== 1 || BLOCKED_CONTENT.has(node.tagName)) return null;
  if (!ALLOWED_TAGS.has(node.tagName)) {
    const fragment = doc.createDocumentFragment();
    for (const child of node.childNodes) {
      const clean = cleanNode(child, doc, scrollTables);
      if (clean) fragment.append(clean);
    }
    return fragment;
  }
  const result = doc.createElement(node.tagName.toLowerCase());
  if (node.tagName === "A") {
    const href = node.getAttribute("href")?.trim();
    if (href && isSafeDescriptionUrl(href, doc.baseURI)) {
      result.setAttribute("href", href);
      result.setAttribute("rel", "noopener noreferrer");
      result.setAttribute("target", "_blank");
    }
  }
  if (node.tagName === "TABLE" || node.tagName === "TH" || node.tagName === "TD") {
    const classes = (node.getAttribute("class") || "")
      .split(/\s+/)
      .filter((name) => ALLOWED_CLASSES.has(name));
    if (classes.length) result.className = classes.join(" ");
  }
  if (node.tagName === "TH" || node.tagName === "TD") {
    for (const attribute of ["colspan", "rowspan"]) {
      const value = Number(node.getAttribute(attribute));
      if (Number.isSafeInteger(value) && value >= 1 && value <= 20)
        result.setAttribute(attribute, String(value));
    }
  }
  for (const child of node.childNodes) {
    const clean = cleanNode(child, doc, scrollTables);
    if (clean) result.append(clean);
  }
  if (scrollTables && node.tagName === "TABLE") {
    const scroll = doc.createElement("div");
    scroll.className = "dc-package-editor__description-table";
    scroll.tabIndex = 0;
    scroll.setAttribute("role", "region");
    scroll.setAttribute("aria-label", "Description table");
    scroll.append(result);
    return scroll;
  }
  return result;
}

function sanitizedDescription(source, doc, scrollTables = false) {
  const template = doc.createElement("template");
  template.innerHTML = String(source ?? "").slice(0, 200_000);
  const fragment = doc.createDocumentFragment();
  for (const child of template.content.childNodes) {
    const clean = cleanNode(child, doc, scrollTables);
    if (clean) fragment.append(clean);
  }
  return fragment;
}

export function appendSanitizedHtml(target, source, doc = document) {
  target.append(sanitizedDescription(source, doc));
}

const TEXT_BLOCKS = new Set(["P", "DIV", "H3", "H4", "LI", "TR", "TABLE", "OL", "UL"]);

export function editableDescriptionText(source, doc = document) {
  const fragment = sanitizedDescription(source, doc);
  let text = "";
  let boundary = false;
  function append(value) {
    if (!value) return;
    if (boundary && text && !text.endsWith("\n") && !value.startsWith("\n")) text += "\n";
    boundary = false;
    text += value;
  }
  function visit(node) {
    const tag = node.tagName;
    if (node.nodeType === 3) {
      // Ignore indentation between structural elements while retaining plain text whitespace.
      if (!boundary || node.textContent.trim()) append(node.textContent);
      return;
    }
    if (tag === "BR") {
      boundary = false;
      text += "\n";
      return;
    }
    if (TEXT_BLOCKS.has(tag)) boundary = true;
    if (tag === "LI") append("• ");
    const children = [...node.childNodes];
    children.forEach((child, index) => {
      if (tag === "TR" && index > 0 && ["TD", "TH"].includes(child.tagName)) append("\t");
      visit(child);
    });
    if (TEXT_BLOCKS.has(tag)) boundary = true;
  }
  visit(fragment);
  const normalized = source.replace(/\r\n?/g, "\n");
  const encoded = text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
  return { text, formatting: normalized !== text && normalized !== encoded };
}

export function renderPackageDescriptions(
  container,
  entries,
  fallback,
  { scrollTables = false } = {}
) {
  container.replaceChildren();
  if (!Array.isArray(entries) || !entries.length) {
    container.textContent = fallback || "Not provided";
    return;
  }
  for (const entry of entries) {
    if (!entry?.description) continue;
    const section = document.createElement("section");
    section.className = "dc-package-description";
    const language = typeof entry.language === "string" ? entry.language.trim() : "";
    const body = document.createElement("div");
    body.className = "dc-package-description__body";
    body.append(sanitizedDescription(entry.description, document, scrollTables));
    if (language) {
      const label = document.createElement("div");
      label.className = "dc-package-description__language";
      label.textContent = language;
      section.append(label);
    }
    section.append(body);
    container.append(section);
  }
  if (!container.childNodes.length) container.textContent = fallback || "Not provided";
}
