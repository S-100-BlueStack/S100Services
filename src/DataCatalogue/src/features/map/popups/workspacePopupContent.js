import { workspaceSelectionKey } from "../workspaces/pipelineVisibility.js";

// The ArcGIS Popup owns visibility, selection, the title and the close button.
export function createWorkspacePopup({ CustomContent, lock }) {
  let alive = true;
  const bindings = new Map();
  const unsubscribe = lock?.subscribe((key, state) => bindings.get(key)?.render(state));

  const contentFields = ["pipelineId", "workspaceId", "pipelineName", "openJobs"];
  const customContent = new CustomContent({
    outFields: contentFields,
    creator({ graphic } = {}) {
      if (!alive) return null;
      const attributes = graphic?.attributes ?? {};
      const key = workspaceSelectionKey(attributes);
      const binding = createContent(attributes);
      bindings.get(key)?.render(null);
      bindings.set(key, binding);
      if (lock) {
        // The SDK may recreate content for a still-open popup. Keep the latest
        // binding and let visible/selectedFeature drive the request lifecycle.
        const apply = (action, ...args) => {
          if (bindings.get(key) === binding && binding.content.isConnected) {
            lock[action](key, ...args);
          }
        };
        binding.connect(apply);
        binding.render(lock.getState(key));
      }
      return binding.content;
    },
  });

  return {
    template: {
      outFields: [...contentFields, "workspaceName"],
      title({ graphic } = {}) {
        const { workspaceName, workspaceId } = graphic?.attributes ?? {};
        return escapeHtml(displayName(workspaceName, workspaceId, "Workspace"));
      },
      content: [customContent],
      actions: [],
      overwriteActions: true,
    },
    retainWorkspaces(keys) {
      for (const [key, binding] of bindings) {
        if (keys.has(key)) continue;
        binding.render(null);
        bindings.delete(key);
      }
    },
    destroy() {
      alive = false;
      unsubscribe?.();
      for (const binding of bindings.values()) binding.render(null);
      bindings.clear();
    },
  };
}

export function watchWorkspacePopupSelection({ view, layer, watch, select }) {
  let previousPopup;
  return watch(
    () => {
      const popup = view.popup;
      const feature = popup?.selectedFeature ?? popup?.viewModel?.selectedFeature;
      return [
        popup,
        popup?.visible === true &&
          popup.collapsed !== true &&
          popup.featureMenuOpen !== true &&
          layer.visible &&
          feature?.visible !== false &&
          feature?.layer === layer,
        feature?.attributes?.pipelineId,
        feature?.attributes?.workspaceId,
      ];
    },
    ([popup, visible, pipelineId, workspaceId]) => {
      const scope = visible && pipelineId && workspaceId ? { pipelineId, workspaceId } : null;
      if (scope && previousPopup && popup !== previousPopup) select(null);
      previousPopup = popup;
      select(scope);
    },
    { initial: true, sync: true }
  );
}

function createContent(attributes) {
  const pipeline = displayName(attributes.pipelineName, attributes.pipelineId, "Unavailable");
  const openJobs = validOpenCount(attributes.openJobs);
  const content = element("div", "dc-workspace-popup");
  content.setAttribute("aria-label", "Workspace details");

  const actions = element("div", "dc-workspace-popup__actions");
  actions.setAttribute("role", "group");
  actions.setAttribute("aria-label", "Workspace actions");
  const take = button("Take workspace");
  const actionLabel = take.children[0];
  const actionIcon = icon("hammer-lock");
  take.prepend(actionIcon);
  take.setAttribute("aria-disabled", "true");

  const owner = element("div", "dc-workspace-popup__lock-owner");
  owner.setAttribute("aria-live", "polite");
  const ownerLabel = element("span", "visually-hidden");
  ownerLabel.textContent = "Workspace owner: ";
  const ownerValue = text("span", "Unavailable");
  owner.append(ownerLabel, ownerValue);
  actions.append(take, owner);
  content.append(actions);

  const information = element("section", "dc-workspace-popup__information");
  information.setAttribute("aria-label", "Workspace information");
  const heading = element("h3", "dc-workspace-popup__section-title");
  heading.textContent = "Information";
  const details = element("dl", "dc-workspace-popup__details");
  appendDetail(details, "Workstream", pipeline);
  if (openJobs !== null) appendDetail(details, "Open packages", String(openJobs));
  information.append(heading, details);
  content.append(information);

  const feedback = element("div", "dc-workspace-popup__feedback");
  const status = element("p", "dc-workspace-popup__status");
  status.setAttribute("role", "status");
  const retry = button("Retry ownership check");
  retry.hidden = true;
  feedback.append(status, retry);
  content.insertBefore(feedback, information);

  const prompt = element("div", "dc-workspace-popup__confirmation");
  prompt.setAttribute("role", "group");
  prompt.setAttribute("aria-label", "Confirm Workspace takeover");
  prompt.hidden = true;
  const question = text("p", "");
  question.setAttribute("aria-live", "polite");
  const confirm = button("Confirm takeover");
  const cancel = button("Cancel");
  prompt.append(question, confirm, cancel);
  content.insertBefore(prompt, information);

  let renderedConfirmation = null;
  let previousPhotoSrc = null;
  let photo = null;

  function setPhoto(src) {
    if (src === previousPhotoSrc) return;
    previousPhotoSrc = src;
    photo?.remove();
    photo = null;
    if (src) {
      const image = element("img", "dc-workspace-popup__photo");
      image.alt = "";
      image.onerror = () => image.remove();
      image.src = src;
      owner.append(image);
      photo = image;
    }
  }

  return {
    content,
    connect(apply) {
      take.onclick = () => {
        if (take.getAttribute("aria-disabled") === "true") return;
        apply("act");
        if (renderedConfirmation) confirm.focus();
      };
      confirm.onclick = () => apply("confirm", renderedConfirmation);
      cancel.onclick = () => apply("cancel");
      retry.onclick = () => {
        take.focus();
        apply("retry");
      };
      content.onkeydown = (event) => {
        if (event.key !== "Escape" || !renderedConfirmation) return;
        event.preventDefault();
        event.stopPropagation();
        apply("cancel");
      };
    },
    render(state) {
      const lock = state?.lock;
      const account = lock?.owner;
      const name = state?.profile?.displayName || account;
      const label = lock?.isOwnedByCurrentUser
        ? "You"
        : (name ?? (lock ? "Unassigned" : "Unavailable"));
      const description = lock?.isOwnedByCurrentUser ? `You (${account})` : label;
      // Preserve focus and avoid repeating screen reader announcements every poll.
      updateText(ownerValue, label);
      ownerValue.title = description;
      updateText(
        ownerLabel,
        lock?.isOwnedByCurrentUser ? `Workspace owner (${account}): ` : "Workspace owner: "
      );
      setPhoto(state?.profile?.photoSrc ?? null);

      let action = "Take workspace";
      if (lock?.isOwnedByCurrentUser) action = "Release workspace";
      else if (account) action = "Take over";
      updateText(actionLabel, action);
      take.setAttribute("aria-disabled", String(!lock || Boolean(state.confirmation)));
      take.setAttribute("aria-expanded", String(Boolean(state?.confirmation)));
      const message = state?.busy
        ? "Updating ownership…"
        : state?.readError || (state?.checking ? "Checking ownership…" : "");
      updateText(status, [state?.notice, message].filter(Boolean).join(" "));
      if (state && !state.readError && retry === document.activeElement) take.focus();
      retry.hidden = !state?.readError;

      if (renderedConfirmation && !state?.confirmation && prompt.contains(document.activeElement)) {
        if (state) take.focus();
      }
      renderedConfirmation = state?.confirmation ?? null;
      prompt.hidden = !renderedConfirmation;
      updateText(question, renderedConfirmation ? `Take over from ${name}?` : "");
    },
  };
}

function updateText(node, value) {
  if (node.textContent !== value) node.textContent = value;
}

function button(label) {
  const node = element("button", "dc-workspace-popup__take");
  node.type = "button";
  node.append(text("span", label));
  return node;
}

function element(tagName, className) {
  const node = document.createElement(tagName);
  node.className = className;
  return node;
}

function text(tagName, value) {
  const node = document.createElement(tagName);
  node.textContent = value;
  return node;
}

function icon(name) {
  const node = document.createElement("calcite-icon");
  node.setAttribute("icon", name);
  node.setAttribute("scale", "s");
  node.setAttribute("aria-hidden", "true");
  return node;
}

function appendDetail(details, label, value) {
  const row = element("div", "dc-workspace-popup__detail");
  const description = text("dd", value);
  row.append(text("dt", label), description);
  details.append(row);
}

function validOpenCount(count) {
  return Number.isSafeInteger(count) && count >= 0 ? count : null;
}

function displayName(value, id, fallback) {
  const name = typeof value === "string" ? value.trim() : "";
  return name && name !== id ? name : fallback;
}

// PopupTemplate titles are HTML formatted by the SDK; do not trust API labels.
function escapeHtml(value) {
  return value
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;")
    .replaceAll("'", "&#39;");
}
