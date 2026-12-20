<script>
  import ParamIcon from './ParamIcon.svelte'
  import SceneDot from './SceneDot.svelte'
  import { onMount, tick } from 'svelte'
  import { createEventDispatcher } from 'svelte'
  import { hoverHint } from '../stores/uiState.js'
  import { dragTranslateYFor, rowDragOver, rowDragLeave, rowDrop } from './rowDrag.js'
  import { resizeHint, measureResizeBounds, computeResizeHeight } from './resizeHandle.js'
  import TextSettingsPopup from './TextSettingsPopup.svelte'
  const dispatch = createEventDispatcher()

  export let slider    = {}   // { id, name, value, readOnly, height } — value is the panel's text
  export let mode      = 'preview'
  export let selected  = false
  export let isFirst   = false
  export let isLast    = false

  const MODULE = 44   // one slider row's height — the app's base sizing unit

  // ── row drag (reorder) — see rowDrag.js ────────────────────────────────────────
  let rowEl

  // ── un-resized default height: fit the text, snapped up to whole MODULEs —
  // a short panel (e.g. "test1") shouldn't default to a fixed two-module
  // block. textEl.scrollHeight reflects the text's true content height
  // independent of whatever height we render the box at, so this isn't
  // circular. Only used until the user explicitly drags a height (slider.height).
  //
  // Snapping naturalHeight alone isn't enough — same issue the manual resize
  // handle already solves via resizeOverhead (see resizeHandle.js): the
  // header/margin/padding/border around the body isn't itself a multiple of
  // MODULE, so a body that's an exact multiple of MODULE can still leave the
  // ROW's outer edge off-grid. overhead is the row's own real, current chrome
  // (whatever it is right now — with or without a header), measured live off
  // rowEl like measureResizeBounds does, so `overhead + body` always lands on
  // a MODULE multiple regardless of showHeader: no fixed header-size constant
  // to keep in sync with the CSS, and no separate accounting for the
  // header/no-header cases.
  let textEl
  let naturalHeight = 0
  let overhead = 0
  // Header is only worth its 44px+margin when it's carrying something to
  // read: the name. An untitled panel would otherwise waste a full MODULE on
  // a blank bar — in edit mode too (the handle lives outside the header, see
  // .handle below, so losing the header doesn't cost it; the remove/badge
  // controls just move off until the panel is named).
  $: showHeader = !!slider.name

  async function remeasure() {
    await tick()
    if (textEl) naturalHeight = textEl.scrollHeight
    if (rowEl) overhead = rowEl.offsetHeight - bodyHeight
  }
  onMount(remeasure)
  // showHeader is included because naming/unnaming a panel changes rowEl's
  // actual chrome (the header appearing/disappearing), so a fresh measurement
  // is needed after Svelte patches the DOM.
  $: (slider.value, slider.id, showHeader, showAsHeader, remeasure())
  // Math.max clamps the TOTAL (overhead + body) to at least one MODULE, not
  // the body alone — overhead here is already bigger than one MODULE, so the
  // floor never actually bites, but clamping the body instead would produce
  // a body/overhead sum that isn't itself a MODULE multiple, undoing the
  // whole point of this snap for the smallest sizes.
  $: fitHeight = naturalHeight
    ? Math.max(MODULE, Math.ceil((overhead + naturalHeight) / MODULE) * MODULE) - overhead
    : MODULE

  $: bodyHeight = slider.height ?? fitHeight
  let rowDragging    = false
  let dragTranslateY = 0

  // ── custom resize handle — see resizeHandle.js. custom (not native CSS
  // resize) so we control the math: capped to the pane's visible area, and
  // Ctrl snaps to whole MODULE increments ──────────────────────────────────────
  let resizing     = false
  let resizeStartY = 0
  let resizeStartH = 0
  let liveHeight   = bodyHeight
  let resizeOverhead = 0
  let maxBodyHeight  = Infinity   // capped to the pane's visible area — can't drag past the window
  let lastCtrlKey = false
  let resizeRaf = null   // see onResizeMove

  function onResizeDown(e) {
    e.preventDefault()
    e.stopPropagation()
    resizing      = true
    resizeStartY  = e.clientY
    resizeStartH  = bodyHeight
    liveHeight    = bodyHeight
    lastCtrlKey   = false
    ;({ resizeOverhead, maxBodyHeight } = measureResizeBounds(rowEl, resizeStartH))
    hoverHint.set(resizeHint(liveHeight, false))
    dispatch('resizeStart', slider.id)
    e.currentTarget.setPointerCapture(e.pointerId)
  }
  function computeHeight(e, snapped = e.ctrlKey) {
    const h = computeResizeHeight({ clientY: e.clientY, resizeStartY, resizeStartH, resizeOverhead, maxBodyHeight, snapped, MODULE })
    return { h, snapped }
  }
  // liveHeight drives this row's own box directly (see .text-wrap below), so
  // it tracks the pointer with zero latency regardless of what the store is
  // doing. The 'resize' dispatch — which the parent turns into a full
  // tabs/sliders/groups clone so *other* rows can reflow around this one's
  // new height — is throttled to one per animation frame instead of one per
  // pointermove. Pointermove can fire far faster than the page can clone and
  // re-render that whole tree, and without throttling the events queue up
  // faster than Svelte can drain them: this row itself stayed smooth before
  // (nothing but liveHeight gated its own box), but everything below it was
  // rendering an increasingly stale backlog of those queued heights, which
  // reads as delayed/rubber-banding tracking and the occasional wrong-height
  // flash ("stretch") when a frame briefly shows a stale value.
  function onResizeMove(e) {
    if (!resizing) return
    lastCtrlKey = e.ctrlKey
    const { h, snapped } = computeHeight(e)
    liveHeight = h
    hoverHint.set(resizeHint(h, snapped))
    if (resizeRaf === null) {
      resizeRaf = requestAnimationFrame(() => {
        resizeRaf = null
        if (resizing) dispatch('resize', liveHeight)
      })
    }
  }
  function onResizeUp(e) {
    if (!resizing) return
    resizing = false
    if (resizeRaf !== null) { cancelAnimationFrame(resizeRaf); resizeRaf = null }
    // Recompute from the pointerup event's own clientY — pointermove can
    // coalesce/drop under the browser, so the last onResizeMove reading can
    // lag behind the actual release point. OR the ctrlKey with the last move's
    // reading too: releasing Ctrl a hair before the mouse button is a common
    // muscle-memory pattern, and shouldn't silently drop the snap on release.
    liveHeight = computeHeight(e, e.ctrlKey || lastCtrlKey).h
    hoverHint.set(null)
    dispatch('resizeCommit', liveHeight)
    dispatch('resizeEnd')
  }

  function onHandleDrag(e) {
    const v = dragTranslateYFor(e, rowEl, isFirst, isLast)
    if (v !== null) dragTranslateY = v
  }

  function commit(e) {
    if (slider.readOnly) return
    dispatch('change', e.target.value)
  }

  // The textarea stops keydown propagation (see on:keydown below) so typing
  // never leaks into the app's global shortcuts — but that also swallows the
  // global Tab-toggles-edit/preview shortcut (App.svelte's window keydown
  // handler skips it on purpose while a text field is focused, via
  // isTextEditable, so it can't fire from here either way). Left alone, Tab
  // just falls through to the browser's native default: focus jumps to
  // whatever's next in tab order, which reads as the shortcut having no
  // effect at all. Replicate the same toggle here so Tab still does the one
  // thing it's supposed to do everywhere else in the app.
  // Plain click/drag inside the textarea is normal text editing and must
  // stay local (not toggle the row's selection). Ctrl+click is the app-wide
  // "add to selection" gesture (see Pane.svelte's onSliderSelect) — for that
  // one case we preventDefault so the browser doesn't just move focus/caret,
  // and let the event bubble to the row's on:click instead of stopping it.
  function onTextPointerDown(e) {
    if (e.ctrlKey) { e.preventDefault(); return }
    e.stopPropagation()
  }
  function onTextClick(e) {
    if (e.ctrlKey) return
    e.stopPropagation()
  }

  function onTextKeydown(e) {
    if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
      e.preventDefault()
      commit(e)
      return
    }
    // Tab: the mode toggle and the blur (which commits) are App.svelte's
    // onTab, in the capture phase. Toggling here too flipped the mode back.
  }

  // ── inline emphasis (md-style `**bold**` / `*italic*`) ─────────────────────────
  // The markers live in the panel's own text, so Grasshopper keeps seeing plain
  // text (asterisks included) and nothing extra is saved. Only these two forms:
  // a marker must hug its word on the inside and not touch a letter, digit or
  // another asterisk on the outside, so `2*3*4` and `a * b` stay as typed. No
  // nesting, no emphasis across a line break.
  const INLINE_RE = /(?<![\w*])\*\*(?=[^\s*])([^\n]+?)(?<=[^\s*])\*\*(?![\w*])|(?<![\w*])\*(?=\S)([^\n*]+?)(?<=\S)\*(?![\w*])/g
  function parseInline(text) {
    const s = String(text ?? '')
    const out = []
    let last = 0
    for (const m of s.matchAll(INLINE_RE)) {
      if (m.index > last) out.push({ t: s.slice(last, m.index) })
      out.push(m[1] !== undefined ? { t: m[1], b: true } : { t: m[2], i: true })
      last = m.index + m[0].length
    }
    if (last < s.length) out.push({ t: s.slice(last) })
    return out
  }
  $: inlineTokens = parseInline(slider.value)

  // ── lists (md-style `- item` / `1. item`) ─────────────────────────────────────
  // Same idea as the emphasis above: the text stays plain, only the formatted
  // view changes. A line is a list item when it starts with `- ` or with a
  // number followed by `.` or `)` and a space, so `-5`, `1.5` and a lone `-`
  // stay as typed. The number is shown as written (no renumbering), one level
  // only. `lines` is null when the text has no list item at all: the panel then
  // keeps its single pre-wrapped run, exactly as before.
  const LIST_RE = /^[ \t]*(-|\d{1,3}[.)])[ \t]+(\S.*)$/
  function parseLines(text) {
    const src = String(text ?? '').split(/\r?\n/)
    let any = false
    const out = src.map(line => {
      const m = LIST_RE.exec(line)
      if (!m) return { tokens: parseInline(line) }
      any = true
      return { marker: m[1] === '-' ? '•' : m[1], tokens: parseInline(m[2]) }
    })
    return any ? out : null
  }
  $: lines = parseLines(slider.value)

  // A writable panel in Preview reads as formatted text until it is clicked;
  // the click swaps in the raw textarea (markers visible), blur swaps back.
  // Edit mode always shows the raw textarea, like the header look below.
  let editing = false
  $: if (mode !== 'preview') editing = false
  $: showFormatted = mode === 'preview' && !editing
  async function startEditing(e) {
    e.stopPropagation()
    editing = true
    await tick()
    if (textEl && textEl.focus) {
      textEl.focus()
      const n = textEl.value?.length ?? 0
      textEl.setSelectionRange?.(n, n)
    }
  }
  function onTextBlur(e) { commit(e); editing = false }

  // ── standalone header display (md-style `#`/`##`/`###`) ──────────────────────
  // A panel whose ENTIRE (trimmed) text is ONE header line becomes its own
  // simple, frameless component in PREVIEW — not the boxed/code-block panel
  // look. Edit mode always shows the normal panel body (raw textarea or, for
  // a wired panel, the plain text-display) regardless, same as any other
  // panel, so the `###` syntax stays visible/typeable there — only preview
  // swaps to the standalone look, once there's nothing left to edit.
  // Row height still comes from the same MODULE-snapped bodyHeight/fitHeight
  // above; this only changes what renders INSIDE .text-wrap, not its size.
  function parseWholeHeader(text) {
    const m = String(text ?? '').trim().match(/^(#{1,3})\s+(.*)$/)
    return m ? { level: m[1].length, text: m[2] } : null
  }
  $: wholeHeader  = parseWholeHeader(slider.value)
  $: showAsHeader = mode === 'preview' && !!wholeHeader

  // ── appearance settings (align/colour/font size) — apply to EITHER render
  // of this panel's text (the standalone header look above, or the normal
  // boxed text-display/text-input below): not header-specific, any Text
  // Panel can use them. One small settings icon in .text-wrap's top-right
  // corner opens TextSettingsPopup.svelte (align/colour/size only — text
  // itself stays typed inline here, the popup never duplicates that editor).
  // Previously this was a 3-button+swatch overlay sitting directly on top of
  // .text-wrap, which could cover/intercept clicks into the text underneath
  // it — a single small icon avoids that.
  const LEVEL_FONT_SIZE = { 1: 15, 2: 13, 3: 12 }   // must match .standalone-header.level-N in the style block below
  const NORMAL_FONT_SIZE = 11                        // must match .text-display/.text-input's font-size below
  $: naturalDefaultSize = wholeHeader ? LEVEL_FONT_SIZE[wholeHeader.level] : NORMAL_FONT_SIZE

  $: textAlign     = slider.textAlign ?? 'left'
  $: textColor     = slider.textColor ?? null
  $: textFontSize  = slider.textFontSize ?? null
  // Header look keeps the box's fixed height (no adaptive growth — rows below
  // would overlap): text that doesn't fit is cut with an ellipsis instead.
  // Line count = how many lines of the header's font fit in the box.
  const HEADER_LINE_HEIGHT = 1.25
  $: headerClamp = (() => {
    const fs = textFontSize ?? naturalDefaultSize
    const boxH = resizing ? liveHeight : bodyHeight
    const lines = Math.max(1, Math.floor(boxH / (fs * HEADER_LINE_HEIGHT)))
    return `line-height: ${HEADER_LINE_HEIGHT}; -webkit-line-clamp: ${lines}`
  })()
  $: textBold      = !!slider.textBold
  $: textItalic    = !!slider.textItalic
  $: textUnderline = !!slider.textUnderline
  $: textStyle = [
    textColor    ? `color: ${textColor}`          : '',
    textFontSize ? `font-size: ${textFontSize}px` : '',
    `text-align: ${textAlign}`,
    textBold      ? 'font-weight: 700'        : '',
    textItalic    ? 'font-style: italic'      : '',
    textUnderline ? 'text-decoration: underline' : '',
  ].filter(Boolean).join('; ')

  let textSettingsPopup = null   // { x, y } | null
  function openTextSettings(e) {
    const rect = e.currentTarget.getBoundingClientRect()
    const w = 176, h = 240
    textSettingsPopup = {
      x: Math.min(rect.left, window.innerWidth  - w - 8),
      y: Math.min(rect.bottom + 4, window.innerHeight - h - 8),
    }
  }
  function onTextAlignChange(e)     { dispatch('textAlign', e.detail) }
  function onTextColorChange(e)     { dispatch('textColor', e.detail) }
  function onTextFontSizeChange(e)  { dispatch('textFontSize', e.detail) }
  function onTextBoldChange(e)      { dispatch('textBold', e.detail) }
  function onTextItalicChange(e)    { dispatch('textItalic', e.detail) }
  function onTextUnderlineChange(e) { dispatch('textUnderline', e.detail) }
</script>

<!-- svelte-ignore a11y-no-static-element-interactions -->
<!-- svelte-ignore a11y-click-events-have-key-events -->
<div class="row" data-slider-id={slider.id} class:edit={mode === 'edit'} class:selected
    class:row-dragging={rowDragging} class:row-last={isLast}
    class:headerless={!showHeader || showAsHeader}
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
    <!-- Spans the whole row (header + body), not just the header — a
         steadier, easier-to-hit grab target than a strip inside the header
         alone, and stays put regardless of showHeader. -->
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
    <!-- Settings sits at the same row-level corner as .del, immediately to
         its left (2026-09-27 kullanıcı: "3 nokta ... çarpıdan biraz
         uzaklaştır", "param viewer ve text panel'deki 3 noktayı da diğer
         ikonlara benzeterek düzenle") — no longer floats inside .text-wrap
         (see ParamViewerRow's matching settings/expand/remove cluster), and
         like .del below, positioned absolutely so it stays put regardless of
         whether .header exists (unnamed panels skip that band). -->
    <button class="corner-btn" on:click|stopPropagation={openTextSettings} title="Text settings">
      <svg width="3" height="12" viewBox="0 0 3 12" fill="currentColor">
        <circle cx="1.5" cy="1.5" r="1.5"/><circle cx="1.5" cy="6" r="1.5"/><circle cx="1.5" cy="10.5" r="1.5"/>
      </svg>
    </button>

    <!-- Outside the resizable body and at the row's far right edge, same
         spot/size/colour every other row type's remove button uses (see
         e.g. SliderRow's .del) — not inside .text-wrap (see corner-controls
         below), and not tied to .header existing, since unnamed panels skip
         that band entirely (see showHeader) but still need to be removable. -->
    <button class="del" on:click|stopPropagation={() => dispatch('remove')} title="Remove">×</button>
  {/if}

  {#if showHeader && !showAsHeader}
  <div class="header">
    <span class="name" title={slider.name}><ParamIcon {slider} {mode} />{slider.name}<SceneDot {slider} /></span>

  </div>
  {/if}

  <div class="text-wrap" style="height: {resizing ? liveHeight : bodyHeight}px">
    {#if showAsHeader}
      <div class="standalone-header level-{wholeHeader.level}"
          class:align-center={textAlign === 'center'} class:align-right={textAlign === 'right'}
          style={textStyle}><span class="header-text" style={headerClamp}>{wholeHeader.text}</span></div>
    {:else if slider.readOnly}
      <div class="text-display readonly" bind:this={textEl} style={textStyle}>{#if slider.value}{#if lines}{#each lines as ln}<span class="ln" class:li={ln.marker} style={ln.marker ? `--mw: ${ln.marker.length + 1}ch` : ''}>{#if ln.marker}<span class="li-mark">{ln.marker}</span>{/if}{#each ln.tokens as k}{#if k.b}<strong>{k.t}</strong>{:else if k.i}<em>{k.t}</em>{:else}{k.t}{/if}{:else}&#8203;{/each}</span>{/each}{:else}{#each inlineTokens as k}{#if k.b}<strong>{k.t}</strong>{:else if k.i}<em>{k.t}</em>{:else}{k.t}{/if}{/each}{/if}{:else}—{/if}</div>
    {:else if showFormatted}
      <!-- svelte-ignore a11y-no-static-element-interactions -->
      <div class="text-display writable" class:placeholder={!slider.value} bind:this={textEl} style={textStyle}
          on:click={startEditing}>{#if slider.value}{#if lines}{#each lines as ln}<span class="ln" class:li={ln.marker} style={ln.marker ? `--mw: ${ln.marker.length + 1}ch` : ''}>{#if ln.marker}<span class="li-mark">{ln.marker}</span>{/if}{#each ln.tokens as k}{#if k.b}<strong>{k.t}</strong>{:else if k.i}<em>{k.t}</em>{:else}{k.t}{/if}{:else}&#8203;{/each}</span>{/each}{:else}{#each inlineTokens as k}{#if k.b}<strong>{k.t}</strong>{:else if k.i}<em>{k.t}</em>{:else}{k.t}{/if}{/each}{/if}{:else}Type text…{/if}</div>
    {:else}
      <!-- svelte-ignore a11y-no-static-element-interactions -->
      <textarea
        class="text-input"
        bind:this={textEl}
        value={slider.value}
        placeholder="Type text… (Ctrl+Enter to apply)"
        spellcheck="false"
        style={textStyle}
        on:click={onTextClick}
        on:pointerdown={onTextPointerDown}
        on:keydown|stopPropagation={onTextKeydown}
        on:change={commit}
        on:blur={onTextBlur}
      ></textarea>
    {/if}

    {#if textSettingsPopup}
      <TextSettingsPopup x={textSettingsPopup.x} y={textSettingsPopup.y}
        align={textAlign} color={textColor} fontSize={textFontSize} defaultSize={naturalDefaultSize}
        bold={textBold} italic={textItalic} underline={textUnderline}
        on:alignChange={onTextAlignChange}
        on:colorChange={onTextColorChange}
        on:fontSizeChange={onTextFontSizeChange}
        on:boldChange={onTextBoldChange}
        on:italicChange={onTextItalicChange}
        on:underlineChange={onTextUnderlineChange}
        on:close={() => textSettingsPopup = null} />
    {/if}
  </div>

  {#if mode === 'edit'}
    <!-- svelte-ignore a11y-no-static-element-interactions -->
    <div class="resize-handle" class:resizing
        on:pointerdown={onResizeDown}
        on:pointermove={onResizeMove}
        on:pointerup={onResizeUp}
        on:pointercancel={onResizeUp}
        on:click|stopPropagation
        title="Drag to resize — hold Ctrl to snap to slider-row increments"
    >
      <span class="grip"></span>
    </div>
  {/if}
</div>

<style>
  .row {
    display: flex;
    flex-direction: column;
    padding: 0 12px 3px;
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
  .row.edit            { padding: 0 70px 3px 26px; }
  /* Without a header, the recessed text box is the row's very first thing —
     flush against the divider line above it (the previous row's .row::after)
     with nothing to hold it off, unlike the bottom edge which already has
     the padding above. Named panels don't need this: the header's own 44px
     band reads as breathing room even with padding-top:0. Matches the
     bottom's 3px (see TabBar's own inter-tab gap for that reference value). */
  .row.headerless      { padding-top: 3px; }
  .row:hover          { background: var(--pane-pattern-mask, transparent); }
  .row.selected       { background: rgba(var(--accent-rgb), 0.15); }
  .row.selected:hover { background: rgba(var(--accent-rgb), 0.22); }
  .row.row-dragging   { opacity: 0.5; position: relative; z-index: 2; }

  .header {
    display: flex;
    align-items: center;
    height: 44px;
    margin-bottom: 4px;
  }

  /* Absolutely positioned (like .resize-handle below) rather than a normal-
     flow flex item — it needs to span the whole row (header + body) as a
     grab target, not just sit inside the header. left:6px + 20px width
     mirrors the other row types' left:6px padding + 20px handle column (see
     e.g. SliderRow's `.row.edit`), so the grip sits at the same horizontal
     position everywhere instead of drifting left; .row's own left padding
     (26px in edit mode, see .row.edit above = that 6px + this 20px) reserves
     exactly the room for it. The grip icon itself is pinned near the top
     (padding-top centers it within the 44px header band) rather than
     centered over the whole span — centering over the full height put it
     noticeably lower on any panel whose body is taller than one module
     (resized, or just multi-line text), since the body's height dominates
     the average. */
  .handle {
    position: absolute;
    left: 6px;
    top: 0;
    bottom: 0;
    width: 20px;
    display: flex;
    align-items: flex-start;
    justify-content: center;
    padding-top: 16px;
    color: rgba(var(--text-rgb), 0.21);
    cursor: grab;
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
  }

  /* Shared box for both row-level icon buttons (settings, remove) — same
     spot/size/colour convention as ParamViewerRow's settings/expand/remove
     cluster (2026-09-27 kullanıcı: "iconların arka plan renkleri ve
     boyutları da tutarlı olsun") — positioned absolutely (like .handle on
     the left) rather than as flex children, since they need to sit at a
     fixed spot regardless of whether .header exists (unnamed panels skip
     that band, see showHeader) or how tall the resizable body is. Opaque
     background (not a border/knockout-shadow trick) so each one also fully
     occludes whatever text sits behind it in the headerless case. top:10px
     centres a 24px box within the 44px .header band when one is shown
     ((44 - 24) / 2 = 10). */
  .corner-btn, .del {
    position: absolute;
    top: 10px;
    width: 24px;
    height: 24px;
    border: none;
    border-radius: 4px;
    background: var(--grid);
    color: rgba(var(--text-rgb), 0.5);
    font-size: 14px;
    cursor: pointer;
    display: flex;
    align-items: center;
    justify-content: center;
    padding: 0;
    transition: background 0.1s, color 0.15s;
  }
  .corner-btn:hover, .del:hover { background: var(--border); color: rgba(var(--text-rgb), 0.85); }

  /* 8px like every other row's × (was 6px, 2px off) — and the settings button
     and the text's reserved right padding below move with it. */
  .del { right: 8px; }
  /* Left of .del with extra breathing room past it (2026-09-27 kullanıcı:
     "çarpıdan biraz uzaklaştır") — keeps remove out of easy fat-finger range. */
  .corner-btn { right: 42px; z-index: 1; }

  /* code-block look: monospace, recessed fill, thin accent rule on the left —
     no height cap here, .text-wrap's inline height (module-based) governs it. */
  .text-wrap { width: 100%; }
  .text-display, .text-input {
    width: 100%;
    height: 100%;
    box-sizing: border-box;
    font-family: 'Segoe UI Mono', Consolas, monospace;
    font-size: 11px;
    background: var(--grid);
    border: 1px solid transparent;
    border-left: 2px solid rgba(var(--text-rgb), 0.15);
    border-radius: 4px;
    padding: 6px 8px;
    overflow-y: auto;
  }
  /* Same thin scrollbar as the dropdown lists (the pane's own thumb is
     var(--grid), which is this box's fill and would not show). */
  .text-display::-webkit-scrollbar, .text-input::-webkit-scrollbar             { width: 4px; }
  .text-display::-webkit-scrollbar-track, .text-input::-webkit-scrollbar-track { background: transparent; }
  .text-display::-webkit-scrollbar-thumb, .text-input::-webkit-scrollbar-thumb { background: rgba(var(--text-rgb), 0.22); border-radius: 2px; }
  .text-display::-webkit-scrollbar-thumb:hover, .text-input::-webkit-scrollbar-thumb:hover { background: rgba(var(--text-rgb), 0.4); }

  .text-display {
    color: rgba(var(--text-rgb), 0.75);
    white-space: pre-wrap;
    word-break: break-word;
  }

  /* Writable vs read-only is told by the box itself, not by a label (the
     label lived in the name row, so an unnamed panel had none):
       writable   filled box, accent rule on the left: "type here"
       read-only  no fill, grey rule: "this is output, read it"  */
  .text-display.readonly { background: transparent; border-radius: 0; cursor: default; }

  /* A writable panel shown as formatted text (Preview, not being typed in):
     same colour and caret as the textarea it stands in for. */
  .text-display.writable { color: var(--text); cursor: text; border-left-color: var(--accent); }
  .text-display.writable:hover { background: color-mix(in srgb, var(--text) 5%, var(--grid)); }
  .text-display.writable.placeholder { color: rgba(var(--text-rgb), 0.35); }
  .text-display strong { font-weight: 700; }
  /* List view (see parseLines): every line is its own block; an item hangs
     its text to the right of the marker, so a wrapped item stays aligned.
     --mw is the marker's width in characters (monospace, so `ch` is exact). */
  .text-display .ln { display: block; }
  .text-display .ln.li { padding-left: var(--mw); text-indent: calc(-1 * var(--mw)); }
  .text-display .li-mark { display: inline-block; width: var(--mw); text-indent: 0; color: rgba(var(--text-rgb), 0.45); }
  .text-display em { font-style: italic; }

  .text-input {
    color: var(--text);
    resize: none;
    outline: none;
    border-left-color: var(--accent);
    transition: border-color 0.15s, background 0.15s;
  }
  /* Being typed in: the whole frame takes the accent, the fill lifts. */
  .text-input:focus { border-color: var(--accent); background: var(--panel-bg); }

  /* standalone header (preview, whole-panel text is one #/##/### line) —
     deliberately NOT sharing .text-display's boxed/monospace/code-block
     look: no background, no border, no left accent rule, plain UI sans-serif
     — reads as its own component, not a text panel. Weight/size scale
     mirrors ValueListRow's .check-header.level-N so both speak the same
     "section label" language elsewhere in the app. Centered vertically in
     whatever MODULE-snapped height .text-wrap has (same box the code-block
     look would've filled), so a header panel just spans however many
     modules its slider.height (or the fit-to-content default) already gives
     it — no separate sizing path. */
  .standalone-header {
    width: 100%;
    height: 100%;
    display: flex;
    /* `safe`: if the wrapped text is ever taller than the box, overflow goes
       downward only instead of spilling up over the divider above. */
    align-items: safe center;
    box-sizing: border-box;
    padding: 0 4px;
    font-family: 'Segoe UI', system-ui, sans-serif;
    white-space: normal;
    word-break: break-word;
  }
  .header-text {
    max-width: 100%;
    min-width: 0;
    display: -webkit-box;
    -webkit-box-orient: vertical;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .standalone-header.level-1 { font-size: 15px; font-weight: 700; letter-spacing: 0.02em; color: rgba(var(--text-rgb), 0.92); }
  .standalone-header.level-2 { font-size: 13px; font-weight: 600; color: rgba(var(--text-rgb), 0.78); }
  .standalone-header.level-3 { font-size: 12px; font-weight: 600; color: rgba(var(--text-rgb), 0.6); }
  .standalone-header.align-center { justify-content: center; text-align: center; }
  .standalone-header.align-right  { justify-content: flex-end; text-align: right; }

  /* absolutely positioned into the row's existing bottom padding (10px, always
     reserved whether or not the handle is rendered) rather than added as a
     normal-flow sibling — otherwise the row grows by 9px the moment edit mode
     turns the handle on, and everything below it visibly jumps */
  .resize-handle {
    position: absolute;
    left: 0;
    right: 0;
    bottom: 0;
    height: 9px;
    display: flex;
    align-items: center;
    justify-content: center;
    cursor: ns-resize;
  }
  .grip {
    width: 28px;
    height: 3px;
    border-radius: 2px;
    background: rgba(var(--text-rgb), 0.15);
    transition: background 0.15s;
  }
  .resize-handle:hover .grip, .resize-handle.resizing .grip { background: var(--accent); }
</style>
