export function createJobActorAvatar() {
  const element = document.createElement("span");
  element.className = "package-history__avatar";
  element.setAttribute("aria-hidden", "true");
  const fallback = document.createElement("calcite-icon");
  fallback.icon = "user";
  fallback.scale = "s";
  const photo = document.createElement("img");
  photo.alt = "";
  photo.hidden = true;
  photo.addEventListener("load", () => {
    if (photo.getAttribute("src")) photo.hidden = false;
  });
  photo.addEventListener("error", () => {
    photo.hidden = true;
  });
  element.append(fallback, photo);

  return {
    element,
    update(profile) {
      // The History service validates and bounds these image data URLs.
      const source = profile?.photoSrc;
      const next = /^data:image\/(?:png|jpeg);base64,/.test(source ?? "") ? source : null;
      if (photo.getAttribute("src") === next) return;
      photo.hidden = true;
      if (next) photo.setAttribute("src", next);
      else photo.removeAttribute("src");
    },
  };
}
