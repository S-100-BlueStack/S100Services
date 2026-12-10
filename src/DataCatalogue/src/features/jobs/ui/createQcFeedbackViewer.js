import { isDirectoryActor } from "../../../shared/api/actorProfile.js";
import { createJobActorAvatar } from "./createJobActorAvatar.js";
import { historyActorLabel, historyTimeLabel } from "../../../shared/domain/historyPresentation.js";
import { getLiveJobPresentation } from "./liveJobPresentation.js";

const PROFILE_LIMIT = 24;
const PROFILE_TTL = 5 * 60_000;
const FAILURE_TTL = 60_000;

export function createQcFeedbackViewer({
  list,
  host,
  getJob,
  onOpen,
  restoreFocus,
  readProfile,
  getHistoryProfile,
}) {
  const view = document.defaultView ?? window;
  const element = document.createElement("section");
  element.id = "data-catalogue-qc-feedback";
  element.className = "package-comment-viewer job-qc-feedback";
  element.hidden = true;
  element.setAttribute("popover", "manual");
  element.setAttribute("role", "dialog");
  element.setAttribute("aria-labelledby", "data-catalogue-qc-feedback-title");

  const header = document.createElement("header");
  const heading = document.createElement("h3");
  heading.id = "data-catalogue-qc-feedback-title";
  heading.textContent = "QC feedback";
  const dismiss = document.createElement("button");
  dismiss.type = "button";
  dismiss.className = "package-comment-viewer__action";
  dismiss.textContent = "Close";
  dismiss.setAttribute("aria-label", "Close QC feedback");
  header.append(heading, dismiss);

  const context = document.createElement("p");
  context.id = "data-catalogue-qc-feedback-context";
  element.setAttribute("aria-describedby", context.id);
  context.className = "job-qc-feedback__context";
  const attribution = document.createElement("div");
  attribution.className = "job-qc-feedback__attribution";
  const avatar = createJobActorAvatar();
  const identity = document.createElement("div");
  const actor = document.createElement("p");
  const time = document.createElement("time");
  identity.append(actor, time);
  attribution.append(avatar.element, identity);
  const reasonLabel = document.createElement("h4");
  reasonLabel.id = "data-catalogue-qc-feedback-reason";
  reasonLabel.textContent = "Rejection reason";
  const scroll = document.createElement("div");
  scroll.className = "package-comment-viewer__scroll";
  scroll.tabIndex = 0;
  scroll.setAttribute("role", "region");
  scroll.setAttribute("aria-labelledby", reasonLabel.id);
  const reason = document.createElement("p");
  reason.className = "package-comment-viewer__text";
  scroll.append(reason);
  element.append(header, context, attribution, reasonLabel, scroll);
  host.append(element);

  let selection = null;
  const profiles = new Map();

  function cachedProfile(packageId, account, eventId) {
    let unavailable;
    for (const [key, entry] of profiles) {
      if (entry.expires <= Date.now()) {
        profiles.delete(key);
        continue;
      }
      if (entry.packageId !== packageId || entry.account !== account) continue;
      if (entry.profile) return entry.profile;
      if (entry.eventId === eventId) unavailable = null;
    }
    return unavailable;
  }

  function showActor(account, profile) {
    const label = historyActorLabel(account);
    actor.textContent = profile?.displayName
      ? `Rejected by ${profile.displayName} (${label})`
      : `Rejected by ${label}`;
    actor.title = account;
    avatar.update(profile);
  }

  async function enrich(current) {
    const { packageId, eventId, account, controller } = current;
    if (!readProfile || !isDirectoryActor(account)) return;
    let profile = null;
    try {
      profile = await readProfile(packageId, eventId, {
        actor: account,
        signal: controller.signal,
      });
    } catch {
      // The active rejection remains usable if optional directory enrichment fails.
    }
    const job = getJob(current.id);
    const rejection = job?.jobStatus?.qc?.rejection;
    if (
      selection !== current ||
      controller.signal.aborted ||
      job?.packageId !== packageId ||
      rejection?.eventId !== eventId ||
      rejection.actor !== account
    ) {
      return;
    }
    const key = JSON.stringify([packageId, eventId, account]);
    if (profiles.size >= PROFILE_LIMIT) profiles.delete(profiles.keys().next().value);
    profiles.set(key, {
      packageId,
      eventId,
      account,
      profile,
      expires: Date.now() + (profile ? PROFILE_TTL : FAILURE_TTL),
    });
    current.profile = profile;
    showActor(account, profile);
  }

  function triggers() {
    return [...list.querySelectorAll("[data-job-focus]")].filter(
      (control) => control.dataset.jobFocus === "qc:feedback"
    );
  }

  function updateExpanded() {
    for (const control of triggers()) {
      control.setAttribute("aria-expanded", String(selection?.anchor === control));
    }
  }

  function close({ focus = false, fallback = false } = {}) {
    if (!selection) return;
    const { id, controller } = selection;
    selection = null;
    controller.abort();
    avatar.update(null);
    document.removeEventListener?.("pointerdown", onOutside, true);
    document.removeEventListener?.("focusin", onOutside, true);
    view.removeEventListener?.("scroll", onScroll, true);
    view.removeEventListener?.("resize", position);
    element.hidePopover?.();
    element.hidden = true;
    reason.textContent = "";
    updateExpanded();
    if (focus) restoreFocus(fallback ? null : id);
  }

  function onOutside(event) {
    if (!element.contains(event.target) && !selection?.anchor.contains(event.target)) close();
  }

  function onScroll(event) {
    if (event.target !== scroll && event.target !== element) position();
  }

  function position() {
    if (!selection) return;
    const { anchor } = selection;
    const rect = anchor.getBoundingClientRect();
    const panel = host.getBoundingClientRect();
    const header = host.querySelector?.(".data-catalogue-overlay-panel__header");
    const toolbar = host.querySelector?.(".job-list__toolbar--live");
    const headerBottom = Math.max(
      header?.getBoundingClientRect().bottom ?? 0,
      toolbar?.getBoundingClientRect().bottom ?? 0
    );
    const edge = 8;
    const gap = 4;
    if (
      !list.contains(anchor) ||
      anchor.closest("details:not([open])") ||
      rect.top < Math.max(panel.top, headerBottom, 0) ||
      rect.bottom > Math.min(panel.bottom, view.innerHeight) ||
      rect.left < Math.max(panel.left, 0) ||
      rect.right > Math.min(panel.right, view.innerWidth)
    ) {
      close({ focus: element.contains(document.activeElement), fallback: true });
      return;
    }
    const below = view.innerHeight - rect.bottom - edge - gap;
    const above = rect.top - edge - gap;
    element.style.maxHeight = "";
    const opensAbove = below < element.offsetHeight && above > below;
    element.style.maxHeight = `${Math.max(0, opensAbove ? above : below)}px`;
    const top = opensAbove ? rect.top - gap - element.offsetHeight : rect.bottom + gap;
    const left = Math.min(
      rect.right - element.offsetWidth,
      view.innerWidth - edge - element.offsetWidth
    );
    element.style.top = `${Math.max(edge, top)}px`;
    element.style.left = `${Math.max(edge, left)}px`;
  }

  function sync() {
    if (!selection) return;
    const { id, eventId, packageId, account } = selection;
    const job = getJob(id);
    const rejection = job?.jobStatus?.qc?.rejection;
    const anchor = triggers().find(
      (control) =>
        control.dataset.feedbackJobId === id && control.dataset.feedbackEventId === eventId
    );
    // A replacement row can keep the disclosure only while it represents the same decision.
    if (
      !anchor ||
      job?.packageId !== packageId ||
      rejection?.eventId !== eventId ||
      rejection.actor !== account
    ) {
      close({ focus: element.contains(document.activeElement), fallback: true });
      return;
    }
    selection.anchor = anchor;
    const presentation = getLiveJobPresentation(job);
    context.textContent = [presentation.shortId, presentation.context].filter(Boolean).join(" · ");
    showActor(account, selection.profile);
    time.dateTime = rejection.occurredAtUtc;
    time.textContent = historyTimeLabel(rejection.occurredAtUtc);
    if (reason.textContent !== rejection.reason) reason.textContent = rejection.reason;
    updateExpanded();
    position();
  }

  function createButton(job) {
    const { eventId } = job.jobStatus.qc.rejection;
    const control = document.createElement("button");
    control.type = "button";
    control.className = "job-card__comments job-qc-feedback-trigger";
    control.dataset.jobFocus = "qc:feedback";
    control.dataset.feedbackJobId = job.id;
    control.dataset.feedbackEventId = eventId;
    control.textContent = "QC feedback";
    const { shortId, context: scope } = getLiveJobPresentation(job);
    control.title = ["QC feedback", shortId, scope].filter(Boolean).join(" · ");
    control.setAttribute("aria-label", control.title);
    control.setAttribute("aria-controls", element.id);
    control.setAttribute("aria-haspopup", "dialog");
    control.setAttribute("aria-expanded", "false");
    control.addEventListener("click", () => {
      const currentJob = getJob(job.id);
      const rejection = currentJob?.jobStatus?.qc?.rejection;
      if (
        !list.contains(control) ||
        currentJob?.packageId !== job.packageId ||
        rejection?.eventId !== eventId
      ) {
        return;
      }
      if (selection?.anchor === control) {
        close({ focus: true });
        return;
      }
      close();
      onOpen();
      const { packageId } = currentJob;
      const account = rejection.actor;
      const profile =
        getHistoryProfile?.(packageId, account) ?? cachedProfile(packageId, account, eventId);
      selection = {
        id: job.id,
        packageId,
        eventId,
        account,
        profile,
        anchor: control,
        controller: new AbortController(),
      };
      element.hidden = false;
      element.showPopover?.();
      scroll.scrollTop = 0;
      document.addEventListener?.("pointerdown", onOutside, true);
      document.addEventListener?.("focusin", onOutside, true);
      view.addEventListener?.("scroll", onScroll, true);
      view.addEventListener?.("resize", position);
      sync();
      if (selection) {
        dismiss.focus({ preventScroll: true });
        if (profile === undefined) void enrich(selection);
      }
    });
    return control;
  }

  function onEscape(event) {
    if (event.key !== "Escape" || !selection) return;
    event.preventDefault();
    event.stopPropagation();
    close({ focus: true });
  }
  element.addEventListener("keydown", onEscape);
  list.addEventListener("keydown", onEscape);
  dismiss.addEventListener("click", () => close({ focus: true }));

  return {
    createButton,
    getCachedProfile: cachedProfile,
    sync,
    close,
    destroy() {
      close();
      profiles.clear();
      list.removeEventListener("keydown", onEscape);
      element.remove();
    },
  };
}
