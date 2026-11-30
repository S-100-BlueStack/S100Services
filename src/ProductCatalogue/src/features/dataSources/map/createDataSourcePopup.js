import { createPopup } from "../../map/popups/createPopup.js";
import { resolveProductContext } from "../../products/domain/productContext.js";
import { createPopupActionBar } from "../../map/popups/popupActionBar.js";
import { closePopupActionDropdown } from "../../map/popups/popupActionDropdown.js";

const readOnlyPopupSections = new WeakMap();

const DISPLAY_FIELDS = Object.freeze([
  Object.freeze({ fieldName: "sourceLabel", label: "Source" }),
  Object.freeze({ fieldName: "datasetName", label: "Product" }),
  Object.freeze({ fieldName: "edition", label: "Edition" }),
  Object.freeze({ fieldName: "update", label: "Update" }),
  Object.freeze({ fieldName: "status", label: "Status" }),
  Object.freeze({ fieldName: "displayScale", label: "Display scale" }),
]);

/**
 * Creates the source-aware popup used by registry-backed Product layers.
 * It deliberately has no compatibility API refresh or job subscriptions.
 */
export function createDataSourcePopupTemplate(source) {
  if (source.capabilities?.backendProductRefresh) return createPopup();
  return {
    title: source.popup?.readOnly ? source.label : `${source.label}: {datasetName}`,
    outFields: ["*"],
    content: ({ graphic } = {}) => createDataSourcePopupContent({ source, graphic }),
  };
}

export function refreshReadOnlyDataSourcePopup(graphic) {
  const section = readOnlyPopupSections.get(graphic)?.deref();
  if (!section?.isConnected) return;
  const fields = graphic.layer?.appSourceDefinition?.popup?.fields;
  if (!fields) return;
  section.replaceChildren();
  renderAttributeRows(section, graphic.attributes, fields);
}

function createDataSourcePopupContent({ source, graphic }) {
  const attributes = graphic?.attributes ?? {};
  const container = document.createElement("div");
  container.className = "popup-container popup-container--with-action-bar";

  const section = document.createElement("div");
  section.className = "popup-section";
  renderAttributeRows(section, attributes, source.popup?.fields);
  if (source.popup?.readOnly) {
    container.className = "popup-container";
    container.appendChild(section);
    if (graphic && typeof graphic === "object") {
      // A closed popup's content must not be held for the lifetime of a map Graphic.
      readOnlyPopupSections.set(graphic, new WeakRef(section));
    }
    return container;
  }

  const context = resolveProductContext({ graphic, attributes });
  const actionBar = createPopupActionBar({
    graphic,
    attributes,
    productContext: context,
  });
  if (actionBar) {
    container.appendChild(actionBar);
    closeOwnedDropdownWhenDisconnected(container, actionBar);
  }
  container.appendChild(section);

  if (!context && import.meta.env?.DEV) {
    console.warn("[Data sources] Popup Product context resolution failed closed.", {
      sourceId: source.id,
      layerId: graphic?.layer?.customId,
    });
  }

  return container;
}

function renderAttributeRows(section, attributes, fields = DISPLAY_FIELDS) {
  let renderedRows = 0;

  for (const field of fields) {
    const value = readAttribute(attributes, field.fieldName);
    if (value === null || value === undefined || value === "") {
      continue;
    }

    section.appendChild(createAttributeRow(field.label, value));
    renderedRows += 1;
  }

  if (renderedRows === 0) {
    section.appendChild(createAttributeRow("Details", "No displayable attributes."));
  }
}

function createAttributeRow(label, value) {
  const row = document.createElement("div");
  row.className = "popup-row";

  const labelElement = document.createElement("span");
  labelElement.className = "popup-label";
  labelElement.textContent = label;

  const valueElement = document.createElement("span");
  valueElement.className = "popup-value";
  valueElement.textContent = String(value);

  row.append(labelElement, valueElement);
  return row;
}

function readAttribute(attributes, requestedName) {
  if (Object.hasOwn(attributes, requestedName)) {
    return attributes[requestedName];
  }

  const normalizedRequestedName = normalizeAttributeName(requestedName);
  for (const [name, value] of Object.entries(attributes)) {
    if (normalizeAttributeName(name) === normalizedRequestedName) {
      return value;
    }
  }

  return null;
}

function normalizeAttributeName(value) {
  return String(value ?? "")
    .replace(/[_\s-]/g, "")
    .toLowerCase();
}

function closeOwnedDropdownWhenDisconnected(container, actionBar) {
  let hasBeenConnected = container.isConnected;
  const observer = new MutationObserver(() => {
    if (container.isConnected) {
      hasBeenConnected = true;
      return;
    }
    if (!hasBeenConnected) {
      return;
    }

    if (actionBar.querySelector?.('[aria-expanded="true"]')) {
      closePopupActionDropdown();
    }
    observer.disconnect();
  });

  observer.observe(document.body, {
    childList: true,
    subtree: true,
  });

  requestAnimationFrame(() => {
    if (container.isConnected) {
      hasBeenConnected = true;
    }
  });
}
