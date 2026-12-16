# DataCatalogue Calcite Usage Log

> 2026-12-14 — Process/Processes supersedes historical Workstream labels for
> live Pipelines. The mock Work stream is unchanged.

Use public components, documented tokens and native controls according to the
owning feature's needs. The [Workspace popup header section](#dc-map-popup-05---native-header-compatibility-exception-2026-11-24)
documents the existing compatibility exception. Dated entries and the original
Jobs/AOI inventory record decisions in their delivery context.

## DC-CREATOR-UX-01 - Creator guidance

Native details and summary keep examples, coverage rules and source links
keyboard-accessible inside the scrolling form. They need no hover, popup
positioning, extra requests or separate visibility state. Native inputs keep
form submission and error focus. The map retains Calcite history actions and
tooltips alongside native Sketch.

Creator uses the public [Sketch visualScale](https://developers.arcgis.com/javascript/latest/references/map-components/components/arcgis-sketch/#visualScale)
at `l` for selection, drawing and contextual tools. The Editor group policy
keeps `s`. Creator reserves 16 rem for AOI (Simple) and 22 rem for AOI (Detailed).
The docked host keeps its basis across operations. Adjacent actions wrap
above attribution before the host shrinks. Native overflow remains available
on constrained maps. Check tool visibility locally after SDK or sizing changes.
Public [Action](https://developers.arcgis.com/calcite-design-system/components/action/)
scale `l` keeps native and completed history on the same pair. The visibility
[Icon](https://developers.arcgis.com/calcite-design-system/components/icon/)
uses `m` inside a native toggle. Visibility, Clear and Fit retain native
keyboard and disabled behavior with 40 px minimum targets. SDK internals
determine actual icon and hit sizes. Check both modes and active tools locally.
A native download anchor supports keyboard use without a click handler or
upload state. No private shadow access or visual scaling transform is used.

## PAGE-01-FE-01 - Assignment information tabs

Use native buttons for a compact ARIA tab strip in the existing information
panel. Arrow keys and Home/End move focus. Enter or Space activates the
focused tab to keep History reads explicit. The selected panel is identified
by its tab. The History view reuses the public Calcite icon and continuation
action with the heading suppressed in Assignment and one panel scrollbar.
The existing native search field retains its form and keyboard semantics.

## DC-PACKAGE-EDITOR-DESCRIPTIONS-FE-01 - Ordered draft and evidence controls

The existing native dialog uses labelled textareas, a fieldset and text
buttons for keyboard editing, explicit replacement, reordering and restoration.
Native input controls keep their identity while the draft changes. Native
details/summary disclosures keep raw Original and History evidence compact
and keyboard accessible. The stored markup preview uses the existing
sanitizer. The shared audit disclosure renders raw strings as text. The
Editor pencil, tooltip and History refresh icon continue to use existing
public Calcite components. The new controls use the existing light and dark
theme tokens.

Correction 02 uses a definition list with native inputs and prefilled textareas.
The remove action uses the public Calcite trash icon in a labelled native
button. A secondary reorder action exposes keyboard-accessible move buttons
only while arranging the list. The persistent footer keeps the existing native
Cancel and Save behaviors.

## Creator category and ZIP archive controls

The unnamed native read-only Category field reuses Priority's sizing and
theme. Its label and linked status remain accessible without adding category
data to FormData. Archive controls use neutral wording and keep the required
template filenames in the disclosure. Server metadata remains authoritative.

Native pressed buttons reuse the Creator switch and visible focus treatment.
The labelled native file input preserves the browser picker, keyboard and
Escape behavior. Live status text, native confirmation and existing theme
tokens keep both modes consistent without a custom upload widget.

## DC-CREATOR-EDITOR-02 - Native form and sketch controls

The compact Creator uses labelled native form controls, buttons and status
regions for keyboard semantics, request-state disabling and plain-text input.
It reuses Calcite theme tokens and the public basemap selector. The native
ArcGIS Sketch web component provides the Calcite-based rectangle tool. Clear
AOI and Fit AOI use native text buttons alongside it. Native confirmation covers
discarding draft inputs and explicit abandonment of an uncertain write.

## DC-CREATOR-DUAL-GEOMETRY-01 - Editing switch and map visibility

Two compact native toggle buttons use the existing form's keyboard and
disabled behavior with one visible selected state and linked geometry
feedback. The map visibility button uses public Calcite eye icons and a
stable accessible name. A read-only geometry status describes manual or
automatic AOI. Completed history uses small Calcite Actions with the
public Undo and Redo icons and Calcite tooltips. The actions inherit theme,
hover and disabled styling from Calcite. The same actions invoke public
native Sketch Undo/Redo during drawing and editing and completed history
while idle. Sketch's native history menu stays hidden. The docked host
uses a compact width for each set of drawing tools and keeps the shared
actions aligned during native contextual changes.

## DC-CREATOR-EDITOR-03 - Geometry mode and compact actions

The existing native form now includes a labelled mode select and linked field
feedback. The native Clear and Fit buttons use context-specific accessible
names. The ArcGIS Sketch component still owns drawing, editing and operation
controls. No additional component registration is needed.

## DC-CREATOR-EDITOR-04 - Native coordinate entry controls

Use a compact inline native section inside the existing Geometry fieldset,
with labelled selects, multiline textarea, text buttons and live status/error
regions. This deliberately follows the Creator's native form convention rather
than adding Calcite inputs or a modal over the map. The coordinate controls have
no form names because only accepted geometry is submitted. The browser retains
native text selection and Undo/Redo; Escape closes the section and restores
opener focus. Existing theme tokens and focus styles apply. No new component
registration or private shadow DOM access is needed. The native Sketch toolbar
and Calcite history actions keep their accepted allocation and positions.

## DC-PACKAGE-TIMELINE-04 - Native history avatars (2026-11-25)

Keep the accepted native read-only timeline. A fixed-size native `img` with
empty alternative text and a public `calcite-icon` (`user`) fallback presents
decorative profile imagery next to the accessible recorded actor/name text.
Native image load/error events control the fallback; no custom element
registration, private shadow DOM, or interactive avatar control is needed.
The existing history scroll and focus ownership is unchanged. Theme tokens
style the avatar border/background; no external image origin is introduced.

---

## DC-PACKAGE-TIMELINE-02 - Native history controls (2026-11-25)

The accepted native read-only timeline, scroll region and theme tokens are
retained. A native icon-only history Refresh uses the existing public
`calcite-icon`; a `calcite-button` exposes Load older events or Retry. The
application owns request availability, focus and loading/error announcements.
Controls remain mounted while requests settle, with `aria-disabled` and guarded
handlers; when the final page removes the focused continuation control, focus
returns to the history scroll region (or Refresh when empty). No private Calcite
DOM or new component registration is required. This separate history refresh
is not a return of the Packages header Refresh in Details.

---

## DC-PACKAGE-TIMELINE-01 - Native read-only history list (2026-11-24)

The design preview uses application-owned native `section`, `ol`, `li` and
`time` elements rather than an interactive Calcite list or a second panel.
History entries are read-only, not selectable actions. A focusable, named
scroll region supports native keyboard scrolling; the existing contextual Job
focus recovery handles rerenders. Theme tokens style the compact timeline and
its `:focus-visible` outline. The preview heading and unavailable-history notice
remain outside the bounded scroll region. No private component DOM, new
component registration, custom keyboard navigation or dependency is required.

---

## DC-TERMINOLOGY-WORKSTREAM-01 - Existing component labels (2026-11-24)

Existing native controls and Calcite actions retain their DOM IDs, lifecycle,
focus and keyboard behavior. The user-facing labels and accessible names use
Workstream / Workstreams for the existing Pipeline concept; Workspace remains
unchanged. No new component or private Calcite access is introduced. Older
entries retain their original technical and historical terminology.

---

## DC-PACKAGE-QC-01 - Native segmented work mode preview (2026-11-24)

The existing application-owned live Work Scope section uses two native radio
inputs with associated labels for the Compilation/QC design preview. A shared
radio name provides mutual exclusion and built-in keyboard navigation without
another component registration or custom key handlers. The checked and
`:focus-visible` states style the visible labels using public Calcite theme
colors; forced-colors mode uses system highlight colors. A native status region
announces unavailable QC filtering. Stable native controls avoid replacing focus
during scope option updates and require no Calcite shadow-DOM access. This is
presentation state only, not a second scope or a persisted workflow filter.
The user accepted this design preview. FE-01 below activates filtering.

---

## DC-PACKAGE-QC-01-FE-01 - Native work mode and rejection confirmation

The functional integration retains the mounted native work-mode radios and
removes the preview notice. The rejection dialog uses native `dialog`, a
labelled `textarea` and explicit buttons to keep multiline input, modal focus
and Escape scoped to one confirmation. Existing Calcite buttons remain the
contextual list and Details actions. The decision status and multiline reason
use text nodes, and the new UI styles use public theme tokens.

Correction 01 adds a native labelled Status select to the Packages list. Its
mounted control preserves native keyboard navigation while the list content
changes. QC feedback follows the existing manual native popover pattern to
anchor outside the scrolling panel. It uses a contextual rejection in memory.
Approve uses the public Calcite Button brand style and Reject uses danger.
Calcite Button 5.2 documents brand, danger, inverse and neutral kinds. Undo
approval is neutral. The destructive confirmation is a Calcite Button inside
the existing native dialog. See the [Button API](https://developers.arcgis.com/calcite-design-system/components/button/).

Correction 02 retains the public Calcite decision buttons and native Status
select. Compact native page buttons with Calcite icons keep keyboard focus
in the mounted toolbar while whole Package groups change. The anchored QC
feedback disclosure uses a labelled native scroll region and the existing
History avatar pattern. The recorded rejection appears before optional
profile enrichment and remains available during directory failures.

---

## DC-PACKAGE-DETAILS-PANEL-01 - Shared metadata and native scroll region (2026-11-24)

The Main Map information panel uses an application-owned semantic `aside`, a
native heading and a scroll region with the same `dl` / `dt` / `dd` renderer and
sanitized description content as live Package Assignment. Public `calcite-action`
controls provide information disclosure and Close; `calcite-button` provides
Retry. This intentionally avoids a second Calcite shell or panel lifecycle and
keeps read-only data separate from interactive assignment controls. Following
v1 browser feedback, v2 positions the native aside over the unchanged map and
preserves the existing left-panel shadow. The public icon-based header Refresh
remains mounted but is hidden in Details; error-only Retry remains available.
Existing application theme tokens style the shared fields and both shadows. No private component DOM,
additional component registration, or SDK dependency change is required.

---

## OWNER-01-FE-01 - Workspace popup lock controls (2026-12-02)

The existing native action button and public Calcite `hammer-lock` icon stay
in the compact ArcGIS CustomContent row. App-owned native buttons also handle
the inline confirmation, Cancel and Retry. Native buttons preserve keyboard
activation and allow the same action button to retain focus through async state
changes. Guarded `aria-disabled` keeps unavailable actions inert. Escape cancels
the inline confirmation while it is active and retains the native popup path
otherwise. The controls use the existing light and dark Workspace palette.
The existing header compatibility adapter retains ownership of native header
styling.

## DC-MAIN-MAP-HOVER-01 - Anchored Workspace takeover (2026-12-02)

The existing Calcite Popover import supplies a fixed overlay anchored to the
native lock button. Calcite handles placement, flipping and outside dismissal.
The native buttons keep the existing compact lock row and keyboard activation
through changes to ownership. Cancel receives initial focus when the opener
still has focus. Capture-phase Escape belongs to the prompt only while that
confirmation is active. The app restores focus for explicit dismissal and
retires the prompt on scope, owner or content changes. Public placement and
style APIs keep the overlay outside the row's layout, with square corners and
the existing popup theme. The OWNER-01-FE-01 entry above describes the earlier
inline interaction. DC-MAIN-MAP-AUTO-REFRESH-01 retains this component and
interaction when the prompt uses Claim workspace wording. The existing navbar
text and native list Refresh remain the catalogue freshness and explicit action
surfaces.

## DC-WORKSPACE-LOCK-UX-01 - Workspace claim presentation (2026-12-03)

Native buttons keep the existing focusable action across ownership states.
Calcite brand, inverse text and focus tokens distinguish the filled Claim
workspace and Confirm actions. Release workspace, Cancel and Retry use the
outlined native style. The hammer-lock icon still uses the public Calcite icon.

The existing Calcite Popover now mounts on the document body, independent of
ArcGIS CustomContent sizing and clipping. Public element anchoring, fixed
placement and flipping remain active. The app owns composed-path outside
click dismissal and capture-phase Escape for the current token. The opener
and prompt may have different focus roots. Both follow the document color
scheme. The specific interaction during popup motion, at viewport edges and
during focus changes requires local ArcGIS browser acceptance.

## DC-MAP-POPUP-05 - Native header compatibility exception (2026-11-24)

The rebuilt Workspace popup uses the native ArcGIS `PopupTemplate` title and
close button plus application-owned native DOM for actions and read-only facts.
`calcite-icon` provides the public `hammer-lock` and `unlock` icons. Native
`Take workspace` was disabled at this milestone and the ownership row used a
placeholder. OWNER-01-DISPLAY subsequently supplied Overview owner and claim
time. The native header adapter remains confined to the existing contrast and
spacing behavior.

ProductCatalogue's working-tree popup reference showed that native status-header
backgrounds are assigned on Calcite's internal header element. The public
`Popup.visibleElements` API cannot replace or color that header and previous
DataCatalogue attempts left a duplicate SDK toolbar. To match the approved
visual layout without a second title or close control, DataCatalogue has one
bounded compatibility exception in `workspacePopupHeaderStyle.js` that locates
the native Calcite panel header and sets/restores its background and text
colors. After the user confirmed the rebuilt layout in both themes but reported
weak dark-mode title contrast, the adapter also styles the existing heading
explicitly and uses public `--calcite-panel-header-action-*` and
`--calcite-action-*` color tokens for the native header actions. Black or white
is chosen against the legend background using relative luminance; hover/press
colors remain legible. The correction introduces no new private selector or
control, and restores the original inline styles and priorities on popup
switch, close, replacement or disposal. It remains isolated to Main Map
Workspace popups.

**Risk:** This internal DOM access is not an official public contract and must
be reverified after ArcGIS/Calcite upgrades. If the header is unavailable, the
native title/close remain functional but no color is applied. Browser tests on
`@arcgis/core` 5.2.1 in both themes are mandatory. Prefer an official public
styling API if one is exposed by a future SDK release. The remaining popup
content relies on application-owned elements and standard CSS only.

---

## DC-ASSIGN-AUTOMATCH — Native read-only Workspace names (2026-11-17)

Package Assignment continues to use a native Pipeline checkbox and the public
`calcite-icon` for the existing binding-comment action. Backend-derived matched
Workspaces are displayed as a native semantic `<ul>` with `<li>` text, not
Calcite checkbox, list selection or private shadow-DOM controls: they are
read-only data, not a user-selectable state. Compact spacing uses existing
application theme tokens; no Calcite API or component contract changes.

---

## DC-UX-03F — Native metadata and long-description disclosure (2026-11-12)

The live Package Assignment Details panel deliberately retains semantic native
HTML `<dl>`, `<dt>` and `<dd>` nodes for a read-only list of backend-derived
metadata, rather than converting each short field into a Calcite expansion
item. A native `<details>`/`<summary>` is created only for descriptions over
650 visible characters: it provides built-in keyboard and expanded/collapsed
semantics without extra component registration or private DOM access. Source
HTML remains behind the existing sanitizer. Field separators and alternating
surfaces use the existing theme-aware `--dc-*` tokens backed by public Calcite
colors. No Calcite component or SDK version is changed.

---

## DC-UX-03E — Package new-tab link (2026-11-12)

The live Packages list uses a native HTML anchor with `target="_blank"` and
`rel="noopener noreferrer"` for standard browser new-tab behavior. The anchor
contains the public `calcite-icon` (`launch`) and has an accessible name that
includes the Package's visible short ID. Focus styling is application-owned
(`:focus-visible`) and themed with public Calcite colors. This intentionally
avoids a `calcite-action` or a JavaScript `window.open` click handler so that
standard link behavior, context menus, keyboard Enter activation and browser
pop-up handling stay intact. The link is constructed from the existing
application route contract, not from a backend URL.

---

## DC-UX-03D — Live Packages typography and status grouping (2026-11-12)

The live main-map Packages list and Details keep public `calcite-action` and
`calcite-button` components. The existing application-owned HTML/CSS controls
the surrounding identity, Severity badge, status group and `<dl>` field rows,
since these are presentation choices rather than new Calcite widget behavior.
The two existing status actions use the public `kind`, `appearance`, `scale` and
`aria-pressed` interfaces; only application-owned container styles and the
existing public button `::part(button)` styling are adjusted. No Calcite
shadow-root queries, private selectors, replacement widget or dependency are
introduced. Neutral `--dc-*` tokens keep the live presentation theme-aware.
Mock Packages and the shared focus-recovery implementation are unchanged.

---

## DC-SDK-02 — Explicit Gallery/Expand color scheme (2026-11-11)

The Esri `arcgis-expand` and `arcgis-basemap-gallery` components remain public
Map Components attached through `view` to the existing `MapView`. During a live
theme change, the application updates the standard `color-scheme` CSS property
on the selector host and both components. This supports Calcite 5.2's
`light-dark()` theme model even when MapView UI reparents the host or Expand
renders floating content. The components keep ownership of thumbnail layout,
selection and keyboard behavior. No private shadow selectors, deprecated
`calcite-mode-*` classes, internal widget styling or new component framework is
used. Browser verification is still needed for the actual floating Gallery.

---

## DC-UX-03C — Compact Pipeline / Workspace groups (2026-11-11)

The main-map Pipelines panel keeps its existing application-owned native checkbox
labels within the public Calcite Action Bar/panel-shell composition. Distinct
Pipeline headers and bounded Workspace scroll regions are styled through
`--dc-surface`, `--dc-surface-alt`, `--dc-border`, `--dc-focus-ring` and public
`--calcite-color-brand` tokens. Nested native checkboxes preserve direct click,
Space/Tab activation and the established visibility behavior. Large groups receive
a keyboard-focusable, labeled scroll region; small groups do not gain an extra
Tab stop. No Calcite widget migration, private shadow-root selector, dependency
or map lifecycle change is needed for this structural UI refinement.

---

## DC-SDK-01 v6 — Restore Esri Basemap Gallery (candidate, 2026-11-11)

The screenshot review of v5 confirmed that imitating the original Esri Basemap
Gallery with native Calcite List/Card controls does not preserve the expected
standard design. The v3-v5 selector replacements are superseded by the actual
public `arcgis-expand` and `arcgis-basemap-gallery` components attached to the
existing `MapView` via their documented `view` properties. `LocalBasemapsSource`
now comes from `@arcgis/core/basemapGallery/LocalBasemapsSource.js`, the supported
5.2 path. The components must be defined before their `source` and `view`
properties are assigned, and are explicitly destroyed when detached.

No Calcite shadow-DOM styling or hand-authored replacement gallery is used.
The gallery's internal layout, thumbnails, selection presentation and keyboard
handling remain owned by Esri. The validation of an optional protected basemap
runs outside MapView startup so an invalid API key cannot block the map.
Real 5.2.1 component rendering is pending browser acceptance; the original
`null.state` error was not reproducible in the SDK-independent test runtime.

---

## DC-SDK-01 v5 — Basemap thumbnail rows (2026-11-11)

User browser feedback on v4 confirmed that `calcite-card` laid out thumbnails
as narrow strips and used a two-column grid unlike the former ArcGIS gallery.
The current selector uses the public `calcite-list` and `calcite-list-item`
(`selectionMode="single-persist"`, `selectionAppearance="highlight"`,
`calciteListChange`, and the `content-start` slot). Each row has a fixed-size
112 x 64 px preview to the left of its label. The panel scrolls vertically.
The colors use documented `--calcite-list-*` variables and existing `--dc-*`
tokens, without shadow-root styling. This supersedes the v4 Card visual
implementation, not the shared basemap-settings service or the operator
migration. Browser verification on Calcite 5.2.1 is still required.

---

## DC-SDK-01 — Basemap selector native control (2026-11-11)

The earlier decision to use public `arcgis-expand` and `arcgis-basemap-gallery`
for DataCatalogue's basemap selector is superseded after browser testing on
ArcGIS 5.2.1 showed a Gallery rendering exception (`null.state`) and an empty
panel. The precise SDK/component root cause has not been independently proven.

The replacement uses an application-owned native button and radio group with
the public `calcite-icon` (`basemap`). Its state is owned by the existing
`basemapSettings` service, and its host stays in public `MapView.ui`. This
avoids both the crashing Gallery lifecycle and private Calcite/ArcGIS DOM
access while preserving light/dark tokens, Escape, focus, and map synchronization.
No new dependency or migration to `arcgis-map` is required.

See [DC_SDK_01_BASEMAP_FOLLOWUP.md](DC_SDK_01_BASEMAP_FOLLOWUP.md).

---

## DC-SDK-01 — Calcite 5.2 public component migration (2026-11-10)

- Keep `calcite-action-bar` with public `expandToggleDisabled = true` and
  `overflowMode = "none"`. They replace the 5.2-deprecated `expandDisabled`
  and `overflowActionsDisabled` properties without changing the docked layout.
- Rely on the browser's `color-scheme` property for Calcite light/dark styling.
  Application CSS continues to use its own `data-theme` selector for targeted
  light/dark variations. No private Calcite internals are touched.
- Continue using `arcgis-expand` and `arcgis-basemap-gallery` with public
  `view`/`source` APIs and Esri's documented `LocalBasemapsSource`. There is no
  legacy BasemapGallery widget instantiated in DataCatalogue.
- Existing application-owned native controls remain intentional opt-outs, as
  documented in the earlier entries. The old Calcite foreground/background
  tokens require a separate visual review before removing their compatibility
  aliases for 6.0.

---

## DC-UX-02 — Preferences controls and navbar parity (2026-11-09)

The application-owned Preferences panel now uses the public `calcite-switch`
component for the theme toggle and independent Auto-save choices. `checked`,
`label`, `calciteSwitchChange` and `setFocus` are public component contracts;
`main.js` registers the component before navbar initialization completes.
Light/dark theme and storage logic remain in DataCatalogue's existing services.

The panel container, group headings, close button, basemap reset action and
popover placement remain application-owned native DOM/CSS. This is intentional:
ProductCatalogue's Preferences surface is a non-modal floating panel, while
DataCatalogue requires its own persistence options and focus/dismissal
lifecycle. CSS uses semantic `--dc-*` and documented `--calcite-*` colors, not
private Calcite selectors or a copied ProductCatalogue stylesheet.

---

## COMMENT-03 - Discard reasons and actions

Native controls at the left of the existing Assignment Save toolbar open
read-only reasons or an anchored Discard popup with Cancel and Discard.
The speech bubble uses a public Calcite icon. The native top layer avoids
the panel clip and keeps the textarea and focus handling local to the popup.
Existing binding Save and binding comment editors keep their interaction.
The read-only popup uses one heading and no action row. Its rows show browser
local time in fixed English format, then the recorded actor with an optional
profile photo and the reason text. Only the outer popup scrolls when the
available anchored space is too small. The heading receives focus on open,
and when a focused Retry or Load older control disappears.

## COMMENT-02 - Binding comment popup

The live card uses a native button with the public Calcite `speech-bubble`
icon for stable focus and compact availability cues. The read-only UI follows
Assignment's toggle, pointer-outside and Escape patterns. Main Map uses a
manual native popover and viewport positioning because its Package list lives
inside a scrollable overlay. This provides an anchored named dialog with no
list displacement. Native controls support close, paging and retry. The
existing Assignment editor owns its own interaction.

## COMMENT-01 - Retained binding comments

The existing native speech-bubble editor keeps its Calcite icon, textarea and
dismissal behavior. Saved text uses a native list in a bounded scroll region.
Retry and Show older comments are native buttons for keyboard support and
stable focus within the same anchored editor. Theme colors use the existing
assignment tokens.

## DC-UX-01 v4 — Map UI ownership and icon emphasis (2026-11-06)

The application retains public Calcite `save`, `refresh` and `speech-bubble`
icons in application-owned native buttons (keyboard and accessible names remain
native). The Save icon uses a larger public icon scale and brand-color state only
when the existing draft/session validation permits Save; the binding comment
icon is slightly larger and keeps its anchored native editor.

For maps, `view.ui.add(host, { position: "top-right", index: 1 })` registers the
existing public `arcgis-expand` basemap component beneath native Zoom, with
assignment Retry at index 2. Controls use public `visualScale = "m"`,
application-owned 32px host dimensions and shared light/dark surface/shadow.
This avoids absolute offsets, deprecated Expand widgets, and shadow-DOM hacks.

---

## DC-UX-01 v3 — Compact icon actions, nested Workspaces and map controls (2026-11-06)

- The Pipeline comment trigger uses Calcite `speech-bubble` via a native
  icon-only button to avoid visually heavy button chrome and retain native
  keyboard focus, click and title semantics. The anchored text editor uses a
  native textarea and close button, not private Calcite popover shadow DOM.
- Live Workspace checkboxes are nested directly in the Pipeline row, matching
  the main-map Pipeline hierarchy. Automatic reads are scoped to selected
  Pipelines. Native labels/checkboxes preserve keyboard input and don't require
  a Calcite accordion or private selectors.
- Package-list Refresh, Pipeline Save and mounted main Packages Refresh use
  native buttons styled as icon-only controls with public Calcite icons and
  `aria-label`/`title`, to preserve stable element identity across updates.
- Main and assignment maps move ArcGIS zoom via public `MapView.ui.move` to
  `top-right`. Basemap actions use the public `arcgis-expand.visualScale = "m"`
  property (available from ArcGIS 5.0). CSS aligns the app-owned overlay hosts;
  no ArcGIS/Calcite internal shadow DOM is accessed. Real browser size alignment
  remains a manual QA check.
- Navbar route links are native links, retaining actual navigation semantics.
  The full-height active underline and reduced-motion guard are adapted from
  ProductCatalogue's header styles, not a custom Calcite navigation element.

---

## DC-UX-01 v2 — Workspace override preview editor (2026-11-06)

The compact Pipeline row uses native checkbox and expand/collapse buttons for
Workspace choice preview. This preserves existing keyboard/tab/focus behavior
without relying on Calcite shadow-DOM internals. The Workspace catalogue is
loaded on demand per Pipeline, and state is owned by the assignment session.
Blue selection/outline tokens use public `--calcite-*` properties. Browser
verification of light/dark and keyboard behavior remains required.

---

## DC-MAP-POLISH-01 — Native map legends (candidate, 2026-11-23)

Main Map's passive Workspace color legend uses application-owned semantic
`section`/`ul` markup, because no additional interactive Calcite map control is
needed. Package Assignment uses native `<details open>` and `<summary>` for a
compact, keyboard-accessible legend disclosure. The browser owns expand/collapse,
focus and disclosure state; no private Calcite shadow DOM, extra persistence key
or replacement component is introduced. The existing public ArcGIS layers and
MapView lifecycle are retained. Check light/dark contrast and native summary
keyboard behavior in the browser.

---

## DC-API-06 Package geometry visualization (2026-11-05)

The assignment-map geometry legend uses the existing application-owned,
non-interactive semantic markup and CSS swatches to distinguish Package AOI,
detailed Features and saved Workspace coverage. A Calcite interactive control
is not needed for a static legend. Map graphics use public ArcGIS GraphicsLayer
and geometry APIs; there is no private Calcite/ArcGIS shadow-DOM manipulation.

---

## DC-API-05 — Compact Jobs controls

Live Job Details uses a public `calcite-action` with the `refresh` icon, accessible
`text` and title instead of another full-width button. Live cards keep the existing
public Calcite detail action and status buttons. Native semantic headings, fact lists
and compact contextual text are intentional application-owned presentation, not new
custom replacements for Calcite controls. Mock Job actions are preserved; no private
shadow-DOM selectors or undocumented properties are introduced.

## DC-API-04 v3 — docked Shell pattern

- Main map now uses public `calcite-shell` and `calcite-shell-panel` with `displayMode="dock"`
  and `contentBehind=false`; the `calcite-action-bar` lives in the documented `action-bar`
  slot. A single `calcite-panel` hosts either the Pipeline visibility panel or Jobs panel.
  This replaces positioning the action bar and content as absolute overlays over the map.
- Native input checkboxes and select controls remain intentional application-owned controls
  inside public Calcite layout components. They provide direct keyboard interaction without
  relying on private shadow-DOM styling. Light/dark follows app tokens, and map navigation
  uses `animate: false` for explicit focus actions.

## Earlier component decisions

## DC-API-04 correction — docked Calcite Action Bar (2026-10-29)

- The main map uses the public `calcite-action-bar` and `calcite-action` components to expose
  icon-only `Jobs` and `Pipelines` actions on the left edge. These are map operations, not
  links between separate pages. `text` remains the accessible label for each action.
- `Package assignment` uses an ordinary semantic `<a>` element in the header because it is
  a separate routed page, not a map action. This is not a Calcite form control opt-out.
- The Pipeline checklist uses native checkboxes and labels in an application-owned side
  panel. This keeps multi-toggle keyboard input compact and avoids private Calcite DOM.
  The panel follows application light/dark tokens and `:focus-visible`.
- The previous native `Jobs` _navbar_ button and selected-Workspace `Focus Workspace`
  discussion below are historical for the original prototype; they are superseded in live
  mode by this correction. The assignment page retains its independent Focus Workspaces
  control and map Retry action.
- No Calcite private shadow-DOM selectors or unsupported custom properties are introduced.

## DC-API-04 map focus controls (2026-10-29)

The native `Focus Workspace` and `Focus Workspaces` buttons extend the accepted compact native
Workspace/assignment control pattern. They preserve ordinary keyboard focus, stable control
identity and the existing `:focus-visible` styling. The map Retry action retains its public
Calcite icon. No shadow-DOM styling, custom map widget framework or new dependency is used.

DataCatalogue should use Calcite and Calcite Components where they fit the UI need.

This document tracks deliberate decisions to use Calcite, and especially deliberate decisions not to use Calcite where a Calcite component looked applicable.

Normal semantic HTML elements such as `header`, `main`, `section`, `nav`, `div`, `h1` and `p` are not considered Calcite opt-outs. An opt-out means choosing custom/native UI where a relevant Calcite component was considered and rejected.

## Policy

Default:

- Prefer Calcite components for buttons, actions, panels, dropdowns, popovers, forms, notices and other interactive UI.
- Use Product Manager patterns where they are already established.
- Use plain semantic HTML for layout and document structure.
- Log active Calcite opt-outs with the reason and any feedback that may be useful to Esri.

## Original Jobs/AOI Calcite usage

| Area                    | Calcite usage                                         | Notes                                                                                                        |
| ----------------------- | ----------------------------------------------------- | ------------------------------------------------------------------------------------------------------------ |
| Navbar Jobs control     | `calcite-icon`                                        | Used inside a native `button` because `calcite-button` styling did not fit the Product Manager-style navbar. |
| Navbar icon actions     | `calcite-action`                                      | Used for Filters and Test notice.                                                                            |
| Navbar theme toggle     | `calcite-action`                                      | Used for light/dark mode toggle, matching Product Manager navbar action pattern.                             |
| Filters panel-dropdown  | `calcite-popover`                                     | Used because filter UI needs panel-like content, not a short menu list.                                      |
| Filter form controls    | `calcite-checkbox`, `calcite-button`, `calcite-label` | Used for Job filters and Job point clustering settings.                                                      |
| Jobs panel close action | `calcite-action`                                      | Used instead of a native close button.                                                                       |
| Assignment map Retry    | `calcite-icon`                                        | Public refresh icon inside the compact application-owned Retry map button.                                   |

## Original Jobs/AOI Calcite opt-outs

| Date       | Area                     | Calcite component considered | Decision                                | Reason                                                                                                                                                                                                                     | Esri feedback                                                                                                                                       |
| ---------- | ------------------------ | ---------------------------- | --------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------- |
| 2026-06-15 | Navbar Jobs panel toggle | `calcite-button`             | Use native `button` with `calcite-icon` | `calcite-button` worked functionally, but the shadow-DOM button styling and focus outline did not align well with the Product Manager navbar style. A native button gives better control while still using a Calcite icon. | A lightweight navbar/panel-toggle variant for `calcite-button` could be useful for app headers that need Product Manager-style navigation controls. |

## Decision notes

### Filters use `calcite-popover` instead of `calcite-dropdown`

Status: Done

The Filters UI needs room for quick filters at the top and later fuller AOI/Job attribute filters. A short list-style dropdown is too restrictive for that layout.

This is not a Calcite opt-out because the implementation still uses Calcite. The decision is to use `calcite-popover` rather than `calcite-dropdown`.

### DC-001 assignment controls use native form elements

Status: Implemented in the candidate; browser acceptance pending.

Native buttons, selects, the Feature search input, checkboxes, textareas and a modal dialog were selected instead of Calcite form/list/dialog components for the compact assignment page. Application-owned controls allow stable keyed textarea updates, predictable native selection/focus behavior, bounded list replacement and the compact Work stream history affordance without shadow-DOM access. The modal uses native Escape cancellation and focus containment/restoration. Shared theme tokens and `:focus-visible` styling preserve the existing visual/accessibility direction.

The existing Jobs navbar control keeps the established native-button/public-`calcite-icon` pattern. The `Feature assignment` navbar control is intentionally text-only after browser-polish review, so it uses the same application-owned native button without a decorative Calcite icon. The assignment-map Retry action uses the same public `calcite-icon` contract with the `refresh` icon inside a small application-owned native button; this keeps the action keyboard/focus behavior and compact overlay styling under application control without ArcGIS or Calcite shadow-DOM manipulation. The assignment-map legend uses application-owned CSS swatches rather than demo-like glyphs or private Calcite styling.

This is a deliberate page-specific opt-out, not a replacement of existing Jobs/Calcite controls. No private selectors, shadow-DOM manipulation or new component dependency are used.

## DC-API compact live controls (2026-10-28)

Status: Implemented candidate; browser acceptance pending.

Pipeline assignment uses the existing native checkbox/label pattern and keyed rows to retain
keyboard focus and one-click behavior. The Workspace/Pipeline selector uses a native select
with optgroups, plus native Reload Workspaces and Reset mock statuses buttons. These choices
extend the existing compact application-owned form pattern rather than introducing a second
component lifecycle. Public Calcite status/buttons/icons remain in the Jobs UI. Shared theme
tokens, small borders and `:focus-visible` style the new controls; no private shadow-DOM access
or new animation is introduced. No live map control is offered for unverified geometry.

### DC-API-04 v4 — docked action bar, floating panels and ArcGIS Basemap Gallery

- Use documented `calcite-shell-panel display-mode="float-content"` to keep the action
  bar docked while floating only the active `calcite-panel` over the existing MapView.
- Use public ArcGIS map components `arcgis-expand` + `arcgis-basemap-gallery`, both
  bound to programmatic MapView with their public `view` property. This avoids
  deprecated `@arcgis/core/widgets/BasemapGallery` and avoids migrating to `arcgis-map`.
- Use the documented `calcite-popover` for the compact Preferences panel, and
  application-owned native select/checkbox inputs rather than private Calcite DOM.
- No private shadow-root selectors or programmatic shadow-DOM manipulation are used.

### DC-API-04 v5 — verified layout and Preferences opt-outs (2026-10-30)

- **Action Bar:** keep public `calcite-action-bar` and `calcite-action`, but position
  the bar in an application-owned fixed-width grid column. The earlier public
  `calcite-shell-panel display-mode="float-content"` still shifted the map in
  local browser tests. The mutually exclusive Jobs/Pipelines content is a native
  floating panel host to guarantee MapView size stability. No private selectors.
- **Preferences:** use an application-owned non-modal panel with native theme select
  and persistence checkboxes, triggered by a public Calcite Action. In local testing
  the v4 Calcite Popover did not become visible. The replacement preserves Escape,
  outside-click dismissal, focus restoration, `aria-expanded` and light/dark tokens.
  No direct component shadow-DOM access or new UI library is introduced.
- **Basemaps:** retain `arcgis-expand` + `arcgis-basemap-gallery` with their documented
  public `view` and `activeBasemap` properties. All four available basemaps appear in
  either theme. Theme only controls automatic defaults, not gallery availability.

### DC-API-04 v6 — neutral Action Bar colors (2026-10-30)

- Keep the existing docked `calcite-action-bar` layout and floating application-owned panel behavior.
- Use public `--calcite-action-bar-background-color` and `--calcite-action-*` CSS properties with semantic `--calcite-color-surface-2/3/4` and `--calcite-color-text-1/2` tokens. The neutral colors follow Calcite light/dark mode without requiring separate hard-coded values.
- Apply the neutral surface to the Action Bar host as well as the component tokens, so the entire 48px map toolbar does not reveal the blue-tinted map background between actions. No shadow-DOM selectors or changes to focus behavior are introduced.

### DC-API-05 v2 — Jobs refresh icon controls (2026-10-30)

- Use an application-owned native icon-only button containing public `calcite-icon`
  (`refresh`) for Jobs list, Job Details and missing-Job retry. A standalone
  `calcite-action` can display its `text` in some contexts, while a text-only
  `calcite-button` was still rendered in the Jobs list.
- Provide native `title`, `aria-label`, `:focus-visible` styling and disabled
  state without private Calcite selectors or altering refresh behavior.

### DC-STAB-02D — Native recovery actions and public keyboard focus (candidate, 2026-11-04)

The assignment toolbar adds application-owned native `button` controls for
read-only binding verification and explicit local draft discard, consistent with
its existing native Save control. Jobs uses stable `data-job-focus` markers on
public `calcite-button`/`calcite-action` hosts and native Refresh buttons to
restore logical keyboard focus after re-rendering. There are no private Calcite
shadow-DOM selectors, new component dependencies, or changes to theme tokens.

### DC-UX-01 — Persistent header Refresh and compact assignment controls (2026-11-06)

The Packages header uses an application-owned native icon-only `button` with a
public `calcite-icon`, `aria-label`, disabled/loading state and
`:focus-visible`, rather than manipulating a Calcite action's shadow root. The
Done/No update toggles continue using public `calcite-button` `kind`,
`appearance` and `aria-pressed` attributes. Package assignment keeps native
form inputs and structural CSS for precise desktop layout; no private
Calcite internals or new components are introduced. The permanent Pipeline
reload control is replaced by an accessible error-only Retry action.

### DC-PACKAGE-EDITOR-FE-01 — Native modal and exact-value inputs (candidate, 2026-12-04)

The Editor uses the Assignment workflow's native modal pattern so browser
focus containment and Escape flow through the same workflow guard. Native
text inputs preserve the exact Severity string and raw text draft; explicit
Clear and Reset controls keep null and omission distinct. The Original and
revision-review comparisons use native table semantics and application
theme tokens.

### DC-PACKAGE-EDITOR-FE-02 — Geometry and Details modal (candidate, 2026-12-08)

Retain the native dialog for one top-layer focus scope and native cancel
handling. Compact native buttons, selects and labels match the existing
Assignment form controls. The map uses the public ArcGIS Sketch component.
Application-owned Undo and Redo use public Calcite icons and stay mounted
through Sketch and completed-draft phases. The narrow-width panel controls
use native pressed buttons and CSS visibility so the map container stays
mounted across responsive changes.

### DC-PACKAGE-EDITOR-FE-02-CORRECTION-03 — Editor map and secondary actions (candidate, 2026-12-08)

The native dialog delegates an intentional backdrop tap to the existing close
guard. The Editor keeps the public ArcGIS Sketch component and its editable
tool configuration, with one mode for Simplified AOI and one mixed-type mode
for Detailed geometry. Group-specific operations use a native disclosure and
an explicit target inside it. The coordinate-entry type stays in the existing
native form. The map legend and imported description table scroll containers
use semantic, theme-aware HTML without adding component dependencies.

### DC-PACKAGE-EDITOR-FE-02-CORRECTION-04 — Detailed actions and edit selection (candidate, 2026-12-08)

Keep the native disclosure for the Editor's secondary actions. Detailed
geometry uses a compact More actions disclosure with individually named,
capability-aware controls. Native buttons retain keyboard activation, and
Escape or choosing an action closes the disclosure with focus restoration.
The AOI toolbar keeps its existing primary controls and AOI disclosure.

Only the Editor disables native click-to-select on ArcGIS Sketch. Its idle
MapView click handler uses a hit test restricted to the editable Sketch layer,
then starts a native Sketch update for an eligible current graphic. The
read-only outline can keep its visual stacking position. Drawing, handles
and active-operation tools remain in Sketch. The Creator's native selection
path is unchanged.

### DC-ASSIGN-MATCH-PREVIEW-FE-01 - Expected Workspace match status and Retry (candidate)

The Workstream row uses its existing native status region and read-only list
for expected match results. A native text Retry button keeps the same
compact styling and keyboard focus rules as the existing Assignment controls.
The map legend retains its native disclosure and shares the prospective outline
color and width with the ArcGIS symbol. The expected Workspace names use
native ArcGIS polygon labels with the same outline color.

## Package reference selection and navigation (DC-PACKAGE-REFERENCES-01-FE)

The UX correction replaces the inline reference search with a public
`calcite-dialog` in modal mode (registered in `main.js`, existing Calcite
dependency). Use the dialog's public open/close events and focus trap,
theme tokens and footer slot. Native search input, labelled checkboxes and pagination buttons keep efficient
repeated selection and keyboard interaction. The Creator trigger and dialog
footer use public `calcite-button` variants: neutral outline for management
and Cancel, brand solid for Apply.
The independent modal draft is applied explicitly; Escape and close discard it.

Assignment Details uses semantic native hyperlinks for Package navigation
inside the existing definition list, with native icon-only Back/Forward
actions in the information header and a status region for metadata read
failures. The ordinary link click and both actions use the existing selection
guard; modified link clicks retain native browser behavior. No private
Calcite DOM access is required.
