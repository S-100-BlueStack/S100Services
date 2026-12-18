import { createHistoryActions } from "../../timeline/ui/historyAttempts.js";
import { createValidationFiles } from "../../validationViewer/ui/validationFiles.js";
import {
  appendWorkspaceDeliveries,
  appendWorkspaceHistory,
} from "../../timeline/ui/workspaceHistory.js";
import { appendIcEncReportViewerAction } from "../../icEncReportViewer/ui/icEncReportViewerAction.js";
import { appendValidationViewerAction } from "../../validationViewer/ui/validationViewerAction.js";
import { getStatusIdByName, getStatusName } from "../../data/stores/statusStore.js";
import { applyProductStatusTone } from "../../../shared/ui/productStatusTone.js";
import { createPackageStatusIndicator } from "../../../shared/ui/packageStatusIndicator.js";
import "@esri/calcite-components/components/calcite-icon";
import "@esri/calcite-components/components/calcite-link";
import {
  createProductHistoryBanner,
  createProductHistoryStateMessage,
  formatHistoryTimestamp,
} from "../../timeline/ui/productHistoryRenderers.js";
import { REVIEW_CONTENT_TYPES, getEnabledReviewContentTypes } from "../domain/reviewProductList.js";
import {
  REVIEW_CONTENT_PRESENTATION_STATE,
  getReviewHistoryPresentation,
  getReviewIcEncPresentation,
  getReviewValidationPresentation,
} from "./reviewContentPresentation.js";
let nextValidationScrollLabelId = 0;

export function createReviewBoard({
  productItems,
  enabledDatasetNames,
  products,
  loading,
  error,
  previousBoard = null,
}) {
  const board = document.createElement("section");
  board.className = "pc-review-board";
  board.setAttribute("aria-label", "Review board");
  board.setAttribute("aria-busy", loading ? "true" : "false");

  if (error) {
    board.appendChild(
      createProductHistoryStateMessage({
        title: "Product Review could not be loaded",
        message: error,
      })
    );
    return board;
  }
  if (loading && products.every((product) => product.loadState === "loading")) {
    board.appendChild(createLoadingState(enabledDatasetNames));
    return board;
  }

  if (enabledDatasetNames.length === 0) {
    board.appendChild(createEmptyState());
    return board;
  }

  const columns = document.createElement("div");
  columns.className = "pc-review-board__columns pc-scrollbar";
  const productsByDatasetName = new Map(
    products.map((product) => [normalizeKey(product.datasetName), product])
  );
  const enabledProductItems = productItems.filter((productItem) => productItem.enabled);

  const previousColumns = new Map(
    [...(previousBoard?.querySelectorAll(".pc-review-column") ?? [])].map((column) => [
      column.dataset.reviewDatasetKey,
      column,
    ])
  );
  for (const productItem of enabledProductItems) {
    const product = productsByDatasetName.get(normalizeKey(productItem.datasetName)) ?? {
      datasetName: productItem.datasetName,
    };
    const previous = previousColumns.get(productItem.id);
    const selection = JSON.stringify(productItem.contentTypes);
    // Keep unrelated History disclosure/scroll state under the existing DOM owner.
    const column =
      previous?.reviewRenderProduct === product && previous.reviewRenderSelection === selection
        ? previous
        : createProductReviewColumn(productItem, product);
    column.dataset.reviewDatasetKey = productItem.id;
    column.reviewRenderProduct = product;
    column.reviewRenderSelection = selection;
    columns.appendChild(column);
  }
  board.appendChild(columns);

  return board;
}

function createLoadingState(enabledDatasetNames) {
  return createProductHistoryStateMessage({
    title: "Loading review content...",
    message: `Loading history for ${enabledDatasetNames.join(", ")}.`,
  });
}

function createEmptyState() {
  return createProductHistoryStateMessage({
    title: "Add products to start reviewing",
    message:
      "Use the sidebar to add product names, or open Product Review from the main map collection.",
  });
}
function createProductReviewColumn(productItem, product) {
  const column = document.createElement("article");
  column.className = "pc-review-column";

  const header = document.createElement("header");
  header.className = "pc-review-column__header";

  const title = document.createElement("h2");
  title.className = "pc-review-column__title";
  title.textContent = productItem.datasetName;
  // The selected content is already visible in the cards and sidebar controls.
  header.appendChild(title);
  if (product.workUnit?.kind === "package") {
    header.appendChild(
      createPackageStatusIndicator(product.displayPackageStatus, product.packageLabel)
    );
  }

  const content = document.createElement("div");
  content.className = "pc-review-column__content pc-scrollbar";

  if (product.loadState === "loading") {
    column.setAttribute("aria-busy", "true");
    content.appendChild(createLoadingState([productItem.datasetName]));
    column.append(header, content);
    return column;
  }

  if (product.refreshError) {
    content.appendChild(
      createProductHistoryStateMessage({
        title: "Package refresh failed",
        message: product.refreshError,
      })
    );
  }
  if (product.workUnit?.kind === "package" && product.members?.length === 2) {
    for (const member of product.members) {
      content.appendChild(createPackageMemberSection(productItem, member));
    }
  } else {
    for (const contentType of getEnabledReviewContentTypes(productItem)) {
      content.appendChild(createReviewContentCard(product, contentType));
    }
  }
  if (!content.hasChildNodes()) {
    content.appendChild(
      createProductHistoryStateMessage({
        title: "No review content selected",
        message: "Select one or more content types in the sidebar for this product.",
      })
    );
  }

  column.append(header, content);

  return column;
}

function createPackageMemberSection(productItem, member) {
  const section = document.createElement("section");
  section.className = "pc-review-member";
  section.dataset.reviewMemberKey = member.memberKey;
  section.setAttribute("aria-label", `${member.memberLabel} ${member.datasetName}`);
  const header = document.createElement("header");
  header.className = "pc-review-member__header";
  const heading = document.createElement("h3");
  heading.className = "pc-review-member__title";
  heading.textContent = member.memberLabel;
  const memberName = document.createElement("span");
  memberName.className = "pc-review-member__dataset-name";
  memberName.textContent = member.datasetName;
  const identity = document.createElement("div");
  identity.className = "pc-review-member__identity";
  // Members retain their own name even when it matches the Package column title.
  identity.append(heading, memberName);
  const metadata = document.createElement("div");
  metadata.className = "pc-review-member__meta";
  const status = document.createElement("span");
  status.className = "pc-review-member__status";
  const { status: memberStatus, errorMessage } = member.memberStatusObservation ?? {};
  status.textContent = member.lifecycleLabel ?? getStatusName(memberStatus) ?? "Unknown";
  applyProductStatusTone(status, memberStatus);
  const edition = document.createElement("span");
  edition.className = "pc-review-member__edition";
  edition.textContent = `Edition ${member.edition ?? "-"}`;
  if (member.lifecycleLabel) edition.textContent += ` · Update ${member.update ?? "-"}`;
  metadata.append(status, edition);
  header.append(identity, metadata);
  section.appendChild(header);
  if (errorMessage) section.appendChild(createContentStateMessage(`Message: ${errorMessage}`));
  const types = getEnabledReviewContentTypes(productItem);
  for (const type of types) section.appendChild(createReviewContentCard(member, type));
  if (!types.length) section.appendChild(createContentStateMessage("No review content selected."));
  return section;
}

function createReviewContentCard(product, contentType) {
  if (contentType === REVIEW_CONTENT_TYPES.HISTORY) {
    return createHistoryReviewCard(product);
  }
  if (contentType === REVIEW_CONTENT_TYPES.IC_ENC_REPORTS) {
    return createArtifactReviewCard({
      product,
      contentType,
      title: "IC-ENC reports",
      presentation: getReviewIcEncPresentation(product),
      artifacts: product.icEncArtifacts ?? [],
    });
  }
  if (contentType === REVIEW_CONTENT_TYPES.INTERNAL_VALIDATION_REPORTS) {
    return createArtifactReviewCard({
      product,
      contentType,
      title: "Internal validation",
      presentation: getReviewValidationPresentation(product),
      artifacts: product.validationArtifacts ?? [],
    });
  }
  return createStateReviewCard({
    product,
    contentType,
    title: "Review content",
    presentation: {
      state: REVIEW_CONTENT_PRESENTATION_STATE.UNAVAILABLE,
      status: "Unavailable",
      message: "This review content type is not available.",
    },
  });
}

function createArtifactReviewCard({ product, contentType, title, presentation, artifacts }) {
  const card = createContentCardShell({
    product,
    contentType,
    title,
    status: presentation.status,
    state: presentation.state,
  });
  if (contentType === REVIEW_CONTENT_TYPES.IC_ENC_REPORTS && product.history?.deliveries) {
    appendWorkspaceDeliveries(card.body, product.history);
  }
  if (product.artifactWarning) {
    card.body.appendChild(createContentStateMessage(product.artifactWarning));
  }
  if (presentation.state !== REVIEW_CONTENT_PRESENTATION_STATE.CONTENT) {
    card.body.appendChild(createContentStateMessage(presentation.message));
    return card.root;
  }
  if (artifacts.length > 5) {
    card.root.classList.add("pc-review-content-card--validation-bounded");
    card.body.classList.add("pc-review-content-card__body--scrollable", "pc-scrollbar");
    card.body.setAttribute("role", "region");
    card.titleElement.id = `pc-review-validation-scroll-label-${++nextValidationScrollLabelId}`;
    card.body.setAttribute("aria-labelledby", card.titleElement.id);
    card.body.tabIndex = 0;
  }
  if (contentType === REVIEW_CONTENT_TYPES.INTERNAL_VALIDATION_REPORTS && product.lifecycleLabel) {
    card.body.appendChild(createValidationFiles(product));
    return card.root;
  }
  for (const artifact of artifacts) {
    card.body.appendChild(createValidationArtifactRow(artifact, product.datasetName, contentType));
  }
  return card.root;
}

function createHistoryReviewCard(product) {
  const presentation = getReviewHistoryPresentation(product);
  const card = createContentCardShell({
    product,
    contentType: REVIEW_CONTENT_TYPES.HISTORY,
    title: "History",
    status: presentation.status,
    state: presentation.state,
  });

  if (product.history?.endpointAvailable) {
    const actions = document.createElement("div");
    actions.className = "pc-review-content-card__actions";
    actions.append(
      createCardActionButton({
        label: "Open all history events",
        text: "Open all",
        onClick: () => setHistoryEventsOpen(card, true),
      }),
      createCardActionButton({
        label: "Collapse all history events",
        text: "Collapse all",
        onClick: () => setHistoryEventsOpen(card, false),
      })
    );
    card.header.appendChild(actions);
  }
  card.body.appendChild(createHistoryContent(product, presentation));
  if (product.extraDownloads?.length) {
    card.body.appendChild(
      createHistoryActions({ files: product.extraDownloads }, product.datasetName)
    );
  }

  return card.root;
}

function createStateReviewCard({ product, contentType, title, presentation }) {
  const card = createContentCardShell({
    product,
    contentType,
    title,
    status: presentation.status,
    state: presentation.state,
  });

  card.body.appendChild(createContentStateMessage(presentation.message));

  return card.root;
}

function createContentCardShell({ product, contentType, title, status, state }) {
  const card = document.createElement("section");
  card.className = `pc-review-content-card pc-review-content-card--${normalizeType(contentType)}`;
  card.dataset.reviewContentType = contentType;
  card.dataset.reviewContentState = state;
  card.setAttribute("aria-label", `${product.datasetName} ${title}`);

  const header = document.createElement("div");
  header.className = "pc-review-content-card__header";
  const titleElement = document.createElement("h3");
  titleElement.className = "pc-review-content-card__title";
  titleElement.textContent = title;

  const statusElement = document.createElement("span");
  statusElement.className = "pc-review-content-card__status";
  statusElement.textContent = status;

  const body = document.createElement("div");
  body.className = "pc-review-content-card__body";
  if (contentType === REVIEW_CONTENT_TYPES.HISTORY) {
    body.classList.add("pc-review-content-card__body--scrollable", "pc-scrollbar");
  }

  header.append(titleElement, statusElement);
  card.append(header, body);
  return {
    root: card,
    header,
    titleElement,
    body,
  };
}

function createContentStateMessage(message) {
  const element = document.createElement("p");
  element.className = "pc-review-content-card__state";
  element.textContent = message;
  return element;
}

function createValidationArtifactRow(artifact, datasetName, contentType) {
  const row = document.createElement("p");
  row.className = "pc-review-content-card__artifact";
  const link = document.createElement("calcite-link");
  link.href = artifact.url;
  link.textContent = `${artifact.productSpecificationLabel}: ${artifact.fileName}`;
  link.download = artifact.fileName || "";
  row.appendChild(link);
  if (
    contentType === REVIEW_CONTENT_TYPES.INTERNAL_VALIDATION_REPORTS &&
    datasetName &&
    /\.vld$/i.test(artifact.fileName ?? "")
  ) {
    appendValidationViewerAction(row, artifact, datasetName);
  }
  if (contentType === REVIEW_CONTENT_TYPES.IC_ENC_REPORTS && artifact.kind === "IcEncReport") {
    appendIcEncReportViewerAction(row, artifact, datasetName, artifact.url);
  }
  if (artifact.kind === "IcEncReport" && artifact.revisionId) {
    const revision = document.createElement("span");
    revision.className = "pc-review-content-card__artifact-revision";
    revision.textContent = `Revision ID: ${artifact.revisionId}`;
    row.appendChild(revision);
  }
  return row;
}

function createCardActionButton({ label, text, onClick }) {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "pc-review-content-card__action-button";
  button.textContent = text;
  button.title = label;
  button.setAttribute("aria-label", label);
  button.addEventListener("click", onClick);

  return button;
}
function setHistoryEventsOpen(card, open) {
  const events = card.root.querySelectorAll(".pc-review-history-event");

  for (const event of events) {
    event.open = open;
  }
}

function createHistoryContent(product, presentation) {
  if (presentation.state !== REVIEW_CONTENT_PRESENTATION_STATE.CONTENT) {
    return createContentStateMessage(presentation.message);
  }

  const fragment = document.createDocumentFragment();
  if (product.history.isDemo) {
    fragment.appendChild(
      createProductHistoryBanner({
        title: "Demo history",
        message:
          "This product history is generated in the frontend until the backend endpoint is available.",
      })
    );
  }

  for (const warning of product.history.warnings ?? []) {
    fragment.appendChild(
      createProductHistoryBanner({
        title: "History note",
        message: warning,
      })
    );
  }
  fragment.appendChild(createCompactHistoryList(product.history.events));
  if (product.history.attempts) appendWorkspaceHistory(fragment, product.history);

  return fragment;
}

function createCompactHistoryList(events) {
  const list = document.createElement("ol");
  list.className = "pc-review-history-list";

  for (const event of events) {
    list.appendChild(createCompactHistoryItem(event));
  }

  return list;
}
function createCompactHistoryItem(event) {
  const item = document.createElement("li");
  const presentationType = event.presentationType ?? event.type;
  item.className = `pc-review-history-list__item pc-review-history-list__item--${normalizeType(presentationType)}`;

  const details = document.createElement("details");
  details.className = "pc-review-history-event";
  if (event.expanded) details.open = true;

  const summary = document.createElement("summary");
  summary.className = "pc-review-history-event__summary";
  const marker = document.createElement("span");
  marker.className = "pc-review-history-event__marker";
  marker.appendChild(createEventIcon(presentationType, event));

  const title = document.createElement("span");
  title.className = "pc-review-history-event__title";
  title.textContent = event.title ?? "History event";

  const meta = document.createElement("span");
  meta.className = "pc-review-history-event__meta";
  meta.textContent = formatHistoryTimestamp(event.timestamp);
  summary.append(marker, title, meta);

  const body = document.createElement("div");
  body.className = "pc-review-history-event__body";

  if (event.description) {
    const description = document.createElement("p");
    description.className = "pc-review-history-event__description";
    description.textContent = event.description;
    body.appendChild(description);
  }

  const visibleDetails = getVisibleEventDetails(event.details ?? []);
  if (event.sourceKind === "package-history") {
    if (event.attempt?.outcome)
      visibleDetails.push({ label: "Outcome", value: event.attempt.outcome });
    if (!event.steps?.length && event.actor)
      visibleDetails.push({ label: "Actor", value: event.actor });
    for (const step of event.steps ?? []) {
      visibleDetails.push({
        label: formatHistoryTimestamp(step.timestamp),
        value: [step.title, step.details[0].value, step.actor].filter(Boolean).join(" · "),
      });
    }
  }
  if (visibleDetails.length > 0) {
    body.appendChild(createEventDetails(visibleDetails));
  }

  if (!body.hasChildNodes()) {
    const empty = document.createElement("p");
    empty.className = "pc-review-history-event__description";
    empty.textContent = "No additional details were returned for this event.";
    body.appendChild(empty);
  }

  details.append(summary, body);
  item.appendChild(details);
  const actions = event.attempt && createHistoryActions(event.attempt, event.datasetName);
  if (actions) item.appendChild(actions);

  return item;
}
function createEventIcon(type, event) {
  const icon = document.createElement("calcite-icon");
  icon.icon = getEventIcon(type, event);
  icon.scale = "s";
  icon.setAttribute("aria-hidden", "true");

  return icon;
}

function createEventDetails(details) {
  const list = document.createElement("dl");
  list.className = "pc-review-history-event__details";

  for (const detail of details) {
    const term = document.createElement("dt");
    term.textContent = detail.label;
    const description = document.createElement("dd");
    description.textContent = detail.value;

    list.append(term, description);
  }

  return list;
}

function getVisibleEventDetails(details) {
  // Review already shows the event timestamp. Retain historical transport data,
  // but omit repetitive record bounds and the retired Update field here.
  const hidden = new Set(["owner", "from", "to", "update"]);
  return details.filter((detail) => !hidden.has(normalizeDetailLabel(detail.label)));
}

function normalizeDetailLabel(label) {
  return String(label ?? "")
    .trim()
    .toLowerCase();
}

function getEventIcon(type, event) {
  switch (type) {
    case "freeze":
      return "snow";
    case "unfreeze":
      return "brightness";
    case "export":
      return "upload";
    case "send":
      return "send";
    case "rollback":
      return "undo";
    case "analysis":
      return "magnifying-glass";
    case "status":
      return getStatusEventIcon(event);
    default:
      return "clock";
  }
}

function getStatusEventIcon(event) {
  // Legacy History records expose the resulting ProductState in these normalized
  // detail rows. Use its authoritative lookup; unknown states remain neutral.
  const status = event.details?.find((detail) => {
    const label = normalizeDetailLabel(detail.label);
    return label === "new status" || label === "status";
  })?.value;
  const mappedId = getStatusIdByName(status);
  const numericId =
    typeof status === "number"
      ? status
      : typeof status === "string" && /^\d+$/.test(status.trim())
        ? Number(status.trim())
        : null;
  switch (mappedId ?? numericId) {
    case 7:
    case 15:
      return "x-circle";
    case 2:
    case 11:
    case 12:
    case 13:
      return "check";
    case 6:
      return "send";
    case 1:
    case 8:
    case 9:
    case 10:
      return "clock";
    default:
      return "information";
  }
}
function normalizeType(type) {
  return String(type ?? "status")
    .trim()
    .toLowerCase()
    .replace(/[^a-z0-9_-]/g, "-");
}

function normalizeKey(value) {
  return String(value ?? "")
    .trim()
    .toUpperCase();
}
