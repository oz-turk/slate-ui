<script>
  // The map of an analysis: every level drawn from its saved boxes. Clicking a cluster goes
  // inside, a list row's target is outlined (locate). Layers colour the same boxes by type,
  // time, wires, issues or what changed since the previous analysis.
  // It is a map, not a copy of the canvas: boxes and wires only, and a name wherever the box is
  // wide enough on screen to carry one, so names come in as one zooms.
  export let d            // the latest analysis (Strata.Core.Analysis.Analyser)
  const ms = v => v == null ? '–' : v >= 1000 ? (v / 1000).toFixed(2) + ' s' : v >= 10 ? Math.round(v) + ' ms' : v.toFixed(1) + ' ms'
  export function inside(key) { levelKey = key; focus = '' }
  $: ws = levels[0]?.wireStats

  // ---- map
  let layer = 'types'        // types | time | wires | issues | changes
  let levelKey = ''
  let focus = ''             // node id outlined on the map
  let showHidden = false
  $: levels = d?.levels || []
  $: level = levels.find(l => l.key === levelKey) || levels[0]
  $: if (d && !levels.some(l => l.key === levelKey)) levelKey = ''
  $: ext = level?.extent || { x: 0, y: 0, w: 1, h: 1 }
  $: pad = Math.max(ext.w, ext.h) * 0.02 + 10

  // Zoom and pan: the wheel zooms around the pointer, dragging moves, a double click fits
  // the level again. `view` is the SVG viewBox; null = fitted. It resets when the level changes.
  let view = null
  let mapEl
  let drag = null
  let dragged = false
  $: fitted = [ext.x - pad, ext.y - pad, ext.w + 2 * pad, ext.h + 2 * pad]
  $: box = view || fitted
  $: levelKey, d, (view = null)
  function scale() { const r = mapEl.getBoundingClientRect(); return Math.max(box[2] / r.width, box[3] / r.height) }
  // canvas units per screen pixel: labels keep one size on screen and show only where they fit
  let mapW = 0, mapH = 0
  $: k = mapW && mapH ? Math.max(box[2] / mapW, box[3] / mapH) : 0
  const fit = (name, px, per = 5.8) => { const n = Math.floor(px / per); return !name || n < 3 ? '' : name.length <= n ? name : name.slice(0, n - 1) + '…' }
  $: labels = !k || !level ? [] : level.nodes.map(n => ({ n, t: fit(n.name, n.w / k - 6) })).filter(x => x.t && x.n.h / k >= 11)
  $: gnames = !k || !level ? [] : level.groups.map(g => ({ g, t: fit(g.name, Math.max(g.w / k, 90), 6.4) })).filter(x => x.t)
  function wheel(e) {
    e.preventDefault()
    const r = mapEl.getBoundingClientRect(), k = scale()
    const x = box[0] + box[2] / 2 + (e.clientX - r.left - r.width / 2) * k
    const y = box[1] + box[3] / 2 + (e.clientY - r.top - r.height / 2) * k
    const f = e.deltaY > 0 ? 1.2 : 1 / 1.2
    view = [x - (x - box[0]) * f, y - (y - box[1]) * f, box[2] * f, box[3] * f]
  }
  function down(e) { drag = { x: e.clientX, y: e.clientY, box: box.slice(), k: scale() }; dragged = false }
  function move(e) {
    if (!drag) return
    const dx = e.clientX - drag.x, dy = e.clientY - drag.y
    if (!dragged && Math.abs(dx) + Math.abs(dy) < 4) return
    dragged = true
    view = [drag.box[0] - dx * drag.k, drag.box[1] - dy * drag.k, drag.box[2], drag.box[3]]
  }
  function up() { drag = null }
  // a row's target: zoom to it
  function zoomTo(id) {
    const n = levels[0]?.nodes.find(x => x.id === id)
    if (!n) return
    const e0 = levels[0].extent, s = Math.max(e0.w, e0.h, 400) * 0.45
    view = [n.x + n.w / 2 - s / 2, n.y + n.h / 2 - s / 2, s, s]
  }
  $: crumbs = levelKey ? levelKey.split('~').map((p, i, all) => all.slice(0, i + 1).join('~')) : []
  $: treeName = Object.fromEntries((d?.tree || []).map(t => [t.key, t.name || '(unnamed)']))

  // ---- since the previous analysis: marks of the level on the map
  $: since = d?.since
  $: tone = !since ? 'none' : since.verdict.startsWith('no changes') ? 'same' : since.verdict.startsWith('logic unchanged') ? 'light' : 'logic'
  $: marks = since?.levels?.find(l => l.key === (level?.key ?? '')) || null
  $: addedSet = new Set(marks?.added || [])
  $: changedSet = new Set(marks?.changed || [])
  $: movedSet = new Set((marks?.moved || []).map(m => m.id))
  $: if (layer === 'changes' && !since) layer = 'types'
  const CH = { added: '#1d3fae', changed: '#0b7f93', moved: '#8faaee' }
  // the first changed level that is not the one shown: where a change inside a cluster can be seen
  export function showChanges(key) { levelKey = key; focus = ''; layer = 'changes' }

  const heat = v => v >= 300 ? 'var(--h4)' : v >= 150 ? 'var(--h3)' : v >= 60 ? 'var(--h2)' : v >= 8 ? 'var(--h1)' : null
  const WARN = 'color-mix(in srgb, var(--warn) 45%, transparent)'
  const KIND_FILL = { slider: 0.28, toggle: 0.28, valuelist: 0.28, swatch: 0.28, panel: 0.16, param: 0.4, relay: 0.4,
                      component: 0.6, script: 0.9, cluster: 0 }
  function fill(n) {
    if (layer === 'changes')
      return addedSet.has(n.id) ? CH.added : changedSet.has(n.id) ? CH.changed : movedSet.has(n.id) ? CH.moved : 'rgba(var(--text-rgb), 0.12)'
    if (layer === 'time') return heat(n.ms || 0) || 'rgba(var(--text-rgb), 0.14)'
    if (layer === 'issues') return n.message === 'error' ? 'var(--err)' : n.message ? WARN : 'rgba(var(--text-rgb), 0.14)'
    if (layer === 'wires') return n.kind === 'relay' ? 'rgba(var(--accent-rgb), 0.9)' : 'rgba(var(--text-rgb), 0.16)'
    return n.kind === 'cluster' ? 'rgba(var(--accent-rgb), 0.25)' : `rgba(var(--text-rgb), ${KIND_FILL[n.kind] ?? 0.4})`
  }
  function curve(w) {
    const dx = Math.max(Math.abs(w.x2 - w.x1) * 0.5, 40)
    return `M${w.x1} ${w.y1} C${w.x1 + dx} ${w.y1} ${w.x2 - dx} ${w.y2} ${w.x2} ${w.y2}`
  }
  function wireColour(w) {
    if (layer !== 'wires') return 'rgba(var(--text-rgb), 0.35)'
    return w.backward ? 'var(--err)' : w.long ? '#2a6fd0' : w.through ? 'var(--h2)' : 'rgba(var(--text-rgb), 0.45)'
  }
  function nodeClick(n) {
    if (dragged) return   // the end of a drag is not a click
    if (n.cluster && levels.some(l => l.key === n.cluster)) { levelKey = n.cluster; focus = '' }
    else focus = focus === n.id ? '' : n.id
  }
  // a row of a list points at a node of the main canvas
  export function locate(id, toLayer) { if (!id) return; levelKey = ''; focus = id; if (toLayer) layer = toLayer; setTimeout(() => zoomTo(id)) }
  const tip = n => `${n.name}${n.type && n.type !== n.name ? ' (' + n.type + ')' : ''}` +
    (n.value ? ' = ' + n.value : '') + (n.ms != null ? '  ·  ' + ms(n.ms) : '') + (n.message ? '  ·  ' + n.message : '') +
    (n.disabled ? '  ·  disabled' : '') + (n.cluster ? '  ·  click: inside' : '')
</script>

{#if d}
<div class="smap">
    <div class="map-head">
      <div class="seg">
        {#each [['types', 'Types'], ['time', 'Time'], ['wires', 'Wires'], ['issues', 'Issues'], ...(since ? [['changes', 'Changes']] : [])] as [k, lab]}
          <button class:on={layer === k} on:click={() => layer = k}>{lab}</button>
        {/each}
      </div>
      {#if layer === 'wires'}<label class="check"><input type="checkbox" bind:checked={showHidden} /> hidden</label>{/if}
      <span class="grow"></span>
      {#if levelKey}<span class="dim">{ext.w} × {ext.h} px · {level?.nodes.length ?? 0} objects</span>{/if}
    </div>
    {#if crumbs.length}
      <div class="crumbs">
        <button on:click={() => { levelKey = ''; focus = '' }}>main</button>
        {#each crumbs as c}<span>›</span><button on:click={() => { levelKey = c; focus = '' }}>{treeName[c] ?? c}</button>{/each}
      </div>
    {/if}
    {#if level}
      <!-- svelte-ignore a11y_no_static_element_interactions -->
      <div class="frame" bind:clientWidth={mapW} bind:clientHeight={mapH}>
      <svg class="map" class:dragging={dragged && drag} bind:this={mapEl} viewBox={box.join(' ')} preserveAspectRatio="xMidYMid meet"
        on:wheel|nonpassive={wheel} on:pointerdown={down} on:pointermove={move} on:pointerup={up} on:pointerleave={up}
        on:dblclick={() => view = null}>
        {#each level.groups as g (g.id)}
          <rect class="group" x={g.x} y={g.y} width={g.w} height={g.h} rx="8"><title>{g.name || '(unnamed)'} · {g.members} nodes · wires {g.wiresIn} in / {g.wiresOut} out</title></rect>
        {/each}
        {#each level.wires as w}
          {#if w.x1 != null && (!w.hidden || (layer === 'wires' && showHidden))}
            <path d={curve(w)} fill="none" stroke={w.hidden ? 'rgba(var(--text-rgb), 0.25)' : wireColour(w)}
              stroke-dasharray={w.hidden ? '6 6' : null} vector-effect="non-scaling-stroke" stroke-width={w.hidden ? 0.6 : 1} />
          {/if}
        {/each}
        {#each level.nodes as n (n.id)}
          <!-- svelte-ignore a11y_click_events_have_key_events a11y_no_static_element_interactions -->
          <rect class="node" class:cluster={n.kind === 'cluster'} class:off={n.disabled} class:focus={focus === n.id}
            x={n.x} y={n.y} width={n.w} height={n.h} rx={n.kind === 'relay' ? n.h / 2 : 3}
            fill={fill(n)} on:click={() => nodeClick(n)}><title>{tip(n)}</title></rect>
        {/each}
        {#if layer === 'changes' && marks}
          {#each marks.moved as g}
            {#if g.x != null}<rect class="ghost moved" x={g.x} y={g.y} width={g.w} height={g.h} rx="3"><title>{g.name}: where it was</title></rect>{/if}
          {/each}
          {#each marks.removed as g}
            {#if g.x != null}<rect class="ghost" x={g.x} y={g.y} width={g.w} height={g.h} rx="3"><title>{g.name}: removed</title></rect>{/if}
          {/each}
        {/if}
        {#if layer === 'wires'}
          {#each level.crossings as c}<circle cx={c[0]} cy={c[1]} r="6" fill="var(--err)" opacity="0.8" />{/each}
        {/if}
        {#each labels as l (l.n.id)}
          <text class="nname" x={l.n.x + l.n.w / 2} y={l.n.y + l.n.h / 2} font-size={10 * k} stroke-width={3 * k}>{l.t}</text>
        {/each}
        {#each gnames as l (l.g.id)}
          <text class="gname" x={l.g.x} y={l.g.y - 4 * k} font-size={11 * k} stroke-width={3 * k}>{l.t}</text>
        {/each}
      </svg>
      </div>
      <div class="legend">
        {#if layer === 'time'}
          <i style="background:var(--h4)"></i>≥ 300 ms <i style="background:var(--h3)"></i>150 <i style="background:var(--h2)"></i>60 <i style="background:var(--h1)"></i>8
          <span class="dim">· a cluster shows everything inside it</span>
        {:else if layer === 'wires'}
          <i style="background:var(--err)"></i>backward / crossing <i style="background:#2a6fd0"></i>&gt; {ws?.longOver ?? 400} px <i style="background:var(--h2)"></i>through an object
        {:else if layer === 'changes'}
          <i style="background:{CH.added}"></i>added <i style="background:{CH.changed}"></i>changed <i style="background:{CH.moved}"></i>moved
          <i class="dash"></i>removed / old place
          {#if marks}<span class="dim">· {marks.added.length} · {marks.changed.length} · {marks.moved.length} · {marks.removed.length}</span>{:else}<span class="dim">· nothing changed on this level</span>{/if}
        {:else if layer === 'issues'}
          <i style="background:var(--err)"></i>error <i style="background:{WARN}"></i>warning <span class="dim">· dashed = disabled</span>
        {:else}
          <span class="dim">darker = components and scripts · outlined = cluster (click to go inside)</span>
        {/if}
      </div>
      <div class="dim small">Scroll to zoom (names appear as boxes get wide enough), drag to move, double-click to fit. Click a cluster to go inside.</div>
    {/if}
</div>
{/if}

<style>
  .smap { display: flex; flex-direction: column; gap: 8px; }
  .map-head { display: flex; align-items: center; gap: 6px; }
  .grow { flex: 1; }
  .dim { font-size: 11px; color: rgba(var(--text-rgb), 0.5); }
  .small { font-size: 11px; padding: 2px 0; }
  button {
    font: inherit; font-size: 11px; color: inherit; height: 22px;
    background: none; border: 1px solid rgba(var(--text-rgb), 0.25); border-radius: 4px;
    padding: 0 9px; cursor: pointer;
  }
  button:hover:not(:disabled) { background: var(--band); }
  button:disabled { opacity: 0.4; cursor: default; }
  .seg { display: flex; }
  .seg button { border-radius: 0; border-right-width: 0; }
  .seg button:first-child { border-radius: 4px 0 0 4px; }
  .seg button:last-child { border-radius: 0 4px 4px 0; border-right-width: 1px; }
  .seg button.on { background: rgba(var(--text-rgb), 0.85); color: var(--pane, var(--bg)); border-color: transparent; }
  .check { font-size: 11px; color: rgba(var(--text-rgb), 0.6); display: flex; align-items: center; gap: 3px; }
  .crumbs { display: flex; align-items: center; gap: 4px; font-size: 11px; color: rgba(var(--text-rgb), 0.4); flex-wrap: wrap; }
  .crumbs button { height: 20px; padding: 0 6px; }

  .frame { height: min(62vh, 560px); border-radius: 6px; background: var(--band); overflow: hidden; }
  .map { display: block; width: 100%; height: 100%; cursor: grab; touch-action: none; }
  .map.dragging { cursor: grabbing; }
  .map .group { fill: rgba(var(--text-rgb), 0.05); stroke: rgba(var(--text-rgb), 0.18); vector-effect: non-scaling-stroke; }
  .map .node { cursor: pointer; stroke: none; }
  .map .node.cluster { stroke: rgba(var(--accent-rgb), 1); stroke-width: 2; vector-effect: non-scaling-stroke; }
  .map .node.off { stroke: rgba(var(--text-rgb), 0.7); stroke-dasharray: 3 3; stroke-width: 1; vector-effect: non-scaling-stroke; fill-opacity: 0.5; }
  .map .node.focus { stroke: rgba(var(--accent-rgb), 1); stroke-width: 3; vector-effect: non-scaling-stroke; }
  .map .ghost { fill: none; stroke: #1d3fae; stroke-dasharray: 5 4; stroke-width: 1.5; vector-effect: non-scaling-stroke; pointer-events: stroke; }
  .map .ghost.moved { stroke: #8faaee; }
  .map text { pointer-events: none; paint-order: stroke; stroke: var(--band); stroke-linejoin: round; fill: var(--ink); }
  .map .nname { text-anchor: middle; dominant-baseline: central; }
  .map .gname { fill: var(--grey); font-weight: 600; }
  .legend { display: flex; align-items: center; gap: 5px; flex-wrap: wrap; font-size: 10.5px; color: rgba(var(--text-rgb), 0.6); }
  .legend i { width: 9px; height: 9px; border-radius: 2px; display: inline-block; margin-left: 4px; }
  .legend i.dash { background: none; border: 1.5px dashed #1d3fae; box-sizing: border-box; }
</style>
