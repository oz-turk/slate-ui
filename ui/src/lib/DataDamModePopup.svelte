<script>
  import { createEventDispatcher } from 'svelte'
  import { clickOutside, fitViewport } from './actions.js'
  const dispatch = createEventDispatcher()

  export let x = 0
  export let y = 0
  export let w = 140   // the row's mode box, when wider
  export let mode = 'never'          // 'always' | 'never' | 'delay'
  export let delaySeconds = 0
  export let gateMode = 'once'       // 'once' | 'always' — see "Gate Options" below

  // Mirrors the native right-click Mode/Delay submenu exactly (one combined
  // list, Always at top then presets then Never — confirmed from a live
  // screenshot, see yapilacaklar/data-dam-capture.md). No free-text entry:
  // the native menu doesn't have one either.
  const PRESETS = [0.25, 0.5, 1.0, 2.0, 10.0]

  function formatSeconds(seconds) {
    return `${seconds.toFixed(2).replace(/0$/, '').replace(/\.$/, '.0')} seconds`
  }

  function pickAlways() {
    dispatch('change', { kind: 'mode', mode: 'always', delaySeconds: 0, delayLabel: 'Always' })
  }
  function pickDelay(seconds) {
    dispatch('change', { kind: 'mode', mode: 'delay', delaySeconds: seconds, delayLabel: formatSeconds(seconds) })
  }
  function pickNever() {
    dispatch('change', { kind: 'mode', mode: 'never', delaySeconds: 0, delayLabel: 'Never' })
  }

  // Gate Options — a second, independent axis from Mode/Delay above (see
  // data-dam-capture.md): whether a linked gate fires once per false→true
  // edge, or keeps the dam acting like BufferMode.Always for as long as it
  // reads true, WITHOUT ever touching the dam's own Mode (PushDataDamGateUpdates
  // in SlateWindow.cs). The header below is what keeps these visually
  // distinct from the Mode list even though both live in one popup.
  function pickGateMode(value) {
    dispatch('change', { kind: 'gateMode', gateMode: value })
  }
</script>

<div class="popup" use:clickOutside={{ onClose: () => dispatch('close') }} style="left: {x}px; top: {y}px; width: {w}px" use:fitViewport={{ x, y }}>
  <!-- The two fixed modes first, then the delays. (The native menu lists
       Never after the delays.) -->
  <button class="item" class:active={mode === 'always'} on:click={pickAlways}>Always</button>
  <button class="item" class:active={mode === 'never'} on:click={pickNever}>Never</button>

  <div class="list delays">
    {#each PRESETS as seconds (seconds)}
      <button class="item" class:active={mode === 'delay' && delaySeconds === seconds} on:click={() => pickDelay(seconds)}>
        {formatSeconds(seconds)}
      </button>
    {/each}
  </div>

  <div class="section-label">Gate Options</div>
  <div class="list">
    <button class="item" class:active={gateMode === 'once'} on:click={() => pickGateMode('once')}>Trigger Once</button>
    <button class="item" class:active={gateMode === 'always'} on:click={() => pickGateMode('always')}>Act as Always</button>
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
  }
  /* Two rules in the whole panel: one over the delays, one inside the
     "Gate Options" heading. */
  .list.delays {
    margin-top: 3px;
    padding-top: 3px;
    border-top: 1px solid rgba(var(--text-rgb), 0.1);
  }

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

  /* Heading and divider in one line: "GATE OPTIONS ———". */
  .section-label {
    display: flex;
    align-items: center;
    gap: 6px;
    padding: 5px 0 3px 7px;
    font-size: 9px;
    font-weight: 600;
    letter-spacing: 0.04em;
    text-transform: uppercase;
    color: rgba(var(--text-rgb), 0.4);
  }
  .section-label::after { content: ''; flex: 1; height: 1px; background: rgba(var(--text-rgb), 0.1); }
</style>
