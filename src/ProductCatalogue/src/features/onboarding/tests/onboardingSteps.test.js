import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import {
  ONBOARDING_STEPS,
  getOnboardingFlowVersion,
  getOnboardingSteps,
  getOnboardingWelcomeContent,
} from "../config/onboardingSteps.js";
import { calculatePopoverPosition } from "../ui/onboardingUi.js";

const expected = {
  main: [
    "navigation",
    "product-search",
    "locator",
    "data-sources",
    "filters",
    "map",
    "popup-actions",
    "product-collection",
    "preferences",
    "saved-preferences",
  ],
  dashboard: [
    "navigation",
    "range",
    "refresh",
    "overview",
    "filters",
    "sorting",
    "paging",
    "activity-links",
    "preferences",
    "saved-preferences",
  ],
  analyze: [
    "navigation",
    "product-picker",
    "product-list",
    "product-cards",
    "refresh",
    "preferences",
    "saved-preferences",
  ],
  review: [
    "navigation",
    "product-picker",
    "workspace-content",
    "product-list",
    "refresh",
    "comparison-board",
    "preferences",
    "saved-preferences",
  ],
};

for (const [route, suffixes] of Object.entries(expected)) {
  test(`${route} has deterministic route-specific coverage and controls`, () => {
    const steps = getOnboardingSteps(route);
    assert.deepEqual(
      steps.map((step) => step.id),
      suffixes.map((id) => `${route}-${id}`)
    );
    assert.match(getOnboardingWelcomeContent(route).title, /Welcome/);
    for (const step of steps) {
      assert.ok(step.title && step.description && step.selectors.length);
      assert.equal(step.behavior, undefined);
      assert.doesNotMatch(step.selectors.join(" "), /nth-child|shadow| input|theme-toggle/);
      assert.doesNotMatch(
        step.description,
        /Apply button|preset|Since yesterday|Last 7 days|localStorage|backend|generation/i
      );
    }
    const copy = steps.map((step) => step.description).join(" ");
    assert.match(copy, /Light \(sun\).*Dark \(moon\)/);
    assert.match(copy, /Auto-save/);
    assert.match(copy, /Restore defaults.*without changing Auto-save/);
    assert.match(copy, /Start introduction/);
    if (route !== "main") {
      assert.doesNotMatch(copy, /Scale hiding|Ctrl|Cmd/);
      assert.doesNotMatch(
        steps.flatMap((step) => step.selectors).join(" "),
        /viewDiv|filter-button|data-sources|product-search|locator|popup/
      );
    }
  });
}

test("preserves route completion versions and rejects unknown route steps", () => {
  assert.equal(getOnboardingFlowVersion("main"), 6);
  for (const route of ["dashboard", "analyze", "review"])
    assert.equal(getOnboardingFlowVersion(route), 3);
  assert.deepEqual(getOnboardingSteps("unknown"), []);
  const ids = Object.values(ONBOARDING_STEPS)
    .flat()
    .map((step) => step.id);
  assert.equal(new Set(ids).size, ids.length);
});

test("separates Product search and Locator and teaches the accepted direct-selection shortcut", () => {
  const steps = getOnboardingSteps("main");
  assert.match(
    steps.find((step) => step.id === "main-product-search").description,
    /navbar Product search action.*active map sources.*popup/
  );
  assert.match(
    steps.find((step) => step.id === "main-locator").description,
    /navbar Locator action.*without selecting a Product/
  );
  assert.equal(steps.find((step) => step.id === "main-product-search").placement, "adjacent-left");
  assert.deepEqual(steps.find((step) => step.id === "main-product-search").positionSelectors, [
    "#main-map-product-search",
  ]);
  assert.equal(steps.find((step) => step.id === "main-locator").placement, "adjacent-left");
  assert.deepEqual(steps.find((step) => step.id === "main-locator").positionSelectors, [
    "#main-map-locator-surface",
  ]);
  assert.match(
    steps.find((step) => step.id === "main-map").description,
    /Click normally.*overlap picker/
  );
  const mapStep = getOnboardingSteps("main", { platform: "Win32" }).find(
    (step) => step.id === "main-map"
  );
  assert.match(mapStep.description, /Ctrl-click.*Ctrl\+Enter/);
  assert.doesNotMatch(mapStep.description, /Cmd|macOS|Collection/);
  const macStep = getOnboardingSteps("main", { platform: "macOS" }).find(
    (step) => step.id === "main-map"
  );
  assert.match(macStep.description, /Cmd-click.*Cmd\+Enter/);
  assert.doesNotMatch(macStep.description, /Ctrl|Windows/);
  assert.equal(
    steps.some((step) => step.id === "main-shortcuts"),
    false
  );
  assert.match(steps[0].description, /new tab/);

  const dataSourceStep = steps.find((step) => step.id === "main-data-sources");
  assert.match(dataSourceStep.description, /enable or disable Product sources/);
  assert.doesNotMatch(dataSourceStep.description, /at least one|keep .* enabled|must .* enabled/i);
  assert.deepEqual(dataSourceStep.reveal, {
    triggerSelector: "#data-sources-button",
    openSelector: ".pc-data-source-panel",
  });
  assert.deepEqual(dataSourceStep.selectors, [".pc-data-source-panel"]);

  const filterStep = steps.find((step) => step.id === "main-filters");
  assert.deepEqual(filterStep.reveal, {
    triggerSelector: "#filter-button",
    openSelector: "#attribute-filter-panel",
  });
  assert.deepEqual(filterStep.selectors, ["#attribute-filter-panel"]);

  const preferences = steps.find((step) => step.id === "main-preferences");
  assert.match(preferences.description, /Scale hiding.*defaults to off/);
});

test("conditional workspace guidance uses route-stable empty-state anchors", () => {
  const dashboard = getOnboardingSteps("dashboard");
  const analyze = getOnboardingSteps("analyze");
  const review = getOnboardingSteps("review");

  const dashboardLinks = dashboard.find((step) => step.id === "dashboard-activity-links");
  assert.deepEqual(dashboardLinks.selectors, [
    ".pc-dashboard-activity-links",
    ".pc-dashboard-activity-table__links-heading",
  ]);
  assert.match(
    dashboardLinks.description,
    /When rows are available.*in Actions.*Links opens Analyze or Review in a new tab/
  );

  const analyzeCards = analyze.find((step) => step.id === "analyze-product-cards");
  assert.deepEqual(analyzeCards.selectors, [".analyze-products"]);
  assert.match(
    analyzeCards.description,
    /Open loaded Product cards.*IC-ENC and Internal validation.*View report opens the viewer.*download retrieves the original file/
  );

  const reviewProducts = review.find((step) => step.id === "review-product-list");
  assert.deepEqual(reviewProducts.selectors, [".pc-review-product-list"]);
  assert.match(reviewProducts.description, /Products appear in this list when added/);

  const reviewBoard = review.find((step) => step.id === "review-comparison-board");
  assert.deepEqual(reviewBoard.selectors, [".pc-review-board"]);
  assert.match(reviewBoard.description, /Explore each Product's selected content/);

  for (const step of [analyzeCards, reviewProducts, reviewBoard]) {
    assert.doesNotMatch(step.selectors.join(" "), /__item|pc-review-column|analyze-product-card/);
  }
});

test("Preferences guidance opens the real shared panel and targets runtime then saved content", () => {
  for (const route of ["main", "dashboard", "analyze", "review"]) {
    const steps = getOnboardingSteps(route);
    const runtime = steps.find((step) => step.id === `${route}-preferences`);
    const saved = steps.find((step) => step.id === `${route}-saved-preferences`);
    const reveal = { triggerSelector: "#preferences-button", openSelector: "#preferences-panel" };

    assert.deepEqual(runtime.reveal, reveal);
    assert.deepEqual(saved.reveal, reveal);
    assert.deepEqual(runtime.selectors, [".pc-preferences-panel__setting--theme"]);
    assert.deepEqual(saved.selectors, [".pc-preferences-panel__group"]);
    assert.ok(saved.highlightSelectors.includes(".pc-preferences-panel__introduction-action"));
    if (route === "main") {
      assert.ok(runtime.highlightSelectors.includes(".pc-preferences-panel__setting--scale"));
    }
    assert.equal(runtime.placement, "left");
    assert.equal(saved.placement, "left");
  }
});

test("all configured targets exist in authoritative application-owned renderers", async () => {
  const paths = [
    "public/components/navbar.html",
    "index.html",
    "src/features/map/search/mainMapSearchControls.js",
    "src/features/map/locator/mainMapLocator.js",
    "src/features/map/filters/attributeFilterPanel.js",
    "src/features/dataSources/ui/dataSourcePanel.js",
    "src/features/preferences/ui/preferencesPanel.js",
    "src/features/productCollection/ui/productCollectionTray.js",
    "src/features/dashboard/ui/dashboardPage.js",
    "src/features/analyze/ui/analyzeSidebar.js",
    "src/features/review/ui/reviewSidebar.js",
    "src/features/review/ui/reviewBoard.js",
  ];
  const sources = (
    await Promise.all(
      paths.map((path) => readFile(new URL(`../../../../${path}`, import.meta.url), "utf8"))
    )
  ).join("\n");
  for (const step of Object.values(ONBOARDING_STEPS).flat()) {
    const selectors = [
      ...step.selectors,
      ...(step.highlightSelectors ?? []),
      ...(step.positionSelectors ?? []),
      ...(step.reveal ? [step.reveal.triggerSelector, step.reveal.openSelector] : []),
    ];
    for (const selector of selectors) {
      if (selector === "[data-onboarding-target='product-search']") {
        assert.match(sources, /onboardingTarget = "product-search"/);
      } else if (selector.startsWith("[data-analyze-reading-key=")) {
        const key = selector.split("'")[1];
        assert.match(sources, new RegExp(`markReadingKey\\(\\w+, "${key}"\\)`));
      } else {
        assert.ok(sources.includes(selector.slice(1)), `${step.id}: ${selector}`);
      }
    }
  }
});

test("onboarding import graph cannot initialize main-map or workspace services", async () => {
  const visited = new Set();
  async function visit(url) {
    if (visited.has(url.href)) return;
    visited.add(url.href);
    const source = await readFile(url, "utf8");
    assert.doesNotMatch(source, /@arcgis|@esri|fetch\(|apiGet|scaleVisibility/);
    for (const [, specifier] of source.matchAll(/from\s+["']([^"']+)["']/g)) {
      assert.ok(specifier.startsWith("."));
      const dependency = new URL(specifier, url);
      assert.ok(dependency.pathname.includes("/features/onboarding/"));
      await visit(dependency);
    }
  }
  await visit(new URL("../services/onboardingService.js", import.meta.url));
});

test("main search guidance stays near its navbar action and beside an opened panel", () => {
  const triggerPosition = calculatePopoverPosition({
    popoverRect: { width: 340, height: 190 },
    targetRect: { left: 750, top: 60, right: 782, bottom: 92, width: 32, height: 32 },
    placement: "adjacent-left",
    viewportWidth: 1440,
    viewportHeight: 900,
    minimumTop: 68,
  });
  assert.deepEqual(triggerPosition, { centered: false, top: 68, left: 398 });
  const panelPosition = calculatePopoverPosition({
    popoverRect: { width: 340, height: 190 },
    targetRect: { left: 750, top: 100, right: 1102, bottom: 350, width: 352, height: 250 },
    placement: "adjacent-left",
    viewportWidth: 1440,
    viewportHeight: 900,
    minimumTop: 68,
  });
  assert.deepEqual(panelPosition, { centered: false, top: 100, left: 398 });
  assert.ok(panelPosition.left + 340 < 750, "guidance must not cover suggestions");
});

test("places map guidance to the upper left of Product search", () => {
  const position = calculatePopoverPosition({
    popoverRect: { width: 340, height: 190 },
    targetRect: {
      left: 640,
      top: 60,
      right: 1080,
      bottom: 100,
      width: 440,
      height: 40,
    },
    placement: "adjacent-left",
    viewportWidth: 1728,
    viewportHeight: 900,
    minimumTop: 68,
  });

  assert.deepEqual(position, {
    centered: false,
    top: 68,
    left: 288,
  });
});
test("keeps an adjacent Product search card on the right when horizontal space exists", () => {
  const position = calculatePopoverPosition({
    popoverRect: { width: 340, height: 190 },
    targetRect: {
      left: 640,
      top: 60,
      right: 1080,
      bottom: 100,
      width: 440,
      height: 40,
    },
    placement: "adjacent-horizontal",
    viewportWidth: 1728,
    viewportHeight: 900,
    minimumTop: 68,
  });
  assert.deepEqual(position, {
    centered: false,
    top: 68,
    left: 1092,
  });
});
test("uses the left side when an adjacent card has no room on the right", () => {
  const position = calculatePopoverPosition({
    popoverRect: { width: 340, height: 190 },
    targetRect: {
      left: 1120,
      top: 60,
      right: 1600,
      bottom: 100,
      width: 480,
      height: 40,
    },
    placement: "adjacent-horizontal",
    viewportWidth: 1728,
    viewportHeight: 900,
    minimumTop: 68,
  });

  assert.deepEqual(position, {
    centered: false,
    top: 68,
    left: 768,
  });
});
test("places Review guidance inside the top-right of the highlighted columns", () => {
  const position = calculatePopoverPosition({
    popoverRect: { width: 340, height: 190 },
    targetRect: {
      left: 330,
      top: 70,
      right: 1140,
      bottom: 820,
      width: 810,
      height: 750,
    },
    placement: "target-top-right",
    viewportWidth: 1440,
    viewportHeight: 900,
    minimumTop: 62,
  });
  assert.deepEqual(position, {
    centered: false,
    top: 82,
    left: 788,
  });
});

test("workspace guidance reflects automatic ranges, current content controls and refresh", () => {
  const descriptions = (route) =>
    getOnboardingSteps(route)
      .map((step) => step.description)
      .join(" ");
  assert.match(descriptions("dashboard"), /valid committed changes apply automatically/);
  assert.match(descriptions("dashboard"), /last successful load/);
  assert.match(descriptions("dashboard"), /Failed events.*select it again to clear/);
  assert.match(descriptions("dashboard"), /After the introduction.*information icons/);
  assert.match(descriptions("dashboard"), /sortable column/);
  assert.match(descriptions("dashboard"), /Previous and Next.*Rows per page/);
  assert.doesNotMatch(
    getOnboardingSteps("dashboard").find((step) => step.id === "dashboard-filters").description,
    /summary row/
  );
  assert.match(descriptions("analyze"), /Open all and Collapse all/);
  assert.match(descriptions("analyze"), /Refresh.*enabled Products/);
  assert.match(descriptions("review"), /History, IC-ENC and Validation for all Products/);
  assert.match(descriptions("review"), /override the workspace choices/);
  assert.match(descriptions("review"), /Scroll down for details and across the board/);
  assert.match(
    descriptions("review"),
    /independently by default.*Sync scrolling.*matching content/
  );
  assert.match(
    descriptions("main"),
    /Product Collection in a Product popup.*Select its name in the tray.*open its popup/
  );
});

test("places below-target guidance above a low control when it fits there", () => {
  assert.deepEqual(
    calculatePopoverPosition({
      popoverRect: { width: 300, height: 180 },
      targetRect: { left: 15, right: 310, top: 420, bottom: 455, width: 295, height: 35 },
      placement: "below",
      viewportWidth: 340,
      viewportHeight: 480,
      minimumTop: 60,
    }),
    { centered: false, top: 228, left: 15 }
  );
});

test("Activity Actions placement keeps a low card out of a neighboring desktop detail pane", () => {
  const step = getOnboardingSteps("dashboard").find(
    (step) => step.id === "dashboard-activity-links"
  );
  const targetRect = { left: 825, right: 1000, top: 630, bottom: 662, width: 175, height: 32 };
  const card = { width: 340, height: 215 };
  const position = calculatePopoverPosition({
    popoverRect: card,
    targetRect,
    protectedRect: targetRect,
    placement: step.placement,
    viewportWidth: 1440,
    viewportHeight: 780,
    minimumTop: 72,
  });
  assert.ok(position.left + card.width <= targetRect.right);
  assert.ok(position.top + card.height <= targetRect.top);
});

test("Analyze short-screen fallback minimizes unavoidable overlap above the lower heading", () => {
  const card = { width: 296, height: 164 };
  const targetRect = { left: 12, right: 308, top: 157, bottom: 194, width: 296, height: 37 };
  const protectedRect = { ...targetRect, bottom: 241, height: 84 };
  const dimensions = {
    popoverRect: card,
    targetRect,
    placement: "adjacent-horizontal",
    viewportWidth: 320,
    viewportHeight: 250,
    minimumTop: 72,
  };
  const ordinary = calculatePopoverPosition(dimensions);
  const position = calculatePopoverPosition({ ...dimensions, protectedRect });
  assert.equal(position.top, 72);
  assert.ok(position.top + card.height <= 250 - 12);
  assert.ok(position.top < ordinary.top);
  assert.ok(position.top + card.height > protectedRect.top, "some overlap is unavoidable");
});

const dashboardActionsRect = {
  left: 735,
  right: 900,
  top: 248,
  bottom: 280,
  width: 165,
  height: 32,
};
const dashboardActionsPlacement = {
  popoverRect: { width: 340, height: 215 },
  targetRect: dashboardActionsRect,
  protectedRect: dashboardActionsRect,
  placement: "below-end",
  viewportWidth: 1440,
  viewportHeight: 430,
  minimumTop: 72,
};

test("Activity Actions uses a clear left fallback when neither vertical position fits", () => {
  const position = calculatePopoverPosition(dashboardActionsPlacement);
  assert.deepEqual(position, { centered: false, left: 383, top: 203 });
  assert.equal(position.left + dashboardActionsPlacement.popoverRect.width + 12, 735);
});

test("Activity Actions keeps a fitting below or above position even when the left side fits", () => {
  assert.deepEqual(
    calculatePopoverPosition({ ...dashboardActionsPlacement, viewportHeight: 780 }),
    { centered: false, left: 560, top: 292 }
  );

  const lowerActions = { ...dashboardActionsRect, top: 328, bottom: 360 };
  assert.deepEqual(
    calculatePopoverPosition({
      ...dashboardActionsPlacement,
      targetRect: lowerActions,
      protectedRect: lowerActions,
      viewportHeight: 540,
    }),
    { centered: false, left: 560, top: 101 }
  );
});

test("Activity Actions keeps the best-effort position when a narrow viewport cannot fit the left fallback", () => {
  const narrowActions = { ...dashboardActionsRect, left: 95, right: 260 };
  assert.deepEqual(
    calculatePopoverPosition({
      ...dashboardActionsPlacement,
      targetRect: narrowActions,
      protectedRect: narrowActions,
      viewportWidth: 390,
    }),
    { centered: false, left: 12, top: 203 }
  );
});

test("the Activity Actions left fallback leaves other placement modes unchanged", () => {
  assert.deepEqual(calculatePopoverPosition({ ...dashboardActionsPlacement, placement: "below" }), {
    centered: false,
    left: 647.5,
    top: 203,
  });
  assert.deepEqual(
    calculatePopoverPosition({ ...dashboardActionsPlacement, placement: "adjacent-horizontal" }),
    { centered: false, left: 912, top: 203 }
  );
});
