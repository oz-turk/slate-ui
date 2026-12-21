import { get } from 'svelte/store'
import { workspaces, allLeaves, syncControl } from './layout.js'
import { scenes, activeSceneId, modifiedIds, applyingSceneId } from './sceneStore.js'
import { postToCs, postStateSnapshot, markDirty } from '../lib/ipc.js'

// Scene = { id, name, values: { [sourceId]: value } }.
//
// v1 records only controls whose value is a plain, settable value: slider,
// toggle, single-select value list / item picker / Item Selector, colour
// picker, MD slider, Graph Mapper (graph type + grip positions) and Text
// Panels that hold typed input. Buttons, Trigger, Data Dam, geometry,
// previews, Param Viewer / Path Mapper (actions or visualisation, not
// values) and wired (read-only) panels are left out.
//
// Added later (older scenes simply have no entry, so they leave these alone):
//   multi    a CheckList's selection, as a sorted array of item indices.
//   preview  a Custom Preview's eye (shown / hidden), shared by its copies.
//   rowvis   a Custom Preview row's Isolate and "only in this workspace"
//            states. These belong to one row, not to the GH object, so the
//            entry is keyed 'row:' + the row's own id.
const KIND_BY_TYPE = {
  slider: 'num', toggle: 'num', valueList: 'num', itemPicker: 'num', humanValueList: 'num',
  colourPicker: 'colour', mdSlider: 'md', graphMapper: 'graph', panel: 'panel'
}

function recordable(s) {
  const kind = KIND_BY_TYPE[s.type ?? 'slider']
  if (!kind || s.value === undefined || s.value === null) return null
  if (s.multiSelect) return (s.type === 'valueList' || s.type === 'humanValueList') && Array.isArray(s.value) ? 'multi' : null
  if (s.type === 'panel' && s.readOnly) return null
  if (kind === 'graph' && !s.value.typeId) return null   // fresh mapper, no graph picked yet
  return kind
}

const ROW_KEY = 'row:'

// Live value of every recordable control, keyed by sourceId (Alt-drag copies
// share it, so one entry per underlying GH object).
function collectCurrent() {
  const out = {}
  const visit = (sliders, groups) => {
    for (const s of sliders ?? []) {
      const src = s.sourceId ?? s.id
      if (s.type === 'customPreview') {
        out[src] = { kind: 'preview', value: s.preview !== false, dot: src }
        out[ROW_KEY + s.id] = { kind: 'rowvis', value: { isolate: s.isolate === true, onlyHere: s.onlyHere === true }, dot: src }
        continue
      }
      const kind = recordable(s)
      if (kind) out[src] = { kind, value: s.value, dot: src }
    }
    for (const g of groups ?? []) visit(g.sliders, g.groups)
  }
  for (const w of get(workspaces))
    for (const leaf of allLeaves(w.layout))
      for (const t of leaf.tabs ?? []) visit(t.sliders, t.groups)
  return out
}

// Every control id present in the Slate tree, whatever its type.
function collectAllIds() {
  const ids = new Set()
  const visit = (sliders, groups) => {
    for (const s of sliders ?? []) {
      ids.add(s.sourceId ?? s.id)
      if (s.type === 'customPreview') ids.add(ROW_KEY + s.id)
    }
    for (const g of groups ?? []) visit(g.sliders, g.groups)
  }
  for (const w of get(workspaces))
    for (const leaf of allLeaves(w.layout))
      for (const t of leaf.tabs ?? []) visit(t.sliders, t.groups)
  return ids
}

// Drops scene entries whose control is no longer in Slate (deleted from the
// canvas or from Slate). Run once when a file is loaded, NOT on every save:
// pruning on save would lose the value if the control comes back through undo.
// By the time restore_state reaches the UI, C# has already removed controls
// with no live GH object, so the tree is the authoritative list.
export function pruneOrphanScenes() {
  const live = collectAllIds()
  scenes.update(list => {
    let changed = false
    const next = list.map(s => {
      const entries = Object.entries(s.values ?? {})
      const kept = entries.filter(([id]) => live.has(id))
      if (kept.length === entries.length) return s
      changed = true
      return { ...s, values: Object.fromEntries(kept) }
    })
    return changed ? next : list
  })
}

// Scenes saved before check lists and preview visibility were recorded have no
// entry for them, so applying one left those controls wherever the last scene
// put them (an eye closed by a new scene stayed closed in every old one). Run
// once per file, on the first load in a version that records them: every such
// scene gets the value the control has right now. See SCENE_FORMAT in ipc.js.
export function backfillScenes() {
  const current = Object.entries(collectCurrent()).filter(([, c]) => c.kind === 'multi' || c.kind === 'preview' || c.kind === 'rowvis')
  if (!current.length) return
  scenes.update(list => {
    let changed = false
    const next = list.map(s => {
      const add = current.filter(([key]) => !(key in (s.values ?? {})))
      if (!add.length) return s
      changed = true
      return { ...s, values: { ...s.values, ...Object.fromEntries(add.map(([key, c]) => [key, norm(c.kind, c.value)])) } }
    })
    return changed ? next : list
  })
}

// Booleans (toggle state pushed from C#) travel as 0/1 — the wire format of
// slider_change / apply_scene is a number.
// A graph keeps only what defines it (type + grip positions); the drawn path
// and the grip constraints the live value also carries are derived.
const norm = (kind, v) => {
  if (kind === 'num' && typeof v === 'boolean') return v ? 1 : 0
  if (kind === 'graph') return { typeId: v.typeId, grips: (v.grips ?? []).map(g => ({ x: g.x, y: g.y })) }
  if (kind === 'multi') return [...v].sort((a, b) => a - b)
  return v
}

let _n = 0
const newSceneId = () => 'scene_' + Date.now() + '_' + (++_n)

// Scene list changes are saved in the .gh -> unsaved changes.
function persist() { postStateSnapshot(); markDirty() }

function currentValues() {
  const values = {}
  for (const [id, { kind, value }] of Object.entries(collectCurrent())) values[id] = norm(kind, value)
  return values
}

export function saveScene(name) {
  const scene = { id: newSceneId(), name: name?.trim() || `Scene ${get(scenes).length + 1}`, values: currentValues() }
  scenes.update(list => [...list, scene])
  activeSceneId.set(scene.id)
  persist()
  return scene
}

export function overwriteScene(id) {
  const values = currentValues()
  scenes.update(list => list.map(s => s.id === id ? { ...s, values } : s))
  activeSceneId.set(id)
  persist()
}

export function renameScene(id, name) {
  const n = name?.trim()
  if (!n) return
  scenes.update(list => list.map(s => s.id === id ? { ...s, name: n } : s))
  persist()
}

export function deleteScene(id) {
  scenes.update(list => list.filter(s => s.id !== id))
  if (get(activeSceneId) === id) activeSceneId.set(null)
  persist()
}

// Applies a scene with ONE message so C# writes every value and schedules a
// single solve. Controls that no longer exist (or whose type changed) are
// skipped, controls added after the scene was saved are left alone. Only
// values that actually differ from the live ones are sent. Returns
// { applied, skipped } where skipped counts scene entries with no matching control.
export function applyScene(id) {
  const scene = get(scenes).find(s => s.id === id)
  if (!scene) return { applied: 0, skipped: 0 }
  const { items: all, skipped } = diffScene(scene)
  const wasActive = get(activeSceneId) === id
  activeSceneId.set(id)
  // Custom Preview visibility is Slate's own state (plus the native Hidden
  // flag for the eye): applied here, not through apply_scene.
  const local = all.filter(i => i.kind === 'preview' || i.kind === 'rowvis')
  const items = all.filter(i => i.kind !== 'preview' && i.kind !== 'rowvis').map(({ id, kind, value }) => ({ id, kind, value }))
  for (const it of local) {
    if (it.kind === 'preview') {
      syncControl(it.id, { preview: it.value })
      postToCs({ type: 'custompreview_change', id: it.id, field: 'preview', value: it.value })
    } else {
      patchRow(it.id.slice(ROW_KEY.length), it.value)
    }
  }
  // Which scene is active is saved in the .gh, and so is the visibility.
  if (local.length || !wasActive) { postStateSnapshot(); markDirty() }
  if (items.length) {
    pendingUntil = Date.now() + APPLY_PENDING_MS
    postToCs({ type: 'apply_scene', items })
    markDirty()   // control values change in GH
    applyingSceneId.set(id)
    // Safety net only: scene_applied normally ends it when the solve is done.
    clearTimeout(applyingTimer)
    applyingTimer = setTimeout(() => applyingSceneId.set(null), APPLYING_MAX_MS)
  }
  return { applied: all.length, skipped }
}

// Patches ONE row by its own id (not every copy of the control).
function patchRow(rowId, patch) {
  const inGroups = groups => (groups ?? []).map(g => ({
    ...g,
    sliders: g.sliders.map(s => s.id === rowId ? { ...s, ...patch } : s),
    groups: inGroups(g.groups)
  }))
  const inNode = n => n.type === 'leaf'
    ? { ...n, tabs: n.tabs.map(t => ({ ...t, sliders: t.sliders.map(s => s.id === rowId ? { ...s, ...patch } : s), groups: inGroups(t.groups) })) }
    : { ...n, a: inNode(n.a), b: inNode(n.b) }
  workspaces.update(list => list.map(w => ({ ...w, layout: inNode(w.layout) })))
}

const APPLYING_MAX_MS = 120000
let applyingTimer

// C# scene_applied: the solve the last apply triggered has finished.
export function sceneApplied() {
  clearTimeout(applyingTimer)
  applyingSceneId.set(null)
}

// Scripting entry point (C# SlateWindow.Automation): the same actions as the
// Scenes menu, with the scene picked by id or by name (exact, then
// case-insensitive). Unknown targets are ignored.
export function runSceneAction(action, target) {
  if (action === 'save') { saveScene(target); return }
  const list = get(scenes)
  const t = String(target ?? '').trim()
  const scene = list.find(s => s.id === t)
             ?? list.find(s => s.name === t)
             ?? list.find(s => s.name.toLowerCase() === t.toLowerCase())
  if (!scene) return
  if (action === 'overwrite') overwriteScene(scene.id)
  else if (action === 'apply') applyScene(scene.id)
  else if (action === 'delete') deleteScene(scene.id)
}

// Scene entries that differ from the live values (items) and entries whose
// control is no longer in Slate (skipped). Numbers compare with a tiny
// tolerance, everything else by content.
function sameValue(a, b) {
  if (typeof a === 'number' && typeof b === 'number') return Math.abs(a - b) < 1e-6
  if (a?.grips && b?.grips) return sameGraph(a, b)
  return a === b || JSON.stringify(a) === JSON.stringify(b)
}

// Grips compare with a looser tolerance: GH may nudge them when it applies
// its own constraints, and an exact match would leave the scene "modified".
function sameGraph(a, b) {
  if (a.typeId !== b.typeId || a.grips.length !== b.grips.length) return false
  return a.grips.every((g, i) => Math.abs(g.x - b.grips[i].x) < 1e-4 && Math.abs(g.y - b.grips[i].y) < 1e-4)
}

function diffScene(scene) {
  const current = collectCurrent()
  const items = []
  let skipped = 0
  for (const [cid, saved] of Object.entries(scene.values ?? {})) {
    const cur = current[cid]
    // A row that is gone only loses its own Isolate state: not worth a
    // "control not found" (its preview entry reports the control itself).
    if (!cur) { if (!cid.startsWith(ROW_KEY)) skipped++; continue }
    if (sameValue(norm(cur.kind, cur.value), saved)) continue
    items.push({ id: cid, kind: cur.kind, value: saved, dot: cur.dot })
  }
  return { items, skipped }
}

// "Modified" indicator. Right after an apply the UI still holds the old values
// until C# pushes the new ones back after the solve, so the scene would look
// modified for a moment; while an apply is pending the answer is false, and the
// pending state ends as soon as the live values match (or after the timeout,
// e.g. a slider that rounds the value to its step and never matches).
const APPLY_PENDING_MS = 4000
let pendingUntil = 0

export function applyPending() { return Date.now() < pendingUntil }

// One shared, debounced computation of which controls differ from the active
// scene (modifiedIds), used by the toolbar dot and the per-control dots.
// Debounced because sliders update the workspaces store at drag rate; while an
// apply is pending it reports nothing and re-checks until the pending state ends.
const EMPTY = new Set()
let refreshTimer

function setModified(next) {
  const cur = get(modifiedIds)
  if (cur.size === next.size && [...next].every(id => cur.has(id))) return   // no change, no re-render
  modifiedIds.set(next)
}

function refreshModified() {
  const scene = get(scenes).find(s => s.id === get(activeSceneId))
  if (!scene) { setModified(EMPTY); return }
  const ids = new Set(diffScene(scene).items.map(i => i.dot ?? i.id))
  if (applyPending()) {
    if (ids.size === 0) pendingUntil = 0
    setModified(EMPTY)
    scheduleRefresh()
    return
  }
  setModified(ids)
}

function scheduleRefresh() {
  clearTimeout(refreshTimer)
  refreshTimer = setTimeout(refreshModified, 150)
}

workspaces.subscribe(scheduleRefresh)
scenes.subscribe(scheduleRefresh)
activeSceneId.subscribe(scheduleRefresh)
