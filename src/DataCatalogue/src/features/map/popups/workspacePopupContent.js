import { workspaceSelectionKey } from "../workspaces/pipelineVisibility.js";

// The ArcGIS Popup owns visibility, selection, the title and the close button.
export function createWorkspacePopup({ CustomContent, lock, getCount }) {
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
      const binding = createContent(attributes, getCount?.(attributes));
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
    updateCount(attributes) {
      bindings.get(workspaceSelectionKey(attributes))?.updateCount(getCount?.(attributes));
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

function createContent(attributes, countEvidence) {
  const pipeline = displayName(attributes.pipelineName, attributes.pipelineId, "Unavailable");

  const content = element("div", "dc-workspace-popup");
  content.setAttribute("aria-label", "Workspace details");

  const actions = element("div", "dc-workspace-popup__actions");
  actions.setAttribute("role", "group");
  actions.setAttribute("aria-label", "Workspace actions");
  const take = button("Claim workspace", "primary");
  take.classList.add("dc-workspace-popup__lock-action");
  // Reserve the wider label in the same grid cell, including when labels wrap.
  take.setAttribute("data-slot-label", "Release workspace");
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
  const count = appendDetail(details, "Open packages", "");

  function updateCount({ count: value, mode } = { count: attributes.openJobs }) {
    const known = validOpenCount(value);
    const label = mode === "qc" ? "Packages pending QC" : "Open packages";
    const text = known === null ? "Unknown" : String(known);
    if (count.label.textContent !== label) count.label.textContent = label;
    if (count.description.textContent !== text) count.description.textContent = text;
  }

  if (countEvidence || validOpenCount(attributes.openJobs) !== null) updateCount(countEvidence);
  else count.row.remove();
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
    updateCount,
    connect(actions) {
      binding = actions;
      take.onclick = () => {
        if (!anchorVisible() || take.getAttribute("aria-disabled") === "true") return;
        binding.apply("act");
      };
      retry.onclick = () => {
        if (!isCurrent()) return;
        take.focus({ preventScroll: true });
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

      if (!state?.busy) {
        const release = lock?.isOwnedByCurrentUser === true;
        updateText(actionLabel, release ? "Release workspace" : "Claim workspace");
        take.setAttribute("data-appearance", release ? "secondary" : "primary");
      }
      if (account && !lock.isOwnedByCurrentUser) take.setAttribute("aria-haspopup", "dialog");
      else take.removeAttribute("aria-haspopup");
      take.setAttribute("aria-disabled", String(!lock || Boolean(state.confirmation)));
      const message = state?.busy
        ? "Updating ownership…"
        : state?.readError || (state?.checking ? "Checking ownership…" : "");
      updateText(status, [state?.notice, message].filter(Boolean).join(" "));
      if (state && !state.readError && retry === content.getRootNode().activeElement) {
        take.focus({ preventScroll: true });
      }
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
          confirmation.popover.contains(content.ownerDocument.activeElement);
        closeConfirmation();
        if (isCurrent()) {
          if (token) openConfirmation(token);
          else if (restoreFocus && anchorVisible()) take.focus({ preventScroll: true });
        }
      }
      if (confirmation) {
        const observedOwner =
          name && name !== token.owner ? `${name} (${token.owner})` : token.owner;
        updateText(confirmation.question, `Claim workspace? Currently owned by ${observedOwner}.`);
      }
    },
  };

  function isCurrent() {
    return binding?.isCurrent() && take.isConnected && content.contains(take);
  }

  function anchorVisible() {
    return (
      isCurrent() &&
      (take.checkVisibility?.({ visibilityProperty: true }) ?? take.getClientRects().length > 0)
    );
  }

  function closeConfirmation() {
    const open = confirmation;
    if (!open) return;
    // Invalidate before closing. Calcite can emit close events after this binding is gone.
    confirmation = null;
    open.events.abort();
    open.observer.disconnect();
    open.intersection.disconnect();
    open.popover.open = false;
    open.popover.remove();
    take.setAttribute("aria-expanded", "false");
  }

  function openConfirmation(token) {
    if (!anchorVisible()) {
      binding.apply("cancel", token);
      return;
    }
    // Each controller token has its own element and listeners. An older close
    // transition therefore cannot dismiss a subsequent confirmation.
    const popover = element("calcite-popover", "dc-workspace-popup__popover");
    Object.assign(popover, {
      referenceElement: take,
      label: "Claim workspace?",
      triggerDisabled: true,
      autoClose: false,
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
    const confirm = button("Confirm", "primary");
    controls.append(cancel, confirm);
    prompt.append(question, controls);
    popover.append(prompt);

    const host = content.ownerDocument.body;
    const events = new AbortController();
    const options = { signal: events.signal };
    const isMounted = () => popover.isConnected && popover.parentNode === host;
    const isOpen = () => confirmation?.token === token && isCurrent() && isMounted();
    const finish = (action, restoreFocus = false) => {
      if (!isOpen()) return;
      binding.apply(anchorVisible() ? action : "cancel", token);
      if (
        restoreFocus &&
        !confirmation &&
        anchorVisible() &&
        take.getRootNode().activeElement !== take
      ) {
        take.focus({ preventScroll: true });
      }
    };
    function retireInvalidPrompt(anchorClipped = false) {
      if (confirmation?.token !== token) return;
      if (!isCurrent()) binding.retire();
      else if (anchorClipped || !isMounted() || !anchorVisible()) binding.apply("cancel", token);
    }

    const observer = new MutationObserver(() => retireInvalidPrompt());
    const intersection = new IntersectionObserver((entries) => {
      const entry = entries.at(-1);
      if (entry) retireInvalidPrompt(!entry.isIntersecting || entry.intersectionRatio === 0);
    });
    confirmation = { token, popover, question, events, observer, intersection };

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

    // Keep the host outside ArcGIS CustomContent sizing and overflow. The
    // HTMLElement reference still lets Calcite track the native popup opener.
    host.append(popover);
    window.addEventListener(
      "click",
      (event) => {
        const path = event.composedPath();
        if (!path.includes(popover) && !path.includes(take)) finish("cancel");
      },
      { ...options, capture: true }
    );
    // CustomContent can detach independently of selection, including across a
    // shadow boundary. Observe the overlay host separately from the opener chain.
    observer.observe(host, { childList: true });
    for (let node = take; node; node = node.parentNode ?? node.host) {
      if (node.parentNode) observer.observe(node.parentNode, { childList: true, attributes: true });
    }
    observer.observe(take, { attributes: true, attributeFilter: ["hidden", "class", "style"] });
    intersection.observe(take);
    take.setAttribute("aria-expanded", "true");
    take.focus({ preventScroll: true });
    popover.open = true;
  }
}

function updateText(node, value) {
  if (node.textContent !== value) node.textContent = value;
}

function button(label, appearance = "secondary") {
  const node = element("button", "dc-workspace-popup__button");
  node.setAttribute("data-appearance", appearance);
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
  const term = text("dt", label);
  const description = text("dd", value);
  row.append(term, description);
  details.append(row);
  return { row, label: term, description };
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
