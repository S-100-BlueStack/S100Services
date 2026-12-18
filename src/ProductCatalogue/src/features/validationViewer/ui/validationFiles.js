import { createValidationViewerAction } from "./validationViewerAction.js";

function labelFor(file) {
  if (/\.vld$/i.test(file.fileName)) return "Validation report";
  if (/-validation-summary\.json$/i.test(file.fileName)) return "Validation summary";
  if (/-validation-shapes\.zip$/i.test(file.fileName)) return "Validation shapes";
  return file.fileName;
}

// The API identifies an export candidate, but supplies no validation run ID.
export function createValidationFiles(product) {
  const container = document.createElement("div");
  container.className = "pc-validation-files";
  const groups = new Map();
  for (const file of product.validationArtifacts) {
    if (!file.candidateId || file.datasetName !== product.datasetName) continue;
    const id = file.candidateId.toLowerCase();
    if (!groups.has(id)) groups.set(id, []);
    groups.get(id).push(file);
  }
  for (const [id, files] of groups) {
    const group = document.createElement("section");
    const attempt = product.history?.attempts.find((row) => row.candidateId === id);
    const heading = document.createElement("div");
    heading.className = "pc-validation-files__heading";
    heading.textContent = `Edition ${attempt?.edition ?? product.edition}`;
    group.appendChild(heading);
    const seen = new Map();
    files.sort((a, b) => Number(/\.vld$/i.test(b.fileName)) - Number(/\.vld$/i.test(a.fileName)));
    for (const file of files) {
      const row = document.createElement("div");
      row.className = "pc-validation-files__row popup-candidate-artifacts";
      const label = labelFor(file);
      const n = (seen.get(label) ?? 0) + 1;
      seen.set(label, n);
      const title = n === 1 ? label : `${label} ${n}`;
      const view = createValidationViewerAction(file, product.datasetName);
      const name = view ?? document.createElement("span");
      if (!view) name.textContent = title;
      else if (n > 1) view.textContent = `View report ${n}`;
      name.title = file.fileName;
      const link = document.createElement("a");
      link.href = file.url;
      link.download = file.fileName;
      link.title = file.fileName;
      link.textContent = "Download";
      link.setAttribute("aria-label", `Download ${title} for ${product.datasetName}`);
      row.append(name, link);
      group.appendChild(row);
    }
    container.appendChild(group);
  }
  return container;
}
