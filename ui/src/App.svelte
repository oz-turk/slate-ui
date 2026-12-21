<script>
  import { onMount, tick } from 'svelte'
  import { get }        from 'svelte/store'
  import PaneLayout     from './lib/PaneLayout.svelte'
  import EditToolbar    from './lib/EditToolbar.svelte'
  import WorkspaceTabs  from './lib/WorkspaceTabs.svelte'
  import StatusBar      from './lib/StatusBar.svelte'
  import SettingsPanel  from './lib/SettingsPanel.svelte'
  import ParamViewerFullscreen from './lib/ParamViewerFullscreen.svelte'
  import {
    layout, workspaces, activeWorkspaceId, allLeaves, restoreLayout, restoreWorkspaces, viewportScopes,
    updatePane, syncControl, removeAllBySourceId, clearAllWorkspaces, resetToDefault, makeLeaf, setActiveWorkspace,
    posAppend, applyWindowEdgeResize, orderedItems, MIN_PANE_SIZE
  } from './stores/layout.js'
  import { ACCENTS, accent, iconCatalog, mode, pinned, theme, deleteRequest, captureRequest, settingsOpen, clearSelectionTick, groupSelectionTick, hoverHint, draggingControl, altHeld, ctrlHeld, fullscreenTreeId, maximizedPaneId, paramViewerItemsCache, allowMultipleCaptures, showParamIcons, iconKeys, iconImages, docStatus, saveFlash, strataAvailable, strataStatus, strataAnalysis, strataActivity } from './stores/uiState.js'
  import { undo, redo, clearHistory, suppressDuring, asResizeChange, asSyncChange } from './stores/history.js'
  import { postToCs, postStateSnapshot, saveDocument } from './lib/ipc.js'
  import { installTooltips } from './lib/tooltip.js'
  import { scenes, activeSceneId } from './stores/sceneStore.js'
  import { pruneOrphanScenes, backfillScenes, runSceneAction, sceneApplied } from './stores/scenes.js'

  // Driven from the theme store directly rather than var(--panel-bg) — that
  // var kept resolving to something dark in light mode for this specific
  // consumer across several rebuilds (root cause never pinned down; the same
  // JS-driven approach for Pane.svelte's edge-tint border was confirmed
  // working via a lime/magenta diagnostic build, so applying it here too).
  $: toolbarBg = $theme === 'light' ? '#f7f5f0' : '#303030'

  // app.css's light-mode override lives on :root[data-theme="light"] (not
  // main[data-theme] — see app.css's comment: custom properties don't
  // inherit upward from <main> to <body>/<html>), so <html> itself needs
  // the attribute too, not just the <main data-theme> below.
  // Focused / isolated Custom Preview rows → C# (each viewport's orbit pivot
  // and what it shows). Only on change.
  let lastFocusKey = null
  $: {
    const scopes = viewportScopes($workspaces)
    const key = JSON.stringify(scopes)
    if (key !== lastFocusKey) { lastFocusKey = key; postToCs({ type: 'viewport_focus', scopes }) }
  }

  $: document.documentElement.dataset.theme = $theme
  $: document.documentElement.dataset.accent = $accent
  // The window icon (drawn in C#) takes the accent too; re-sent on theme change
  // since each accent has a separate dark/light colour.
  $: postToCs({ type: 'accent_changed', color: (ACCENTS.find(a => a.id === $accent) ?? ACCENTS[0])[$theme === 'light' ? 'light' : 'dark'] })

  // Strata's panel on the canvas wears Slate's theme: its raised surface and text colour,
  // sent whenever the theme changes (read from the stylesheet, so they cannot drift apart).
  $: if ($strataAvailable && $theme) tick().then(() => {
    const css = getComputedStyle(document.documentElement)
    postToCs({ type: 'strata_theme', surface: css.getPropertyValue('--panel-bg').trim(), text: css.getPropertyValue('--text').trim() })
  })

  // Styled tooltips in place of the browser's `title` popup (tooltip.js).
  onMount(installTooltips)

  // Startup splash (index.html): faded out once the UI is ready — after the
  // saved layout is restored (restore_state), or the fallback below.
  function hideSplash() {
    const el = document.getElementById('splash')
    if (!el || el.classList.contains('hide')) return
    requestAnimationFrame(() => {   // let the restored layout paint first
      el.classList.add('hide')
      setTimeout(() => el.remove(), 400)
    })
  }

  // ── C# ↔ JS ───────────────────────────────────────────────────────────────────
  onMount(() => {
    window.chrome?.webview?.addEventListener('message', e => {
      try {
        const msg = JSON.parse(e.data)
        // *_update = Grasshopper's side of a control catching Slate up: not an edit.
        if (typeof msg.type === 'string' && msg.type.endsWith('_update')) asSyncChange(() => handleMessage(msg))
        else handleMessage(msg)
      } catch {}
    })
    postToCs({ type: 'ui_ready' })
    postToCs({ type: 'strata_probe' })
    // A document with no saved layout never gets restore_state: don't wait for it.
    setTimeout(hideSplash, 1500)
    // A document with its own saved ui_state gets this from the restore_state
    // handler below once C# restores it — but a document with none (new/
    // unsaved file, no Slate history yet) never triggers that path, so C#'s
    // native-side theme default file (see SlateWindow's WriteThemeDefaultFile)
    // would otherwise only get populated by incidental later interaction
    // (resize, a settings change...). Reporting the theme we're actually
    // opened with here, unconditionally, closes that gap on every load.
    postStateSnapshot()
  })

  // ── window-edge resize ───────────────────────────────────────────────────────
  // Which OS window edge is being dragged is detected entirely client-side:
  // a left/top-edge drag moves the window (screenX/screenY shifts alongside
  // the size change), a right/bottom-edge drag only changes size. Diffing
  // against the previous tick's screenX/screenY gives exactly the delta
  // applyWindowEdgeResize (→ shrinkTopLeftEdge) expects. This runs
  // synchronously in the same reflow pass the browser already does for the
  // resize, so there's no cross-process round trip and no flicker — unlike
  // an earlier C#-driven version of this feature that posted the delta over
  // WebView2's IPC, which was a tick behind the native reflow and visibly
  // flashed the wrong pane size on every tick before correcting.
  let prevScreenX = window.screenX
  let prevScreenY = window.screenY
  let resizeSettleTimer = null

  // A real mouse drag on a window edge fires many resize ticks, each only a
  // few px (however fast the pointer moves between browser paint frames) —
  // well under this. Aero Snap (also Win+Arrow, maximize/restore, a
  // monitor/DPI change) instead relocates+resizes the window in one native
  // jump, hundreds of px at once. shrinkTopLeftEdge below subtracts
  // deltaX/deltaY as raw px from whichever pane sits on that edge, so
  // treating a jump this size as a drag tick yanked that pane straight
  // toward MIN_PANE_SIZE in one shot (confirmed live 2026-09-21 snapping the
  // window to a screen's left edge — see pencere-snap-tab-boyutu.md). Above
  // this threshold, treat it as an OS-driven jump instead and skip the pane
  // math entirely rather than misapplying it.
  const EDGE_DRAG_MAX_TICK_PX = 100

  function onWindowResize() {
    const deltaX = window.screenX - prevScreenX
    const deltaY = window.screenY - prevScreenY
    prevScreenX = window.screenX
    prevScreenY = window.screenY
    if (Math.abs(deltaX) <= EDGE_DRAG_MAX_TICK_PX && Math.abs(deltaY) <= EDGE_DRAG_MAX_TICK_PX)
      asResizeChange(() => applyWindowEdgeResize(deltaX, deltaY))

    // No native "drag ended" event to hook (unlike C#'s ResizeEnd), so commit
    // to C#/.gh persistence after a short quiet period instead — mirrors
    // history.js's own settle debounce for undo grouping.
    clearTimeout(resizeSettleTimer)
    resizeSettleTimer = setTimeout(postStateSnapshot, 400)
  }

  // Dragging the window by its title bar (a pure move, no size change) never
  // fires a `resize` event, so prevScreenX/Y would otherwise go stale after
  // any such move. The next real edge-resize tick would then diff against
  // that stale pre-move position and compute a phantom delta, shrinking a
  // pane on the opposite edge from the one actually being dragged. Polling
  // at a low frequency keeps prevScreenX/Y caught up during idle periods;
  // it's skipped while resizeSettleTimer is set (mid-gesture or still
  // within its settle window) so it never fights the real resize math.
  let moveResyncTimer = null

  onMount(() => {
    window.addEventListener('resize', onWindowResize)
    moveResyncTimer = setInterval(() => {
      if (resizeSettleTimer) return
      prevScreenX = window.screenX
      prevScreenY = window.screenY
    }, 250)
    return () => {
      window.removeEventListener('resize', onWindowResize)
      clearInterval(moveResyncTimer)
    }
  })

  // ── Global keyboard shortcuts ────────────────────────────────────────────────
  // Ignored while typing in a text field (renaming a tab/group, editing a value)
  // so keys like x/c/Tab still behave normally there instead of being hijacked.
  function isTextEditable(el) {
    return el?.tagName === 'INPUT' || el?.tagName === 'TEXTAREA' || el?.isContentEditable
  }

  // Tracked continuously so x/c can resolve "whatever's under the mouse" without
  // needing a real pointer event at keypress time.
  let mouseX = 0, mouseY = 0
  onMount(() => {
    function onPointerMove(e) { mouseX = e.clientX; mouseY = e.clientY }
    window.addEventListener('pointermove', onPointerMove)
    return () => window.removeEventListener('pointermove', onPointerMove)
  })

  // x/c resolution logic, factored out so it can fire from two sources: the
  // normal DOM keydown below, and the C# host's capture_hotkey/delete_hotkey
  // messages (see handleMessage) — a fallback for when Rhino's own command
  // line has silently stolen keyboard focus from the WebView2, which stops
  // the DOM keydown from ever firing (a general Rhino/Eto focus-routing issue
  // seen elsewhere in Rhino too, not specific to this plugin). A press only
  // ever runs from one of the two: handleMessage drops the host's copy while
  // this page has focus (see the hostHotkey check there).
  function triggerDelete() {
    // Guards against the poll-triggered path too, not just the DOM keydown
    // below — typing "x" into one of Slate's own rename boxes shouldn't
    // delete whatever's under the mouse just because the poll doesn't know
    // a text field has focus.
    if (get(mode) !== 'edit' || isTextEditable(document.activeElement)) return
    const el = document.elementFromPoint(mouseX, mouseY)
    const paneEl = el?.closest('[data-pane-id]')
    if (!paneEl) return
    const sliderEl = el?.closest('[data-slider-id]')
    if (sliderEl) {
      // Alt+X removes every copy of this control at once (any workspace) —
      // plain X only ever drops the one widget under the mouse, a copy stays
      // a copy. Same "all copies" op the row's own context menu offers.
      if (get(altHeld)) {
        const sourceId = deleteAllCopiesSourceId(sliderEl.dataset.sliderId)
        if (sourceId) { removeAllBySourceId(sourceId); postStateSnapshot() }
        return
      }
      deleteRequest.set({ paneId: paneEl.dataset.paneId, sliderId: sliderEl.dataset.sliderId }); return
    }
    // Only the group's own header row deletes the group — hovering its body
    // (padding, gaps between rows, a row's edge) must not, since one stray "x"
    // there used to wipe the whole group instead of nothing.
    const headerEl = el?.closest('.group-header')
    const groupEl  = headerEl?.closest('[data-group-id]')
    if (groupEl) deleteRequest.set({ paneId: paneEl.dataset.paneId, groupId: groupEl.dataset.groupId })
  }
  function triggerCapture() {
    if (get(mode) !== 'edit' || isTextEditable(document.activeElement)) return
    const el = document.elementFromPoint(mouseX, mouseY)
    const paneEl  = el?.closest('[data-pane-id]')
    // closest() walks up from whatever's directly under the mouse — a
    // slider row inside a group still resolves to that group's own .group
    // div, and a nested group resolves to the innermost one, same as the
    // group's own "+ Capture" button already does per-group.
    const groupEl = el?.closest('[data-group-id]')
    if (paneEl) captureRequest.set({ paneId: paneEl.dataset.paneId, groupId: groupEl?.dataset.groupId ?? null })
  }

  // Ctrl+Space: the pane under the pointer fills the layout area; pressed
  // again (anywhere) it goes back. Fired only by the C# host's poll (see
  // maximize_hotkey in handleMessage), in both edit and preview mode.
  function toggleMaximize(x, y) {
    if (get(maximizedPaneId) !== null) { maximizedPaneId.set(null); return }
    const paneEl = document.elementFromPoint(x, y)?.closest('[data-pane-id]')
    if (paneEl) maximizedPaneId.set(paneEl.dataset.paneId)
  }

  // altHeld drives the faint highlight on corner-handles (see
  // CornerHandle.svelte) so the user sees what an Alt+corner drag would
  // grab before they start dragging — only the 4 corners light up, not the
  // whole edge, so it's clear a drag has to start right at one of them.
  // ctrlHeld just feeds StatusBar's modifier-specific hint list (no visual
  // highlight elsewhere) — tracked in the same block since it needs the
  // same resync/blur handling.
  // blur is needed too — Alt+Tabbing away from the window doesn't fire a
  // keyup here.
  onMount(() => {
    function onKeydown(e) {
      if (e.key === 'Alt') altHeld.set(true)
      else if (e.key === 'Control' || e.key === 'Meta') ctrlHeld.set(true)
    }
    function onKeyup(e) {
      if (e.key === 'Alt') altHeld.set(false)
      else if (e.key === 'Control' || e.key === 'Meta') ctrlHeld.set(false)
    }
    function onBlur() { altHeld.set(false); ctrlHeld.set(false) }
    // Alt is a Windows "system key" (WM_SYSKEYUP) — mid corner-drag its
    // release can get swallowed before reaching this window, leaving
    // altHeld stuck true (corners stay hidden until a later Alt press/
    // release cycle happens to land cleanly — the "every other time"
    // symptom). Any pointer move carries the live modifier state, so
    // resync from it as a self-healing fallback instead of trusting
    // keyup alone. Gated on an actual change so it doesn't force a
    // getBoundingClientRect() in every CornerHandle on every mousemove.
    // Ctrl doesn't have that system-key quirk, but resyncing it here too
    // is free and keeps it equally self-healing.
    function onPointerMove(e) {
      if (get(altHeld) !== e.altKey) altHeld.set(e.altKey)
      const ctrl = e.ctrlKey || e.metaKey
      if (get(ctrlHeld) !== ctrl) ctrlHeld.set(ctrl)
    }
    window.addEventListener('keydown', onKeydown)
    window.addEventListener('keyup', onKeyup)
    window.addEventListener('blur', onBlur)
    window.addEventListener('pointermove', onPointerMove)
    return () => {
      window.removeEventListener('keydown', onKeydown)
      window.removeEventListener('keyup', onKeyup)
      window.removeEventListener('blur', onBlur)
      window.removeEventListener('pointermove', onPointerMove)
    }
  })

  onMount(() => {
    // Tab is ONLY the Edit/Preview toggle — never focus traversal, anywhere,
    // including inside a text field (2026-10-04 kullanıcı: "tab'a bastığımda
    // yandaki component'ı seçmesin... text edit'teyken de preview'a geçsin").
    // Capture phase so no element's own keydown handler can swallow it before
    // we get to preventDefault the browser's default focus move; the focused
    // field is blurred so the keys that follow aren't treated as typing.
    function onTab(e) {
      if (e.key !== 'Tab' || e.ctrlKey || e.altKey || e.metaKey) return
      e.preventDefault()
      const el = document.activeElement
      if (isTextEditable(el)) el.blur()
      mode.update(m => m === 'edit' ? 'preview' : 'edit')
    }

    function onKeydown(e) {
      // Ctrl+Space belongs to the host's maximize hotkey; keep it from also
      // pressing a focused button or typing a space.
      if ((e.ctrlKey || e.metaKey) && e.code === 'Space') { e.preventDefault(); return }

      // F5 / Ctrl+R would reload the page: nothing to gain (the host restores
      // the same panel) and the undo history is lost.
      if (e.key === 'F5' || ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'r')) { e.preventDefault(); return }

      // Ctrl+S saves the .gh even from inside a text field; blurring first
      // commits the field's edit so it is part of what gets saved.
      if ((e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && e.key.toLowerCase() === 's') {
        e.preventDefault()
        if (isTextEditable(document.activeElement)) document.activeElement.blur()
        saveDocument()
        return
      }

      if (isTextEditable(document.activeElement)) return

      if ((e.ctrlKey || e.metaKey) && !e.altKey) {
        const k = e.key.toLowerCase()
        if (k === 'y' || (k === 'z' && e.shiftKey)) { e.preventDefault(); redo(); return }
        if (k === 'z') { e.preventDefault(); undo(); return }
      }

      if ((e.ctrlKey || e.metaKey) && e.key >= '1' && e.key <= '9') {
        const idx = parseInt(e.key, 10) - 1
        const ws = get(workspaces)[idx]
        if (ws) { e.preventDefault(); setActiveWorkspace(ws.id); postStateSnapshot() }
        return
      }

      if (get(mode) !== 'edit') return

      if (e.key === 'Escape') {
        clearSelectionTick.update(n => n + 1)
        return
      }

      if (e.key === 'x') { triggerDelete(); return }
      // !e.repeat: a held key must stay one capture (with allowMultipleCaptures
      // on, auto-repeat would add a widget per repeat).
      if (e.key === 'c') { if (!e.repeat) triggerCapture(); return }
      if (e.key === 'g') { groupSelectionTick.update(n => n + 1); return }
    }
    window.addEventListener('keydown', onKeydown)
    window.addEventListener('keydown', onTab, true)
    return () => {
      window.removeEventListener('keydown', onKeydown)
      window.removeEventListener('keydown', onTab, true)
    }
  })

  // Spans every workspace, not just the active one — a GH object already
  // captured somewhere shouldn't silently get captured again into another.
  // Collects sourceId (the underlying GH object's guid), not each widget's
  // own id — a widget's id is unique per copy (see duplicateSlider in
  // Pane.svelte), sourceId is what's shared and what capture cares about.
  function allSourceIds() {
    const ids = new Set()
    function collectGroups(groups) {
      for (const g of groups) {
        g.sliders.forEach(s => ids.add(s.sourceId ?? s.id))
        collectGroups(g.groups ?? [])
      }
    }
    for (const w of get(workspaces))
      for (const leaf of allLeaves(w.layout))
        for (const t of leaf.tabs) {
          t.sliders.forEach(s => ids.add(s.sourceId ?? s.id))
          collectGroups(t.groups)
        }
    return ids
  }

  // Resolves a widget's own id (as found in the DOM via data-slider-id) to
  // its sourceId, for the Alt+X "delete all copies" path in triggerDelete
  // above — that path only ever has the DOM id of whatever's under the
  // mouse, not the widget object itself.
  function deleteAllCopiesSourceId(widgetId) {
    function searchGroups(groups) {
      for (const g of groups) {
        const hit = g.sliders.find(s => s.id === widgetId)
        if (hit) return hit.sourceId ?? hit.id
        const found = searchGroups(g.groups ?? [])
        if (found) return found
      }
      return null
    }
    for (const w of get(workspaces))
      for (const leaf of allLeaves(w.layout))
        for (const t of leaf.tabs) {
          const hit = t.sliders.find(s => s.id === widgetId)
          if (hit) return hit.sourceId ?? hit.id
          const found = searchGroups(t.groups)
          if (found) return found
        }
    return null
  }

  function addSliderToGroupInTree(groups, groupId, slider) {
    return groups.map(g =>
      g.id === groupId
        ? { ...g, sliders: [...g.sliders, { ...slider, pos: posAppend(g) }] }
        : { ...g, groups: addSliderToGroupInTree(g.groups ?? [], groupId, slider) }
    )
  }

  // Shared by every "captured a control" message (slider_added, toggle_added, ...) —
  // finds where it should land (by tabId/label, falling back to the first pane/tab)
  // and inserts it into that tab's top-level list or the target group.
  //
  // control.id/msg.id arrive equal to each other (every *_added handler below
  // just echoes the GH guid C# sent as both) — that guid becomes this widget's
  // sourceId, not its id. The widget gets its own fresh id here so a later
  // Alt-drag copy (Pane.svelte's duplicateSlider) can mint more widgets
  // against the same sourceId without ever colliding with this one in a
  // Svelte keyed {#each}. allowMultipleCaptures (Settings) only affects
  // whether capturing an already-captured GH object from the canvas is
  // allowed to add a second widget for it — Alt-drag duplication in the UI
  // itself always works, that check lives entirely in duplicateSlider.
  function addCapturedControl(control, msg) {
    if (!get(allowMultipleCaptures) && allSourceIds().has(msg.id)) return
    const withId = { ...control, id: crypto.randomUUID(), sourceId: msg.id }
    const target = findCaptureTarget(msg)
    if (!target) return
    const groupId = resolveCapturedGroupId(msg.groupId)
    updatePane(target.paneId, p => ({
      tabs: p.tabs.map(t => t.id !== target.tabId ? t : groupId
        ? { ...t, groups: addSliderToGroupInTree(t.groups, groupId, withId) }
        : { ...t, sliders: [...t.sliders, { ...withId, pos: posAppend(t) }] })
    }))
    postStateSnapshot()
  }

  // A captured GH group (C# group_added, sent before its members): an empty
  // Slate group at the tab's top level or inside msg.groupId (nested GH
  // groups); the members that follow carry msg.id as their groupId.
  //
  // Same once-per-GH-object rule as addCapturedControl: if the target tab
  // already has a Slate group made from this GH group (msg.sourceId), no new
  // group is opened; msg.id is aliased to the existing one so the members
  // that follow land there (anything removed from it since comes back, the
  // rest is skipped by addCapturedControl's own guard). This also makes the
  // 'c' hotkey's double fire (DOM keydown + C# capture_hotkey) harmless for
  // groups, which used to leave an empty second group behind.
  const capturedGroupAlias = new Map()
  function resolveCapturedGroupId(groupId) {
    return groupId ? (capturedGroupAlias.get(groupId) ?? groupId) : null
  }
  function findGroupBySource(groups, sourceId) {
    for (const g of groups ?? []) {
      if (g.sourceId === sourceId) return g
      const inner = findGroupBySource(g.groups, sourceId)
      if (inner) return inner
    }
    return null
  }
  function addCapturedGroup(msg) {
    const target = findCaptureTarget(msg)
    if (!target) return
    const parentId = resolveCapturedGroupId(msg.groupId)
    if (msg.sourceId && !get(allowMultipleCaptures)) {
      const tab = allLeaves(get(layout)).find(l => l.paneId === target.paneId)
                    ?.tabs.find(t => t.id === target.tabId)
      const existing = findGroupBySource(tab?.groups, msg.sourceId)
      if (existing) { capturedGroupAlias.set(msg.id, existing.id); return }
    }
    const group = { id: msg.id, label: msg.name, collapsed: false, previewShow: true, sliders: [], groups: [],
                    ...(msg.sourceId ? { sourceId: msg.sourceId } : {}),
                    ...(msg.color ? { color: msg.color } : {}) }
    const nest = groups => groups.map(g => g.id === parentId
      ? { ...g, groups: [...(g.groups ?? []), { ...group, pos: posAppend(g) }] }
      : { ...g, groups: nest(g.groups ?? []) })
    updatePane(target.paneId, p => ({
      tabs: p.tabs.map(t => t.id !== target.tabId ? t : parentId
        ? { ...t, groups: nest(t.groups) }
        : { ...t, groups: [...t.groups, { ...group, pos: posAppend(t) }] })
    }))
    postStateSnapshot()
  }

  function findCaptureTarget(msg) {
    const $l  = get(layout)
    const leaves = allLeaves($l)
    let targetPaneId = null, targetTabId = null
    for (const leaf of leaves) {
      const t = leaf.tabs.find(t => t.id === msg.tabId)
             ?? leaf.tabs.find(t => t.label.toLowerCase() === (msg.tabId ?? '').toLowerCase())
      if (t) { targetPaneId = leaf.paneId; targetTabId = t.id; break }
    }
    if (!targetPaneId) {
      // Same stale-activeTabId guard as Pane.svelte's activeTab derivation —
      // a leaf's stored activeTabId can point at a tab that's no longer
      // there, and inserting into that id here would silently drop the
      // captured control (nothing in p.tabs would match it).
      const fallbackLeaf = leaves[0]
      targetPaneId = fallbackLeaf?.paneId
      targetTabId  = fallbackLeaf?.tabs.find(t => t.id === fallbackLeaf.activeTabId)?.id ?? fallbackLeaf?.tabs[0]?.id
    }
    if (!targetPaneId) return null
    return { paneId: targetPaneId, tabId: targetTabId }
  }

  // ── sort_positions_result support ────────────────────────────────────────────
  // Positions come back keyed by sourceId (see Pane.svelte's sortActiveTab —
  // C# only knows GH guids), not the widget's own id, so every lookup below
  // has to go through sourceId too.
  function collectSliderIdsDeep(sliders, groups) {
    const ids = (sliders ?? []).map(s => s.sourceId ?? s.id)
    for (const g of groups ?? []) ids.push(...collectSliderIdsDeep(g.sliders, g.groups))
    return ids
  }
  // [left, y, width] sort key — a slider uses its own live bounds; a group
  // uses the topmost (then leftmost) slider descendant's, at any nesting
  // depth, so a group sorts to wherever its "highest" child sits.
  // Missing/unresolved positions (id no longer live in the GH doc, or an
  // empty group) sort last.
  function sortPositionKey(item, positions) {
    if (item.kind === 'slider') {
      const p = positions[item.data.sourceId ?? item.id]
      return p ? [p[0], p[1], p[2]] : [Infinity, Infinity, 0]
    }
    let best = [Infinity, Infinity, 0]
    for (const id of collectSliderIdsDeep(item.data.sliders, item.data.groups)) {
      const p = positions[id]
      if (!p) continue
      if (p[1] < best[1] || (p[1] === best[1] && p[0] < best[0])) best = [p[0], p[1], p[2]]
    }
    return best
  }
  // Column-first order: GH definitions read left to right, with inputs stacked
  // in vertical columns. Columns are decided by horizontal OVERLAP, not by
  // comparing left edges — a narrow toggle right-aligned under a wide slider
  // has a much larger left X than the slider but sits squarely under it, and
  // overlap handles left/right/centre alignment alike. Items are visited
  // left to right; one joins the current column if its [left, left+width]
  // overlaps the column's running extent by at least half of the narrower of
  // the two, otherwise it starts a new column. Columns go left to right, then
  // top to bottom within each. (C# mirror: Bridge/CanvasOrder.cs — keep in step.)
  function rankByColumns(items, positions) {
    const keyed = items.map(it => ({ it, k: sortPositionKey(it, positions) }))
    let colL = 0, colR = 0, col = -1
    for (const e of [...keyed].sort((a, b) => a.k[0] - b.k[0])) {
      if (e.k[0] === Infinity) { e.col = Infinity; continue }   // unresolved → last
      const l = e.k[0], r = e.k[0] + e.k[2]
      const overlap = Math.min(r, colR) - Math.max(l, colL)
      if (col < 0 || overlap < 0.5 * Math.min(r - l, colR - colL)) { col++; colL = l; colR = r }
      else { colL = Math.min(colL, l); colR = Math.max(colR, r) }
      e.col = col
    }
    return keyed
      .sort((a, b) => (a.col === b.col ? 0 : a.col - b.col) || a.k[1] - b.k[1] || a.k[0] - b.k[0])
      .map(e => e.it)
  }
  // Unlike reorderTabTopLevel (used by the pane's Type/Name sorts, which
  // deliberately move a group as one untouched block), Canvas Position is
  // expected to reach inside groups too — the same recursive position lookup
  // above (a group's key = its topmost/leftmost descendant) already implies
  // "wherever things actually sit on the canvas", so leaving a group's own
  // contents in whatever order they happened to be captured in would read as
  // only half-sorted. Recurses into every level of `container` (tab or
  // group), re-ranking that level's own sliders+groups by position and
  // handing each subgroup back through itself for its own contents.
  function sortContainerByPosition(container, positions) {
    const ranked = rankByColumns(orderedItems(container), positions)
    const rank = new Map(ranked.map((it, i) => [it.id, i]))
    return {
      ...container,
      sliders: container.sliders.map(s => ({ ...s, pos: rank.get(s.id) })),
      groups: (container.groups ?? []).map(g =>
        sortContainerByPosition({ ...g, pos: rank.get(g.id) }, positions)
      ),
    }
  }

  // WebView2's own Ctrl+scroll zoom — C# posts the new factor as it changes;
  // shown as a transient status-bar hint (same slot hover hints use) since
  // there's no hover/leave pair to key off of, just cleared a beat after the
  // last event so a burst of wheel ticks doesn't flicker it.
  let zoomHideTimer = null
  let saveFlashTimer = null
  function showZoomHint(factor) {
    hoverHint.set(`Zoom: ${Math.round(factor * 100)}%`)
    clearTimeout(zoomHideTimer)
    zoomHideTimer = setTimeout(() => hoverHint.set(null), 900)
  }

  function handleMessage(msg) {
    if (msg.type === 'scene_applied') sceneApplied()

    // Status bar: last solve time + last save (C# PushDocStatus), and the
    // brief "Saved" / "Save cancelled" confirmation after Slate's own save.
    if (msg.type === 'doc_status') docStatus.set({ solveMs: msg.solveMs ?? null, savedAt: msg.savedAt ?? null, modified: !!msg.modified })
    if (msg.type === 'save_result') {
      saveFlash.set(msg.ok ? 'ok' : 'failed')
      clearTimeout(saveFlashTimer)
      saveFlashTimer = setTimeout(() => saveFlash.set(null), 2500)
    }

    if (msg.type === 'zoom_changed') {
      showZoomHint(msg.factor)
    }

    // Ground truth from the C# host's GetAsyncKeyState poll (see
    // SlateWindow.cs) — supersedes the DOM keydown/keyup/pointermove
    // tracking below whenever it arrives, since it isn't subject to
    // Chromium's own Alt/system-key handling swallowing the event.
    if (msg.type === 'alt_state') {
      altHeld.set(msg.held)
    }

    // Same GetAsyncKeyState poll, watching 'c'/'x' instead of Alt — see
    // triggerCapture/triggerDelete above and the poll timer in SlateWindow.cs.
    //
    // One source per key press, picked by where the keyboard input actually
    // goes: while this page has focus the DOM keydown above handles the key
    // (no poll delay, and a press during a long solve stays queued), so the
    // host's copy of the same press is dropped here. Only when focus is
    // elsewhere (Rhino's command line) does the poll act. Acting on both used
    // to run every hotkey twice: an empty second group on capture, a second
    // widget with allowMultipleCaptures on, a possible second row on delete.
    const hostHotkey = msg.type === 'capture_hotkey' || msg.type === 'delete_hotkey' || msg.type === 'group_hotkey'
    if (hostHotkey && document.hasFocus()) return
    // Ctrl+Space, host-only (not gated on focus above): the pointer position
    // comes with it in device px, because over a native viewport the WebView
    // gets neither the key nor pointermove.
    if (msg.type === 'maximize_hotkey') {
      const dpr = window.devicePixelRatio
      toggleMaximize(msg.x / dpr, msg.y / dpr)
    }
    // 'F' over a viewport (host-only, like Ctrl+Space): frame what's focused
    // there. Dropped while typing in a text field of this page.
    if (msg.type === 'zoomfocus_hotkey' && !(document.hasFocus() && isTextEditable(document.activeElement)))
      postToCs({ type: 'viewport_cmd', id: msg.id, cmd: 'zoomFocus' })
    if (msg.type === 'capture_hotkey') triggerCapture()
    if (msg.type === 'delete_hotkey')  triggerDelete()
    // Same poll again for 'g' — no mouse-position resolution needed (it acts
    // on whatever's already selected, not whatever's under the cursor), but
    // still needs the ground-truth fallback since GH's canvas has its own
    // native "Group" command on the same key that a stolen keydown would hit.
    // Same edit-mode / text-field guards the DOM keydown path has.
    if (msg.type === 'group_hotkey' && get(mode) === 'edit' && !isTextEditable(document.activeElement))
      groupSelectionTick.update(n => n + 1)

    if (msg.type === 'automation_scene') runSceneAction(msg.action, msg.target)

    if (msg.type === 'group_added') addCapturedGroup(msg)

    if (msg.type === 'slider_added') {
      addCapturedControl({ id: msg.id, type: 'slider', name: msg.name, min: msg.min, max: msg.max, value: msg.value, decimalPlaces: msg.decimalPlaces }, msg)
    }

    if (msg.type === 'toggle_added') {
      addCapturedControl({ id: msg.id, type: 'toggle', name: msg.name, value: msg.value }, msg)
    }

    if (msg.type === 'button_added') {
      addCapturedControl({ id: msg.id, type: 'button', name: msg.name, value: msg.value }, msg)
    }

    if (msg.type === 'valueList_added') {
      addCapturedControl({ id: msg.id, type: 'valueList', name: msg.name, options: msg.options, value: msg.value, multiSelect: msg.multiSelect, cycle: msg.cycle, loop: msg.loop }, msg)
    }

    if (msg.type === 'panel_added') {
      addCapturedControl({ id: msg.id, type: 'panel', name: msg.name, value: msg.value, readOnly: msg.readOnly }, msg)
    }

    if (msg.type === 'itemPicker_added') {
      addCapturedControl({ id: msg.id, type: 'itemPicker', name: msg.name, options: msg.options, value: msg.value }, msg)
    }

    // Human plugin's "Item Selector" — same shape as valueList/itemPicker on the
    // wire, kept as its own type so it round-trips through RestoreState correctly.
    if (msg.type === 'humanValueList_added') {
      addCapturedControl({ id: msg.id, type: 'humanValueList', name: msg.name, options: msg.options, value: msg.value, multiSelect: msg.multiSelect, cycle: msg.cycle, loop: msg.loop }, msg)
    }

    if (msg.type === 'colourPicker_added') {
      addCapturedControl({ id: msg.id, type: 'colourPicker', name: msg.name, value: msg.value }, msg)
    }

    // Native MD Slider — value is an { x, y } pair, xMin..yMax the axis domains.
    if (msg.type === 'mdSlider_added') {
      addCapturedControl({ id: msg.id, type: 'mdSlider', name: msg.name, value: msg.value, xMin: msg.xMin, xMax: msg.xMax, yMin: msg.yMin, yMax: msg.yMax }, msg)
    }

    // Native Graph Mapper — value is { typeId, grips: [{x,y,c}], path: [[x,y]...] },
    // types the list of graph types GH knows ({ id, name }).
    if (msg.type === 'graphMapper_added') {
      addCapturedControl({ id: msg.id, type: 'graphMapper', name: msg.name, value: msg.value, types: msg.types }, msg)
    }

    // Pancake plugin's "True Only Button" — same shape as a core button on the
    // wire, kept as its own type so it round-trips through RestoreState correctly.
    if (msg.type === 'pancakeButton_added') {
      addCapturedControl({ id: msg.id, type: 'pancakeButton', name: msg.name, value: msg.value }, msg)
    }

    // Native "Trigger" (GH_Timer) — no single "value": interval (signed ms,
    // sign = mode) + intervalString (GH's own formatted text) + lockTargets.
    if (msg.type === 'trigger_added') {
      addCapturedControl({ id: msg.id, type: 'trigger', name: msg.name, interval: msg.interval, intervalString: msg.intervalString, lockTargets: msg.lockTargets, paused: !!msg.paused }, msg)
    }

    // Native geometry-holding param (Point/Curve/Brep/Mesh/Surface/SubD/Box/
    // generic Geometry). internalize defaults false here (native GH parity —
    // see SlateEvent.GeometryParamAdded) and is never touched by C# again;
    // only "count" changes after a pick (geometryParam_updated below).
    if (msg.type === 'geometryParam_added') {
      addCapturedControl({ id: msg.id, type: 'geometryParam', name: msg.name, geomKind: msg.geomKind, count: msg.count, wired: msg.wired, internalize: false }, msg)
    }

    if (msg.type === 'geometryParam_updated') {
      syncControl(msg.id, { name: msg.name, count: msg.count, wired: msg.wired })
    }

    // Native "Data Dam" (GH_DataDamComponent) — mode is "always"/"never"/
    // "delay" (mirrors the native right-click submenu's own combined preset
    // list, see yapilacaklar/data-dam-capture.md); delayLabel is C#'s own
    // formatted text (no native display-string property exists here, unlike
    // Trigger's intervalString). gateLinked/gateName start false/null — see
    // dataDam_gate_selected below for how a Select Gate link is attached.
    if (msg.type === 'dataDam_added') {
      addCapturedControl({ id: msg.id, type: 'dataDam', name: msg.name, mode: msg.mode, delaySeconds: msg.delaySeconds, delayLabel: msg.delayLabel, transferPossible: msg.transferPossible, gateLinked: msg.gateLinked, gateName: msg.gateName, gateMode: 'once' }, msg)
    }

    // Catches Mode/Delay/name changes made directly on the native canvas,
    // plus a gate link breaking (its source deleted on the canvas) — see
    // PushDataDamUpdates/PushDataDamGateUpdates in SlateWindow.cs. Never
    // touches gateId (see dataDam_gate_selected for the only thing that does).
    if (msg.type === 'dataDam_update') {
      syncControl(msg.id, { name: msg.name, mode: msg.mode, delaySeconds: msg.delaySeconds, delayLabel: msg.delayLabel, transferPossible: msg.transferPossible, gateLinked: msg.gateLinked, gateName: msg.gateName })
    }

    // One-shot reply to DataDamRow's Select Gate button. gateId has no live
    // GH counterpart (pure Slate bookkeeping, like geometryParam's
    // "internalize") — RestoreState can't refresh it from anywhere, so it's
    // persisted explicitly here rather than relying on the periodic
    // dataDam_update push above (which never carries or triggers a save).
    if (msg.type === 'dataDam_gate_selected') {
      syncControl(msg.id, { gateLinked: msg.gateLinked, gateName: msg.gateName, gateId: msg.gateId })
      postStateSnapshot()
    }

    // Native "Custom Preview" (GH_CustomPreviewComponent) — preview/render/
    // enabled are booleans (preview = !Hidden, enabled = !Locked), filter is
    // the viewport name pattern. customPreview_update catches changes made on
    // the native canvas (see PushCustomPreviewUpdates in SlateWindow.cs).
    if (msg.type === 'customPreview_added') {
      // variant 'curve' = Rhino 8's Custom Curve Preview: a linetype in place
      // of the viewport filter, no Render flag.
      const kind = msg.variant === 'curve'
        ? { variant: 'curve', linetype: msg.linetype ?? '', linetypeLinked: !!msg.linetypeLinked, linetypes: msg.linetypes ?? [], linetypeDashes: msg.linetypeDashes ?? {} }
        : { render: msg.render, filter: msg.filter }
      addCapturedControl({ id: msg.id, type: 'customPreview', name: msg.name, preview: msg.preview, enabled: msg.enabled, colour: msg.colour ?? null, colourLinked: !!msg.colourLinked, ...kind }, msg)
    }

    if (msg.type === 'customPreview_update') {
      // Colour: not while its picker is being dragged (the echo of an older
      // step would pull the picker back) — same guard as the slider rows.
      const colour = get(draggingControl)?.sourceId === msg.id ? {} : { colour: msg.colour ?? null }
      const kind = msg.variant === 'curve'
        ? { variant: 'curve', linetype: msg.linetype ?? '', linetypeLinked: !!msg.linetypeLinked, linetypes: msg.linetypes ?? [], linetypeDashes: msg.linetypeDashes ?? {} }
        : { render: msg.render, filter: msg.filter }
      syncControl(msg.id, { name: msg.name, preview: msg.preview, enabled: msg.enabled, colourLinked: !!msg.colourLinked, ...kind, ...colour })
    }

    // Native "Param Viewer" (GH_ParamViewer) — tree is the generic
    // { kids: [...] } / { count } shape built from GH's own GraphicTree
    // (see BuildParamViewerTree in SlateWindow.cs). Re-pushed on every solve
    // (paramViewer_update) since the wired source's data can change freely,
    // same reasoning as panel_text_update.
    if (msg.type === 'paramViewer_added') {
      addCapturedControl({ id: msg.id, type: 'paramViewer', name: msg.name, tree: msg.tree, source: msg.source ?? undefined, mapping: msg.mapping ?? undefined }, msg)
    }

    if (msg.type === 'paramViewer_update') {
      syncControl(msg.id, msg.mapping ? { name: msg.name, tree: msg.tree, mapping: msg.mapping } : { name: msg.name, tree: msg.tree })
    }

    if (msg.type === 'slider_name_update') {
      syncControl(msg.id, { name: msg.name })
    }

    // Slider min/max/decimalPlaces (see PushSliderRangeUpdates in SlateWindow.cs).
    if (msg.type === 'slider_range_update') {
      syncControl(msg.id, { min: msg.min, max: msg.max, decimalPlaces: msg.decimalPlaces })
    }

    // Slider/toggle/button VALUE, pushed on every solve (see
    // PushSliderValueUpdates in SlateWindow.cs) — until Alt-drag copies
    // existed, a value only ever changed through the one widget bound to it,
    // so this round trip was never needed; now dragging one copy has to reach
    // every sibling copy (and a value changed by hand on the canvas itself),
    // and syncControl's sourceId-based match fans it out to all of them.
    if (msg.type === 'control_value_update') {
      // Not into the widget being dragged: the echo is a solve (or more) behind
      // the pointer and would snap its thumb back. Its own value is already what
      // GH was last given. Sibling copies still get it.
      const d = $draggingControl
      syncControl(msg.id, { value: msg.value }, d && d.sourceId === msg.id ? d.widgetId : null)
    }

    // Panels, item pickers and Item Selectors can change on their own between
    // solves (panel: upstream data flowing into a connected/read-only one; the
    // other two: their wired candidate list) — synced separately since they
    // carry more than a name.
    if (msg.type === 'panel_text_update') {
      syncControl(msg.id, { name: msg.name, value: msg.text, readOnly: msg.readOnly })
    }

    if (msg.type === 'itemPicker_update') {
      syncControl(msg.id, { name: msg.name, options: msg.options, value: msg.value })
    }

    if (msg.type === 'humanValueList_update') {
      syncControl(msg.id, { name: msg.name, options: msg.options, value: msg.value, multiSelect: msg.multiSelect, cycle: msg.cycle, loop: msg.loop })
    }

    // Native Value List's items are hand-edited on the canvas, not wired —
    // but still need the same live sync once they've already been added to
    // a Slate tab (see PushValueListUpdates in SlateWindow.cs).
    if (msg.type === 'valueList_update') {
      syncControl(msg.id, { name: msg.name, options: msg.options, value: msg.value, multiSelect: msg.multiSelect, cycle: msg.cycle, loop: msg.loop })
    }

    if (msg.type === 'colourPicker_update') {
      syncControl(msg.id, { name: msg.name, value: msg.value })
    }

    if (msg.type === 'mdSlider_update') {
      // Not into the pad being dragged (see control_value_update); copies still get it.
      const d = $draggingControl
      syncControl(msg.id, { name: msg.name, value: msg.value, xMin: msg.xMin, xMax: msg.xMax, yMin: msg.yMin, yMax: msg.yMax }, d && d.sourceId === msg.id ? d.widgetId : null)
    }

    if (msg.type === 'graphMapper_update') {
      syncControl(msg.id, { name: msg.name, value: msg.value })
    }

    // Catches Interval/LockTargets changes made directly on the native canvas
    // (ModeBox/LockBox, or the right-click Interval submenu) — see
    // PushTriggerUpdates in SlateWindow.cs.
    if (msg.type === 'trigger_update') {
      syncControl(msg.id, { name: msg.name, interval: msg.interval, intervalString: msg.intervalString, lockTargets: msg.lockTargets, paused: !!msg.paused })
    }

    // Scenes reference captured controls by id, so they go with them.
    if (msg.type === 'cleared') {
      clearAllWorkspaces()
      scenes.set([]); activeSceneId.set(null)
      postStateSnapshot()
    }

    if (msg.type === 'reset') {
      // Sent when the window moves to a document with no saved panel (a new
      // file), and by the component's Reset input. Like restore_state it is
      // not a user edit in the panel: the steps recorded so far belong to the
      // document that was showing (Ctrl+Z in a new file brought back the
      // previous file's panel), and it must not flag a file as modified.
      clearHistory()
      suppressDuring(() => resetToDefault())
      scenes.set([]); activeSceneId.set(null)
      postStateSnapshot()
    }

    // Reply to Pane.svelte's 'sort_positions_request' (its right-click Sort:
    // Canvas Position) — msg.positions is { sliderId: [x, y] }, the live GH
    // pivot for each slider id it asked about. Fetched fresh and used once
    // here to compute a new order for that tab, recursively through every
    // group (see sortContainerByPosition); the coordinates themselves are
    // never stored, only the resulting `pos` — same field every other
    // reorder already persists.
    if (msg.type === 'icon_catalog_result') iconCatalog.set(msg.items)

    // Strata tab: availability (probe) and, after a request or a checkpoint, the status.
    if (msg.type === 'strata_activity') { strataActivity.set(msg.activity || null); return }
    if (msg.type === 'strata_analysis') {
      strataAnalysis.set({ supported: !!msg.supported, analysis: msg.analysis || null, result: msg.result || null })
      return
    }
    if (msg.type === 'strata_status') {
      strataAvailable.set(!!msg.available)
      if (msg.status) strataStatus.set(msg.status)
    }

    if (msg.type === 'icons_result') {
      iconKeys.update(k => ({ ...k, ...msg.keys }))
      iconImages.update(i => ({ ...i, ...msg.images }))

    }

    if (msg.type === 'sort_positions_result') {
      const leaf = allLeaves(get(layout)).find(l => l.tabs.some(t => t.id === msg.tabId))
      const tab = leaf?.tabs.find(t => t.id === msg.tabId)
      if (leaf && tab) {
        const sortedTab = sortContainerByPosition(tab, msg.positions)
        updatePane(leaf.paneId, p => ({
          tabs: p.tabs.map(t => t.id === tab.id ? sortedTab : t)
        }))
        postStateSnapshot()
      }
    }

    // Reply to DataTreeSunburst's 'paramViewer_request_items' — see
    // GetParamViewerLeafItems in SlateWindow.cs. Cached by key so a leaf the
    // user has already drilled into (and hasn't re-solved since) doesn't
    // re-request on every back/forward through it.
    if (msg.type === 'paramViewer_items_result') {
      const key = `${msg.id}:${(msg.path ?? []).join(',')}`
      paramViewerItemsCache.update(c => ({ ...c, [key]: msg.items }))
    }

    if (msg.type === 'restore_state') {
      // msg.workspaces is the current multi-workspace format
      // msg.layout is the older single-tree format
      // msg.tabs is the oldest, legacy flat format
      // Loading a file is not a user action — suppress it so it doesn't land
      // on the undo stack (undoing past it would blow away the loaded layout).
      const winW = msg.winW ?? 900, winH = msg.winH ?? 600
      // savedWinW/savedWinH (from C#) is the window size the layout was LAST
      // SAVED against, before this open's screen-fit clamp (see
      // SlateWindow.ApplyGeometry) possibly shrank it for a smaller screen —
      // e.g. a layout authored on a 5K monitor, reopened on a 4K one. When
      // that differs from the actual (winW/winH) size, every existing sizeA
      // is rescaled per axis so panes keep their proportions instead of the
      // trailing ~20% landing off-screen. A ~1 ratio (same-resolution reopen,
      // the common case) is left alone rather than nudged by rounding.
      const rawScaleX = msg.savedWinW ? winW / msg.savedWinW : 1
      const rawScaleY = msg.savedWinH ? winH / msg.savedWinH : 1
      const scaleX = Math.abs(rawScaleX - 1) < 0.01 ? 1 : rawScaleX
      const scaleY = Math.abs(rawScaleY - 1) < 0.01 ? 1 : rawScaleY
      // The steps recorded so far belong to the document that was open before.
      clearHistory()
      suppressDuring(() => {
        if (msg.workspaces) {
          restoreWorkspaces(
            msg.workspaces.map(w => ({ ...w, layout: reconcileLayout(w.layout, winW, winH, scaleX, scaleY) })),
            msg.activeWorkspaceId
          )
        } else if (msg.layout) {
          restoreLayout(reconcileLayout(msg.layout, winW, winH, scaleX, scaleY))
        } else if (msg.tabs) {
          // legacy: single pane
          const leaf = makeLeaf(msg.tabs, msg.activeTabId)
          restoreLayout(leaf)
        }
      })
      // Same fallback as readDefaultTheme (uiState.js) / ReadThemeDefaultFile
      // (SlateWindow.cs) — an old file saved under the since-removed 'beta'
      // theme (2026-09-22..09-24) lands on 'dark' instead of an unstyled value.
      if (msg.theme) theme.set(msg.theme === 'light' ? 'light' : 'dark')
      // Same per-file-wins-over-localStorage-default rule as the theme above.
      if (typeof msg.showIcons === 'boolean') showParamIcons.set(msg.showIcons)
      // Per-document; files saved before scenes existed have no field -> empty.
      scenes.set(Array.isArray(msg.scenes) ? msg.scenes : [])
      pruneOrphanScenes()
      if ((msg.sceneFormat ?? 1) < 2) backfillScenes()
      // Files saved before this was stored have no field -> none active.
      activeSceneId.set(get(scenes).some(s => s.id === msg.activeSceneId) ? msg.activeSceneId : null)
      postStateSnapshot()
      hideSplash()
    }
  }

  // Walk a restored layout tree and hydrate it (re-attach live slider refs).
  // The tree already has values/min/max from C# RestoreState.
  //
  // Also migrates pre-sizeA saves: those split nodes only have a fractional
  // "ratio" (0-1), not a pixel sizeA — converted here using (w, h), the pixel
  // space actually available to this node. That starts as the whole window
  // (winW/winH, sent alongside restore_state — the window size the ratio was
  // set against) and shrinks going down the tree as ancestor splits carve it
  // up, so each split's ratio is read against the space it really had.
  //
  // scaleX/scaleY (default 1, i.e. no-op): applied to an already-pixel sizeA
  // instead of the legacy ratio conversion above — see the restore_state
  // handler's comment on savedWinW/savedWinH for why this is separate from
  // the ratio migration path (different screen/resolution than last save,
  // not an old file format).
  function reconcileLayout(node, w, h, scaleX = 1, scaleY = 1) {
    if (node.type === 'leaf') return node
    let sizeA = node.sizeA != null
      ? Math.max(MIN_PANE_SIZE, Math.round(node.sizeA * (node.dir === 'h' ? scaleX : scaleY)))
      : (node.ratio != null ? Math.round(node.ratio * (node.dir === 'h' ? w : h)) : 260)
    const aw = node.dir === 'h' ? sizeA : w
    const ah = node.dir === 'h' ? h : sizeA
    const bw = node.dir === 'h' ? Math.max(0, w - sizeA) : w
    const bh = node.dir === 'h' ? h : Math.max(0, h - sizeA)
    return { ...node, sizeA, a: reconcileLayout(node.a, aw, ah, scaleX, scaleY), b: reconcileLayout(node.b, bw, bh, scaleX, scaleY) }
  }
</script>

<main class:edit={$mode === 'edit'} data-theme={$theme}>
  <header class="global-toolbar" style="background: {toolbarBg}">
    <WorkspaceTabs mode={$mode} />
    <EditToolbar
      bind:mode={$mode}
      bind:pinned={$pinned}
      on:pin={e => postToCs({ type: 'pin', value: e.detail })}
    />
  </header>
  {#if $settingsOpen}<SettingsPanel />{/if}

  <div class="layout-root">
    <PaneLayout node={$layout} />
  </div>

  <StatusBar />
</main>

{#if $fullscreenTreeId}<ParamViewerFullscreen />{/if}

<style>
  :global(*, *::before, *::after) { box-sizing: border-box; margin: 0; padding: 0; }
  :global(body) {
    background: var(--bg);
    color: var(--text);
    font-family: 'Segoe UI', system-ui, sans-serif;
    font-size: 13px;
    overflow: hidden;
    user-select: none;
    -webkit-font-smoothing: antialiased;
  }

  main {
    display: flex;
    flex-direction: column;
    height: 100vh;
    position: relative;
  }
  main.edit { outline: 1px solid rgba(var(--accent-rgb), 0.2); }

  .global-toolbar {
    flex-shrink: 0;
    display: flex;
    align-items: stretch;
    /* background set inline from toolbarBg (JS/$theme-driven, see above) */
    border-radius: 0 0 4px 4px;
    overflow: hidden;
    margin-bottom: 3px;
  }

  .layout-root {
    position: relative;   /* containing block for a maximized pane (Pane.svelte) */
    flex: 1;
    overflow: hidden;
    display: flex;
    padding: 0 3px 3px 3px;
  }
</style>
