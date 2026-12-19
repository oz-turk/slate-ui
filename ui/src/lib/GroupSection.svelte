<script>
  import { createEventDispatcher } from 'svelte'
  import { flipTranslate as flip } from './flipTranslate.js'
  import { cubicOut } from 'svelte/easing'
  import SliderRow from './SliderRow.svelte'
  import ToggleRow from './ToggleRow.svelte'
  import ButtonRow from './ButtonRow.svelte'
  import ValueListRow from './ValueListRow.svelte'
  import PanelRow from './PanelRow.svelte'
  import ColourPickerRow from './ColourPickerRow.svelte'
  import MdSliderRow from './MdSliderRow.svelte'
  import GraphMapperRow from './GraphMapperRow.svelte'
  import TriggerRow from './TriggerRow.svelte'
  import GeometryParamRow from './GeometryParamRow.svelte'
  import DataDamRow from './DataDamRow.svelte'
  import CustomPreviewRow from './CustomPreviewRow.svelte'
  import ParamViewerRow from './ParamViewerRow.svelte'
  import TextSettingsPopup from './TextSettingsPopup.svelte'
  import { hoverHint } from '../stores/uiState.js'
  import { orderedItems } from '../stores/layout.js'
  const dispatch = createEventDispatcher()

  // slider.type → row component (falls back to SliderRow when unset/unknown)
  const ROW_COMPONENTS = { toggle: ToggleRow, button: ButtonRow, valueList: ValueListRow, panel: PanelRow, itemPicker: ValueListRow, humanValueList: ValueListRow, colourPicker: ColourPickerRow, mdSlider: MdSliderRow, graphMapper: GraphMapperRow, pancakeButton: ButtonRow, trigger: TriggerRow, geometryParam: GeometryParamRow, dataDam: DataDamRow, customPreview: CustomPreviewRow, paramViewer: ParamViewerRow }

  export let group        = {}
  export let mode         = 'preview'
  export let selectedIds  = new Set()
  export let dropHighlight = false
  export let dropNest      = false
  export let dropBeforeMe  = false
  export let dropAfterMe   = false
  export let dropTarget    = null
  export let activeDrag    = null
  export let depth         = 0
  // id of the row currently being resized, or null — passed down from Pane.
  // While set, flip is skipped for the whole list (see row-slot below), not
  // just this row: see Pane.svelte's resizingSliderId comment for why.
  export let resizingSliderId = null
  // The id of whichever container (a parent group, or null for top-level)
  // this group instance itself lives in — rides along on headerDragOver/Drop
  // so Pane.svelte always knows exactly where to insert a dragged group,
  // same as sliderRowDragOver already carries groupId for slider rows.
  export let containerId   = null

  $: items = orderedItems(group)

  // Preview-pin only means anything for geometryParam captures (the only
  // type with actual 3D viewport preview — sliders/toggles/etc. are canvas-only
  // UI, IGH_PreviewObject-filtered out on the C# side anyway) — hiding the
  // toggle on groups that don't have one avoids a control that visibly does
  // nothing. Recurses into subgroups too, same reasoning as the pin itself
  // applying recursively (see PreviewPinConduit).
  function containsGeometryParam(g) {
    if ((g.sliders ?? []).some(s => s.type === 'geometryParam')) return true
    return (g.groups ?? []).some(containsGeometryParam)
  }
  $: showPreviewPin = containsGeometryParam(group)

  let editingLabel = false
  let labelValue   = ''

  const HEADER_SHADE = ['transparent', 'rgba(0, 0, 0, 0.15)', 'rgba(0, 0, 0, 0.28)']   // depth 0/1/2 — mirrors the depth header rules below

  // ONE appearance menu per group header (TextSettingsPopup, same popup as
  // Text Panel rows in PanelRow.svelte): header Background palette on top,
  // then label align/colour/size/B/I/U. Opened by the "⋮" button (edit mode
  // only, keeps preview clean) OR right-click on the header (both modes —
  // it's look-only, and the look is what preview mode shows). Stored on the
  // group itself; label settings apply to the label only, not the contents.
  // Label changes ride one 'textStyle' event as a {field: value} patch
  // instead of a separate event per field; the background is its own
  // 'colorChange' event (group.color).
  const LABEL_FONT_SIZE = 11   // must match .label's font-size below
  $: labelStyle = [
    group.textColor     ? `color: ${group.textColor}`          : '',
    group.textFontSize  ? `font-size: ${group.textFontSize}px` : '',
    group.textAlign     ? `text-align: ${group.textAlign}`     : '',
    group.textBold      ? 'font-weight: 800'                   : '',
    group.textItalic    ? 'font-style: italic'                 : '',
    group.textUnderline ? 'text-decoration: underline'         : '',
  ].filter(Boolean).join('; ')

  let textPopup = null   // { x, y } | null
  const POPUP_W = 176, POPUP_H = 340
  function openTextSettings(e) {
    const rect = e.currentTarget.getBoundingClientRect()
    textPopup = {
      x: Math.min(rect.left, window.innerWidth  - POPUP_W - 8),
      y: Math.min(rect.bottom + 4, window.innerHeight - POPUP_H - 8),
    }
  }
  const patchText = patch => dispatch('textStyle', { id: group.id, patch })

  // stopPropagation so Pane.svelte's own contextmenu listener on the
  // surrounding .pane doesn't also open its menu on top (same bubbling trap
  // as TabBar's tab colour — see yapilacaklar/tab-color-menu-bubbling.md).
  function onHeaderContextMenu(e) {
    e.preventDefault()
    e.stopPropagation()
    textPopup = {
      x: Math.min(e.clientX, window.innerWidth  - POPUP_W - 8),
      y: Math.min(e.clientY, window.innerHeight - POPUP_H - 8),
    }
  }

  function startRename() {
    if (mode !== 'edit') return
    editingLabel = true
    labelValue   = group.label ?? ''
  }

  function commitRename() {
    editingLabel = false
    if (labelValue.trim()) dispatch('rename', { id: group.id, label: labelValue.trim() })
  }

  function onKeydown(e) {
    if (e.key === 'Enter')  { commitRename(); e.preventDefault() }
    if (e.key === 'Escape') { editingLabel = false }
  }
  function focusAndSelect(node) {
    node.focus()
    node.select()
  }

  // Header is split into three drop zones so a dragged group can be reordered
  // as a sibling (top/bottom edge, like slider rows) as well as nested inside
  // (middle band) — top-level VS Code/Notion-style tree convention.
  function headerZone(e) {
    const rect = e.currentTarget.getBoundingClientRect()
    const frac = (e.clientY - rect.top) / rect.height
    // Expanded: "after the group" means below its whole body (see the exit
    // zone at the bottom of .group), not the header's lower edge — that edge
    // sits at the TOP of the group and read as the wrong place to aim for.
    if (!group.collapsed) return frac < 0.25 ? 'before' : 'nest'
    return frac < 0.25 ? 'before' : frac > 0.75 ? 'after' : 'nest'
  }
  // Every dispatch below carries group.id (and containerId, the container
  // THIS group lives in) explicitly rather than relying on the listener's
  // own closure — these events bubble up unchanged through a chain of bare
  // `on:headerDragOver` forwards on nested <svelte:self>, so by the time
  // Pane.svelte's listener sees one, it has no way to tell which depth (or
  // which parent container) it originated at unless the payload says so
  // (same reason sliderId+groupId ride along in sliderRowDragOver's payload —
  // this lets a dragged group target a slider row's container directly
  // instead of needing to search the whole tree for it).
  function headerDragOver(e) { dispatch('headerDragOver', { id: group.id, pos: headerZone(e), groupId: containerId }) }
  function headerDragLeave(e) {
    if (!e.currentTarget.contains(e.relatedTarget)) dispatch('headerDragLeave', group.id)
  }
  // Expanded group only: strip under the last row (shown while a drag is in
  // flight). Hovering it = place the dragged item right after this group, as
  // its sibling — otherwise the last row's lower half only ever means "last
  // inside this group", with no way out at the bottom of the tab.
  function exitDragOver() { dispatch('headerDragOver', { id: group.id, pos: 'after', groupId: containerId }) }
  function exitDragLeave(e) {
    if (!e.currentTarget.contains(e.relatedTarget)) dispatch('headerDragLeave', group.id)
  }
  function exitDrop() { dispatch('headerDrop', { id: group.id, pos: 'after', groupId: containerId }) }
  function headerDrop(e) { dispatch('headerDrop', { id: group.id, pos: headerZone(e), groupId: containerId }) }

  // Same "fade the thing being dragged" treatment SliderRow gives its own
  // .row via row-dragging — applied to the outer .group div so it dims the
  // header AND everything inside (child sliders, nested subgroups) as one
  // unit, for free, via plain CSS opacity inheritance.
  let groupDragging = false

  // In preview mode a plain click toggles (expand/collapse), same as always.
  // In edit mode, collapse/expand is the chevron's job only (see onChevronClick)
  // — a plain click on the rest of the header does nothing there, and
  // ctrl/cmd-click still selects the group, same modifier SliderRow uses for
  // its own selection. Pane.svelte resolves shift (range vs single) once it
  // also knows the rest of the tab's selection state.
  function performHeaderClick(ctrl, shift) {
    if (mode === 'edit') {
      if (ctrl) dispatch('groupSelect', { id: group.id, shift })
    } else {
      dispatch('toggle', group.id)
    }
  }
  function onHeaderClick(e) {
    performHeaderClick(e.ctrlKey || e.metaKey, e.shiftKey)
  }
  // Chevron is the one always-collapse/expand control, regardless of mode —
  // stopPropagation so it never also runs performHeaderClick above (which
  // in edit mode wouldn't toggle anyway, but would still swallow a ctrl-click
  // as a select instead of a toggle if this bubbled).
  function onChevronClick(e) {
    e.stopPropagation()
    dispatch('toggle', group.id)
  }

  // The label sits on flex:1, so it covers most of the header's width —
  // visually it IS "the rest of the header", not just the text. It still
  // needs its own click to stopPropagation (so the header underneath
  // doesn't ALSO fire and double up), but that means it has to run the same
  // toggle/select itself rather than just swallowing the click. The wrinkle
  // is dblclick-to-rename: a real double-click fires click, click, dblclick
  // in that order, so a naive immediate toggle/select on every click would
  // flash it twice before the rename lands. e.detail is the browser's own
  // click count (1 on the first click, 2 on the second click of the same
  // double-click) — skipping anything past 1 avoids that flash with zero
  // added latency, no timer needed, unlike a debounce.
  function onLabelClick(e) {
    if (e.detail > 1) return
    performHeaderClick(e.ctrlKey || e.metaKey, e.shiftKey)
  }
</script>

<!-- svelte-ignore a11y-no-static-element-interactions -->
<div class="group" class:nested={depth > 0} class:drop-before-me={dropBeforeMe} class:drop-after-me={dropAfterMe} class:group-dragging={groupDragging} data-group-id={group.id} style="--depth:{depth}">
  <!-- svelte-ignore a11y-click-events-have-key-events -->
  <div class="group-header"
      class:drop-highlight={dropHighlight}
      class:drop-nest={dropNest}
      class:selected={selectedIds.has(group.id)}
      class:colored={!!group.color}
      style={group.color ? `--gc: ${group.color}; --hdr-base: ${depth === 0 ? 'var(--bg)' : 'transparent'}; --shade: ${HEADER_SHADE[Math.min(depth, 2)]}` : ''}
      on:click={onHeaderClick}
      on:contextmenu={onHeaderContextMenu}
      on:mouseenter={() => hoverHint.set('Double-click: rename  ·  Ctrl-click: select (with contents) — Ctrl+Shift-click: range  ·  Drag items onto the header to add them, drag the group itself to reorder (top/bottom edge) or nest it (middle)')}
      on:mouseleave={() => hoverHint.set(null)}
      on:dragover|preventDefault={headerDragOver}
      on:dragleave={headerDragLeave}
      on:drop|preventDefault={headerDrop}
  >
    {#if mode === 'edit'}
      <!-- svelte-ignore a11y-no-static-element-interactions -->
      <div class="handle"
          draggable="true"
          on:click|stopPropagation
          on:dragstart={e => { e.dataTransfer.effectAllowed = 'move'; groupDragging = true; dispatch('headerDragStart', { groupId: group.id, altKey: e.altKey }) }}
          on:dragend={() => { groupDragging = false; dispatch('groupDragEnd') }}
      >
        <svg width="8" height="12" viewBox="0 0 8 12" fill="currentColor">
          <circle cx="2" cy="2"  r="1.2"/><circle cx="6" cy="2"  r="1.2"/>
          <circle cx="2" cy="6"  r="1.2"/><circle cx="6" cy="6"  r="1.2"/>
          <circle cx="2" cy="10" r="1.2"/><circle cx="6" cy="10" r="1.2"/>
        </svg>
      </div>
    {/if}

    <!-- svelte-ignore a11y-click-events-have-key-events -->
    <!-- svelte-ignore a11y-no-static-element-interactions -->
    <span class="chevron" class:open={!group.collapsed} on:click={onChevronClick}>›</span>

    {#if editingLabel}
      <input class="label-input" bind:value={labelValue} use:focusAndSelect
        on:blur={commitRename} on:keydown={onKeydown} on:click|stopPropagation />
    {:else}
      <!-- svelte-ignore a11y-no-static-element-interactions -->
      <span class="label" on:click|stopPropagation={onLabelClick} on:dblclick|stopPropagation={startRename} style={labelStyle}>{group.label ?? 'Group'}</span>
    {/if}

    {#if mode === 'edit'}
      <button class="icon-btn" class:active={!!textPopup} title="Label appearance"
          on:click|stopPropagation={openTextSettings}>
        <svg width="12" height="12" viewBox="0 0 24 24" fill="currentColor">
          <circle cx="12" cy="5" r="2"/><circle cx="12" cy="12" r="2"/><circle cx="12" cy="19" r="2"/>
        </svg>
      </button>
    {/if}

    <!-- Always drawn on the GH canvas, regardless of GH's own preview filter/mode/boundary
         (see PreviewPinConduit) — a canvas-display concern, not a Slate editing one, so
         it's shown in both edit and preview mode, unlike capture/delete below. Only shown
         at all when the group actually has a geometryParam in it (see showPreviewPin). -->
    {#if showPreviewPin}
      <!-- Gate over this group's items' own preview-pin flags (see
           GeometryParamRow's identical eye icon) — Blender collection-
           visibility model: default (missing/true) = open, items decide for
           themselves; explicitly closed = nothing under it shows regardless
           of item flags. "active" mirrors GeometryParamRow's own pin icon —
           lit (blue) while visible, dim while hidden. -->
      <button class="icon-btn pin-btn" class:active={group.previewShow !== false}
          on:click|stopPropagation={() => dispatch('togglePreviewPin', group.id)}
          title={group.previewShow === false ? 'Group hidden — pinned items inside are suppressed, click to show them again' : 'Group visible — pinned items inside show on the GH canvas, click to hide them all'}>
        <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
          {#if group.previewShow === false}
            <path d="M10.733 5.076a10.744 10.744 0 0 1 11.205 6.575 1 1 0 0 1 0 .696 10.747 10.747 0 0 1-1.444 2.49" />
            <path d="M14.084 14.158a3 3 0 0 1-4.242-4.242" />
            <path d="M17.479 17.499a10.75 10.75 0 0 1-15.417-5.151 1 1 0 0 1 0-.696 10.75 10.75 0 0 1 4.446-5.143" />
            <path d="m2 2 20 20" />
          {:else}
            <path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8Z" />
            <circle cx="12" cy="12" r="3" />
          {/if}
        </svg>
      </button>
    {/if}

    {#if mode === 'edit'}
      <button class="capture-btn" on:click|stopPropagation={() => dispatch('capture', { groupId: group.id })} title="Capture selected sliders into group">
        + Capture
      </button>
      <button class="del-group" on:click|stopPropagation={() => dispatch('remove', group.id)} title="Delete group">×</button>
    {/if}
  </div>

  {#if textPopup}
    <TextSettingsPopup x={textPopup.x} y={textPopup.y}
      showBg bgColor={group.color ?? null}
      on:bgChange={e        => dispatch('colorChange', { id: group.id, color: e.detail })}
      align={group.textAlign ?? 'left'} color={group.textColor ?? null}
      fontSize={group.textFontSize ?? null} defaultSize={LABEL_FONT_SIZE}
      bold={!!group.textBold} italic={!!group.textItalic} underline={!!group.textUnderline}
      on:alignChange={e     => patchText({ textAlign: e.detail })}
      on:colorChange={e     => patchText({ textColor: e.detail })}
      on:fontSizeChange={e  => patchText({ textFontSize: e.detail })}
      on:boldChange={e      => patchText({ textBold: e.detail })}
      on:italicChange={e    => patchText({ textItalic: e.detail })}
      on:underlineChange={e => patchText({ textUnderline: e.detail })}
      on:close={() => textPopup = null} />
  {/if}

  {#if !group.collapsed}
    <div class="group-body" style="margin-left: {mode === 'edit' ? 36 : 12}px">
      {#if group.sliders.length === 0 && (group.groups ?? []).length === 0}
        <div class="empty-group">Empty group</div>
      {/if}

      {#each items as item, i (item.id)}
        <div class="row-slot" animate:flip={{ duration: resizingSliderId ? 0 : 150, easing: cubicOut }}>
          {#if item.kind === 'slider'}
            {@const slider = item.data}
            <svelte:component
              this={ROW_COMPONENTS[slider.type] ?? SliderRow}
              {slider} {mode}
              selected={selectedIds.has(slider.id)}
              isFirst={i === 0}
              isLast={i === items.length - 1}
              on:change={e      => dispatch('sliderChange',      { id: slider.id, type: slider.type, value: e.detail, multiSelect: slider.multiSelect })}
              on:commit={e      => dispatch('sliderCommit',      { id: slider.id, type: slider.type, value: e.detail })}
              on:resize={e       => dispatch('sliderResize',       { id: slider.id, height: e.detail })}
              on:resizeCommit={e => dispatch('sliderResizeCommit', { id: slider.id, height: e.detail })}
              on:resizeStart={e  => dispatch('sliderResizeStart', e.detail)}
              on:resizeEnd={()   => dispatch('sliderResizeEnd')}
              on:select={e      => dispatch('sliderSelect',      { id: slider.id, shift: e.detail.shift, ctrl: e.detail.ctrl })}
              on:textAlign={e => dispatch('sliderTextAlign', { id: slider.id, align: e.detail })}
              on:textColor={e => dispatch('sliderTextColor', { id: slider.id, color: e.detail })}
              on:textFontSize={e => dispatch('sliderTextFontSize', { id: slider.id, size: e.detail })}
              on:textBold={e => dispatch('sliderTextBold', { id: slider.id, value: e.detail })}
              on:textItalic={e => dispatch('sliderTextItalic', { id: slider.id, value: e.detail })}
              on:textUnderline={e => dispatch('sliderTextUnderline', { id: slider.id, value: e.detail })}
              on:paramViewerSize={e       => dispatch('sliderParamViewerSize',       { id: slider.id, size: e.detail })}
              on:paramViewerShowCounts={e => dispatch('sliderParamViewerShowCounts', { id: slider.id, value: e.detail })}
              on:patch={e => dispatch('sliderPatch', { id: slider.id, patch: e.detail })}
              on:remove={()      => dispatch('sliderRemove',     { groupId: group.id, sliderId: slider.id })}
              on:dragStart={e   => dispatch('sliderDragStart',   { sliderId: slider.id, groupId: group.id, altKey: e.detail })}
              on:contextMenu={e => dispatch('sliderContextMenu', { pos: e.detail, slider })}
              on:dragEnd={()    => dispatch('sliderDragEnd')}
              on:rowDragOver={e => dispatch('sliderRowDragOver', { sliderId: slider.id, pos: e.detail, groupId: group.id })}
              on:rowDragLeave={()=> dispatch('sliderRowDragLeave',{ sliderId: slider.id })}
              on:rowDrop={e     => dispatch('sliderRowDrop',     { sliderId: slider.id, pos: e.detail })}
            />
          {:else}
            {@const subGroup = item.data}
            <svelte:self
              group={subGroup}
              {mode}
              {selectedIds}
              {dropTarget}
              {resizingSliderId}
              {activeDrag}
              depth={depth + 1}
              containerId={group.id}
              dropHighlight={dropTarget?.type === 'group-header' && dropTarget.id === subGroup.id && dropTarget.pos === 'nest' && activeDrag?.type === 'slider'}
              dropNest={dropTarget?.type === 'group-header' && dropTarget.id === subGroup.id && dropTarget.pos === 'nest' && activeDrag?.type === 'group'}
              dropBeforeMe={dropTarget?.type === 'group-header' && dropTarget.id === subGroup.id && dropTarget.pos === 'before'}
              dropAfterMe={dropTarget?.type === 'group-header' && dropTarget.id === subGroup.id && dropTarget.pos === 'after'}
              on:toggle
              on:groupSelect
              on:rename
              on:colorChange
              on:textStyle
              on:togglePreviewPin
              on:remove
              on:sliderChange
              on:sliderCommit
              on:sliderResize
              on:sliderResizeCommit
              on:sliderResizeStart
              on:sliderResizeEnd
              on:sliderSelect
              on:sliderTextAlign
              on:sliderTextColor
              on:sliderTextFontSize
              on:sliderTextBold
              on:sliderTextItalic
              on:sliderTextUnderline
              on:sliderRemove
              on:sliderContextMenu
              on:headerDragStart
              on:headerDragOver
              on:headerDragLeave
              on:headerDrop
              on:groupDragEnd
              on:sliderDragStart
              on:sliderDragEnd
              on:sliderRowDragOver
              on:sliderRowDragLeave
              on:sliderRowDrop
              on:capture
            />
          {/if}
        </div>
      {/each}
    </div>
    {#if activeDrag}
      <!-- svelte-ignore a11y-no-static-element-interactions -->
      <div class="exit-zone"
          on:dragover|preventDefault={exitDragOver}
          on:dragleave={exitDragLeave}
          on:drop|preventDefault={exitDrop}></div>
    {/if}
  {/if}
</div>

<style>
  .group {
    position: relative;
  }
  /* A nested group sits inside its parent's .group-body, which already pushes
     children right by its own border-left (1px) + padding-left (8px) — on top
     of this group's own margin-left below (set inline, which positions ITS
     line under ITS OWN chevron the same way at every depth), that compounds
     into a bigger gap between a parent's line and a child's line than between
     the pane edge and a top-level group's line (which has no such parent step
     to compound with). Cancelling that inherited step here — instead of
     shrinking the inline margin-left itself, which would pull the line out
     from under this group's own chevron — keeps every line-to-line gap equal
     to the pane-to-first-line one, and the chevron alignment intact at every
     depth (width:auto absorbs the 9px back on the right, so nothing overflows). */
  .group.nested {
    margin-left: -9px;
  }
  .group-header.drop-nest {
    background: rgba(var(--accent-rgb), 0.12) !important;
    outline: 1px solid rgba(var(--accent-rgb), 0.33);
  }

  /* Top/bottom edge of the header = reorder as a sibling, not nest — shown as
     an insertion line (same idea as sliders visibly shifting on live reorder,
     but a group block is tall enough that the shift alone isn't always obvious). */
  .group.drop-before-me::before,
  .group.drop-after-me::after {
    content: '';
    position: absolute;
    left: 0; right: 0;
    height: 2px;
    background: var(--accent);
    z-index: 1;
  }
  .exit-zone { height: 14px; }
  .group.drop-before-me::before { top: -1px; }
  .group.drop-after-me::after   { bottom: -1px; }

  /* Mirrors SliderRow's .row.row-dragging — dims the group being dragged
     (header + everything inside it) so it reads clearly as "this is what's
     moving" against the live-reordering siblings around it. */
  .group.group-dragging { opacity: 0.5; z-index: 2; }

  .group-header {
    display: flex;
    align-items: center;
    gap: 4px;
    padding-left: 6px;
    padding-right: 6px;
    height: 44px;
    cursor: pointer;
    user-select: none;
    transition: background 0.1s;
  }
  /* depth-based header color — each level a touch darker than --bg */
  .group[style*="--depth:0"] .group-header { background: var(--bg); }
  .group[style*="--depth:1"] .group-header { background: rgba(0, 0, 0, 0.15); }
  .group[style*="--depth:2"] .group-header { background: rgba(0, 0, 0, 0.28); }

  .group-header:hover          { background: var(--grid) !important; }

  /* Header colour (right-click → Group colour). Painted as ONE translucent
     gradient layer over an OPAQUE base, never a second translucent fill over
     the pane's own — same double-paint trap as the pane header (see
     Pane.svelte paneStyleCss). Base is the pane-pattern knockout colour when
     a pattern exists (so the pattern can't bleed through the tint), else the
     same surface the uncoloured header uses at that depth: --bg at depth 0,
     nothing at depth 1/2 (their darkening is the --shade layer instead).
     Specificity is deliberately higher than the depth/hover/selected rules
     above so the tint survives all of them; hover and selected re-stack on
     top of it rather than replacing it. */
  /* --gc / --hdr-base / --shade are set inline on the header (see markup,
     HEADER_SHADE in script) — NOT via [style*="--depth:N"] selectors on
     .group: the browser re-serialises that inline style as "--depth: 0;"
     (space after the colon), so those substring selectors never match. */
  .group .group-header.colored:not(.drop-highlight) {
    background-color: var(--pane-pattern-mask, var(--hdr-base));
    background-image: linear-gradient(var(--gc), var(--gc)), linear-gradient(var(--shade), var(--shade));
  }
  .group .group-header.colored.selected:not(.drop-highlight) {
    background-image: linear-gradient(rgba(var(--accent-rgb), 0.15), rgba(var(--accent-rgb), 0.15)), linear-gradient(var(--gc), var(--gc)), linear-gradient(var(--shade), var(--shade));
  }
  .group .group-header.colored:not(.drop-highlight):hover {
    background-color: var(--grid) !important;
    background-image: linear-gradient(var(--gc), var(--gc)) !important;
  }
  .group-header.drop-highlight { background: rgba(var(--accent-rgb), 0.25); outline: 1px solid rgba(var(--accent-rgb), 0.6); }
  /* Mirrors SliderRow's .row.selected — ctrl-click marks the group itself
     (this) AND its contents (their own rows pick up `selected` the same way,
     via the selectedIds prop threaded down to them). */
  .group-header.selected       { background: rgba(var(--accent-rgb), 0.15); }
  .group-header.selected:hover { background: rgba(var(--accent-rgb), 0.22) !important; }

  .handle {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 20px;
    height: 100%;
    color: rgba(var(--text-rgb), 0.2);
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

  .chevron {
    font-size: 14px;
    transition: transform 0.15s;
    display: inline-block;
    transform: rotate(0deg);
    width: 12px;
    flex-shrink: 0;
    /* knockout outline — deepest levels dip to very low opacity on purpose
       (recede for hierarchy) which a busy pane pattern would otherwise wash
       out. OPAQUE pane colour, see SliderRow's .handle for why. */
    text-shadow:
      2px 0 1.5px var(--pane-pattern-mask, transparent), -2px 0 1.5px var(--pane-pattern-mask, transparent),
      0 2px 1.5px var(--pane-pattern-mask, transparent), 0 -2px 1.5px var(--pane-pattern-mask, transparent),
      2px 2px 1.5px var(--pane-pattern-mask, transparent), -2px -2px 1.5px var(--pane-pattern-mask, transparent),
      2px -2px 1.5px var(--pane-pattern-mask, transparent), -2px 2px 1.5px var(--pane-pattern-mask, transparent);
  }
  /* depth-based chevron/label color */
  .group[style*="--depth:0"] .chevron { color: rgba(var(--text-rgb), 0.36); }
  .group[style*="--depth:1"] .chevron { color: rgba(var(--text-rgb), 0.29); }
  .group[style*="--depth:2"] .chevron { color: rgba(var(--text-rgb), 0.22); }
  .chevron.open { transform: rotate(90deg); }

  .label {
    flex: 1;
    font-size: 11px;
    font-weight: 600;
    text-transform: uppercase;
    letter-spacing: 0.05em;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    /* knockout outline — see .chevron above */
    text-shadow:
      2px 0 1.5px var(--pane-pattern-mask, transparent), -2px 0 1.5px var(--pane-pattern-mask, transparent),
      0 2px 1.5px var(--pane-pattern-mask, transparent), 0 -2px 1.5px var(--pane-pattern-mask, transparent),
      2px 2px 1.5px var(--pane-pattern-mask, transparent), -2px -2px 1.5px var(--pane-pattern-mask, transparent),
      2px -2px 1.5px var(--pane-pattern-mask, transparent), -2px 2px 1.5px var(--pane-pattern-mask, transparent);
  }
  /* A coloured header paints an opaque fill of its own (see .colored above),
     so there is no pattern behind its text to knock out — and the outline,
     in the PANE's colour, showed as a pale halo against the header's. */
  .group-header.colored .label,
  .group-header.colored .chevron { text-shadow: none; }
  .group-header.colored .handle  { filter: none; }
  .group[style*="--depth:0"] .label { color: rgba(var(--text-rgb), 0.47); }
  .group[style*="--depth:1"] .label { color: rgba(var(--text-rgb), 0.35); }
  .group[style*="--depth:2"] .label { color: rgba(var(--text-rgb), 0.28); }

  .label-input {
    flex: 1;
    background: var(--panel-bg);
    border: 1px solid rgba(var(--accent-rgb), 0.53);
    border-radius: 3px;
    color: var(--text);
    font-size: 11px;
    font-family: inherit;
    padding: 1px 5px;
    outline: none;
  }

  .icon-btn {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 20px;
    height: 20px;
    border-radius: 4px;
    border: 1px solid transparent;
    background: transparent;
    color: rgba(var(--text-rgb), 0.21);
    cursor: pointer;
    flex-shrink: 0;
    padding: 0;
    transition: background 0.1s, color 0.1s, border-color 0.1s;
  }
  .icon-btn:hover  { background: var(--grid); color: rgba(var(--text-rgb), 0.58); }
  .icon-btn.active { background: rgba(var(--accent-rgb), 0.4); border-color: var(--accent); color: var(--text); }

  .capture-btn {
    padding: 2px 6px;
    border: 1px solid rgba(var(--accent-rgb), 0.2);
    border-radius: 3px;
    background: transparent;
    color: var(--accent-light);
    font-size: 10px;
    font-family: inherit;
    cursor: pointer;
    transition: border-color 0.15s, color 0.15s;
    flex-shrink: 0;
    white-space: nowrap;
  }
  .capture-btn:hover { border-color: rgba(var(--accent-rgb), 0.53); color: var(--accent-light); }

  /* 20px / 14px — same as every row's .del (2026-10-04 kullanıcı: slider'ın
     × işareti group'unkinden büyüktü; group's was 16px / 13px). */
  .del-group {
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
    padding: 0;
    transition: background 0.1s, color 0.1s;
    flex-shrink: 0;
    /* Header's right padding is 6px, every row's × ends 8px from the edge —
       2px more so the two line up (2026-10-04 kullanıcı: "group x'i biraz daha sağda"). */
    margin-right: 2px;
  }
  .del-group:hover { background: var(--grid); color: rgba(var(--text-rgb), 0.58); }

  /* Tree-indent guide: every nesting level shifts ALL of its content right
     by the same step, leaf rows included — not just group headers — so a
     slider two groups deep visually lines up under its own group instead of
     starting flush with top-level items. Compounds naturally with nesting
     since each subgroup's own .group-body applies the same padding again.
     margin-left (set inline, above) lines the border up under the chevron's
     own centre — 12px in preview, 36px in edit where the drag handle pushes
     the chevron over by 24px (20px handle + 4px flex gap). */
  .group-body {
    padding-left: 8px;
    border-left: 1px solid rgba(var(--text-rgb), 0.1);
  }
  .row-slot   { display: block; }

  .empty-group {
    padding: 10px 28px;
    font-size: 11px;
    color: rgba(var(--text-rgb), 0.21);
  }
</style>
