// Version only changed routes so existing completions elsewhere stay intact.
export const ONBOARDING_FLOW_VERSION = 3;
export const MAIN_ONBOARDING_FLOW_VERSION = 6;

export function getOnboardingFlowVersion(routeName) {
  const normalizedRouteName = String(routeName ?? "main")
    .trim()
    .toLowerCase();
  return normalizedRouteName === "main" ? MAIN_ONBOARDING_FLOW_VERSION : ONBOARDING_FLOW_VERSION;
}

export const ONBOARDING_WELCOME_CONTENT = Object.freeze({
  main: {
    title: "Welcome to Product Catalogue",
    description: "Take a short tour of the main controls and Product workflows.",
  },
  dashboard: {
    title: "Welcome to Dashboard",
    description: "Take a short tour of activity ranges, filters and Product workflows.",
  },
  analyze: {
    title: "Welcome to Analyze",
    description: "Take a short tour of adding Products and reviewing their data and reports.",
  },
  review: {
    title: "Welcome to Product Review",
    description: "Take a short tour of adding Products and comparing them side by side.",
  },
});
const SAVED_PREFERENCES_DESCRIPTION =
  "Auto-save remembers settings in this browser. Turning it off removes the saved value without changing the current setting. Restore defaults restores settings without changing Auto-save. Start introduction replays this guide.";

export const ONBOARDING_STEPS = Object.freeze({
  main: [
    {
      id: "main-navigation",
      title: "Move between workspaces",
      description:
        "Dashboard shows activity, Analyze inspects Products, and Review compares them. From the main map, these links open a new tab and leave the map available.",
      selectors: [".header-center"],
      placement: "below",
    },
    {
      id: "main-product-search",
      title: "Find a Product",
      description:
        "Open the navbar Product search action to search Products from active map sources. Choose a result to locate the Product on the map and open its popup.",
      selectors: ["[data-onboarding-target='product-search']"],
      // Anchor the card beside the visible search panel, or its navbar trigger.
      placement: "adjacent-left",
      positionSelectors: ["#main-map-product-search"],
    },
    {
      id: "main-locator",
      title: "Find a location",
      description:
        "Open the navbar Locator action to search addresses, populated places and postal locations in Denmark and Greenland. Choosing a result moves the map without selecting a Product.",
      selectors: ["#main-map-locator-button"],
      // Position beside the Locator surface without covering its suggestions.
      placement: "adjacent-left",
      positionSelectors: ["#main-map-locator-surface"],
    },
    {
      id: "main-data-sources",
      title: "Choose Data sources",
      description:
        "Data sources lets you enable or disable Product sources and choose which sources are active on the map.",
      selectors: [".pc-data-source-panel"],
      placement: "left",
      reveal: {
        triggerSelector: "#data-sources-button",
        openSelector: ".pc-data-source-panel",
      },
    },
    {
      id: "main-filters",
      title: "Filter visible Products",
      description:
        "Filters narrow Products by Display scale, Status and Usage band; Idle is excluded by default. The count beside Filters shows active filters.",
      selectors: ["#attribute-filter-panel"],
      placement: "left",
      reveal: {
        triggerSelector: "#filter-button",
        openSelector: "#attribute-filter-panel",
      },
    },
    {
      id: "main-map",
      title: "Inspect Products",
      description:
        "Hover highlights a Product temporarily without changing selection. Click normally to open a Product, or choose from the overlap picker when Products overlap.",
      selectors: ["#viewDiv"],
      placement: "left-center",
      highlight: false,
      requires: "main-product-popup",
      advanceOnReady: true,
    },
    {
      id: "main-popup-actions",
      title: "Use the Product popup",
      description:
        "When available, the popup action row contains Pause/Resume, Discard, Send/Accept and Tools. Disabled actions explain when an operation is unavailable.",
      selectors: ["#viewDiv"],
      placement: "adjacent-horizontal",
      popupAnchor: "actions",
      requires: "main-product-popup",
    },
    {
      id: "main-product-collection",
      title: "Build a Product Collection",
      description:
        "Use Product Collection in a Product popup to add it. Select its name in the tray to locate it on the map and open its popup. Use Analyze or Review to open a supported collection.",
      selectors: ["#viewDiv"],
      placement: "adjacent-horizontal",
      popupAnchor: "collection",
      requires: "main-product-popup",
    },
    {
      id: "main-preferences",
      title: "Choose your display settings",
      description:
        "Theme switches between Light (sun) and Dark (moon). Scale hiding is an optional Main-map setting and defaults to off.",
      selectors: [".pc-preferences-panel__setting--theme"],
      highlightSelectors: [
        ".pc-preferences-panel__setting--theme",
        ".pc-preferences-panel__setting--scale",
      ],
      placement: "left",
      reveal: {
        triggerSelector: "#preferences-button",
        openSelector: "#preferences-panel",
      },
    },
    {
      id: "main-saved-preferences",
      title: "Remember your preferences",
      description: SAVED_PREFERENCES_DESCRIPTION,
      selectors: [".pc-preferences-panel__group"],
      highlightSelectors: [
        ".pc-preferences-panel__group",
        ".pc-preferences-panel__introduction-action",
      ],
      placement: "left",
      reveal: {
        triggerSelector: "#preferences-button",
        openSelector: "#preferences-panel",
      },
    },
  ],
  dashboard: [
    {
      id: "dashboard-navigation",
      title: "Move between workspaces",
      description:
        "Product Catalogue opens the main map; Dashboard shows activity, Analyze inspects Products, and Review compares them. The current workspace is marked in the navbar.",
      selectors: [".header-center"],
      placement: "below",
    },
    {
      id: "dashboard-range",
      title: "Set the activity range",
      description:
        "Choose From and optional To dates and times; valid committed changes apply automatically.",
      selectors: [".pc-dashboard-range-builder"],
      placement: "below",
    },
    {
      id: "dashboard-refresh",
      title: "Refresh activity",
      description:
        "Refresh reloads the current range. The adjacent time records the last successful load.",
      selectors: [".pc-dashboard-refresh-status"],
      placement: "below",
    },
    {
      id: "dashboard-overview",
      title: "Read the overview",
      description:
        "The overview summarizes activity, reports, recorded distribution and current errors. Select Failed events to filter Activity, or select it again to clear the filter. After the introduction, use the information icons to learn how counts are calculated.",
      selectors: [".pc-dashboard-summary"],
      placement: "below",
      keepTargetVisible: true,
    },
    {
      id: "dashboard-filters",
      title: "Narrow the activity list",
      description: "Search activity or filter by type, status, importance, reports and Product.",
      selectors: [".pc-dashboard-filters"],
      placement: "below",
    },
    {
      id: "dashboard-sorting",
      title: "Sort activity",
      description: "Select a sortable column heading to change the activity order.",
      selectors: [".pc-dashboard-sort-button"],
      highlightAll: true,
      placement: "below",
    },
    {
      id: "dashboard-paging",
      title: "Choose how much to show",
      description:
        "Use Previous and Next to browse activity. Rows per page changes how many activities are displayed.",
      selectors: [".pc-dashboard-pagination"],
      placement: "below",
    },
    {
      id: "dashboard-activity-links",
      title: "Use Activity actions",
      description:
        "When rows are available, use History, IC-ENC or Validation in Actions to inspect details and reports. Links opens Analyze or Review in a new tab. Close the detail panel to return to the summaries.",
      selectors: [".pc-dashboard-activity-links", ".pc-dashboard-activity-table__links-heading"],
      placement: "below-end",
      keepTargetVisible: true,
    },
    {
      id: "dashboard-preferences",
      title: "Choose your display settings",
      description: "Use Theme to switch between Light (sun) and Dark (moon).",
      selectors: [".pc-preferences-panel__setting--theme"],
      placement: "left",
      reveal: {
        triggerSelector: "#preferences-button",
        openSelector: "#preferences-panel",
      },
    },
    {
      id: "dashboard-saved-preferences",
      title: "Remember your preferences",
      description: SAVED_PREFERENCES_DESCRIPTION,
      selectors: [".pc-preferences-panel__group"],
      highlightSelectors: [
        ".pc-preferences-panel__group",
        ".pc-preferences-panel__introduction-action",
      ],
      placement: "left",
      reveal: {
        triggerSelector: "#preferences-button",
        openSelector: "#preferences-panel",
      },
    },
  ],
  analyze: [
    {
      id: "analyze-navigation",
      title: "Move between workspaces",
      description:
        "Product Catalogue opens the main map; Dashboard shows activity, Analyze inspects Products, and Review compares them. The current workspace is marked in the navbar.",
      selectors: [".header-center"],
      placement: "below",
    },
    {
      id: "analyze-product-picker",
      title: "Add Products",
      description: "Search the Product catalog and add at least one Product to continue.",
      selectors: [".analyze-dataset-form"],
      placement: "adjacent-horizontal",
      requires: "analyze-selection",
      advanceOnReady: true,
    },
    {
      id: "analyze-product-list",
      title: "Manage Products",
      description:
        "Enable or disable Products without removing them, or remove Products you no longer need. Continue when Product content is ready.",
      selectors: [".analyze-dataset-list"],
      placement: "adjacent-horizontal",
      requires: "analyze-content",
    },
    {
      id: "analyze-product-cards",
      title: "Explore Product content",
      description:
        "Open loaded Product cards individually or use Open all and Collapse all. Explore metadata, History, IC-ENC and Internal validation. Where available, View report opens the viewer and download retrieves the original file.",
      selectors: [".analyze-products"],
      highlightSelectors: [
        "[data-analyze-reading-key='open-all']",
        "[data-analyze-reading-key='collapse-all']",
        ".analyze-product-card__summary",
      ],
      positionSelectors: [".analyze-products__actions"],
      placement: "adjacent-horizontal",
      keepTargetVisible: true,
    },
    {
      id: "analyze-refresh",
      title: "Refresh this workspace",
      description:
        "Use Refresh to reload enabled Products and their content. Workspace data also updates when changes are detected.",
      selectors: [".analyze-workspace-refresh"],
      placement: "adjacent-horizontal",
    },
    {
      id: "analyze-preferences",
      title: "Choose your display settings",
      description: "Use Theme to switch between Light (sun) and Dark (moon).",
      selectors: [".pc-preferences-panel__setting--theme"],
      placement: "left",
      reveal: {
        triggerSelector: "#preferences-button",
        openSelector: "#preferences-panel",
      },
    },
    {
      id: "analyze-saved-preferences",
      title: "Remember your preferences",
      description: SAVED_PREFERENCES_DESCRIPTION,
      selectors: [".pc-preferences-panel__group"],
      highlightSelectors: [
        ".pc-preferences-panel__group",
        ".pc-preferences-panel__introduction-action",
      ],
      placement: "left",
      reveal: {
        triggerSelector: "#preferences-button",
        openSelector: "#preferences-panel",
      },
    },
  ],
  review: [
    {
      id: "review-navigation",
      title: "Move between workspaces",
      description:
        "Product Catalogue opens the main map; Dashboard shows activity, Analyze inspects Products, and Review compares them. The current workspace is marked in the navbar.",
      selectors: [".header-center"],
      placement: "below",
    },
    {
      id: "review-product-picker",
      title: "Compose your comparison",
      description:
        "Search the Product catalog and add at least one Product to continue. Add another Product to compare them side by side.",
      selectors: [".pc-review-product-form"],
      placement: "adjacent-horizontal",
      requires: "review-selection",
      advanceOnReady: true,
    },
    {
      id: "review-workspace-content",
      title: "Choose content for all Products",
      description:
        "The Content controls toggle History, IC-ENC and Validation for all Products. A mixed checkbox means individual Products have different choices; unavailable reports remain clearly marked.",
      selectors: [".pc-review-workspace-content"],
      placement: "adjacent-horizontal",
    },
    {
      id: "review-product-list",
      title: "Adjust individual Products",
      description:
        "Products appear in this list when added. Enable or disable a Product without removing it, and use its History, IC-ENC and Validation checkboxes to override the workspace choices.",
      selectors: [".pc-review-product-list"],
      placement: "adjacent-horizontal",
    },
    {
      id: "review-refresh",
      title: "Refresh the comparison",
      description: "Use Refresh to reload enabled Products and their content.",
      selectors: [".pc-review-product-list__refresh-button"],
      placement: "adjacent-horizontal",
      requires: "review-content",
    },
    {
      id: "review-comparison-board",
      title: "Read Product content",
      description:
        "Explore each Product's selected content. Scroll down for details and across the board to see other Products.",
      selectors: [".pc-review-board"],
      placement: "target-top-right",
    },
    {
      id: "review-preferences",
      title: "Choose your display settings",
      description:
        "Switch between Light (sun) and Dark (moon). Product columns scroll independently by default. Enable Sync scrolling to scroll matching content together.",
      selectors: [".pc-preferences-panel__setting--theme"],
      highlightSelectors: [
        ".pc-preferences-panel__setting--theme",
        "#preferences-review-sync-scrolling-label",
        "#preferences-review-sync-scrolling",
      ],
      placement: "left",
      reveal: {
        triggerSelector: "#preferences-button",
        openSelector: "#preferences-panel",
      },
    },
    {
      id: "review-saved-preferences",
      title: "Remember your preferences",
      description: SAVED_PREFERENCES_DESCRIPTION,
      selectors: [".pc-preferences-panel__group"],
      highlightSelectors: [
        ".pc-preferences-panel__group",
        ".pc-preferences-panel__introduction-action",
      ],
      placement: "left",
      reveal: {
        triggerSelector: "#preferences-button",
        openSelector: "#preferences-panel",
      },
    },
  ],
});
export function getOnboardingSteps(routeName, { platform } = {}) {
  const steps = ONBOARDING_STEPS[routeName] ?? [];
  if (routeName !== "main") return steps;

  // The selected Product shortcut supports both modifiers; show only the
  // platform-appropriate key to keep the tour readable.
  const detectedPlatform =
    platform ??
    (typeof navigator === "undefined"
      ? ""
      : (navigator.userAgentData?.platform ?? navigator.platform ?? ""));
  const modifier = /mac/i.test(String(detectedPlatform)) ? "Cmd" : "Ctrl";
  return steps.map((step) =>
    step.id === "main-map"
      ? {
          ...step,
          description: `${step.description} Use ${modifier}-click to open only the highlighted Product, or ${modifier}+Enter with map focus.`,
        }
      : step
  );
}

export function getOnboardingWelcomeContent(routeName) {
  return ONBOARDING_WELCOME_CONTENT[routeName] ?? ONBOARDING_WELCOME_CONTENT.main;
}
