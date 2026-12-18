<script>
  import { createEventDispatcher } from 'svelte'
  import { clickOutside, fitViewport } from './actions.js'
  const dispatch = createEventDispatcher()

  export let x = 0
  export let y = 0
  export let w = 168            // the row's interval box, when wider
  export let interval = -1000   // signed ms — negative = Manual, positive = cyclic

  // Mirrors the native right-click Interval submenu's preset list exactly
  // (see yapilacaklar/trigger-capture.md), so the label shown here always
  // matches what GH itself would display for the same value.
  const PRESETS = [
    { ms: 10, label: '10 ms' },
    { ms: 20, label: '20 ms' },
    { ms: 50, label: '50 ms' },
    { ms: 100, label: '100 ms' },
    { ms: 200, label: '200 ms' },
    { ms: 500, label: '500 ms' },
    { ms: 1000, label: '1 second' },
    { ms: 2000, label: '2 seconds' },
    { ms: 5000, label: '5 seconds' },
    { ms: 10000, label: '10 seconds' },
    { ms: 30000, label: '30 seconds' },
    { ms: 60000, label: '1 minute' },
    { ms: 300000, label: '5 minutes' },
    { ms: 900000, label: '15 minutes' },
    { ms: 3600000, label: '1 hour' },
  ]

  $: isManual = interval < 0
  $: magnitude = Math.abs(interval) || 1000

  function pickManual() {
    dispatch('change', { interval: -magnitude, intervalString: '----------' })
  }
  function pickPreset(preset) {
    dispatch('change', { interval: preset.ms, intervalString: preset.label })
  }

  // Same ms→label rule as formatMs in TriggerRow.svelte, kept local since
  // this is the only other place custom values get a display string.
  function formatMs(ms) {
    if (ms < 1000) return `${ms} ms`
    if (ms < 60000) { const s = ms / 1000; return `${s} second${s === 1 ? '' : 's'}` }
    if (ms < 3600000) { const m = ms / 60000; return `${m} minute${m === 1 ? '' : 's'}` }
    const h = ms / 3600000
    return `${h} hour${h === 1 ? '' : 's'}`
  }

  let customText = String(magnitude)
  function commitCustom() {
    const ms = Math.max(1, Math.round(Number(customText)))
    if (!Number.isFinite(ms) || ms <= 0) return
    dispatch('change', { interval: ms, intervalString: formatMs(ms) })
  }
</script>

<div class="popup" use:clickOutside={{ onClose: () => dispatch('close') }} style="left: {x}px; top: {y}px; width: {w}px" use:fitViewport={{ x, y }}>
  <!-- One list: Manual is its first row and scrolls with it, with a rule
       under it. The rule is inside the list, so it ends where the rows'
       fill ends, clear of the scrollbar. -->
  <div class="list">
    <button class="item" class:active={isManual} on:click={pickManual}>Manual</button>
    <div class="rule"></div>
    {#each PRESETS as preset (preset.ms)}
      <button class="item" class:active={!isManual && interval === preset.ms} on:click={() => pickPreset(preset)}>
        {preset.label}
      </button>
    {/each}
  </div>

  <div class="custom">
    <input type="number" min="1" step="1" bind:value={customText}
        on:keydown={e => e.key === 'Enter' && commitCustom()}
        placeholder="Custom ms" />
    <button class="commit" on:click={commitCustom}>Set</button>
  </div>
</div>

<style>
  /* Same panel and rows as Dropdown.svelte, so every list in Slate reads alike. */
  .popup {
    position: fixed;
    background: var(--panel-bg);
    border: 1px solid var(--border);
    border-radius: 5px;
    padding: 3px;
    box-shadow: 0 8px 24px rgba(0, 0, 0, 0.45);
    z-index: 1000;
    display: flex;
    flex-direction: column;
    box-sizing: border-box;
  }

  .list {
    display: flex;
    flex-direction: column;
    max-height: 198px;
    overflow-y: auto;
    /* Right: room between the rows' fill and the scrollbar (this list always scrolls). */
    padding-right: 3px;
  }

  .rule { flex-shrink: 0; height: 1px; margin: 3px 0; background: rgba(var(--text-rgb), 0.1); }

  .item {
    flex-shrink: 0;
    height: 22px;
    text-align: left;
    padding: 0 7px;
    border: none;
    border-radius: 3px;
    background: transparent;
    color: rgba(var(--text-rgb), 0.82);
    font-size: 11px;
    font-family: inherit;
    white-space: nowrap;
    cursor: pointer;
  }
  .item:hover  { background: rgba(var(--text-rgb), 0.08); color: var(--text); }
  /* Selected: fill and weight, so it reads whatever the accent colour. */
  .item.active, .item.active:hover { background: rgba(var(--accent-rgb), 0.22); color: var(--text); font-weight: 600; }

  /* Set apart from the list by space alone. */
  .custom {
    display: flex;
    gap: 3px;
    margin-top: 5px;
  }
  .custom input {
    flex: 1;
    width: 0;
    min-width: 0;
    height: 22px;
    padding: 0 7px;
    border: 1px solid var(--grid);
    border-radius: 3px;
    background: var(--bg);
    color: var(--text);
    font-size: 11px;
    font-family: inherit;
    outline: none;
    box-sizing: border-box;
  }
  .custom input:focus { border-color: var(--accent); }
  /* No browser spinner: the value is typed, and the arrows crowd the box. */
  .custom input { appearance: textfield; -moz-appearance: textfield; }
  .custom input::-webkit-outer-spin-button,
  .custom input::-webkit-inner-spin-button { -webkit-appearance: none; margin: 0; }
  .custom input::placeholder { color: rgba(var(--text-rgb), 0.36); }
  .commit {
    height: 22px;
    padding: 0 9px;
    border: 1px solid var(--grid);
    border-radius: 3px;
    background: var(--grid);
    color: rgba(var(--text-rgb), 0.75);
    font-size: 11px;
    font-family: inherit;
    cursor: pointer;
    flex-shrink: 0;
  }
  .commit:hover { color: var(--text); border-color: var(--border); }
  /* Thin bar, as in the panes; the browser's own is far too heavy here. */
  .list::-webkit-scrollbar       { width: 4px; }
  .list::-webkit-scrollbar-track { background: transparent; }
  .list::-webkit-scrollbar-thumb { background: rgba(var(--text-rgb), 0.22); border-radius: 2px; }
  .list::-webkit-scrollbar-thumb:hover { background: rgba(var(--text-rgb), 0.4); }
</style>
