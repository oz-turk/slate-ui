<script>
  import ParamIcon from './ParamIcon.svelte'
  import { createEventDispatcher, onDestroy } from 'svelte'
  import ColourPickerPopup from './ColourPickerPopup.svelte'
  import Dropdown from './Dropdown.svelte'
  import { draggingControl, hoverHint } from '../stores/uiState.js'
  import { dragTranslateYFor, rowDragOver, rowDragLeave, rowDrop } from './rowDrag.js'
  const dispatch = createEventDispatcher()

  export let slider    = {}   // { id, name, preview, render, enabled, filter, colour, colourLinked }
                              // variant 'curve' (Custom Curve Preview): linetype, linetypeLinked,
                              // linetypes instead of render/filter
  export let mode      = 'preview'
  export let selected  = false
  export let isFirst   = false
  export let isLast    = false

  // ── row drag (reorder) — see rowDrag.js ────────────────────────────────────────
  let rowEl
  let rowDragging    = false
  let dragTranslateY = 0

  function onHandleDrag(e) {
    const v = dragTranslateYFor(e, rowEl, isFirst, isLast)
    if (v !== null) dragTranslateY = v
  }

  // Preview / Render / Enabled mirror the native Custom Preview context menu
  // items one to one; each is a plain on/off patched locally and sent to C#.
  // Undefined (not yet pushed) reads as on, matching the native defaults.
  $: isCurve   = slider.variant === 'curve'
  $: previewOn = slider.preview !== false
  $: renderOn  = slider.render  !== false
  $: enabledOn = slider.enabled !== false
  // Focus is Slate-only (no native counterpart): viewport tabs orbit around
  // the centre of every focused preview. Undefined reads as off.
  $: focusOn   = slider.focus === true
  // Isolate is Slate-only too, and the eye button's third state: once a row
  // in a workspace is isolated, that workspace's viewport tabs show only the
  // isolated (and focused) previews. Rhino's own viewports are not affected.
  $: isolateOn = slider.isolate === true && previewOn

  // Only here ("Show Only in This Workspace") works the other way round:
  // this preview is drawn in this workspace's viewports and hidden in every
  // other workspace's. Independent of Isolate, so a row can have both: the
  // eye button then shows half of each look.
  $: onlyHereOn = slider.onlyHere === true && previewOn
  $: bothOn = isolateOn && onlyHereOn

  // Click: Preview on/off as ever (and out of Isolate / Only here). Alt+click
  // cycles on → Isolate → Only here → both → on, turning Preview on first
  // if it was off.
  function onEyeClick(e) {
    if (e.altKey) {
      if (bothOn) {
        dispatch('change', { field: 'isolate', value: false })
        dispatch('change', { field: 'onlyHere', value: false })
      } else if (isolateOn) {
        dispatch('change', { field: 'isolate', value: false })
        dispatch('change', { field: 'onlyHere', value: true })
      } else if (onlyHereOn) {
        dispatch('change', { field: 'isolate', value: true })
      } else {
        if (!previewOn) dispatch('change', { field: 'preview', value: true })
        dispatch('change', { field: 'isolate', value: true })
      }
      return
    }
    if (slider.isolate) dispatch('change', { field: 'isolate', value: false })
    if (slider.onlyHere) dispatch('change', { field: 'onlyHere', value: false })
    toggle('preview', previewOn)
  }
  // Focus has its own Isolate, the same way: once a row in a workspace has
  // its focus isolated, that workspace's viewports orbit around those rows
  // only, instead of every focused row of every workspace.
  $: focusIsolateOn = slider.focusIsolate === true && focusOn
  function onFocusClick(e) {
    if (e.altKey) {
      if (!focusOn) dispatch('change', { field: 'focus', value: true })
      dispatch('change', { field: 'focusIsolate', value: !focusIsolateOn })
      return
    }
    if (slider.focusIsolate) dispatch('change', { field: 'focusIsolate', value: false })
    toggle('focus', focusOn)
  }
  $: focusTitle = focusIsolateOn
    ? "Focus isolated — this workspace's viewports orbit around its isolated rows only. Alt+click: release, click: focus off"
    : focusOn ? 'Focus on — viewport tabs orbit around this. Click to release, Alt+click to isolate in this workspace'
              : 'Focus — make viewport tabs orbit around this preview. Alt+click: only in this workspace'
  $: eyeTitle = bothOn
    ? 'Isolated and only here — the only preview this workspace shows, hidden in every other workspace. Alt+click: release, click: hide'
    : isolateOn
    ? "Isolated — this workspace's viewports show only isolated previews. Alt+click: show only in this workspace, click: hide"
    : onlyHereOn ? 'Only here — hidden in every other workspace. Alt+click: isolate as well, click: hide'
    : previewOn ? 'Preview on — click to hide in viewports, Alt+click to isolate in this workspace'
                : 'Preview off — click to show in viewports, Alt+click to isolate in this workspace'

  function toggle(field, current) {
    dispatch('change', { field, value: !current })
  }

  // Colour: the material in the component's M input (it has no colour
  // property of its own). colour = "#rrggbbaa" | null (M empty);
  // colourLinked = M is wired, so the colour is shown but can't be set here.
  const CHECKER = `linear-gradient(45deg, #4a4a4a 25%, transparent 25%),
      linear-gradient(-45deg, #4a4a4a 25%, transparent 25%),
      linear-gradient(45deg, transparent 75%, #4a4a4a 75%),
      linear-gradient(-45deg, transparent 75%, #4a4a4a 75%)`
  $: swatchStyle = slider.colour
    ? `background-image: linear-gradient(${slider.colour}, ${slider.colour}), ${CHECKER};
       background-size: 100% 100%, 8px 8px, 8px 8px, 8px 8px, 8px 8px;
       background-position: 0 0, 0 0, 0 4px, 4px -4px, -4px 0;
       background-color: #2a2a2a;`
    : ''
  $: colourTitle = slider.colourLinked
    ? `Colour comes from the wire into the ${isCurve ? 'Colour' : 'M'} input — change it there`
    : slider.colour ? 'Colour — click to change' : 'No colour set — click to choose one'

  let popup = null   // { x, y } | null
  // While the picker is open, GH's echo of an older step must not overwrite
  // the colour being dragged (see customPreview_update in App.svelte).
  function releaseDrag() { draggingControl.update(cur => cur && cur.widgetId === slider.id ? null : cur) }
  function openPopup(e) {
    if (slider.colourLinked) return
    const rect = e.currentTarget.getBoundingClientRect()
    const w = 216, h = 300
    popup = {
      x: Math.min(rect.left, window.innerWidth  - w - 8),
      y: Math.min(rect.bottom + 4, window.innerHeight - h - 8),
    }
    draggingControl.set({ sourceId: slider.sourceId ?? slider.id, widgetId: slider.id })
  }
  function closePopup() { popup = null; releaseDrag() }
  onDestroy(releaseDrag)

  // Curve variant: the linetype list is Continuous plus the Rhino document's
  // linetypes. An empty input draws nothing, hence the "No linetype" entry.
  $: linetypeOptions = slider.linetypes?.length ? slider.linetypes : (slider.linetype ? [slider.linetype] : ['Continuous'])
  // dash = the linetype's own pattern as an SVG dasharray (from C#).
  $: linetypeItems = linetypeOptions.map(n => ({ value: n, label: n, dash: slider.linetypeDashes?.[n] ?? '' }))
  $: linetypeTitle = slider.linetypeLinked
    ? 'Linetype comes from the wire into the Linetype input — change it there'
    : slider.linetype ? 'Linetype — from the Rhino document\'s linetypes'
                      : 'No linetype set — the curves are not drawn until one is chosen'

  // Filter is text: commit on Enter / blur only (not per keystroke), so a
  // half-typed pattern never briefly hides the geometry in some viewport.
  let filterValue = slider.filter ?? ''
  let filterFocused = false
  $: if (!filterFocused) filterValue = slider.filter ?? ''
  function commitFilter() {
    filterFocused = false
    const v = filterValue.trim()
    if (v !== (slider.filter ?? '')) dispatch('change', { field: 'filter', value: v })
  }
  function onFilterKey(e) {
    e.stopPropagation()
    if (e.key === 'Enter')  e.currentTarget.blur()
    if (e.key === 'Escape') { filterValue = slider.filter ?? ''; e.currentTarget.blur() }
  }
</script>

<!-- svelte-ignore a11y-no-static-element-interactions -->
<!-- svelte-ignore a11y-click-events-have-key-events -->
<div class="row" data-slider-id={slider.id} class:edit={mode === 'edit'} class:selected
    class:row-dragging={rowDragging} class:row-last={isLast}
    bind:this={rowEl}
    style={dragTranslateY ? `transform: translateY(${dragTranslateY}px)` : ''}
    on:click={e => mode === 'edit' && dispatch('select', { shift: e.shiftKey, ctrl: e.ctrlKey })}
    on:dragenter|preventDefault={e => e.dataTransfer.dropEffect = 'move'}
    on:dragover|preventDefault={e => rowDragOver(e, dispatch)}
    on:dragleave={e => rowDragLeave(e, dispatch)}
    on:drop|preventDefault={e => rowDrop(e, dispatch)}
    on:contextmenu|preventDefault|stopPropagation={e => dispatch('contextMenu', { x: e.clientX, y: e.clientY })}
>
  {#if mode === 'edit'}
    <!-- svelte-ignore a11y-no-static-element-interactions -->
    <div class="handle"
        draggable="true"
        on:click|stopPropagation
        on:dragstart={e => { e.dataTransfer.effectAllowed = 'move'; rowDragging = true; dispatch('dragStart', e.altKey) }}
        on:drag={onHandleDrag}
        on:dragend={() => { rowDragging = false; dragTranslateY = 0; dispatch('dragEnd') }}
    >
      <svg width="8" height="12" viewBox="0 0 8 12" fill="currentColor">
        <circle cx="2" cy="2"  r="1.2"/><circle cx="6" cy="2"  r="1.2"/>
        <circle cx="2" cy="6"  r="1.2"/><circle cx="6" cy="6"  r="1.2"/>
        <circle cx="2" cy="10" r="1.2"/><circle cx="6" cy="10" r="1.2"/>
      </svg>
    </div>
  {/if}

  <span class="name" title={slider.name}><ParamIcon {slider} {mode} />{slider.name}</span>

  <!-- Same 44px column as GeometryParamRow/DataDamRow's pick/mode buttons, so
       the filter box lines up with theirs. Holds the Focus toggle: viewport
       tabs orbit around the centre of every focused preview (Lucide "crosshair",
       ISC license). -->
  <span class="gutter">
    <button class="icon-btn" class:active={focusOn} class:isolate={focusIsolateOn} on:click|stopPropagation={onFocusClick}
        on:mouseenter={() => hoverHint.set('Click: focus on/off  ·  Alt+click: isolate focus in this workspace (its viewports orbit around isolated rows only)')}
        on:mouseleave={() => hoverHint.set(null)}
        title={focusTitle}>
      <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
        <circle cx="12" cy="12" r="10" />
        <line x1="22" x2="18" y1="12" y2="12" /><line x1="6" x2="2" y1="12" y2="12" />
        <line x1="12" x2="12" y1="6" y2="2" /><line x1="12" x2="12" y1="22" y2="18" />
      </svg>
    </button>
  </span>

  <!-- Viewport Filter: wildcard pattern matched against viewport names
       (empty or * = every viewport), same field as the native menu's text box. -->
  {#if isCurve}
    <!-- Custom Curve Preview has no viewport filter; its own setting is the linetype. -->
    <!-- svelte-ignore a11y-no-static-element-interactions -->
    <!-- svelte-ignore a11y-click-events-have-key-events -->
    <div class="linetype" on:click|stopPropagation>
      <Dropdown items={linetypeItems} value={slider.linetype || null} disabled={slider.linetypeLinked}
          placeholder="No linetype" title={linetypeTitle}
          on:change={e => dispatch('change', { field: 'linetype', value: e.detail })} />
    </div>
  {:else}
  <input class="filter" type="text" spellcheck="false"
      placeholder="All viewports"
      title="Viewport filter — wildcard pattern matched against viewport names (e.g. Perspective, Top, P*). Empty = every viewport."
      bind:value={filterValue}
      on:focus={() => filterFocused = true}
      on:blur={commitFilter}
      on:keydown={onFilterKey}
      on:click|stopPropagation />
  {/if}

  <div class="icon-cluster">
    <!-- Colour: same box as the buttons beside it; opens the colour picker. -->
    <button class="icon-btn swatch" class:empty={!slider.colour} class:linked={slider.colourLinked}
        style={swatchStyle} title={colourTitle} on:click|stopPropagation={openPopup}></button>

    <!-- Preview: viewport drawing on/off (Lucide "eye"/"eye-off", ISC license) -->
    <button class="icon-btn" class:active={previewOn} class:isolate={isolateOn && !bothOn} class:only-here={onlyHereOn && !bothOn} class:both={bothOn} on:click|stopPropagation={onEyeClick}
        on:mouseenter={() => hoverHint.set('Click: preview on/off  ·  Alt+click: isolate in this workspace, again: show only in this workspace, again: both, again: back to on')}
        on:mouseleave={() => hoverHint.set(null)}
        title={eyeTitle}>
      {#if bothOn}
        <!-- Both: the button is split down the middle. Left half is the
             Isolate look (solid accent, heavy icon), right half the Only here
             look (plain "on" with the thick bottom edge). The same eye is
             drawn twice, each copy clipped to its own half. -->
        <svg class="half iso" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round">
          <path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8Z" />
          <circle cx="12" cy="12" r="3" />
        </svg>
      {/if}
      <svg class:half={bothOn} class:here={bothOn} width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
        {#if previewOn}
          <path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8Z" />
          <circle cx="12" cy="12" r="3" />
        {:else}
          <path d="M10.733 5.076a10.744 10.744 0 0 1 11.205 6.575 1 1 0 0 1 0 .696 10.747 10.747 0 0 1-1.444 2.49" />
          <path d="M14.084 14.158a3 3 0 0 1-4.242-4.242" />
          <path d="M17.479 17.499a10.75 10.75 0 0 1-15.417-5.151 1 1 0 0 1 0-.696 10.75 10.75 0 0 1 4.446-5.143" />
          <path d="m2 2 20 20" />
        {/if}
      </svg>
    </button>

    <!-- Render: include in Rendered/Raytraced display and renders (Lucide "camera"/"camera-off", ISC license).
         Custom Curve Preview has no such flag. -->
    {#if !isCurve}
    <button class="icon-btn" class:active={renderOn} on:click|stopPropagation={() => toggle('render', renderOn)}
        title={renderOn ? 'Render on — included in renders, click to exclude' : 'Render off — excluded from renders, click to include'}>
      <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
        {#if renderOn}
          <path d="M13.997 4a2 2 0 0 1 1.76 1.05l.486.9A2 2 0 0 0 18.003 7H20a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2h1.997a2 2 0 0 0 1.759-1.048l.489-.904A2 2 0 0 1 10.004 4z" />
          <circle cx="12" cy="13" r="3" />
        {:else}
          <path d="M14.564 14.558a3 3 0 1 1-4.122-4.121" />
          <path d="m2 2 20 20" />
          <path d="M20 20H4a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2h1.997a2 2 0 0 0 .819-.175" />
          <path d="M9.695 4.024A2 2 0 0 1 10.004 4h3.993a2 2 0 0 1 1.76 1.05l.486.9A2 2 0 0 0 18.003 7H20a2 2 0 0 1 2 2v7.344" />
        {/if}
      </svg>
    </button>
    {:else}
    <!-- Empty slot the size of the Render button, so Bake and Enabled sit
         under the same buttons of a Custom Preview row. -->
    <span class="slot"></span>
    {/if}

    <!-- Bake: opens GH's own "Bake..." dialog (layer picker) for this component. Unlike
         a plain param bake it also bakes each item's material. Same Lucide "egg-fried" icon
         (ISC license) as the geometry param's bake button (GeometryParamRow.svelte). -->
    <button class="icon-btn action" on:click|stopPropagation={() => dispatch('change', { field: 'bake' })}
        title={isCurve ? 'Bake… — bakes the curves with their linetype and colour' : 'Bake… — bakes the previewed geometry with its materials'}>
      <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
        <circle cx="11.5" cy="12.5" r="3.5" />
        <path d="M3 8c0-3.5 2.5-6 6.5-6 5 0 4.83 3 7.5 5s5 2 5 6c0 4.5-2.5 6.5-7 6.5-2.5 0-2.5 2.5-6 2.5s-7-2-7-5.5c0-3 1.5-3 1.5-5C3.5 10 3 9 3 8Z" />
      </svg>
    </button>

    <!-- Enabled: component solves or not (Lucide "power", ISC license) -->
    <button class="icon-btn" class:active={enabledOn} on:click|stopPropagation={() => toggle('enabled', enabledOn)}
        title={enabledOn ? 'Enabled — click to disable the component' : 'Disabled — click to enable the component'}>
      <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
        <path d="M12 2v10" />
        <path d="M18.4 6.6a9 9 0 1 1-12.77.04" />
      </svg>
    </button>
  </div>

  {#if mode === 'edit'}
    <button class="del" on:click|stopPropagation={() => dispatch('remove')} title="Remove">×</button>
  {/if}
</div>

{#if popup}
  <ColourPickerPopup x={popup.x} y={popup.y} hex={slider.colour ?? (isCurve ? '#000000ff' : '#c80000ff')}
      on:change={e => dispatch('change', { field: 'colour', value: e.detail })}
      on:close={closePopup}
  />
{/if}

<style>
  /* name | filter (1fr) | 3 icon buttons — same name column / left edge as
     TriggerRow/GeometryParamRow/DataDamRow so rows line up in a list. */
  .row {
    display: grid;
    grid-template-columns: var(--name-col-w, 110px) 44px 1fr 140px;
    align-items: center;
    gap: 0;
    padding: 0 12px;
    height: 44px;
    transition: background 0.1s, transform 0.08s ease-out;
    position: relative;
  }
  .row:not(.row-last)::after {
    content: '';
    position: absolute;
    left: 12px;
    right: 12px;
    bottom: 0;
    height: 1px;
    background: var(--edge-tint);
    pointer-events: none;
  }
  .row.edit { grid-template-columns: 20px var(--name-col-w, 110px) 44px 1fr 140px 24px; padding: 0 8px 0 6px; }
  .row:hover          { background: var(--pane-pattern-mask, transparent); }
  .row.selected       { background: rgba(var(--accent-rgb), 0.15); }
  .row.selected:hover { background: rgba(var(--accent-rgb), 0.22); }
  .row.row-dragging   { opacity: 0.5; position: relative; z-index: 2; }

  .handle {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 20px;
    height: 100%;
    color: rgba(var(--text-rgb), 0.21);
    cursor: grab;
    flex-shrink: 0;
    filter:
      drop-shadow(2px 0 1.5px var(--pane-pattern-mask, transparent))
      drop-shadow(-2px 0 1.5px var(--pane-pattern-mask, transparent))
      drop-shadow(0 2px 1.5px var(--pane-pattern-mask, transparent))
      drop-shadow(0 -2px 1.5px var(--pane-pattern-mask, transparent));
  }
  .handle:hover  { color: rgba(var(--text-rgb), 0.43); }
  .handle:active { cursor: grabbing; }

  .name {
    font-size: 12px;
    font-weight: 500;
    color: rgba(var(--text-rgb), 0.85);
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    padding-right: 8px;
  }

  .gutter { min-width: 0; display: flex; align-items: center; }

  .filter {
    height: 22px;
    min-width: 0;
    margin-right: 8px;
    padding: 0 8px;
    border-radius: 4px;
    border: 1px solid var(--grid);
    background: var(--grid);
    color: var(--text);
    font-size: 10px;
    font-family: inherit;
    outline: none;
    box-sizing: border-box;
  }
  .linetype { min-width: 0; margin-right: 8px; --dd-h: 22px; --dd-fs: 10px; }
  .filter::placeholder { color: rgba(var(--text-rgb), 0.36); }
  .filter:hover { border-color: var(--border); }
  .filter:focus { border-color: var(--accent); }

  .icon-cluster {
    display: flex;
    align-items: center;
    justify-content: flex-start;
    gap: 6px;
  }

  .icon-btn {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 22px;
    height: 22px;
    border-radius: 4px;
    border: 1px solid var(--grid);
    background: var(--grid);
    color: rgba(var(--text-rgb), 0.4);
    cursor: pointer;
    flex-shrink: 0;
    padding: 0;
  }
  .slot { width: 22px; height: 22px; flex-shrink: 0; }
  .icon-btn.active { background: rgba(var(--accent-rgb), 0.4); border-color: var(--accent); color: var(--text); }
  .icon-btn:hover  { color: var(--text); border-color: var(--border); }
  .icon-btn:not(.active):hover { color: var(--text); }
  .icon-btn.active:hover { border-color: var(--accent); }
  .icon-btn:active { transform: scale(0.92); }
  /* Isolate: solid accent, so it can't be taken for plain "on". Same icon as
     "on", drawn heavier. */
  .icon-btn.isolate, .icon-btn.isolate:hover { background: var(--accent); border-color: var(--accent); color: var(--bg); }
  .icon-btn.isolate svg { stroke-width: 2.6; }
  /* Only here: plain "on" with a thick bottom edge inside the box; the icon
     moves up a pixel to stay centred in what is left. */
  .icon-btn.only-here { box-shadow: inset 0 -3px 0 var(--accent); }
  .icon-btn.only-here svg { transform: translateY(-1px); }
  /* Both: split along the diagonal, half of each look, with a clear cut
     between them. Top-left triangle is Isolate, bottom-right is Only here
     (so its thick bottom edge keeps the whole width). The two eye copies
     sit on top of each other, each clipped to its own triangle, a little
     short of the cut. */
  .icon-btn.both, .icon-btn.both:hover {
    position: relative;
    border-color: var(--accent);
    background:
      linear-gradient(var(--accent), var(--accent)) left bottom / 100% 3px no-repeat,
      linear-gradient(to bottom right,
        var(--accent) calc(50% - 1px),
        var(--bg) calc(50% - 1px), var(--bg) calc(50% + 1px),
        rgba(var(--accent-rgb), 0.4) calc(50% + 1px));
  }
  .icon-btn.both svg.half { position: absolute; left: 50%; top: 50%; margin: -6px 0 0 -6px; }
  .icon-btn.both svg.half.iso  { color: var(--bg);   clip-path: polygon(0 0, calc(100% - 1.5px) 0, 0 calc(100% - 1.5px)); }
  .icon-btn.both svg.half.here { color: var(--text); clip-path: polygon(100% 1.5px, 100% 100%, 1.5px 100%); }
  .icon-btn.swatch.empty  { background: transparent; border-style: dashed; border-color: var(--border); }
  .icon-btn.swatch.linked { cursor: default; }
  .icon-btn.swatch.linked:active { transform: none; }

  .del {
    width: 20px;
    height: 20px;
    border: none;
    background: transparent;
    color: rgba(var(--text-rgb), 0.21);
    font-size: 14px;
    cursor: pointer;
    border-radius: 3px;
    display: flex;
    align-items: center;
    justify-content: center;
    text-shadow:
      2px 0 1.5px var(--pane-pattern-mask, transparent), -2px 0 1.5px var(--pane-pattern-mask, transparent),
      0 2px 1.5px var(--pane-pattern-mask, transparent), 0 -2px 1.5px var(--pane-pattern-mask, transparent),
      2px 2px 1.5px var(--pane-pattern-mask, transparent), -2px -2px 1.5px var(--pane-pattern-mask, transparent),
      2px -2px 1.5px var(--pane-pattern-mask, transparent), -2px 2px 1.5px var(--pane-pattern-mask, transparent);
    transition: background 0.1s, color 0.1s;
    margin-left: 4px;
    padding: 0;
    justify-self: end;
  }
  .del:hover { background: var(--grid); color: rgba(var(--text-rgb), 0.58); }
</style>
