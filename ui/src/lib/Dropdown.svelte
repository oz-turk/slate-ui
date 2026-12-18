<script>
  // Slate's own drop-down list, in place of the browser's <select> (whose
  // popup ignores the theme). Used by the Value List row and the curve
  // preview's linetype list.
  //   items: [{ value, label, dash? }] — dash = SVG stroke-dasharray for a
  //     line sample drawn before the label (linetypes); '' = a solid line.
  //   showIndex: number column on the left, apart from the labels (a Value
  //     List's items are often numbers themselves).
  // A search box appears once the list is long enough to need one.
  import { createEventDispatcher, tick } from 'svelte'
  import { clickOutside, fitViewport } from './actions.js'
  const dispatch = createEventDispatcher()

  export let items       = []
  export let value       = null
  export let disabled    = false
  export let placeholder = ''
  export let title       = ''
  export let showIndex   = false

  const SEARCH_FROM = 9   // items; below this the box would only take room

  let boxEl, popEl, searchEl
  let pos      = null   // { x, y, w } | null — open when set
  let query    = ''
  let active   = 0      // keyboard / hover row within `shown`
  let closedAt = 0

  $: current    = items.find(it => it.value === value)
  $: hasPreview = items.some(it => it.dash != null)
  $: searchable = items.length >= SEARCH_FROM
  $: q          = query.trim().toLowerCase()
  $: shown      = items
      .map((it, index) => ({ ...it, index }))
      .filter(it => !q || String(it.label).toLowerCase().includes(q) || (showIndex && String(it.index) === q))
  $: if (active >= shown.length) active = Math.max(0, shown.length - 1)

  async function open() {
    if (disabled) return
    // The outside-click handler has just closed it on this very press.
    if (performance.now() - closedAt < 250) return
    const r = boxEl.getBoundingClientRect()
    query  = ''
    active = Math.max(0, items.findIndex(it => it.value === value))
    pos    = { x: r.left, y: r.bottom + 3, w: Math.max(r.width, 150) }
    await tick()
    ;(searchable ? searchEl : popEl)?.focus()
    scrollToActive()
  }
  function close() {
    if (!pos) return
    pos = null
    closedAt = performance.now()
  }
  function pick(it) {
    close()
    closedAt = 0
    if (it.value !== value) dispatch('change', it.value)
  }
  async function scrollToActive() {
    await tick()
    popEl?.querySelector('.opt.active')?.scrollIntoView({ block: 'nearest' })
  }
  // Marks the list while it scrolls, so its rows can step back from the bar.
  function scrollGap(node) {
    const check = () => node.classList.toggle('scrolls', node.scrollHeight > node.clientHeight + 1)
    const ro = new ResizeObserver(check)
    ro.observe(node)
    check()
    return { update: check, destroy() { ro.disconnect() } }
  }
  function onKey(e) {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault()
      if (!shown.length) return
      active = (active + (e.key === 'ArrowDown' ? 1 : -1) + shown.length) % shown.length
      scrollToActive()
    } else if (e.key === 'Enter') {
      e.preventDefault()
      if (shown[active]) pick(shown[active])
    } else if (e.key === 'Escape') {
      close()
    }
    e.stopPropagation()
  }
</script>

<!-- svelte-ignore a11y-no-static-element-interactions -->
<!-- svelte-ignore a11y-click-events-have-key-events -->
<div class="dd" class:open={pos} class:disabled {title}>
  <div class="box" bind:this={boxEl} on:click|stopPropagation={() => pos ? close() : open()}>
    {#if hasPreview && current}
      <svg class="ln" viewBox="0 0 34 10"><line x1="1" y1="5" x2="33" y2="5" stroke-dasharray={current.dash ?? ''} /></svg>
    {/if}
    <span class="val" class:empty={!current}>{current ? current.label : placeholder}</span>
    <svg class="chev" viewBox="0 0 8 8"><path d="M1 2.5 4 5.5 7 2.5" /></svg>
  </div>

  {#if pos}
    <div class="pop" bind:this={popEl} tabindex="-1"
        style="left: {pos.x}px; top: {pos.y}px; width: {pos.w}px"
        use:clickOutside={{ onClose: close }} use:fitViewport={{ x: pos.x, y: pos.y }}
        on:click|stopPropagation on:keydown={onKey}>
      {#if searchable}
        <input class="search" type="text" spellcheck="false" placeholder="Search…"
            bind:this={searchEl} bind:value={query} on:input={() => active = 0} />
      {/if}
      <div class="list" use:scrollGap={shown.length}>
        {#each shown as it, i (it.index)}
          <div class="opt" class:sel={it.value === value} class:active={i === active}
              on:mouseenter={() => active = i} on:click={() => pick(it)}>
            {#if showIndex}<span class="idx">{it.index}</span>{/if}
            {#if it.dash != null}
              <svg class="ln" viewBox="0 0 34 10"><line x1="1" y1="5" x2="33" y2="5" stroke-dasharray={it.dash} /></svg>
            {/if}
            <span class="t">{it.label}</span>
          </div>
        {:else}
          <div class="none">No match</div>
        {/each}
      </div>
    </div>
  {/if}
</div>

<style>
  .dd { position: relative; width: 100%; min-width: 0; font-size: var(--dd-fs, 11px); }

  .box {
    display: flex;
    align-items: center;
    gap: 6px;
    height: var(--dd-h, 24px);
    padding: 0 8px;
    border-radius: 4px;
    border: 1px solid var(--grid);
    background: var(--grid);
    color: rgba(var(--text-rgb), 0.85);
    cursor: pointer;
    user-select: none;
    box-sizing: border-box;
    transition: border-color 0.15s;
  }
  .box:hover     { border-color: var(--border); }
  .dd.open .box  { border-color: var(--accent); }
  .dd.disabled .box { cursor: default; opacity: 0.7; }
  .dd.disabled .box:hover { border-color: var(--grid); }

  .val { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .val.empty { color: rgba(var(--text-rgb), 0.4); }

  .chev { width: 8px; height: 8px; flex-shrink: 0; fill: none; stroke: currentColor; stroke-width: 1.6;
          stroke-linecap: round; stroke-linejoin: round; opacity: 0.55; transition: transform 0.14s; }
  .dd.open .chev { transform: rotate(180deg); }

  .ln { width: 34px; height: 10px; flex-shrink: 0; color: rgba(var(--text-rgb), 0.75); }
  .ln line { stroke: currentColor; stroke-width: 1.6; stroke-linecap: round; }
  .box .ln { width: 26px; }

  .pop {
    position: fixed;
    z-index: 1000;
    display: flex;
    flex-direction: column;
    max-height: 260px;
    padding: 3px;
    background: var(--panel-bg);
    border: 1px solid var(--border);
    border-radius: 5px;
    box-shadow: 0 8px 24px rgba(0, 0, 0, 0.45);
    font-size: 11px;
    outline: none;
    box-sizing: border-box;
  }
  .search {
    height: 22px;
    margin: 0 0 3px;
    padding: 0 7px;
    border-radius: 3px;
    border: 1px solid var(--grid);
    background: var(--bg);
    color: var(--text);
    font: inherit;
    outline: none;
    flex-shrink: 0;
  }
  .search:focus { border-color: var(--accent); }
  .list { overflow-y: auto; min-height: 0; }
  /* Room between the rows' fill and the scrollbar. */
  .list:global(.scrolls) { padding-right: 3px; }

  .opt {
    display: flex;
    align-items: center;
    gap: 7px;
    height: 22px;
    padding: 0 7px;
    border-radius: 3px;
    color: rgba(var(--text-rgb), 0.82);
    white-space: nowrap;
    cursor: pointer;
  }
  .opt.active { background: rgba(var(--text-rgb), 0.08); color: var(--text); }
  /* Selected: fill and weight, so it reads whatever the accent colour. */
  .opt.sel    { background: rgba(var(--accent-rgb), 0.22); color: var(--text); font-weight: 600; }
  .opt.sel .ln { color: var(--accent); }
  .t { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; }

  /* Index: its own column behind a rule, so "0" the index never reads
     as part of "0" the item. Inside the row's padding, so the rounded row
     keeps its left edge. */
  .idx {
    /* Full row height: the rules of adjacent rows join into one line. */
    align-self: stretch;
    display: flex;
    align-items: center;
    justify-content: flex-end;
    min-width: 14px;
    padding-right: 7px;
    font-size: 9px;
    font-variant-numeric: tabular-nums;
    color: rgba(var(--text-rgb), 0.45);
    border-right: 1px solid rgba(var(--text-rgb), 0.18);
    box-sizing: content-box;
    flex-shrink: 0;
  }
  .opt.sel .idx { color: var(--accent); border-right-color: var(--accent); }

  .none { padding: 4px 10px; color: rgba(var(--text-rgb), 0.4); }
  /* Thin bar, as in the panes; the browser's own is far too heavy here. */
  .list::-webkit-scrollbar       { width: 4px; }
  .list::-webkit-scrollbar-track { background: transparent; }
  .list::-webkit-scrollbar-thumb { background: rgba(var(--text-rgb), 0.22); border-radius: 2px; }
  .list::-webkit-scrollbar-thumb:hover { background: rgba(var(--text-rgb), 0.4); }
</style>
