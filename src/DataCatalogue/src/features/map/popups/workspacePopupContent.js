import { workspaceSelectionKey } from "../workspaces/pipelineVisibility.js";

// The ArcGIS Popup owns visibility, selection, the title and the close button.
export function createWorkspacePopup({ CustomContent, lock }) {
  let alive = true;
  const bindings = new Map();
  const unsubscribe = lock?.subscribe((key, state) => bindings.get(key)?.render(state));

  function retireBinding(key) {
    const binding = bindings.get(key);
    if (!binding) return;
    bindings.delete(key);
    const token = binding.retire();
    if (token) lock?.cancel(key, token);
  }

  const contentFields = ["pipelineId", "workspaceId", "pipelineName", "openJobs"];
  const customContent = new CustomContent({
    outFields: contentFields,
    creator({ graphic } = {}) {
      if (!alive) return null;
      const attributes = graphic?.attributes ?? {};
      const key = workspaceSelectionKey(attributes);
      const binding = createContent(attributes);
      retireBinding(key);
      bindings.set(key, binding);
      if (lock) {
        // The SDK may recreate content for a still-open popup. Keep the latest
        // binding and let visible/selectedFeature drive the request lifecycle.
        binding.connect({
          isCurrent: () => bindings.get(key) === binding,
          apply: (action, ...args) => lock[action](key, ...args),
          retire: () => retireBinding(key),
        });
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
      for (const key of bindings.keys()) {
        if (!keys.has(key)) retireBinding(key);
      }
    },
    destroy() {
      alive = false;
      unsubscribe?.();
      for (const key of bindings.keys()) retireBinding(key);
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
  take.setAttribute("aria-expanded", "false");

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

  let confirmation = null;
  let binding;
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
    connect(actions) {
      binding = actions;
      take.onclick = () => {
        if (!isCurrent() || take.getAttribute("aria-disabled") === "true") return;
        binding.apply("act");
      };
      retry.onclick = () => {
        if (!isCurrent()) return;
        take.focus();
        binding.apply("retry");
      };
    },
    retire() {
      const token = confirmation?.token;
      closeConfirmation();
      take.setAttribute("aria-disabled", "true");
      return token;
    },
    render(state) {
      const lock = state?.lock;
      const account = lock?.owner;
      const name = state?.profile?.displayName || account;
      const label = lock?.isOwnedByCurrentUser
        ? "You"
        : (name ?? (account === null ? "Unlocked" : "Unavailable"));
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
      if (account && !lock.isOwnedByCurrentUser) take.setAttribute("aria-haspopup", "dialog");
      else take.removeAttribute("aria-haspopup");
      take.setAttribute("aria-disabled", String(!lock || Boolean(state.confirmation)));
      const message = state?.busy
        ? "Updating ownership…"
        : state?.readError || (state?.checking ? "Checking ownership…" : "");
      updateText(status, [state?.notice, message].filter(Boolean).join(" "));
      if (state && !state.readError && retry === document.activeElement) take.focus();
      retry.hidden = !state?.readError;

      const token = state?.confirmation ?? null;
      if (token !== (confirmation?.token ?? null)) {
        // Only an authoritative change or read error may restore focus here.
        // Explicit and outside dismissals keep their own focus behavior.
        const restoreFocus =
          !token &&
          confirmation &&
          (state?.readError ||
            (lock && (lock.owner !== confirmation.token.owner || lock.isOwnedByCurrentUser))) &&
          isCurrent() &&
          confirmation.popover.contains(take.getRootNode().activeElement);
        closeConfirmation();
        if (isCurrent()) {
          if (token) openConfirmation(token);
          else if (restoreFocus) take.focus({ preventScroll: true });
        }
      }
      if (confirmation) {
        const observedOwner =
          name && name !== token.owner ? `${name} (${token.owner})` : token.owner;
        updateText(confirmation.question, `Take over from ${observedOwner}?`);
      }
    },
  };

  function isCurrent() {
    return binding?.isCurrent() && take.isConnected && content.contains(take);
  }

  function closeConfirmation() {
    const open = confirmation;
    if (!open) return;
    // Invalidate before closing. Calcite can emit close events after this binding is gone.
    confirmation = null;
    open.events.abort();
    open.observer.disconnect();
    open.popover.open = false;
    open.popover.remove();
    take.setAttribute("aria-expanded", "false");
  }

  function openConfirmation(token) {
    // Each controller token has its own element and listeners. An older close
    // transition therefore cannot dismiss a subsequent confirmation.
    const popover = element("calcite-popover", "dc-workspace-popup__popover");
    Object.assign(popover, {
      referenceElement: take,
      label: "Confirm Workspace takeover",
      triggerDisabled: true,
      autoClose: true,
      focusTrapDisabled: true,
      overlayPositioning: "fixed",
      placement: "bottom-start",
      flipPlacements: ["top-start", "bottom-end", "top-end"],
      scale: "s",
    });

    const prompt = element("div", "dc-workspace-popup__confirmation");
    const question = text("p", "");
    const controls = element("div", "dc-workspace-popup__confirmation-actions");
    const cancel = button("Cancel");
    const confirm = button("Confirm");
    controls.append(cancel, confirm);
    prompt.append(question, controls);
    popover.append(prompt);

    const events = new AbortController();
    const observer = new MutationObserver(() => {
      if (confirmation?.token === token && (!isCurrent() || !popover.isConnected)) {
        binding.retire();
      }
    });
    const options = { signal: events.signal };
    confirmation = { token, popover, question, events, observer };

    const isOpen = () => confirmation?.token === token && isCurrent() && popover.isConnected;
    const finish = (action, restoreFocus = false) => {
      if (!isOpen()) return;
      binding.apply(action, token);
      if (
        restoreFocus &&
        !confirmation &&
        isCurrent() &&
        take.getRootNode().activeElement !== take
      ) {
        take.focus({ preventScroll: true });
      }
    };
    confirm.onclick = () => finish("confirm", true);
    cancel.onclick = () => finish("cancel", true);
    popover.addEventListener("calcitePopoverBeforeClose", () => finish("cancel"), options);
    popover.addEventListener(
      "calcitePopoverOpen",
      () => {
        if (isOpen() && take.getRootNode().activeElement === take) {
          cancel.focus({ preventScroll: true });
        }
      },
      options
    );

    // Capture only while a confirmation owns Escape, before the event reaches
    // either Calcite's or the native ArcGIS Popup's keyboard handling.
    window.addEventListener(
      "keydown",
      (event) => {
        if (event.key !== "Escape" || !isOpen()) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        finish("cancel", true);
      },
      { ...options, capture: true }
    );

    content.append(popover);
    // CustomContent can replace the opener independently of selection.
    // Watch only its ancestor chain, including a possible shadow-root boundary.
    for (let node = take; node; node = node.parentNode ?? node.host) {
      if (node.parentNode) observer.observe(node.parentNode, { childList: true });
    }
    take.setAttribute("aria-expanded", "true");
    take.focus({ preventScroll: true });
    popover.open = true;
  }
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
