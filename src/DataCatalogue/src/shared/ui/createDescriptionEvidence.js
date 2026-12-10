function textElement(tag, value) {
  const element = document.createElement(tag);
  element.textContent = value;
  return element;
}

export function descriptionLanguageLabel(language) {
  return language === null ? "No language" : language === "" ? "Empty language" : language;
}

// Mount stored text only when requested. Original may contain large legacy lists.
export function createDescriptionEvidence(label, entries, { open = false, onListCreated } = {}) {
  const section = document.createElement("section");
  section.className = "dc-description-evidence";
  if (!entries?.length) {
    const status =
      entries === undefined
        ? "Unavailable"
        : entries === null
          ? "No descriptions recorded"
          : "Empty list";
    section.append(textElement("p", `${label}: ${status}`));
    return section;
  }

  const disclosure = document.createElement("details");
  disclosure.append(
    textElement(
      "summary",
      `${label} (${entries.length} ${entries.length === 1 ? "entry" : "entries"})`
    )
  );
  let populated = false;
  function populate() {
    if (!disclosure.open || populated) return;
    populated = true;
    const list = document.createElement("ol");
    list.tabIndex = 0;
    list.setAttribute("aria-label", label);
    for (const { language, description } of entries) {
      const row = document.createElement("li");
      row.append(
        textElement("span", descriptionLanguageLabel(language)),
        textElement("pre", description)
      );
      list.append(row);
    }
    disclosure.append(list);
    onListCreated?.(list);
  }
  disclosure.addEventListener("toggle", populate);
  if (open) {
    disclosure.open = true;
    populate();
  }
  section.append(disclosure);
  return section;
}
