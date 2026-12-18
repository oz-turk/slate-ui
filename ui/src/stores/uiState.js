import { writable } from 'svelte/store'
export const mode   = writable('preview')
export const pinned = writable(true)

// 'dark' | 'light' — toggled in the settings panel, persisted two
// ways: per-file with the rest of the workspace state (ipc.js / App.svelte's
// restore_state handler takes priority when a file has its own saved theme),
// and as a cross-file default in localStorage (WebView2's profile — see
// SlateWindow.cs's userDataFolder — outlives any single .gh file) so a file
// with no saved theme opens in whatever the user picked last, not always dark.
// (a third 'beta' theme existed 2026-09-22..09-24 as a testbed for the
// pane background/pattern feature — removed once that feature graduated to
// dark/light directly; an old file/localStorage value of 'beta' just falls
// through the THEMES.includes() check below to 'dark'.)
const THEMES = ['dark', 'light']
function readDefaultTheme() {
  try {
    const t = localStorage.getItem('slate-theme')
    return THEMES.includes(t) ? t : 'dark'
  } catch {
    return 'dark'
  }
}
export const theme = writable(readDefaultTheme())

// Accent colour (Settings > Accent) — personal preference, plain localStorage
// like the icon choices, not saved into the .gh. 'blue' is the original
// look; the others are pastel/deeper variants defined in app.css
// (:root[data-accent=...]). dark/light here are only the swatch preview colours.
export const ACCENTS = [
  { id: 'blue', label: 'Blue', dark: '#74a2ff', light: '#3d6fd6' },
  { id: 'orange', label: 'Orange', dark: '#ffb27a', light: '#d9772b' },
  { id: 'red', label: 'Red', dark: '#ff8f8f', light: '#d14b4b' },
  { id: 'green', label: 'Green', dark: '#86d6a6', light: '#3a9a63' },
  { id: 'purple', label: 'Purple', dark: '#b9a0ff', light: '#7a5bd6' },
  { id: 'mono', label: 'Mono', dark: '#e6e6e6', light: '#3a3a3a' },
]
function readAccent() {
  try {
    const a = localStorage.getItem('slate-accent')
    return ACCENTS.some(x => x.id === a) ? a : 'blue'
  } catch { return 'blue' }
}
export const accent = writable(readAccent())
accent.subscribe(v => {
  try { localStorage.setItem('slate-accent', v) } catch {}
})

// Status bar hint — null means "show the default, mode-based shortcut list";
// any component can set() its own hint on hover and clear it (set null) on leave.
export const hoverHint = writable(null)

// Status bar readouts from C# (doc_status): { solveMs, savedAt (epoch ms), modified }.
export const docStatus = writable({ solveMs: null, savedAt: null, modified: false })
// 'ok' | 'failed' | null — brief confirmation after a save from Slate.
export const saveFlash = writable(null)

// Strata tab (StrataLink.cs): strataAvailable = the Strata plugin is installed (the pane
// menu offers "Strata Tab" only then); strataStatus = its last Status() JSON, or null.
export const strataAvailable = writable(false)
export const strataStatus = writable(null)
// Strata analysis (no git): { supported, analysis: { folder, schema, index, latest } | null,
// result: the outcome of an Analyse that just ran | null }, or null before the first answer.
export const strataAnalysis = writable(null)
// Strata activity: Strata's own JSON ({ ok, workMs, sessionMs, idleLimitS, solves, lastMs,
// avgMs, minMs, maxMs }), or null when the installed Strata does not count it.
export const strataActivity = writable(null)

// { sourceId, widgetId } of the slider the user is dragging right now (kept for
// a short moment after release). GH pushes each control's value back after every
// solve (control_value_update); during a drag that echo lags the pointer by a
// solve or more, so applying it to the dragged widget would snap its thumb back
// to an older value. App.svelte applies the echo to every OTHER copy of the same
// control (they are not under the pointer, and C# sends each value only once, so
// skipping it for them would leave them stale for good) and skips just this widget.
export const draggingControl = writable(null)

// "x"/"c" hotkeys act on whatever's under the mouse, resolved via
// document.elementFromPoint() rather than wiring hover state through every
// row/pane component. App.svelte sets these; the matching Pane instance
// (found by paneId) reacts and clears it.
export const deleteRequest  = writable(null)  // { paneId, sliderId } | { paneId, groupId } | null
export const captureRequest = writable(null)  // { paneId, groupId } | null — groupId null means "capture to the tab, not a specific group"

// Toggled by the gear icon in EditToolbar.
export const settingsOpen = writable(false)

// Escape clears selection everywhere at once — a tick counter rather than a
// per-pane request, since every Pane (not just one under the mouse) should react.
export const clearSelectionTick = writable(0)

// "g" groups the current selection — same broadcast-tick shape as
// clearSelectionTick above (not a paneId-targeted request like delete/capture-
// Request) since it acts on whatever Pane already holds a selection, not
// whatever's under the mouse.
export const groupSelectionTick = writable(0)

// Whether capturing a GH object from the canvas (the "c" hotkey / right-click
// capture) is allowed to add a second widget for an object that already has
// one somewhere (any workspace) — see App.svelte's addCapturedControl. Off by
// default: capturing the same slider twice by accident is easy to do and easy
// not to notice. Independent of Alt-drag duplication in the UI itself (see
// Pane.svelte's duplicateSlider), which always works regardless of this
// setting — this only gates capture-from-canvas. A personal workflow
// preference, not a per-file setting, so it's plain localStorage, same as
// undoLimit-style prefs, not part of state_snapshot.
function readAllowMultipleCaptures() {
  try { return localStorage.getItem('slate-allow-multi-capture') === 'true' } catch { return false }
}
export const allowMultipleCaptures = writable(readAllowMultipleCaptures())
allowMultipleCaptures.subscribe(v => {
  try { localStorage.setItem('slate-allow-multi-capture', v ? 'true' : 'false') } catch {}
})

// True while Alt is held — lets corner-handles highlight themselves as "this
// drag will act on more than just one pane" before the user even starts
// dragging. Set/cleared in App.svelte.
export const altHeld = writable(false)

// True while Ctrl (or Cmd) is held — StatusBar swaps its default hint list
// for the Ctrl-specific shortcuts (multi/range-select, undo, workspace
// switch) while it's down. Set/cleared in App.svelte alongside altHeld.
export const ctrlHeld = writable(false)

// Id of the paramViewer control currently shown fullscreen (covers the whole
// Slate window, not the OS screen) — null when closed. Set by
// ParamViewerRow's expand button, cleared by ParamViewerFullscreen's close
// button or Escape (see App.svelte).
export const fullscreenTreeId = writable(null)

// Id of the pane temporarily filling the whole layout area (Ctrl+Space over
// it; Ctrl+Space again restores). View state only: not saved, not in undo.
export const maximizedPaneId = writable(null)

// SplitIds currently moving together as an aligned-edge group drag — each
// divider is a separate component instance (they can belong to completely
// unrelated split subtrees), so this is how the one under the pointer tells
// the others to render as part of the same highlighted line. Empty when no
// group drag is in progress; set to just the dragged divider's own id once
// it's broken off (Alt / shake) mid-drag.
export const activeDragGroup = writable([])

// On-demand cache for the Data Tree Explorer's item-view drill-in (drilling
// all the way into a real branch to read its actual values, rendered as
// its own ring — see DataTreeSunburst.svelte's itemsPath/itemsNode).
// Keyed by `${paramViewerId}:${path}`; filled by App.svelte's
// 'paramViewer_items_result' handler. Deliberately not persisted/read by
// state_snapshot — always a fresh request per drill, GH data can change
// between opens and a branch can hold thousands of items.
export const paramViewerItemsCache = writable({})

// "Show icons" (Settings) — GH's own icon for each captured object's type
// next to its row name, clickable in preview mode to jump to the original
// object on the canvas. Off by default. Personal preference, plain
// localStorage like allowMultipleCaptures. iconKeys / iconImages are the
// live (never persisted) answers to Pane.svelte's icons_request: sourceId ->
// GH component guid, and guid -> PNG data URI.
function readShowParamIcons() {
  try { return localStorage.getItem('slate-show-icons') === 'true' } catch { return false }
}
export const showParamIcons = writable(readShowParamIcons())
showParamIcons.subscribe(v => {
  try { localStorage.setItem('slate-show-icons', v ? 'true' : 'false') } catch {}
})
// Scenes > "Show changes": a small dot next to every control whose value differs
// from the active scene. Personal preference, localStorage only, off by default.
function readShowSceneChanges() {
  try { return localStorage.getItem('slate-show-scene-changes') === 'true' } catch { return false }
}
export const showSceneChanges = writable(readShowSceneChanges())
showSceneChanges.subscribe(v => {
  try { localStorage.setItem('slate-show-scene-changes', v ? 'true' : 'false') } catch {}
})
export const iconKeys   = writable({})
export const iconImages = writable({})

// Settings > Show icons lists every capturable object type under GH's own
// Params groups; the user hides the ones whose icon isn't wanted. Stored as the
// *hidden* guids so new types default to shown. localStorage only (personal
// preference). iconCatalog = [{ guid, name, group, icon }] from C#.
export const ICON_GROUPS = [
  { id: 'geometry',  label: 'Geometry' },
  { id: 'primitive', label: 'Primitive' },
  { id: 'input',     label: 'Input' },
  { id: 'other',     label: 'Other' },
]
export const iconCatalog = writable([])
function readHiddenIconTypes() {
  try { return JSON.parse(localStorage.getItem('slate-hidden-icon-types') ?? '[]') } catch { return [] }
}
export const hiddenIconTypes = writable(readHiddenIconTypes())
hiddenIconTypes.subscribe(v => {
  try { localStorage.setItem('slate-hidden-icon-types', JSON.stringify(v)) } catch {}
})
