// The API selects the next edition or update from the exact published dataset.
export function createElectronicExportConfiguration(specification, label) {
  return {
    visible: true,
    displayLabel: label,
    helpText: `Create ${label} export candidate.`,
    leaves: [
      {
        id: "export-candidate",
        label: "Candidate",
        operationKind: "Candidate",
        capability: "popupExport",
        visible: true,
        implemented: true,
        backendTarget: specification,
        handlerId: "export-candidate",
        helpText: `Create the next ${label} export candidate.`,
        confirmation: {
          title: "Export {datasetName}",
          message: `Create the next ${label} export candidate for {datasetName}?`,
          confirmText: "Export",
        },
      },
    ],
  };
}
