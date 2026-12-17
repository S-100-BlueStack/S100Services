/**
 * Shared popup action presentation for any source-aware Product.
 * This module describes controls; it never grants backend mutation permission.
 * Existing package action IDs are retained for stable reconciliation/onboarding.
 */
export function createPopupWorkflowActions({
  paused = false,
  primaryAction = "send",
  eligibleMembers = null,
  actionEligibility = null,
  subject = "product",
  canonical = false,
  availableOperations = [],
} = {}) {
  const pauseOperation = paused ? "resume" : "pause";
  const primaryOperation = ["accept", "catalogueDataset", "validate", "export"].includes(
    primaryAction
  )
    ? primaryAction
    : "send";
  const primaryLabel =
    primaryOperation === "accept"
      ? canonical
        ? "Acknowledge rejection"
        : "Accept"
      : primaryOperation === "export"
        ? canonical
          ? "Export"
          : "Retry export"
        : primaryOperation === "validate"
          ? "Validate"
          : primaryOperation === "catalogueDataset"
            ? "Catalogue dataset"
            : eligibleMembers?.length
              ? `Send (${eligibleMembers.length})`
              : "Send";
  const operationIcon = (operation) =>
    operation === "catalogueDataset" ? "data" : operation === "accept" ? "check" : "send";
  const isPackage = subject === "package";
  const action = (id, operation, label, icon, helpText) => ({
    id,
    operation,
    label,
    icon,
    helpText,
    ariaLabel: label,
    controlKind: "unavailable-package",
    textEnabled: false,
    disabled: true,
    disabledReason: `Unable to ${operation} this ${subject} right now.`,
    loading: false,
    availability: {
      frontendSupported: true,
      backendAuthorized:
        typeof actionEligibility?.[operation] === "boolean" ? actionEligibility[operation] : null,
      dispatchImplemented: false,
    },
    className: "popup-action-bar__action--workflow",
  });

  const actions = [
    action(
      "package-pause-resume",
      pauseOperation,
      paused ? (canonical ? "Release" : "Resume") : canonical ? "Hold" : "Pause",
      paused ? "play" : "pause",
      canonical
        ? paused
          ? "Release the package for production."
          : "Hold new production while retaining pending observations."
        : paused
          ? `Resume delivery for this ${subject}.`
          : `Pause delivery for this ${subject}.`
    ),
    action(
      "package-discard-export",
      "discard",
      "Discard",
      "x-circle",
      canonical
        ? "Discard the current package candidates. This cannot be undone."
        : isPackage
          ? "Discard the S-101 and S-57 package. This cannot be undone."
          : "Discard this product's active candidate. This cannot be undone."
    ),
    action(
      "package-send-accept",
      primaryOperation,
      primaryLabel,
      operationIcon(primaryOperation),
      primaryOperation === "accept"
        ? canonical
          ? "Close the rejected package and retire all current candidates."
          : isPackage
            ? "Acknowledge rejected candidates without retiring accepted peers."
            : `Accept the ${subject} results.`
        : primaryOperation === "export"
          ? canonical
            ? "Export eligible products in this package."
            : "Retry the retained source observation."
          : primaryOperation === "validate"
            ? "Validate the stored exchange set again."
            : primaryOperation === "catalogueDataset"
              ? "Catalogue the accepted package in S-128."
              : `Send the ${subject} to IC-ENC.`
    ),
  ];
  if (canonical) {
    const extra = {
      export: ["Export", "send"],
      validate: ["Validate", "check"],
      catalogueDataset: ["Catalogue dataset", operationIcon("catalogueDataset")],
      send: ["Send", "send"],
    };
    for (const [operation, [label, icon]] of Object.entries(extra)) {
      if (operation !== primaryOperation && availableOperations.includes(operation)) {
        actions.push(
          action(`package-${operation}`, operation, label, icon, `${label} this package.`)
        );
      }
    }
  }
  return actions;
}
