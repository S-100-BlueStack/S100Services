# Application tooltips

`helpTooltip.js` provides one application-owned visual tooltip for compact controls across the Main Map, navbar, Dashboard, Analyze, Review and supporting panels.

`globalHelpTooltips.js` delegates help for application-owned controls. Inferred help is
limited to icon-only actions. Visible text, field names and ordinary choices provide their
own labels. Producers author a `title` when users need additional information, such as a
full refresh timestamp, a next sort direction or an unavailable-action reason. The global
owner captures useful authored titles in `data-app-original-title` and removes the native
`title`. The Last updated presentation can read this stored value after a failed refresh.
A producer can set a new title to replace it. The owner retires redundant titles and
detached targets, preserves accessible names and updates open help in place.

Popup actions keep local bindings and Escape rules through `popupActionHelp.js`.
Enabled Tools entries use their visible text. A consequential or unavailable entry
can still supply help; unavailable entries use the menu node for hover and the
button's accessible description. Product-error triggers own a separate selectable
overlay.

Mouse help follows the pointer within the viewport and disappears on leave unless
the anchor has visible keyboard focus. A click leaves native focus intact without
pinning hover help. Native `:focus-visible` and the application's programmatic
visible-focus state keep keyboard help available. Ordinary help dismisses on Escape
without consuming it. Popup and explicit metric help keep their existing priority.

The one visual overlay is pointer-transparent and shares the existing theme tokens.
Use public component hosts and keep ArcGIS-owned map chrome outside the delegated
system.

## Historical R05 onboarding isolation and self-describing controls (candidate record)

During an active Introduction tour, `onboardingUi` marks `document.body` with
`data-pc-onboarding-active` and publishes the application-owned `pc-onboarding-start`
event. Shared help dismisses a visible tooltip and refuses to show another one
while the tour is active. The tour removes the marker during ordinary completion,
Escape, restart and teardown; later pointer or focus interactions can show help
again. No framework shadow DOM is inspected, and accessible control names are
not removed.

Visible Dashboard filters and page-size choices and Review content choices
no longer show redundant hover help. Product names already printed in Dashboard
and Review likewise have no repeated name tooltip. The existing Review checkbox
`aria-label` values, unavailable-action reasons, icon-only action help and the
selectable popup error details remain available.

The reviewed Current-to-Proposed wording is implemented in the R05 v2
candidate: navbar, search, Filters, Dashboard activity/reports, Analyze/Review,
Preferences and ordinary popup action help use shorter labels. Visible Product
option names do not produce redundant hover titles. This change does not
override backend-supplied disabled reasons, remove accessible names or suppress
selectable Product-error details. Local browser acceptance was pending at the time of this
candidate. FI-043 and the DSA-04 correction were subsequently accepted; review the
current tooltip and Introduction implementation before changing behavior. This record
does not establish separate R05 browser acceptance.

## Explicit metric help

Controls that deliberately explain a metric can opt into delegated activation with
`data-app-help-on-click`. Their accessible name identifies the metric, while
`data-app-original-title` supplies the explanation without a native title. Hover
and focus use the same overlay as other application controls; activation can reopen
help after Escape. Escape consumes the event only while explicit help is open and
its trigger owns focus. Consumers with their own Escape handler must respect
`defaultPrevented`. Ordinary hover help and popup-specific Escape behavior are
unchanged. Visible Dashboard KPI cards are excluded from redundant delegated help.
