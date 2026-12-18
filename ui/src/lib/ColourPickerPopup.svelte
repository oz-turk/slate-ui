<script>
  import { createEventDispatcher } from 'svelte'
  import { hex8ToRgba, rgbaToHex8, rgbToHsl, hslToRgb } from './colorUtils.js'
  import { clickOutside, fitViewport } from './actions.js'
  import EditableValue from './EditableValue.svelte'
  const dispatch = createEventDispatcher()

  export let x   = 0
  export let y   = 0
  export let hex = '#ffffffff'   // #RRGGBBAA

  let tab = 'hsla'   // 'hsla' | 'rgba' — HSLA opens first

  // h/s/l are their OWN state, not a pure derivation of r/g/b — rgbToHsl is
  // lossy at s===0 (any grey, hue undefined, returns h=0 unconditionally —
  // see colorUtils.js). Re-deriving on every change meant dragging H while
  // S was 0 immediately round-tripped through a grey RGB and snapped H back
  // to 0, making it impossible to dial in a hue before raising saturation.
  // skipHslSync marks an rgba update that came FROM setHsl itself (h/s/l
  // already known exactly, no need to reconstruct them lossily) — every
  // other write path (RGB sliders, hex input, eyedropper) leaves it false so
  // the HSLA tab still follows along as expected.
  let r = 255, g = 255, b = 255, a = 255
  let h = 0, s = 0, l = 100
  let skipHslSync = false
  $: {
    ;({ r, g, b, a } = hex8ToRgba(hex))
    if (!skipHslSync) ({ h, s, l } = rgbToHsl(r, g, b))
    skipHslSync = false
  }
  $: alphaPct = Math.round(a / 255 * 100)
  $: hexRgb   = hex.slice(1, 7)

  function emit(rgba) {
    hex = rgbaToHex8(rgba)
    dispatch('change', hex)
  }

  function setRgb(patch)   { emit({ r, g, b, a, ...patch }) }
  function setHsl(patch) {
    h = patch.h ?? h
    s = patch.s ?? s
    l = patch.l ?? l
    const rgb = hslToRgb(h, s, l)
    skipHslSync = true
    emit({ r: rgb.r, g: rgb.g, b: rgb.b, a: patch.a ?? a })
  }
  function setAlpha(pct) {
    const na = Math.round(Math.max(0, Math.min(100, pct)) / 100 * 255)
    emit({ r, g, b, a: na })
  }

  function channelMove(e, min, max, setter) {
    const rect = e.currentTarget.getBoundingClientRect()
    const pct = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width))
    setter(min + (max - min) * pct)
  }
  function onChannelDown(e, min, max, setter) {
    e.currentTarget.setPointerCapture(e.pointerId)
    channelMove(e, min, max, setter)
  }
  function onChannelMove(e, min, max, setter) {
    if (e.buttons === 1) channelMove(e, min, max, setter)
  }

  function onHexInput(e) {
    const v = e.target.value.replace(/[^0-9a-fA-F]/g, '').slice(0, 6)
    if (v.length === 6) emit({ ...hex8ToRgba('#' + v), a })
  }

  const hasEyeDropper = typeof window !== 'undefined' && !!window.EyeDropper
  async function pickEyedropper() {
    if (!hasEyeDropper) return
    try {
      const result = await new window.EyeDropper().open()
      emit({ ...hex8ToRgba(result.sRGBHex), a })
    } catch {
      // user cancelled the pick — nothing to do
    }
  }

  // gradient backgrounds — each track's own visual IS the value indicator.
  // satBg used to interpolate at the CURRENT l — a literal "what would this
  // saturation look like at today's lightness" preview, but at low/high l
  // both endpoints (0% and 100% sat) sit near black/white regardless of hue,
  // so the whole track read as a flat single colour right when l was most
  // extreme (see lightBg below, which sidesteps the identical trap by fixing
  // its OWN reference point at 50% instead of following the live channel).
  // Pinning l to 50% here the same way keeps the ramp visibly grey→vivid at
  // every hue/lightness combination — the L track already shows where the
  // real lightness sits, so this one no longer needs to double as that.
  $: hueBg  = `linear-gradient(to right, #f00, #ff0, #0f0, #0ff, #00f, #f0f, #f00)`
  $: satBg  = `linear-gradient(to right, hsl(${h}, 0%, 50%), hsl(${h}, 100%, 50%))`
  $: lightBg = `linear-gradient(to right, #000, hsl(${h}, ${s}%, 50%), #fff)`
  $: rBg = `linear-gradient(to right, rgb(0,${g},${b}), rgb(255,${g},${b}))`
  $: gBg = `linear-gradient(to right, rgb(${r},0,${b}), rgb(${r},255,${b}))`
  $: bBg = `linear-gradient(to right, rgb(${r},${g},0), rgb(${r},${g},255))`
  $: alphaBg = `linear-gradient(to right, rgba(${r},${g},${b},0), rgba(${r},${g},${b},1)),
                 repeating-conic-gradient(#5a5a5a 0% 25%, #3a3a3a 0% 50%) 50% / 8px 8px`
</script>

<!-- svelte-ignore a11y-click-events-have-key-events -->
<!-- svelte-ignore a11y-no-static-element-interactions -->
<!-- Wherever this is nested (e.g. inside TextSettingsPopup, or directly
     inside a row's DOM subtree), a click here would otherwise bubble past
     this popup into whatever click handler its host row/pane has (row
     selection, etc.) — see TextSettingsPopup's own note on this. clickOutside
     listens on window in the capture phase (actions.js), so stopping the
     bubble phase here doesn't affect it. -->
<div class="popup" on:click|stopPropagation use:clickOutside={{ onClose: () => dispatch('close') }} style="left: {x}px; top: {y}px" use:fitViewport={{ x, y }}>
  <div class="tabs">
    <button class="tab" class:active={tab === 'hsla'} on:click={() => tab = 'hsla'}>HSLA</button>
    <button class="tab" class:active={tab === 'rgba'} on:click={() => tab = 'rgba'}>RGBA</button>
  </div>

  <div class="preview-row">
    <div class="swatch" style="background: {hex}"></div>
    <span class="hash">#</span>
    <input class="hex-input" value={hexRgb} maxlength="6" spellcheck="false" on:change={onHexInput} />
    {#if hasEyeDropper}
      <button class="eyedrop-btn" on:click={pickEyedropper} title="Pick a colour from the screen">
        <!-- Lucide "pipette" icon (ISC license) — https://lucide.dev/icons/pipette -->
        <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
          <path d="m12 9-8.414 8.414A2 2 0 0 0 3 18.828v1.344a2 2 0 0 1-.586 1.414A2 2 0 0 1 3.828 21h1.344a2 2 0 0 0 1.414-.586L15 12" />
          <path d="m18 9 .4.4a1 1 0 1 1-3 3l-3.8-3.8a1 1 0 1 1 3-3l.4.4 3.4-3.4a1 1 0 1 1 3 3z" />
          <path d="m2 22 .414-.414" />
        </svg>
      </button>
    {/if}
  </div>

  {#if tab === 'hsla'}
    <div class="channel">
      <span class="label">H</span>
      <div class="track" role="slider" tabindex="0" aria-valuemin={0} aria-valuemax={360} aria-valuenow={Math.round(h)} style="background: {hueBg}"
          on:pointerdown={e => onChannelDown(e, 0, 360, v => setHsl({ h: v }))}
          on:pointermove={e => onChannelMove(e, 0, 360, v => setHsl({ h: v }))}
      ><div class="thumb" style="left: {h / 360 * 100}%"></div></div>
      <EditableValue value={h} min={0} max={360} suffix="°" on:commit={e => setHsl({ h: e.detail })} />
    </div>
    <div class="channel">
      <span class="label">S</span>
      <div class="track" role="slider" tabindex="0" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(s)} style="background: {satBg}"
          on:pointerdown={e => onChannelDown(e, 0, 100, v => setHsl({ s: v }))}
          on:pointermove={e => onChannelMove(e, 0, 100, v => setHsl({ s: v }))}
      ><div class="thumb" style="left: {s}%"></div></div>
      <EditableValue value={s} min={0} max={100} suffix="%" on:commit={e => setHsl({ s: e.detail })} />
    </div>
    <div class="channel">
      <span class="label">L</span>
      <div class="track" role="slider" tabindex="0" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(l)} style="background: {lightBg}"
          on:pointerdown={e => onChannelDown(e, 0, 100, v => setHsl({ l: v }))}
          on:pointermove={e => onChannelMove(e, 0, 100, v => setHsl({ l: v }))}
      ><div class="thumb" style="left: {l}%"></div></div>
      <EditableValue value={l} min={0} max={100} suffix="%" on:commit={e => setHsl({ l: e.detail })} />
    </div>
  {:else}
    <div class="channel">
      <span class="label">R</span>
      <div class="track" role="slider" tabindex="0" aria-valuemin={0} aria-valuemax={255} aria-valuenow={Math.round(r)} style="background: {rBg}"
          on:pointerdown={e => onChannelDown(e, 0, 255, v => setRgb({ r: v }))}
          on:pointermove={e => onChannelMove(e, 0, 255, v => setRgb({ r: v }))}
      ><div class="thumb" style="left: {r / 255 * 100}%"></div></div>
      <EditableValue value={r} min={0} max={255} on:commit={e => setRgb({ r: e.detail })} />
    </div>
    <div class="channel">
      <span class="label">G</span>
      <div class="track" role="slider" tabindex="0" aria-valuemin={0} aria-valuemax={255} aria-valuenow={Math.round(g)} style="background: {gBg}"
          on:pointerdown={e => onChannelDown(e, 0, 255, v => setRgb({ g: v }))}
          on:pointermove={e => onChannelMove(e, 0, 255, v => setRgb({ g: v }))}
      ><div class="thumb" style="left: {g / 255 * 100}%"></div></div>
      <EditableValue value={g} min={0} max={255} on:commit={e => setRgb({ g: e.detail })} />
    </div>
    <div class="channel">
      <span class="label">B</span>
      <div class="track" role="slider" tabindex="0" aria-valuemin={0} aria-valuemax={255} aria-valuenow={Math.round(b)} style="background: {bBg}"
          on:pointerdown={e => onChannelDown(e, 0, 255, v => setRgb({ b: v }))}
          on:pointermove={e => onChannelMove(e, 0, 255, v => setRgb({ b: v }))}
      ><div class="thumb" style="left: {b / 255 * 100}%"></div></div>
      <EditableValue value={b} min={0} max={255} on:commit={e => setRgb({ b: e.detail })} />
    </div>
  {/if}

  <div class="channel">
    <span class="label">A</span>
    <div class="track checker" role="slider" tabindex="0" aria-valuemin={0} aria-valuemax={100} aria-valuenow={alphaPct} style="background: {alphaBg}"
        on:pointerdown={e => onChannelDown(e, 0, 100, setAlpha)}
        on:pointermove={e => onChannelMove(e, 0, 100, setAlpha)}
    ><div class="thumb" style="left: {alphaPct}%"></div></div>
    <EditableValue value={alphaPct} min={0} max={100} suffix="%" on:commit={e => setAlpha(e.detail)} />
  </div>
</div>

<style>
  .popup {
    position: fixed;
    width: 216px;
    background: var(--panel-bg);
    border: 1px solid var(--grid);
    border-radius: 6px;
    padding: 10px;
    box-shadow: 0 8px 24px rgba(0, 0, 0, 0.45);
    z-index: 1000;
    display: flex;
    flex-direction: column;
    gap: 8px;
  }

  .tabs {
    display: flex;
    gap: 4px;
  }
  .tab {
    flex: 1;
    height: 20px;
    border: 1px solid var(--grid);
    border-radius: 3px;
    background: transparent;
    color: rgba(var(--text-rgb), 0.58);
    font-size: 10px;
    font-weight: 600;
    letter-spacing: 0.02em;
    font-family: inherit;
    cursor: pointer;
    transition: border-color 0.15s, color 0.15s;
  }
  .tab:hover  { border-color: var(--border); color: rgba(var(--text-rgb), 0.73); }
  .tab.active { border-color: rgba(var(--accent-rgb), 0.4); color: var(--accent-light); }

  .preview-row {
    display: flex;
    align-items: center;
    gap: 6px;
  }
  .swatch {
    width: 24px;
    height: 24px;
    border-radius: 4px;
    border: 1px solid var(--grid);
    flex-shrink: 0;
    background-image:
      linear-gradient(45deg, #4a4a4a 25%, transparent 25%),
      linear-gradient(-45deg, #4a4a4a 25%, transparent 25%),
      linear-gradient(45deg, transparent 75%, #4a4a4a 75%),
      linear-gradient(-45deg, transparent 75%, #4a4a4a 75%);
    background-size: 8px 8px;
    background-position: 0 0, 0 4px, 4px -4px, -4px 0;
    background-color: #2a2a2a;
  }
  .hash {
    font-family: 'Segoe UI Mono', Consolas, monospace;
    font-size: 11px;
    color: rgba(var(--text-rgb), 0.43);
  }
  .hex-input {
    flex: 1;
    min-width: 0;
    height: 20px;
    background: var(--bg);
    border: 1px solid var(--grid);
    border-radius: 3px;
    color: var(--text);
    font-family: 'Segoe UI Mono', Consolas, monospace;
    font-size: 11px;
    text-transform: uppercase;
    padding: 0 6px;
  }
  .hex-input:focus { border-color: var(--accent); outline: none; }
  .eyedrop-btn {
    width: 20px;
    height: 20px;
    border: 1px solid var(--grid);
    border-radius: 3px;
    background: transparent;
    color: rgba(var(--text-rgb), 0.58);
    display: flex;
    align-items: center;
    justify-content: center;
    cursor: pointer;
    flex-shrink: 0;
    padding: 0;
    transition: border-color 0.15s, color 0.15s;
  }
  .eyedrop-btn:hover { border-color: rgba(var(--accent-rgb), 0.4); color: var(--accent-light); }

  .channel {
    display: grid;
    grid-template-columns: 12px 1fr 32px;
    align-items: center;
    gap: 8px;
  }
  .label {
    font-size: 10px;
    font-weight: 600;
    color: rgba(var(--text-rgb), 0.43);
  }

  .track {
    position: relative;
    height: 14px;
    border-radius: 7px;
    cursor: ew-resize;
    border: 1px solid rgba(0, 0, 0, 0.25);
  }
  .track.checker { background-color: #2a2a2a; }

  .thumb {
    position: absolute;
    top: 50%;
    transform: translate(-50%, -50%);
    width: 12px;
    height: 12px;
    border-radius: 50%;
    background: #fff;
    border: 1.5px solid rgba(0, 0, 0, 0.4);
    box-shadow: 0 1px 3px rgba(0, 0, 0, 0.5);
    pointer-events: none;
  }
</style>
