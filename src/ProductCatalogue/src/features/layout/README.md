# Shared navbar primary navigation

The four primary route links in `public/components/navbar.html` use native HTML
`<a>` elements. The accepted `calcite-link` experiment in candidate v3 was
reverted because its native inline anchor could not provide a full-height
clickable area and the separate application underline through public Calcite
styling. Artifact/download links in Analyze and Review still use Calcite Link.

- Keep the `data-nav-*` attributes and the existing URL-building/navigation
  policy. Main Map opens Dashboard/Analyze/Review in new tabs; workspace routes
  navigate in the same tab, preserving `target` and `rel` behavior.
- `navbarRouteState.js` sets `aria-current="page"` on exactly one route.
  The active link has a fixed white 3px indicator at the navbar's bottom edge.
- Other links animate the same white indicator from left to right on hover or
  keyboard focus. The entire link height is clickable, not just the text; the
  native pointer cursor, Enter activation, keyboard focus and visited link
  contrast all remain available. Respect `prefers-reduced-motion`.
- Descriptive route labels do not show duplicate application hover tooltips.
  The shared help system still owns tooltips for icon-only actions and other
  controls; framework map controls remain untouched.
- Keep focus outlines visible. Do not manipulate Calcite shadow DOM or replace
  standard anchor navigation with custom click handlers.

For manual verification, hover the top, text and bottom of each link in both
application themes. Check pointer and click across the full 50px navbar height,
animated hover/focus versus solid current-route indicator, reduced-motion
behavior, Tab/Enter navigation, and Main Map new-tab links.

## Narrow-screen route layout

At widths up to 900 px, the four routes use a compact two-row navbar. The native route
links remain keyboard-accessible in a horizontally scrollable first row. The second row
wraps complete refresh/time and Notifications/Preferences groups. The Main Map still
prepends the Search and Locator actions before Filters and Data sources. Each popover
retains its own anchor, and the route links retain their desktop height and indicator.
On Dashboard, Analyze and Review, the utility group is the only visible tool group;
it has no leading separator or separator padding. Main Map retains both separators.

Check Preferences and Notifications at 320, 390, 620, 820 and 1280 px in both themes.
Check that keyboard focus brings clipped route links into view and that Main Map tools keep
their state and anchor during resize. The navbar uses native Calcite scale M and public
action color tokens for default, hover, pressed and persistent active states.

## Refresh timestamp

The Main Map timestamp reserves the same clock-width slot before, during and after a refresh.
Manual refresh uses the shared source refresh coordinator's start and completion events. A CSS
animation reveals one to four dots without resizing the slot or introducing a JavaScript timer.
Reduced motion displays four static dots. The existing tooltip and accessible label describe
refreshing data; a complete success publishes the new time, while a failed or incomplete manual
refresh restores the previous successful presentation. The compatibility source finishing alone
must not end the animation while another active source is still refreshing.
