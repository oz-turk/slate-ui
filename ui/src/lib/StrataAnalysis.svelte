<script>
  // Strata analysis (no git): what Strata measured on the active definition the last time
  // "Analyse" ran, and the list of earlier analyses. Everything comes from the Strata plugin
  // (StrataLink.cs) as its own JSON; this view only draws it. The map is drawn from the
  // saved boxes of every level: clicking a cluster goes inside, a row's target is outlined.
  import { onMount } from 'svelte'
  import { strataAnalysis } from '../stores/uiState.js'
  import { postToCs } from './ipc.js'

  let busy = false
  function request() { postToCs({ type: 'strata_analysis_request' }) }
  function analyse() { busy = true; postToCs({ type: 'strata_analyse' }) }
  onMount(request)
  $: if ($strataAnalysis) busy = false

  $: a = $strataAnalysis?.analysis
  $: d = a?.latest
  $: index = a?.index || []
  $: failed = $strataAnalysis?.result && !$strataAnalysis.result.ok ? $strataAnalysis.result.message : ''

  // ---- formatting
  const num = n => n == null ? '–' : Number(n).toLocaleString('en-US')
  const ms = v => v == null ? '–' : v >= 1000 ? (v / 1000).toFixed(2) + ' s' : v >= 10 ? Math.round(v) + ' ms' : v.toFixed(1) + ' ms'
  const kb = b => b == null ? '–' : b >= 1048576 ? (b / 1048576).toFixed(1) + ' MB' : Math.round(b / 1024) + ' KB'
  const when = iso => { const t = new Date(iso); return isNaN(t) ? '' : t.toLocaleString([], { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) }
  const KIND = { slider: 'Sliders', toggle: 'Toggles', valuelist: 'Value lists', component: 'Components', panel: 'Panels',
                 param: 'Params', script: 'Scripts', cluster: 'Clusters', relay: 'Relays', swatch: 'Colour swatches' }

  // ---- map
  let layer = 'types'        // types | time | wires | issues | changes
  let showReport = false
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
  const prevWhen = st => { const m = /^(\d{4})-(\d\d)-(\d\d)_(\d\d)(\d\d)/.exec(st || ''); return m ? when(`${m[1]}-${m[2]}-${m[3]}T${m[4]}:${m[5]}`) : '' }
  const CH = { added: '#1d3fae', changed: '#0b7f93', moved: '#8faaee' }
  // the first changed level that is not the one shown: where a change inside a cluster can be seen
  function showChanges(key) { levelKey = key; focus = ''; layer = 'changes' }

  const heat = v => v >= 300 ? '#6e3605' : v >= 150 ? '#a85a0b' : v >= 60 ? '#d98a1f' : v >= 8 ? '#edbe6a' : null
  const KIND_FILL = { slider: 0.28, toggle: 0.28, valuelist: 0.28, swatch: 0.28, panel: 0.16, param: 0.4, relay: 0.4,
                      component: 0.6, script: 0.9, cluster: 0 }
  function fill(n) {
    if (layer === 'changes')
      return addedSet.has(n.id) ? CH.added : changedSet.has(n.id) ? CH.changed : movedSet.has(n.id) ? CH.moved : 'rgba(var(--text-rgb), 0.12)'
    if (layer === 'time') return heat(n.ms || 0) || 'rgba(var(--text-rgb), 0.14)'
    if (layer === 'issues') return n.message === 'error' ? '#d0302a' : n.message ? '#b0126f' : 'rgba(var(--text-rgb), 0.14)'
    if (layer === 'wires') return n.kind === 'relay' ? 'rgba(var(--accent-rgb), 0.9)' : 'rgba(var(--text-rgb), 0.16)'
    return n.kind === 'cluster' ? 'rgba(var(--accent-rgb), 0.25)' : `rgba(var(--text-rgb), ${KIND_FILL[n.kind] ?? 0.4})`
  }
  function curve(w) {
    const dx = Math.max(Math.abs(w.x2 - w.x1) * 0.5, 40)
    return `M${w.x1} ${w.y1} C${w.x1 + dx} ${w.y1} ${w.x2 - dx} ${w.y2} ${w.x2} ${w.y2}`
  }
  function wireColour(w) {
    if (layer !== 'wires') return 'rgba(var(--text-rgb), 0.35)'
    return w.backward ? '#d0302a' : w.long ? '#2a6fd0' : w.through ? '#d98a1f' : 'rgba(var(--text-rgb), 0.45)'
  }
  function nodeClick(n) {
    if (dragged) return   // the end of a drag is not a click
    if (n.cluster && levels.some(l => l.key === n.cluster)) { levelKey = n.cluster; focus = '' }
    else focus = focus === n.id ? '' : n.id
  }
  // a row of a list points at a node of the main canvas
  function locate(id, toLayer) { if (!id) return; levelKey = ''; focus = id; if (toLayer) layer = toLayer; setTimeout(() => zoomTo(id)) }
  const tip = n => `${n.name}${n.type && n.type !== n.name ? ' (' + n.type + ')' : ''}` +
    (n.value ? ' = ' + n.value : '') + (n.ms != null ? '  ·  ' + ms(n.ms) : '') + (n.message ? '  ·  ' + n.message : '') +
    (n.disabled ? '  ·  disabled' : '') + (n.cluster ? '  ·  click: inside' : '')

  // ---- lists
  $: t = d?.timing
  $: maxSlow = Math.max(1, ...(t?.slowest || []).map(x => x.ms))
  $: maxCl = Math.max(1, ...(t?.clusters || []).map(x => x.ms))
  $: maxNodes = Math.max(1, ...(d?.tree || []).map(x => x.nodes))
  $: ws = levels[0]?.wireStats
  $: straightPct = ws?.visible ? Math.round(100 * ws.straight / ws.visible) : 0
  function spark(vals) {
    const v = vals.filter(x => x != null)
    if (v.length < 2) return ''
    const mn = Math.min(...v), mx = Math.max(...v)
    return v.map((x, i) => `${i ? 'L' : 'M'}${(i * 100 / (v.length - 1)).toFixed(1)} ${(18 - (x - mn) / (mx - mn || 1) * 16).toFixed(1)}`).join('')
  }
</script>

<div class="analysis">
  <div class="bar">
    <span class="label">Analysis</span>
    {#if d}<span class="when" title={a.folder}>{when(d.analysed)} · {index.length} saved</span>{/if}
    <span class="grow"></span>
    {#if a?.report}<button on:click={() => postToCs({ type: 'strata_open_report' })} title="Open the full report in the browser">Report</button>{/if}
    {#if a?.schema}<button on:click={() => postToCs({ type: 'strata_open_drawing' })} title="Open the separate drawing (SVG) in the browser">Drawing</button>{/if}
    <button class="primary" on:click={analyse} disabled={busy || $strataAnalysis?.supported === false}
      title="Measure the definition and write the result next to its file. Nothing is recomputed or saved.">{busy ? 'Analysing…' : 'Analyse'}</button>
  </div>

  {#if $strataAnalysis?.supported === false}
    <div class="note">This version of Strata has no analysis.</div>
  {:else if failed}
    <div class="note">{failed}</div>
  {:else if !d}
    <div class="note">No analysis of this definition yet.</div>
  {:else}
    <div class="figures">
      <div><b>{num(d.counts.nodes)}</b><span>nodes · {num(d.counts.nodesInClusters)} in clusters</span></div>
      <div><b>{num(d.counts.wires)}</b><span>wires · {num(d.counts.hiddenWires)} hidden</span></div>
      <div><b>{num(d.counts.clustersOnCanvas)}<i>/ {num(d.counts.clusterDefinitions)}</i></b><span>clusters / definitions · {d.counts.depth} deep</span></div>
      <div><b>{t ? ms(t.sumMs) : '–'}</b><span>{t ? 'component time · ' + t.source : 'no times read'}</span></div>
      <div><b>{kb(d.fileBytes)}</b><span>file size</span></div>
      <div><b>{d.health.errors} · {d.health.warnings}</b><span>errors · warnings · {d.counts.disabled} disabled</span></div>
    </div>

    <!-- since the previous analysis -->
    {#if since}
      <details open={tone !== 'same'}>
        <summary class="since {tone}"><span>Since the previous analysis · {prevWhen(since.stamp)}</span><em>{since.verdict}</em></summary>
        {#each since.summary as line}<div class="line">{line.replace(/^- /, '')}</div>{/each}
        {#if since.levels.length}
          <div class="sub">Where</div>
          {#each since.levels as l (l.key)}
            <button class="row plain" on:click={() => showChanges(l.key)} title="Show these changes on the map">
              <span class="kind">{l.logicSame ? 'layout' : 'logic'}</span>
              <span class="name">{l.key ? (treeName[l.key] ?? l.key) : 'main canvas'}<small>{l.added.length} added · {l.changed.length} changed · {l.moved.length} moved · {l.removed.length} removed</small></span>
            </button>
          {/each}
        {/if}
        {#if since.levels.length || since.levelsAdded.length || since.levelsRemoved.length}
          <button class="link" on:click={() => showReport = !showReport}>{showReport ? 'Hide' : 'Show'} the full report</button>
          {#if showReport}<pre class="report">{since.report}</pre>{/if}
        {/if}
      </details>
    {:else}
      <div class="dim small">First analysis: nothing to compare with yet.</div>
    {/if}

    <!-- map -->
    <div class="map-head">
      <div class="seg">
        {#each [['types', 'Types'], ['time', 'Time'], ['wires', 'Wires'], ['issues', 'Issues'], ...(since ? [['changes', 'Changes']] : [])] as [k, lab]}
          <button class:on={layer === k} on:click={() => layer = k}>{lab}</button>
        {/each}
      </div>
      {#if layer === 'wires'}<label class="check"><input type="checkbox" bind:checked={showHidden} /> hidden</label>{/if}
      <span class="grow"></span>
      <span class="dim">{ext.w} × {ext.h} px · {level?.nodes.length ?? 0} nodes</span>
    </div>
    {#if crumbs.length}
      <div class="crumbs">
        <button on:click={() => { levelKey = ''; focus = '' }}>main</button>
        {#each crumbs as c}<span>›</span><button on:click={() => { levelKey = c; focus = '' }}>{treeName[c] ?? c}</button>{/each}
      </div>
    {/if}
    {#if level}
      <!-- svelte-ignore a11y_no_static_element_interactions -->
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
          {#each level.crossings as c}<circle cx={c[0]} cy={c[1]} r="6" fill="#d0302a" opacity="0.8" />{/each}
        {/if}
        {#each level.groups as g (g.id)}
          {#if g.name && g.w > ext.w * 0.06}
            <text class="gname" x={g.x + 6} y={g.y - 8} font-size={Math.max(ext.w, ext.h) / 70}>{g.name}</text>
          {/if}
        {/each}
      </svg>
      <div class="legend">
        {#if layer === 'time'}
          <i style="background:#6e3605"></i>≥ 300 ms <i style="background:#a85a0b"></i>150 <i style="background:#d98a1f"></i>60 <i style="background:#edbe6a"></i>8
          <span class="dim">· a cluster shows everything inside it</span>
        {:else if layer === 'wires'}
          <i style="background:#d0302a"></i>backward / crossing <i style="background:#2a6fd0"></i>&gt; {ws?.longOver ?? 400} px <i style="background:#d98a1f"></i>through an object
        {:else if layer === 'changes'}
          <i style="background:{CH.added}"></i>added <i style="background:{CH.changed}"></i>changed <i style="background:{CH.moved}"></i>moved
          <i class="dash"></i>removed / old place
          {#if marks}<span class="dim">· {marks.added.length} · {marks.changed.length} · {marks.moved.length} · {marks.removed.length}</span>{:else}<span class="dim">· nothing changed on this level</span>{/if}
        {:else if layer === 'issues'}
          <i style="background:#d0302a"></i>error <i style="background:#b0126f"></i>warning <span class="dim">· dashed = disabled</span>
        {:else}
          <span class="dim">darker = components and scripts · outlined = cluster (click to go inside)</span>
        {/if}
      </div>
      <div class="dim small">Scroll to zoom, drag to move, double-click to fit. Click a cluster to go inside.</div>
    {/if}

    <!-- time -->
    {#if t}
      <details open>
        <summary><span>Performance</span><em>{ms(t.sumMs)} of component time{t.slowest[0] ? '; slowest ' + t.slowest[0].name + ' ' + ms(t.slowest[0].ms) : ''}</em></summary>
        <div class="dim small">Times of the last solution ({t.source}); nothing was recomputed.{t.solveMs != null ? ' Full solve ' + ms(t.solveMs) + '.' : ''}</div>
        <div class="sub">Slowest components</div>
        {#each t.slowest as s}
          <button class="row" on:click={() => locate(s.locate, 'time')} title="Show on the map">
            <span class="name">{s.name}<small>{s.kind} · {s.where}</small></span>
            <span class="track"><span style="width:{100 * s.ms / maxSlow}%; background:{heat(s.ms) || 'rgba(var(--text-rgb), 0.3)'}"></span></span>
            <span class="val">{ms(s.ms)}</span>
          </button>
        {/each}
        {#if t.clusters.length}
          <div class="sub">Time per top-level cluster (everything inside)</div>
          {#each t.clusters as c}
            <button class="row" on:click={() => locate(c.locate, 'time')} title="Show on the map">
              <span class="name">{c.name}</span>
              <span class="track"><span style="width:{100 * c.ms / maxCl}%; background:{heat(c.ms) || 'rgba(var(--text-rgb), 0.3)'}"></span></span>
              <span class="val">{ms(c.ms)}</span>
            </button>
          {/each}
        {/if}
      </details>
    {/if}

    <!-- health -->
    <details>
      <summary><span>Health</span><em>{d.health.errors} errors, {d.health.warnings} warnings on the canvas; {d.health.errorsInClusters} / {d.health.warningsInClusters} inside clusters; {d.counts.disabled} disabled</em></summary>
      {#each d.health.issues as i}
        <button class="row plain" on:click={() => locate(i.locate, 'issues')} title="Show on the map">
          <span class="kind {i.kind}">{i.kind}</span>
          <span class="name">{i.name}<small>{i.detail}{i.detail ? ' · ' : ''}{i.where}</small></span>
        </button>
      {:else}<div class="dim small">Nothing to report.</div>{/each}
      {#each d.health.scriptClashes as c}
        <div class="sub">Script "{c.name}" exists with different code</div>
        {#each c.versions as v}<div class="dim small">{v.hash} · {v.lines} lines · {v.where.join(', ')}</div>{/each}
      {/each}
    </details>

    <!-- cluster tree -->
    {#if d.tree.length}
      <details>
        <summary><span>Cluster tree</span><em>{d.tree.length} definitions, {d.counts.depth} levels deep</em></summary>
        <div class="tree head"><span>Cluster</span><span>Nodes</span><span>Used</span><span>Time</span><span>Stored</span></div>
        {#each d.tree as r (r.key)}
          <button class="tree" on:click={() => { levelKey = r.key; focus = '' }} title="Show the inside on the map">
            <span class="tname" style="padding-left:{(r.depth - 1) * 10}px" class:unnamed={!r.name}>{r.name || 'no name'}</span>
            <span class="tbar"><span style="width:{100 * Math.log(1 + r.nodes) / Math.log(1 + maxNodes)}%"></span><b>{num(r.nodes)}</b></span>
            <span>{r.uses > 1 ? r.uses + '×' : ''}</span>
            <span>{r.ms != null ? ms(r.ms) : ''}</span>
            <span>{r.bytes != null ? kb(r.bytes) : ''}</span>
          </button>
        {/each}
      </details>
    {/if}

    <!-- wires -->
    {#if ws}
      <details>
        <summary><span>Wires and layout</span><em>{ws.wires} wires: {ws.visible} visible, {ws.hidden} hidden; {d.counts.relays} relays, {d.counts.gates} gates</em></summary>
        <div class="pairs">
          <span>Straight</span><b>{straightPct}% ({ws.straight})</b>
          <span>Kinked (up to 8 px off)</span><b>{ws.kinked}</b>
          <span>Sloped</span><b>{ws.sloped}</b>
          <span>Backward</span><b>{ws.backward}</b>
          <span>Longer than {ws.longOver} px</span><b>{ws.long}</b>
          <span>Through another object</span><b>{ws.through}</b>
          <span>Crossings</span><b>{ws.crossings}</b>
          <span>Groups · notes</span><b>{d.counts.groups} · {d.counts.notes}</b>
        </div>
        <div class="dim small">Main canvas. Port positions are placed evenly on the box edge, so these are close to, not exactly, what Grasshopper draws.</div>
      </details>
    {/if}

    <!-- types and plugins -->
    <details>
      <summary><span>Node types and plugins</span><em>{d.types.slice(0, 3).map(x => x.n + ' ' + (KIND[x.kind] || x.kind).toLowerCase()).join(', ')}; {d.plugins.length} plugins</em></summary>
      <div class="pairs">
        {#each d.types as x}<span>{KIND[x.kind] || x.kind}</span><b>{x.n}</b>{/each}
      </div>
      {#if d.plugins.length}
        <div class="sub">Plugins (objects on the canvas · inside clusters)</div>
        <div class="pairs">
          {#each d.plugins as p}<span>{p.name}</span><b>{p.canvas} · {p.inClusters}</b>{/each}
        </div>
      {/if}
    </details>

    <!-- over time -->
    <details>
      <summary><span>Over time</span><em>{index.length} {index.length === 1 ? 'analysis' : 'analyses'} in this folder</em></summary>
      {#if index.length > 1}
        <div class="sparks">
          {#each [['Nodes', index.map(x => x.nodes), num], ['Component time', index.map(x => x.sumMs), ms], ['File size', index.map(x => x.fileBytes), kb]] as [lab, vals, fmt]}
            <div><span>{lab}</span><svg viewBox="0 0 100 20" preserveAspectRatio="none"><path d={spark(vals)} fill="none" stroke="currentColor" vector-effect="non-scaling-stroke" /></svg><b>{fmt(vals[0])} → {fmt(vals[vals.length - 1])}</b></div>
          {/each}
        </div>
      {/if}
      {#each [...index].reverse() as x (x.stamp)}
        <div class="hist"><span>{when(x.analysed)}</span><span class="dim">{x.verdict ? x.verdict + ' · ' : ''}{num(x.nodes)} nodes · {x.sumMs != null ? ms(x.sumMs) : '–'} · {kb(x.fileBytes)} · {x.errors ?? 0}/{x.warnings ?? 0}</span></div>
      {/each}
    </details>
  {/if}
</div>

<style>
  .analysis { display: flex; flex-direction: column; gap: 8px; margin-top: 6px; padding-top: 8px; border-top: 1px solid var(--edge-tint); }
  .bar, .map-head { display: flex; align-items: center; gap: 6px; }
  .grow { flex: 1; }
  .label { font-size: 12px; font-weight: 600; color: rgba(var(--text-rgb), 0.9); }
  .when, .dim { font-size: 11px; color: rgba(var(--text-rgb), 0.5); }
  .small { font-size: 11px; padding: 2px 0; }
  .note { font-size: 12px; color: rgba(var(--text-rgb), 0.55); padding: 4px 0; }
  button {
    font: inherit; font-size: 11px; color: rgba(var(--text-rgb), 0.8);
    background: rgba(var(--text-rgb), 0.07); border: 1px solid var(--edge-tint); border-radius: 4px;
    padding: 3px 8px; cursor: pointer;
  }
  button:hover:not(:disabled) { background: rgba(var(--text-rgb), 0.12); }
  button:disabled { opacity: 0.4; cursor: default; }
  button.primary { background: rgba(var(--accent-rgb), 0.2); border-color: rgba(var(--accent-rgb), 0.45); color: rgba(var(--text-rgb), 0.95); }

  .figures { display: grid; grid-template-columns: repeat(auto-fill, minmax(120px, 1fr)); gap: 6px; }
  .figures div { padding: 6px 8px; border: 1px solid var(--edge-tint); border-radius: 5px; display: flex; flex-direction: column; min-width: 0; }
  .figures b { font-size: 15px; font-weight: 600; color: rgba(var(--text-rgb), 0.95); font-variant-numeric: tabular-nums; }
  .figures i { font-style: normal; font-size: 11px; font-weight: 400; color: rgba(var(--text-rgb), 0.5); margin-left: 3px; }
  .figures span { font-size: 10.5px; color: rgba(var(--text-rgb), 0.5); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }

  .seg { display: flex; }
  .seg button { border-radius: 0; border-right-width: 0; }
  .seg button:first-child { border-radius: 4px 0 0 4px; }
  .seg button:last-child { border-radius: 0 4px 4px 0; border-right-width: 1px; }
  .seg button.on { background: rgba(var(--accent-rgb), 0.25); color: rgba(var(--text-rgb), 0.95); }
  .check { font-size: 11px; color: rgba(var(--text-rgb), 0.6); display: flex; align-items: center; gap: 3px; }
  .crumbs { display: flex; align-items: center; gap: 4px; font-size: 11px; color: rgba(var(--text-rgb), 0.4); flex-wrap: wrap; }
  .crumbs button { padding: 1px 6px; }

  .map { width: 100%; max-height: 420px; background: rgba(var(--text-rgb), 0.03); border: 1px solid var(--edge-tint); border-radius: 5px; }
  .map { cursor: grab; touch-action: none; }
  .map.dragging { cursor: grabbing; }
  .map .group { fill: rgba(var(--text-rgb), 0.05); stroke: rgba(var(--text-rgb), 0.18); vector-effect: non-scaling-stroke; }
  .map .node { cursor: pointer; stroke: none; }
  .map .node.cluster { stroke: rgba(var(--accent-rgb), 1); stroke-width: 2; vector-effect: non-scaling-stroke; }
  .map .node.off { stroke: rgba(var(--text-rgb), 0.7); stroke-dasharray: 3 3; stroke-width: 1; vector-effect: non-scaling-stroke; fill-opacity: 0.5; }
  .map .node.focus { stroke: rgba(var(--accent-rgb), 1); stroke-width: 3; vector-effect: non-scaling-stroke; }
  .map .ghost { fill: none; stroke: #1d3fae; stroke-dasharray: 5 4; stroke-width: 1.5; vector-effect: non-scaling-stroke; pointer-events: stroke; }
  .map .ghost.moved { stroke: #8faaee; }
  .map .gname { fill: rgba(var(--text-rgb), 0.6); pointer-events: none; }
  .legend { display: flex; align-items: center; gap: 5px; flex-wrap: wrap; font-size: 10.5px; color: rgba(var(--text-rgb), 0.6); }
  .legend i { width: 9px; height: 9px; border-radius: 2px; display: inline-block; margin-left: 4px; }

  details { border: 1px solid var(--edge-tint); border-radius: 5px; padding: 0 8px; }
  details[open] { padding-bottom: 8px; }
  summary { cursor: pointer; padding: 6px 0; display: flex; flex-direction: column; gap: 1px; list-style: none; }
  summary span { font-size: 10px; text-transform: uppercase; letter-spacing: 0.04em; color: rgba(var(--text-rgb), 0.45); }
  summary em { font-style: normal; font-size: 12px; color: rgba(var(--text-rgb), 0.88); }
  summary.since { border-left: 3px solid rgba(var(--text-rgb), 0.2); padding-left: 8px; margin-left: -8px; }
  summary.since.light { border-left-color: rgba(var(--accent-rgb), 0.5); }
  summary.since.logic { border-left-color: rgba(var(--accent-rgb), 1); }
  .line { font-size: 12px; color: rgba(var(--text-rgb), 0.85); padding: 1px 0; }
  .legend i.dash { background: none; border: 1.5px dashed #1d3fae; box-sizing: border-box; }
  button.link { background: none; border: none; padding: 4px 0; color: rgba(var(--accent-rgb), 1); text-decoration: underline; }
  .report { margin: 4px 0 0; padding: 6px 8px; font-size: 11px; line-height: 1.45; white-space: pre-wrap; max-height: 320px; overflow: auto;
            color: rgba(var(--text-rgb), 0.8); background: rgba(var(--text-rgb), 0.04); border-radius: 4px; }
  .report::-webkit-scrollbar       { width: 4px; height: 4px; }
  .report::-webkit-scrollbar-track { background: transparent; }
  .report::-webkit-scrollbar-thumb { background: var(--grid); border-radius: 2px; }
  .sub { font-size: 11px; font-weight: 600; color: rgba(var(--text-rgb), 0.7); margin: 8px 0 3px; }

  .row { display: grid; grid-template-columns: minmax(0, 1.2fr) minmax(40px, 1fr) auto; align-items: center; gap: 8px; width: 100%; text-align: left; background: none; border: none; border-radius: 3px; padding: 3px 2px; }
  .row.plain { grid-template-columns: auto minmax(0, 1fr); }
  .name { font-size: 12px; color: rgba(var(--text-rgb), 0.88); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; display: flex; flex-direction: column; }
  .name small { font-size: 10.5px; color: rgba(var(--text-rgb), 0.5); overflow: hidden; text-overflow: ellipsis; }
  .track { height: 4px; background: rgba(var(--text-rgb), 0.08); border-radius: 2px; overflow: hidden; }
  .track span { display: block; height: 100%; }
  .val { font-size: 11px; font-variant-numeric: tabular-nums; color: rgba(var(--text-rgb), 0.85); }
  .kind { font-size: 10px; padding: 0 5px; border-radius: 3px; background: rgba(var(--text-rgb), 0.1); color: rgba(var(--text-rgb), 0.7); }
  .kind.error { background: #d0302a; color: #fff; }
  .kind.warning { background: #b0126f; color: #fff; }

  .tree { display: grid; grid-template-columns: minmax(0, 1.4fr) minmax(60px, 1fr) 32px 56px 56px; gap: 6px; align-items: center; width: 100%; text-align: left; background: none; border: none; border-bottom: 1px solid var(--edge-tint); border-radius: 0; padding: 3px 0; font-size: 11px; font-variant-numeric: tabular-nums; }
  .tree.head { color: rgba(var(--text-rgb), 0.45); font-size: 10px; }
  .tree span { text-align: right; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .tree .tname, .tree.head span:first-child { text-align: left; font-size: 12px; }
  .tree.head span:first-child { font-size: 10px; }
  .tname.unnamed { color: rgba(var(--text-rgb), 0.45); font-style: italic; }
  .tbar { display: flex; align-items: center; gap: 5px; }
  .tbar span { flex: 1; height: 4px; background: rgba(var(--text-rgb), 0.35); border-radius: 2px; max-width: 100%; }
  .tbar b { font-weight: 400; }

  .pairs { display: grid; grid-template-columns: 1fr auto; gap: 2px 12px; font-size: 12px; color: rgba(var(--text-rgb), 0.7); }
  .pairs b { font-weight: 500; color: rgba(var(--text-rgb), 0.9); text-align: right; font-variant-numeric: tabular-nums; }
  .sparks { display: flex; flex-direction: column; gap: 4px; margin-bottom: 6px; }
  .sparks div { display: grid; grid-template-columns: 100px 1fr auto; align-items: center; gap: 8px; font-size: 11px; color: rgba(var(--text-rgb), 0.6); }
  .sparks svg { height: 20px; width: 100%; color: rgba(var(--accent-rgb), 1); }
  .sparks b { font-weight: 500; color: rgba(var(--text-rgb), 0.85); }
  .hist { display: flex; justify-content: space-between; gap: 8px; font-size: 11.5px; padding: 3px 0; border-bottom: 1px solid var(--edge-tint); color: rgba(var(--text-rgb), 0.85); }
</style>
