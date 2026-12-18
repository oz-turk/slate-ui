<script>
  import ParamIcon from './ParamIcon.svelte'
  import { createEventDispatcher } from 'svelte'
  import TriggerIntervalPopup from './TriggerIntervalPopup.svelte'
  import { dragTranslateYFor, rowDragOver, rowDragLeave, rowDrop } from './rowDrag.js'
  const dispatch = createEventDispatcher()

  export let slider    = {}   // { id, name, interval, intervalString, lockTargets, paused }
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

  $: isManual = (slider.interval ?? -1000) < 0
  // A cyclic trigger is either running or paused (the GH object disabled);
  // the last button is its play/pause, as on the canvas. Manual: one update.
  $: running = !isManual && !slider.paused

  // ── interval popup ───────────────────────────────────────────────────────────
  let popup = null   // { x, y } | null
  function openPopup(e) {
    const rect = e.currentTarget.getBoundingClientRect()
    // Opens under the box at the box's width, like Dropdown.svelte;
    // fitViewport keeps it inside the window.
    popup = { x: rect.left, y: rect.bottom + 3, w: Math.max(rect.width, 150) }
  }
  function onPopupChange(e) {
    dispatch('change', { kind: 'interval', interval: e.detail.interval, intervalString: e.detail.intervalString })
    popup = null
  }

  // Quick canvas-style mode flip (native ModeBox) — just negates the sign,
  // keeping the magnitude so toggling back restores the same cyclic value.
  function toggleMode() {
    const magnitude = Math.abs(slider.interval ?? 1000) || 1000
    const interval = isManual ? magnitude : -magnitude
    const intervalString = isManual ? formatMs(magnitude) : '----------'
    dispatch('change', { kind: 'interval', interval, intervalString })
  }

  function formatMs(ms) {
    if (ms < 1000) return `${ms} ms`
    if (ms < 60000) { const s = ms / 1000; return `${s} second${s === 1 ? '' : 's'}` }
    if (ms < 3600000) { const m = ms / 60000; return `${m} minute${m === 1 ? '' : 's'}` }
    const h = ms / 3600000
    return `${h} hour${h === 1 ? '' : 's'}`
  }

  function toggleLock() {
    dispatch('change', { kind: 'lock', value: !slider.lockTargets })
  }

  function fire() {
    dispatch('change', { kind: 'fire' })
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

  <!-- Empty gutter — mirrors SliderRow's "lo bound" column so the interval
       box below lines up with the slider track's own start position. -->
  <span class="gutter"></span>

  <!-- Stays within the same column SliderRow gives its track (see .row grid
       below) instead of sizing to its own text or spanning further right —
       otherwise the icons after it would shift between rows depending on how
       long each row's interval label is ("1 second" vs "----------"). -->
  <button class="interval" class:open={popup} on:click|stopPropagation={openPopup} title="Interval">
    <span class="val">{slider.intervalString ?? '----------'}</span>
    <svg class="chev" viewBox="0 0 8 8"><path d="M1 2.5 4 5.5 7 2.5" /></svg>
  </button>

  <!-- Merged trailing slot, same pattern as GeometryParamRow's icon-cluster
       (see its own comment) — mode/lock/play packed flush-left in one 112px
       column instead of mode alone centered in a 44px column then a separate
       68px pair, so this row's first icon (mode) lands at the exact same x as
       GeometryParamRow's first icon (Clear) regardless of how many icons
       either row has. -->
  <div class="icon-cluster">
    <!-- Lucide "refresh-cw" icon (ISC license) — https://lucide.dev/icons/refresh-cw -->
    <button class="icon-btn" class:active={!isManual} on:click|stopPropagation={toggleMode}
        title={isManual ? 'Manual mode (click for cyclic)' : 'Cyclic mode (click for manual)'}>
      <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
        <path d="M21 12a9 9 0 0 0-9-9 9.75 9.75 0 0 0-6.74 2.74L3 8" />
        <path d="M3 3v5h5" />
        <path d="M3 12a9 9 0 0 0 9 9 9.75 9.75 0 0 0 6.74-2.74L21 16" />
        <path d="M16 16h5v5" />
      </svg>
    </button>

    <!-- Lucide "lock"/"lock-open" icons (ISC license) — https://lucide.dev/icons/lock -->
    <button class="icon-btn" class:active={slider.lockTargets} on:click|stopPropagation={toggleLock}
        title={slider.lockTargets ? 'Targets locked (click to free)' : 'Free target objects (click to lock)'}>
      <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
        <rect width="18" height="11" x="3" y="11" rx="2" ry="2" />
        {#if slider.lockTargets}
          <path d="M7 11V7a5 5 0 0 1 10 0v4" />
        {:else}
          <path d="M7 11V7a5 5 0 0 1 9.9-1" />
        {/if}
      </svg>
    </button>

    <!-- Lucide "play" icon (ISC license) — https://lucide.dev/icons/play -->
    <!-- Lucide "play" / "pause" icons (ISC license) -->
    <button class="icon-btn play" class:active={running} on:click|stopPropagation={fire}
        title={isManual ? 'Trigger update' : running ? 'Running — click to pause' : 'Paused — click to run'}>
      <svg width="12" height="12" viewBox="0 0 24 24" fill="currentColor" stroke="none">
        {#if running}
          <rect x="6" y="4" width="4" height="16" rx="1" /><rect x="14" y="4" width="4" height="16" rx="1" />
        {:else}
          <polygon points="6 3 20 12 6 21 6 3" />
        {/if}
      </svg>
    </button>
  </div>

  {#if mode === 'edit'}
    <button class="del" on:click|stopPropagation={() => dispatch('remove')} title="Remove">×</button>
  {/if}
</div>

{#if popup}
  <TriggerIntervalPopup x={popup.x} y={popup.y} w={popup.w} interval={slider.interval ?? -1000}
      on:change={onPopupChange}
      on:close={() => popup = null}
  />
{/if}

<style>
  /* First 3 columns (name / lo-bound / track) match SliderRow's own pixel-for-
     pixel so this row's interval box lines up with every SliderRow's track
     above/below it in the same tab. Trailing column is a single merged 112px
     slot (see icon-cluster below) rather than SliderRow's separate 44px/68px
     split — combined width is identical (44+68 == 112) so the 1fr column
     ends up exactly as wide either way. */
  .row {
    display: grid;
    grid-template-columns: var(--name-col-w, 110px) 44px 1fr 112px;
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
  .row.edit { grid-template-columns: 20px var(--name-col-w, 110px) 44px 1fr 112px 24px; padding: 0 8px 0 6px; }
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
    /* knockout outline — keeps the handle visible over a busy pane pattern.
       OPAQUE pane colour — text-shadow/filter colours respect the colour's
       own alpha, so a translucent outline would let the pattern bleed
       straight back through (see Pane.svelte's paneStyleCss). */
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

  .gutter { min-width: 0; }

  .interval {
    height: 22px;
    margin-right: 8px;
    display: flex;
    align-items: center;
    gap: 6px;
    min-width: 0;
    padding: 0 8px;
    border-radius: 4px;
    border: 1px solid var(--grid);
    background: var(--grid);
    color: rgba(var(--text-rgb), 0.85);
    font-size: 10px;
    font-family: inherit;
    text-align: left;
    cursor: pointer;
    transition: border-color 0.15s;
  }
  .interval.open, .interval.open:hover { border-color: var(--accent); }
  .interval .val { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .interval .chev { width: 8px; height: 8px; flex-shrink: 0; fill: none; stroke: currentColor; stroke-width: 1.6;
                    stroke-linecap: round; stroke-linejoin: round; opacity: 0.55; transition: transform 0.14s; }
  .interval.open .chev { transform: rotate(180deg); }
  .interval:hover { color: var(--text); border-color: var(--border); }

  .icon-cluster {
    display: flex;
    align-items: center;
    /* flex-start, not flex-end — see GeometryParamRow's identical comment:
       keeps this row's first icon (mode) flush at the same x as that row's
       first icon (Clear) regardless of icon count on either side. */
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
    color: rgba(var(--text-rgb), 0.5);
    cursor: pointer;
    flex-shrink: 0;
    padding: 0;
  }
  .icon-btn:hover  { color: rgba(var(--text-rgb), 0.85); border-color: var(--border); }
  .icon-btn.active { background: rgba(var(--accent-rgb), 0.4); border-color: var(--accent); color: var(--text); }
  .icon-btn.play   { color: rgba(var(--text-rgb), 0.75); }
  .icon-btn.play:hover  { background: rgba(var(--accent-rgb), 0.4); border-color: var(--accent); color: var(--text); }
  .icon-btn.play:active { transform: scale(0.92); }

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
    /* knockout outline — see SliderRow's .bound for why */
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
