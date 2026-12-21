import { writable, derived, get } from 'svelte/store'
import { generateMockTree, generateDenseMockTree } from '../lib/treeMock.js'

// ── ID generators ─────────────────────────────────────────────────────────────
let _pc = 0, _sc = 0, _tc = 0, _wc = 0
const pid  = () => 'pane_'  + (++_pc)
const sid  = () => 'split_' + (++_sc)
const wid  = () => 'ws_'    + (++_wc)
export const newTabId = () => 'tab_' + Date.now() + '_' + (++_tc)
export const newSplitId = () => sid()

// Restoring a saved file hands back ids that were minted by a PAST page
// session's own counters (e.g. "ws_2", "pane_5") — this session's _pc/_sc/_wc
// start back at 0, so the next locally-generated id can collide with one
// that's already in the restored tree (classic case: a file saved with two
// workspaces "ws_1"/"ws_2" is reopened, and clicking "+" mints "ws_1" again).
// A duplicate id breaks the {#each ... (id)} keyed block it lands in — that
// component stops updating, which reads as the whole panel going unresponsive
// for anything touching workspaces (switching, adding, capturing) while
// unrelated state (e.g. edit/preview mode) keeps working fine. Bumping each
// counter past the highest restored number closes that gap.
function bumpCounterPastId(id, prefix, current) {
  if (typeof id !== 'string' || !id.startsWith(prefix)) return current
  const n = parseInt(id.slice(prefix.length), 10)
  return Number.isFinite(n) && n > current ? n : current
}
function reconcileCounters(node) {
  if (!node) return
  if (node.type === 'leaf') { _pc = bumpCounterPastId(node.paneId, 'pane_', _pc); return }
  if (node.type === 'split') {
    _sc = bumpCounterPastId(node.splitId, 'split_', _sc)
    reconcileCounters(node.a)
    reconcileCounters(node.b)
  }
}

// Smallest "{prefix} N" (N >= 1) not already present in existingLabels — so
// naming fills gaps left by deletions instead of climbing forever.
function nextAvailableName(existingLabels, prefix) {
  const used = new Set()
  const re = new RegExp('^' + prefix + ' (\\d+)$')
  for (const label of existingLabels) {
    const m = re.exec(label)
    if (m) used.add(parseInt(m[1], 10))
  }
  let n = 1
  while (used.has(n)) n++
  return prefix + ' ' + n
}

// ── constructors ──────────────────────────────────────────────────────────────
export function makeLeaf(tabs, activeTabId) {
  if (!tabs) {
    const id = newTabId()
    tabs = [{ id, label: 'Main', sliders: [], groups: [] }]
    activeTabId = id
  }
  return { type: 'leaf', paneId: pid(), tabs, activeTabId: activeTabId ?? tabs[0]?.id ?? null }
}

// sizeA = pixel width/height of pane `a` (the earlier/top-or-left side); `b` is
// always flex:1 and absorbs the rest — so growing the window only grows `b`.
// presetId lets a caller know the new split's id before the store update
// resolves (see splitPane's own presetId param).
function makeSplit(dir, a, b, sizeA = 260, presetId) {
  return { type: 'split', splitId: presetId ?? sid(), dir, sizeA, a, b }
}

// ── store ─────────────────────────────────────────────────────────────────────
// Each workspace is a fully independent pane/split/tab tree — switching the
// active one swaps the whole layout, like a separate desktop.
const _initialWorkspaceId = wid()
const _initialLayout = makeLeaf()
// Dev-only seed for the Data Tree Explorer (see ParamViewerRow/
// DataTreeSunburst) — `import.meta.env.DEV` is false in the built .gha
// bundle (npm run build), so this never reaches a real user. Stands in for
// a real Path Mapper capture until that exists (yapilacaklar/data-tree-editor.md).
if (import.meta.env.DEV) {
  _initialLayout.tabs[0].sliders.push(
    { id: 'dev_paramviewer_sample', type: 'paramViewer', name: 'Data tree (sample)', tree: generateMockTree(), pos: 0 },
    { id: 'dev_paramviewer_dense',  type: 'paramViewer', name: 'Data tree (dense)',  tree: generateDenseMockTree(), pos: 1 },
    { id: 'dev_pathmapper_sample', type: 'paramViewer', source: 'mapper', name: 'Path Mapper (sample)', tree: generateMockTree(), mapping: [], pos: 2 },
  )
}
export const workspaces = writable([
  { id: _initialWorkspaceId, label: 'Workspace 1', layout: _initialLayout }
])
export const activeWorkspaceId = writable(_initialWorkspaceId)

// `layout` stays a store holding just the ACTIVE workspace's tree, so every
// existing read site ($layout / get(layout)) keeps working unchanged.
export const layout = derived(
  [workspaces, activeWorkspaceId],
  ([$workspaces, $activeId]) => $workspaces.find(w => w.id === $activeId)?.layout ?? $workspaces[0]?.layout
)

// All the tree-mutating exports below funnel through this instead of a plain
// `layout.set/update`, so they transparently operate on whichever workspace
// is currently active.
function updateActiveLayout(fn) {
  const activeId = get(activeWorkspaceId)
  workspaces.update(list => list.map(w => w.id === activeId ? { ...w, layout: fn(w.layout) } : w))
}

// ── tree helpers ──────────────────────────────────────────────────────────────
export function findLeaf(node, paneId) {
  if (node.type === 'leaf') return node.paneId === paneId ? node : null
  return findLeaf(node.a, paneId) ?? findLeaf(node.b, paneId)
}

export function allLeaves(node) {
  if (node.type === 'leaf') return [node]
  return [...allLeaves(node.a), ...allLeaves(node.b)]
}

function mapLeaf(node, paneId, fn) {
  if (node.type === 'leaf') return node.paneId === paneId ? { ...node, ...fn(node) } : node
  return { ...node, a: mapLeaf(node.a, paneId, fn), b: mapLeaf(node.b, paneId, fn) }
}

function mapSplit(node, splitId, fn) {
  if (node.type === 'leaf') return node
  if (node.splitId === splitId) return { ...node, ...fn(node) }
  return { ...node, a: mapSplit(node.a, splitId, fn), b: mapSplit(node.b, splitId, fn) }
}

function doSplit(node, paneId, dir, side, sizeA, label, presetId) {
  if (node.type === 'leaf') {
    if (node.paneId !== paneId) return node
    const tabId = newTabId()
    const fresh = makeLeaf([{ id: tabId, label, sliders: [], groups: [] }], tabId)
    const [a, b] = side === 'before' ? [fresh, node] : [node, fresh]
    return makeSplit(dir, a, b, sizeA, presetId)
  }
  return { ...node, a: doSplit(node.a, paneId, dir, side, sizeA, label, presetId), b: doSplit(node.b, paneId, dir, side, sizeA, label, presetId) }
}

function doCollapse(node, paneId) {
  if (node.type === 'leaf') return node
  if (node.a.type === 'leaf' && node.a.paneId === paneId) return node.b
  if (node.b.type === 'leaf' && node.b.paneId === paneId) return node.a
  return { ...node, a: doCollapse(node.a, paneId), b: doCollapse(node.b, paneId) }
}

// Extract tab from a pane, return [newNode, tab | null]
function doExtractTab(node, paneId, tabId) {
  let tab = null
  function walk(n) {
    if (n.type !== 'leaf' || n.paneId !== paneId) {
      if (n.type === 'split') return { ...n, a: walk(n.a), b: walk(n.b) }
      return n
    }
    tab = n.tabs.find(t => t.id === tabId) ?? null
    const tabs = n.tabs.filter(t => t.id !== tabId)
    const activeTabId = n.activeTabId === tabId ? (tabs[0]?.id ?? null) : n.activeTabId
    return { ...n, tabs, activeTabId }
  }
  return [walk(node), tab]
}

function doInsertTab(node, paneId, tab) {
  return mapLeaf(node, paneId, n => ({
    tabs: [...n.tabs, tab],
    activeTabId: tab.id
  }))
}

export const MIN_PANE_SIZE = 40

// Trims `amount` off whatever pane(s) sit at the top/left edge along `dir`,
// leaving every other pane's own pixel size exactly as it was — 'a' is
// always the top/left, fixed-px side of a split (see makeSplit), so walking
// down through matching-dir splits' 'a' side (and both sides of any
// perpendicular split, since those don't move along `dir` at all) reaches
// exactly the pane(s) that actually need to shrink.
function shrinkTopLeftEdge(node, dir, amount) {
  if (node.type === 'leaf') return node
  if (node.dir === dir) {
    return { ...node, sizeA: Math.max(MIN_PANE_SIZE, node.sizeA - amount), a: shrinkTopLeftEdge(node.a, dir, amount) }
  }
  return { ...node, a: shrinkTopLeftEdge(node.a, dir, amount), b: shrinkTopLeftEdge(node.b, dir, amount) }
}

// Wraps the whole tree in a new root split so the fresh pane spans the full
// window edge regardless of how the existing tree is carved up — but unlike
// a plain wrap, only the pane(s) actually touching that edge shrink to make
// room; everything else keeps its exact pixel size. For the 'after' (bottom/
// right) edge this falls out for free: the old tree becomes the wrap's fixed
// 'a' side, and flex:1 already funnels all the space change to whichever
// pane sits furthest along `dir` inside it. For 'before' (top/left) the
// fresh pane itself is the fixed 'a' side, so the old tree's own top/left
// chain needs trimming explicitly (shrinkTopLeftEdge) by the same amount.
function doSplitSpanning(node, dir, side, sizeA, label, presetId) {
  const tabId = newTabId()
  const fresh = makeLeaf([{ id: tabId, label, sliders: [], groups: [] }], tabId)
  if (side === 'before') {
    return makeSplit(dir, fresh, shrinkTopLeftEdge(node, dir, sizeA), sizeA, presetId)
  }
  return makeSplit(dir, node, fresh, sizeA, presetId)
}

// ── exported mutations (all apply to the active workspace) ───────────────────
export function updatePane(paneId, fn) {
  updateActiveLayout(l => mapLeaf(l, paneId, fn))
}

export function setSplitSize(splitId, sizeA) {
  updateActiveLayout(l => mapSplit(l, splitId, () => ({ sizeA })))
}

// presetId (optional): if the caller already generated the new split's id via
// newSplitId() (e.g. to target it with setSplitSize before this update
// resolves), pass it here so the tree uses that same id instead of minting
// its own.
export function splitPane(paneId, dir, side = 'after', sizeA = 260, presetId) {
  updateActiveLayout(l => {
    const labels = allLeaves(l).flatMap(leaf => leaf.tabs.map(t => t.label))
    const label  = nextAvailableName(labels, 'Tab')
    return doSplit(l, paneId, dir, side, sizeA, label, presetId)
  })
}

export function splitPaneSpanning(dir, side = 'after', sizeA = 260, presetId) {
  updateActiveLayout(l => {
    const labels = allLeaves(l).flatMap(leaf => leaf.tabs.map(t => t.label))
    const label  = nextAvailableName(labels, 'Tab')
    return doSplitSpanning(l, dir, side, sizeA, label, presetId)
  })
}

export function collapsePane(paneId) {
  updateActiveLayout(l => {
    const result = doCollapse(l, paneId)
    // Don't collapse the last pane
    return result?.type ? result : l
  })
}

// Runs `extract` against fromWorkspaceId's layout and `insert` against
// toWorkspaceId's layout — used by every cross-pane move (tab or item) so
// they all work whether the source and destination pane live in the same
// workspace (the common case) or the user switched workspace mid-drag
// (WorkspaceTabs activates the hovered workspace without ending the drag).
// `extract(layout) => [newLayout, payload]`, payload falsy means "nothing
// found to move" and aborts; `insert(layout, payload) => newLayout`.
function moveBetweenWorkspaces(fromWorkspaceId, toWorkspaceId, extract, insert) {
  const list = get(workspaces)
  const fromWs = list.find(w => w.id === fromWorkspaceId)
  if (!fromWs) return
  const [strippedLayout, payload] = extract(fromWs.layout)
  if (!payload) return
  if (fromWorkspaceId === toWorkspaceId) {
    workspaces.set(list.map(w => w.id === fromWorkspaceId ? { ...w, layout: insert(strippedLayout, payload) } : w))
    return
  }
  const toWs = list.find(w => w.id === toWorkspaceId)
  if (!toWs) return
  workspaces.set(list.map(w => {
    if (w.id === fromWorkspaceId) return { ...w, layout: strippedLayout }
    if (w.id === toWorkspaceId)   return { ...w, layout: insert(toWs.layout, payload) }
    return w
  }))
}

export function moveTab(fromWorkspaceId, fromPaneId, tabId, toWorkspaceId, toPaneId) {
  if (fromWorkspaceId === toWorkspaceId && fromPaneId === toPaneId) return
  moveBetweenWorkspaces(fromWorkspaceId, toWorkspaceId,
    l => doExtractTab(l, fromPaneId, tabId),
    (l, tab) => doInsertTab(l, toPaneId, tab)
  )
}

export function splitWithTab(fromWorkspaceId, fromPaneId, tabId, toWorkspaceId, targetPaneId, dir, side) {
  moveBetweenWorkspaces(fromWorkspaceId, toWorkspaceId,
    l => doExtractTab(l, fromPaneId, tabId),
    (l, tab) => {
      function splitAndInsert(n) {
        if (n.type === 'leaf') {
          if (n.paneId !== targetPaneId) return n
          const newPane = makeLeaf([tab], tab.id)
          const [a, b] = side === 'before' ? [newPane, n] : [n, newPane]
          return makeSplit(dir, a, b)
        }
        return { ...n, a: splitAndInsert(n.a), b: splitAndInsert(n.b) }
      }
      return splitAndInsert(l)
    }
  )
}

// Legacy restore path: an old save had a single tree, not a workspace list —
// collapse it into the current (or a fresh) single workspace.
export function restoreLayout(newLayout) {
  reconcileCounters(newLayout)
  newLayout = migrateTabPositions(newLayout)
  const id = get(activeWorkspaceId) ?? wid()
  workspaces.set([{ id, label: 'Workspace 1', layout: newLayout }])
  activeWorkspaceId.set(id)
}

// Full restore from the new multi-workspace state format.
export function restoreWorkspaces(workspaceList, activeId) {
  for (const w of workspaceList) {
    _wc = bumpCounterPastId(w.id, 'ws_', _wc)
    reconcileCounters(w.layout)
  }
  workspaceList = workspaceList.map(w => ({ ...w, layout: migrateTabPositions(w.layout) }))
  workspaces.set(workspaceList)
  activeWorkspaceId.set(activeId ?? workspaceList[0]?.id ?? null)
}

// Full structural reset — back to a single empty workspace/pane/tab. Unlike
// clearAllWorkspaces() (empties sliders/groups, keeps the layout), this drops
// the layout itself too.
export function resetToDefault() {
  const id = wid()
  workspaces.set([{ id, label: 'Workspace 1', layout: makeLeaf() }])
  activeWorkspaceId.set(id)
}

// ── workspace management ──────────────────────────────────────────────────────
export function addWorkspace() {
  const id = wid()
  workspaces.update(list => {
    const label = nextAvailableName(list.map(w => w.label), 'Workspace')
    return [...list, { id, label, layout: makeLeaf() }]
  })
  activeWorkspaceId.set(id)
}

export function removeWorkspace(id) {
  let nextActive = null
  workspaces.update(list => {
    if (list.length <= 1) return list   // never remove the last workspace
    const filtered = list.filter(w => w.id !== id)
    nextActive = filtered[0]?.id ?? null
    return filtered
  })
  if (get(activeWorkspaceId) === id && nextActive) activeWorkspaceId.set(nextActive)
}

export function renameWorkspace(id, label) {
  workspaces.update(list => list.map(w => w.id === id ? { ...w, label } : w))
}

// Move workspace `from` to the slot currently held by workspace `to`.
export function reorderWorkspaces(from, to) {
  workspaces.update(list => {
    const fi = list.findIndex(w => w.id === from)
    const ti = list.findIndex(w => w.id === to)
    if (fi < 0 || ti < 0 || fi === ti) return list
    const next = [...list]
    const [moved] = next.splice(fi, 1)
    next.splice(ti, 0, moved)
    return next
  })
}

export function setActiveWorkspace(id) {
  activeWorkspaceId.set(id)
}

// Maps every tab, in every pane, of one layout tree through fn — used to reach
// into every workspace at once (a captured GH object's id could in principle
// show up in more than one, e.g. slider name sync or a global clear).
function mapAllTabs(node, fn) {
  if (node.type === 'leaf') return { ...node, tabs: node.tabs.map(fn) }
  return { ...node, a: mapAllTabs(node.a, fn), b: mapAllTabs(node.b, fn) }
}
function updateAllWorkspaces(fn) {
  workspaces.update(list => list.map(w => ({ ...w, layout: fn(w.layout) })))
}

// Maps every tab, in every pane, across every workspace through fn.
export function updateAllTabs(fn) {
  updateAllWorkspaces(node => mapAllTabs(node, fn))
}

// Applies a live OS window-border resize delta to every workspace's root
// extent (not just the active one — a physical window resize changes every
// workspace's available space, unlike a manual divider drag which is scoped
// to the visible layout via updateActiveLayout). Reuses shrinkTopLeftEdge
// (written for the spanning-split feature) unchanged: deltaX/deltaY are the
// window's Location delta since the last tick, which is only nonzero on the
// side whose top/left edge actually moved — the opposite (bottom/right) edge
// case needs no tree mutation at all, flex:1 on the 'b' side already absorbs
// it. Per-axis guards avoid rebuilding every workspace's tree on a no-op tick.
export function applyWindowEdgeResize(deltaX, deltaY) {
  if (!deltaX && !deltaY) return
  updateAllWorkspaces(node => {
    let n = node
    if (deltaX) n = shrinkTopLeftEdge(n, 'h', deltaX)
    if (deltaY) n = shrinkTopLeftEdge(n, 'v', deltaY)
    return n
  })
}

// Clears sliders/groups from every tab, across ALL workspaces — mirrors the
// C# side's ClearAll(), which drops every tracked GH object regardless of
// which workspace it happened to be captured into.
export function clearAllWorkspaces() {
  updateAllTabs(t => ({ ...t, sliders: [], groups: [] }))
}

// ── targeted control sync (name / panel text / item-picker options) ──────────
// C# pushes these on every GH document solve — for every tracked slider,
// panel, item picker, across every workspace, whether or not it's the one
// currently visible. A blind updateAllTabs() rebuild would reconstruct every
// workspace's whole tree for every single push. syncControl instead skips any
// workspace/pane/tab/group that doesn't actually contain the id, so unrelated
// branches keep their exact object reference — no wasted work, and Svelte
// doesn't even consider re-rendering what didn't change.
//
// Matches on sourceId (the underlying GH object's guid, shared by a captured
// control and every Alt-drag copy made of it — see duplicateSlider in
// Pane.svelte) rather than the widget's own id, so a push naturally fans out
// to every copy at once instead of just the one that happened to be captured
// first. Falls back to id for the handful of dev-seed/legacy items that
// predate the id/sourceId split and never got a sourceId of their own.
function matchesSource(s, id) { return (s.sourceId ?? s.id) === id }

// except: widget id to leave untouched (the slider currently under the pointer).
function patchGroupsIfPresent(groups, id, patch, except = null) {
  const hit = s => matchesSource(s, id) && s.id !== except
  let changed = false
  const next = groups.map(g => {
    const hasHere = g.sliders.some(hit)
    const [subGroups, subChanged] = patchGroupsIfPresent(g.groups ?? [], id, patch, except)
    if (!hasHere && !subChanged) return g
    changed = true
    return {
      ...g,
      sliders: hasHere ? g.sliders.map(s => hit(s) ? { ...s, ...patch } : s) : g.sliders,
      groups: subGroups
    }
  })
  return [changed ? next : groups, changed]
}

function patchNodeIfPresent(node, id, patch, except = null) {
  const hit = s => matchesSource(s, id) && s.id !== except
  if (node.type === 'leaf') {
    let changed = false
    const tabs = node.tabs.map(t => {
      const hasHere = t.sliders.some(hit)
      const [groups, subChanged] = patchGroupsIfPresent(t.groups, id, patch, except)
      if (!hasHere && !subChanged) return t
      changed = true
      return {
        ...t,
        sliders: hasHere ? t.sliders.map(s => hit(s) ? { ...s, ...patch } : s) : t.sliders,
        groups
      }
    })
    return changed ? { ...node, tabs } : node
  }
  const a = patchNodeIfPresent(node.a, id, patch, except)
  const b = patchNodeIfPresent(node.b, id, patch, except)
  return (a === node.a && b === node.b) ? node : { ...node, a, b }
}

export function syncControl(id, patch, exceptWidgetId = null) {
  workspaces.update(list => list.map(w => {
    const layout = patchNodeIfPresent(w.layout, id, patch, exceptWidgetId)
    return layout === w.layout ? w : { ...w, layout }
  }))
}

// ── remove every copy of a captured control (Alt+X) ───────────────────────────
// Plain delete (removeSlider in Pane.svelte) only ever drops the one widget
// under the mouse — a copy stays a copy. This is the "no, really all of them"
// counterpart: strips every widget sharing sourceId, in every group, every
// tab, every workspace. Same recursive shape as extractSlidersByIds, just
// spread across the whole workspace list instead of one tab.
function removeBySourceFromGroups(groups, sourceId) {
  return groups.map(g => ({
    ...g,
    sliders: g.sliders.filter(s => !matchesSource(s, sourceId)),
    groups: removeBySourceFromGroups(g.groups ?? [], sourceId)
  }))
}
function removeBySourceFromNode(node, sourceId) {
  if (node.type === 'leaf') {
    return {
      ...node,
      tabs: node.tabs.map(t => ({
        ...t,
        sliders: t.sliders.filter(s => !matchesSource(s, sourceId)),
        groups: removeBySourceFromGroups(t.groups, sourceId)
      }))
    }
  }
  return { ...node, a: removeBySourceFromNode(node.a, sourceId), b: removeBySourceFromNode(node.b, sourceId) }
}
export function removeAllBySourceId(sourceId) {
  workspaces.update(list => list.map(w => ({ ...w, layout: removeBySourceFromNode(w.layout, sourceId) })))
}

// Every widget (any workspace/tab/group) sharing sourceId — used to tell a
// single copy from a control with siblings (e.g. to only show "Delete all
// copies" in a row's context menu when there's actually more than one).
function collectBySourceFromGroups(groups, sourceId, out) {
  for (const g of groups) {
    for (const s of g.sliders) if (matchesSource(s, sourceId)) out.push(s)
    collectBySourceFromGroups(g.groups ?? [], sourceId, out)
  }
}
// What each viewport tab works from, by tab id (SlateViewports.cs). A Custom
// Preview row's Focus and Preview are shared by all its copies and count
// everywhere. Each also has an Isolate state (Alt+click), set per row, that
// counts only for the row's own workspace — so every viewport in a workspace
// gets the same answer:
//   focus          source ids it orbits around. Normally every focused row
//                  of every workspace. Once a row in the workspace has its
//                  focus isolated: only those rows.
//   focusIsolated  whether that is the case.
//   show           null = everything GH previews. Once a row in the workspace
//                  has its preview isolated: only those rows, plus the
//                  focus-isolated ones (what the camera turns around is
//                  never hidden).
//   hide           source ids this workspace never draws: previews a row in
//                  ANOTHER workspace keeps to itself ("Show Only in This
//                  Workspace", onlyHere, set per row like Isolate). A preview
//                  marked in several workspaces shows in each of them. A row
//                  can be isolated as well: the two do not exclude each
//                  other. Left out when there is nothing to hide.
//   ws             the workspace id.
export function viewportScopes(wss) {
  const allFocus = new Set()
  const onlyAnywhere = new Set()
  const perWs = wss.map(w => {
    const focusIso = new Set(), isolate = new Set(), only = new Set(), viewports = []
    const visit = s => {
      if (s.type !== 'customPreview') return
      const id = s.sourceId ?? s.id
      if (s.focus) allFocus.add(id)
      if (s.focus && s.focusIsolate) focusIso.add(id)
      if (s.isolate && s.preview !== false) isolate.add(id)
      if (s.onlyHere && s.preview !== false) { only.add(id); onlyAnywhere.add(id) }
    }
    const visitGroups = gs => { for (const g of gs) { g.sliders.forEach(visit); visitGroups(g.groups ?? []) } }
    for (const leaf of allLeaves(w.layout))
      for (const t of leaf.tabs) {
        if (t.viewport) viewports.push(t.id)
        t.sliders.forEach(visit); visitGroups(t.groups ?? [])
      }
    return { id: w.id, focusIso, isolate, only, viewports }
  })
  const out = {}
  for (const w of perWs) {
    const focusIsolated = w.focusIso.size > 0
    // Hidden here (kept to another workspace): not something to orbit around
    // or frame here either.
    const hide = [...onlyAnywhere].filter(id => !w.only.has(id)).sort()
    const focus = [...(focusIsolated ? w.focusIso : allFocus)].filter(id => !hide.includes(id)).sort()
    const show = w.isolate.size ? [...new Set([...w.isolate, ...w.focusIso])].sort() : null
    for (const v of w.viewports) out[v] = { focus, focusIsolated, show, ...(hide.length ? { hide } : {}), ws: w.id }
  }
  return out
}

export function countBySourceId(sourceId) {
  let count = 0
  for (const w of get(workspaces)) {
    for (const leaf of allLeaves(w.layout)) {
      for (const t of leaf.tabs) {
        for (const s of t.sliders) if (matchesSource(s, sourceId)) count++
        const out = []
        collectBySourceFromGroups(t.groups, sourceId, out)
        count += out.length
      }
    }
  }
  return count
}

// Find the splitId of the immediate parent split that contains paneId as a direct leaf child
export function findParentSplitId(node, paneId) {
  if (node.type === 'leaf') return null
  if ((node.a.type === 'leaf' && node.a.paneId === paneId) ||
      (node.b.type === 'leaf' && node.b.paneId === paneId)) return node.splitId
  return findParentSplitId(node.a, paneId) ?? findParentSplitId(node.b, paneId)
}

function leftmostLeafId(node) { return node.type === 'leaf' ? node.paneId : leftmostLeafId(node.a) }
function rightmostLeafId(node) { return node.type === 'leaf' ? node.paneId : rightmostLeafId(node.b) }

// Find paneId of the adjacent pane in the given direction from paneId.
//
// Crossing the nearest matching-direction split only tells you which SIDE
// (a/b subtree) the neighbor is in — in a 2x2 (or deeper) grid that side is
// itself split further, and grabbing its flat leftmost/rightmost leaf picks
// whichever leaf happens to be first in that subtree, regardless of row/
// column. E.g. bottom-left's "after"/horizontal neighbor in a 2x2 grid used
// to resolve to top-right (leftmostLeafId of the whole right side) instead
// of bottom-right (the pane actually adjacent to it).
//
// Fix: after crossing into the sibling subtree, replay the same a/b choices
// the source leaf's path made at every split AFTER the crossing point (i.e.
// every split along a different axis than the one we just crossed) — that
// walks down to the leaf that shares the source's position on those other
// axes, which is the one that's actually geometrically adjacent.
export function findNeighborPane(node, paneId, dir, side) {
  function descend(n, remainingPath) {
    for (const { which } of remainingPath) {
      if (n.type === 'leaf') break
      n = n[which]
    }
    return n.type === 'leaf' ? n.paneId : leftmostLeafId(n)
  }
  function walk(n, path) {
    if (n.type === 'leaf') {
      if (n.paneId !== paneId) return null
      for (let i = path.length - 1; i >= 0; i--) {
        const { split, which } = path[i]
        if (split.dir !== dir) continue
        if (side === 'after'  && which === 'a') return descend(split.b, path.slice(i + 1))
        if (side === 'before' && which === 'b') return descend(split.a, path.slice(i + 1))
      }
      return null
    }
    return walk(n.a, [...path, { split: n, which: 'a' }])
        ?? walk(n.b, [...path, { split: n, which: 'b' }])
  }
  return walk(node, [])
}

// ── unified slider/group ordering ─────────────────────────────────────────────
// Sliders and groups live in two separate arrays (sliders[]/groups[]) — kept
// that way because the C# side (SlateWindow.cs's RestoreState) reads exactly
// those two keys off the saved JSON to reattach live GH_NumberSlider refs, so
// the wire shape can't change. Visual order instead comes from a `pos` field
// on each item; these helpers are the single place that combines the two
// arrays into one ordered view, used by both rendering (Pane.svelte,
// GroupSection.svelte) and every insert/reorder function below.
export function orderedItems(container) {
  const items = [
    ...container.sliders.map(s => ({ kind: 'slider', id: s.id, pos: s.pos ?? 0, data: s })),
    ...(container.groups ?? []).map(g => ({ kind: 'group', id: g.id, pos: g.pos ?? 0, data: g })),
  ]
  items.sort((a, b) => a.pos - b.pos)
  return items
}

// Depth-first, top-to-bottom slider-id order for a tab — the same order
// GroupSection recurses sliders/groups into when rendering. Pane.svelte's
// shift range-select uses this to resolve "everything between the
// anchor and the clicked row" regardless of how deeply either is nested.
export function flattenSliderIds(tab) {
  const ids = []
  function walk(container) {
    for (const item of orderedItems(container)) {
      if (item.kind === 'slider') ids.push(item.id)
      else walk(item.data)
    }
  }
  walk(tab)
  return ids
}

// Fractional position strictly between two neighbors — either can be null
// ("no neighbor on that side"). Inserting between two existing items this way
// never requires renumbering anything else in the container.
export function posBetween(before, after) {
  if (before == null && after == null) return 0
  if (before == null) return after - 1
  if (after == null)  return before + 1
  return (before + after) / 2
}

// Position for appending after everything currently in a container.
export function posAppend(container) {
  const items = orderedItems(container)
  return items.length ? items[items.length - 1].pos + 1 : 0
}

// Assigns each of `items` a fresh, sequentially-increasing pos starting right
// after whatever's already in `container` — used by every "just tack this
// onto the end" mutation (cross-pane/cross-tab/cross-group moves, capture,
// group-removal promoting its children back to the parent).
export function withAppendedPositions(container, items) {
  let p = posAppend(container)
  return items.map(it => ({ ...it, pos: p++ }))
}

// Re-numbers a tab's top-level sliders+groups to match `orderedIds` (every
// id currently in the tab, in the desired new order) — used by the pane's
// manual Sort menu (by type, by name, by canvas position). Only rewrites
// `pos`; doesn't touch which container each item lives in or anything inside
// a group. Ids not found in orderedIds keep their existing pos (defensive —
// shouldn't happen since callers build orderedIds from the tab itself).
export function reorderTabTopLevel(tab, orderedIds) {
  const rank = new Map(orderedIds.map((id, i) => [id, i]))
  return {
    ...tab,
    sliders: tab.sliders.map(s => rank.has(s.id) ? { ...s, pos: rank.get(s.id) } : s),
    groups:  tab.groups.map(g  => rank.has(g.id) ? { ...g,  pos: rank.get(g.id) } : g),
  }
}

// Old saves have no `pos` field — assigns one from today's fixed visual order
// (all sliders, then all groups, recursively into each nested group) so a
// restored file looks exactly like it did before `pos` existed. A no-op for
// any item that already has one (lets a partially-migrated tree pass through
// unchanged too).
function migratePositions(container) {
  let i = 0
  const sliders = container.sliders.map(s => s.pos != null ? s : { ...s, pos: i++ })
  const groups = (container.groups ?? []).map(g => {
    const g2 = g.pos != null ? g : { ...g, pos: i++ }
    return { ...g2, ...migratePositions(g2) }
  })
  return { sliders, groups }
}
function migrateTabPositions(node) {
  if (node.type === 'leaf') return { ...node, tabs: node.tabs.map(t => ({ ...t, ...migratePositions(t) })) }
  return { ...node, a: migrateTabPositions(node.a), b: migrateTabPositions(node.b) }
}

// Pulls every slider whose id is in idSet out of a tab (top-level + any depth of
// nested groups), preserving each list's relative order. Exported so Pane.svelte's
// own multi-select drag/move logic can reuse it instead of keeping a second copy.
export function extractSlidersByIds(tab, idSet) {
  const extracted = []
  function stripSliders(sliders) {
    return sliders.filter(s => {
      if (idSet.has(s.id)) { extracted.push(s); return false }
      return true
    })
  }
  function stripGroups(groups) {
    return groups.map(g => ({ ...g, sliders: stripSliders(g.sliders), groups: stripGroups(g.groups ?? []) }))
  }
  const sliders = stripSliders(tab.sliders)
  const groups  = stripGroups(tab.groups)
  return [{ ...tab, sliders, groups }, extracted]
}

// Move a slider (or a whole multi-selected block of sliders) or a single group
// from one pane/tab to another pane/tab — pane/tab may live in different
// workspaces (see moveBetweenWorkspaces) when the user switched workspace
// mid-drag via WorkspaceTabs.
//
// target (optional) is where in the destination tab the drop landed, the same
// three things a same-pane drag works from:
//   { id, pos: 'before' | 'after', groupId }  beside row/group `id`, inside
//                                             group `groupId` (null = top level)
//   { id, pos: 'nest' }                       into group `id`, at its end
// Without one (drop on empty space or on a tab button), or when `id` is no
// longer there, the items go to the end of the tab as before.
function placeAtTarget(container, targetId, pos, items, itemType) {
  const ordered = orderedItems(container)
  const idx = ordered.findIndex(it => it.id === targetId)
  let placed
  if (idx < 0) placed = withAppendedPositions(container, items)
  else {
    const before = pos === 'after' ? ordered[idx] : ordered[idx - 1]
    const after  = pos === 'after' ? ordered[idx + 1] : ordered[idx]
    let p = before?.pos ?? null
    placed = items.map(it => { p = posBetween(p, after?.pos ?? null); return { ...it, pos: p } })
  }
  return itemType === 'slider'
    ? { ...container, sliders: [...container.sliders, ...placed] }
    : { ...container, groups: [...(container.groups ?? []), ...placed] }
}
// Applies fn to the group with this id, at any depth; `hit.found` reports
// whether it exists.
function mapGroupById(groups, id, fn, hit) {
  return (groups ?? []).map(g => {
    if (g.id === id) { hit.found = true; return fn(g) }
    return { ...g, groups: mapGroupById(g.groups, id, fn, hit) }
  })
}
function insertAtTarget(tab, items, itemType, target) {
  const append = c => placeAtTarget(c, null, 'after', items, itemType)
  if (!target) return append(tab)
  const hit = { found: false }
  if (target.pos === 'nest') {
    const groups = mapGroupById(tab.groups, target.id, append, hit)
    return hit.found ? { ...tab, groups } : append(tab)
  }
  const place = c => placeAtTarget(c, target.id, target.pos, items, itemType)
  if (!target.groupId) return place(tab)
  const groups = mapGroupById(tab.groups, target.groupId, place, hit)
  return hit.found ? { ...tab, groups } : append(tab)
}

export function moveCrossPaneItem(fromWorkspaceId, fromPaneId, fromTabId, itemIds, itemType, toWorkspaceId, toPaneId, toTabId, target = null) {
  moveBetweenWorkspaces(fromWorkspaceId, toWorkspaceId,
    l => {
      let items = []
      function extract(n) {
        if (n.type === 'split') return { ...n, a: extract(n.a), b: extract(n.b) }
        if (n.paneId !== fromPaneId) return n
        return { ...n, tabs: n.tabs.map(t => {
          if (t.id !== fromTabId) return t
          if (itemType === 'slider') {
            const [stripped, extracted] = extractSlidersByIds(t, new Set(itemIds))
            items = extracted
            return stripped
          } else {
            const found = t.groups.find(g => g.id === itemIds[0])
            items = found ? [found] : []
            return { ...t, groups: t.groups.filter(g => g.id !== itemIds[0]) }
          }
        })}
      }
      const newLayout = extract(l)
      return [newLayout, items.length ? items : null]
    },
    (l, items) => {
      function insert(n) {
        if (n.type === 'split') return { ...n, a: insert(n.a), b: insert(n.b) }
        if (n.paneId !== toPaneId) return n
        return { ...n, tabs: n.tabs.map(t => {
          return t.id !== toTabId ? t : insertAtTarget(t, items, itemType, target)
        })}
      }
      return insert(l)
    }
  )
}
