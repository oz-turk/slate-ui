<script>
  // Strata tab: the home of the active definition, from the separate Strata plugin
  // (StrataLink.cs). Three zones with fixed rows:
  //   Live        what is true now: changes since the last checkpoint, time worked, solves
  //   Analysis    what the last "Analyse" measured (a snapshot: it does not update by itself)
  //   Checkpoints the newest of the history
  // A row never moves or disappears; state changes its value and emphasis only. Three layers:
  // the closed row, the row opened in place (the first rows of its view), and the full view,
  // which replaces the home on a narrow pane and sits beside it on a wide one.
  // Everything shown is Strata's own JSON; nothing is computed here but its presentation.
  import { onMount, onDestroy, tick } from 'svelte'
  import { strataAvailable, strataStatus, strataAnalysis, strataActivity } from '../stores/uiState.js'
  import { postToCs } from './ipc.js'
  import StrataRows from './StrataRows.svelte'
  import StrataMap from './StrataMap.svelte'

  // ---- data
  let loading = false, busy = false
  function refresh() { loading = true; postToCs({ type: 'strata_request' }); postToCs({ type: 'strata_analysis_request' }) }
  function analyse() { busy = true; postToCs({ type: 'strata_analyse' }) }
  let poll
  onMount(() => {
    refresh()
    // the time worked and the solve figures: cheap on Strata's side, so asked once a second
    const ask = () => postToCs({ type: 'strata_activity_request' })
    ask(); poll = setInterval(ask, 1000)
  })
  onDestroy(() => { clearInterval(poll); clearTimeout(later) })
  // Strata's `rev` goes up when the definition may have changed (an edit, a solution): the status
  // (Changes, Checkpoint) is read again once the edits pause, so those rows are live too. The pause is
  // long on purpose: reading the status takes Strata about half a second on a large definition.
  let later, seenRev
  $: rev = $strataActivity?.ok ? $strataActivity.rev : undefined
  $: if (rev !== seenRev) {
    if (seenRev !== undefined && rev !== undefined) { clearTimeout(later); later = setTimeout(() => postToCs({ type: 'strata_request' }), 4000) }
    seenRev = rev
  }
  $: if ($strataStatus) loading = false
  $: if ($strataAnalysis) busy = false

  $: s = $strataStatus
  $: an = $strataAnalysis?.analysis
  $: d = an?.latest
  $: index = an?.index || []
  $: failed = $strataAnalysis?.result && !$strataAnalysis.result.ok ? $strataAnalysis.result.message : ''
  $: act = $strataActivity?.ok ? $strataActivity : null

  // ---- formatting
  const num = n => n == null ? '–' : Number(n).toLocaleString('en-US')
  const ms = v => v == null ? '–' : v >= 1000 ? (v / 1000).toFixed(2) + ' s' : v >= 10 ? Math.round(v) + ' ms' : v.toFixed(1) + ' ms'
  const kb = b => b == null ? '–' : b >= 1048576 ? (b / 1048576).toFixed(1) + ' MB' : Math.round(b / 1024) + ' KB'
  const stamp = iso => { const t = new Date(iso); return isNaN(t) ? '' : t.toLocaleString([], { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) }
  const cap = t => t ? t[0].toUpperCase() + t.slice(1) : t
  const plural = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`
  function dur(v) {
    if (v == null) return '–'
    const sec = Math.floor(v / 1000), h = Math.floor(sec / 3600), m = Math.floor(sec % 3600 / 60)
    return h ? `${h}h ${String(m).padStart(2, '0')}m` : m ? `${m}m ${String(sec % 60).padStart(2, '0')}s` : `${sec}s`
  }
  function ago(iso) {
    const t = Date.parse(iso)
    if (isNaN(t)) return ''
    const m = Math.round((Date.now() - t) / 60000)
    if (m < 1) return 'just now'
    if (m < 60) return `${m} min ago`
    const h = Math.round(m / 60)
    if (h < 24) return `${h} h ago`
    const dd = Math.round(h / 24)
    if (dd < 14) return `${dd} d ago`
    return new Date(t).toLocaleDateString()
  }
  const KIND = { slider: 'Sliders', toggle: 'Toggles', valuelist: 'Value lists', component: 'Components', panel: 'Panels',
                 param: 'Params', script: 'Scripts', cluster: 'Clusters', relay: 'Relays', swatch: 'Colour swatches' }

  // ---- rows of the views (the styles are in StrataRows)
  const kv = (n, v) => ({ k: 'kv', n, v })
  $: history = s?.history || []
  $: hasPast = !!(s?.hasHistory || s?.continuesFrom)
  $: verdict = s?.verdict || ''
  $: verdictHead = cap(verdict.split(';')[0].trim())
  $: verdictCats = (verdict.split(';')[1] || '').trim()
  $: changed = !!s?.changed && hasPast
  // The summary's lines as rows: a sign (+ new, − removed, ~ changed), the line, its class, and
  // under it the detail lines with "was → now" split out. An older Strata gives the text only.
  const wasNow = l => { const m = /^(.*?): (.*) -> (.*)$/.exec(l); return m ? { n: m[1], was: m[2], now: m[3] } : { n: l } }
  function chgRow(c) {
    const text = c.class === 'layout' ? c.text.replace(/^layout: /, '') : c.text
    const sign = /^new\b/.test(text) ? '+' : /^removed\b/.test(text) ? '−' : '~'
    const m = /^(new|removed|[a-z /]+?): (.*)$/.exec(text)
    return { k: 'chg', sign, head: m ? m[1] : '', n: m ? m[2] : text, cls: c.class, where: c.where, lines: (c.lines || []).map(wasNow) }
  }
  $: chgRows = s?.changes ? s.changes.map(chgRow)
    : (s?.summary || '').split('\n').slice(1).map(l => l.replace(/^- /, '').trim()).filter(Boolean).map(n => ({ k: 'text', n }))
  // A checkpoint row reads as: did the logic change (filled dot) or only the layout / values
  // (ring), its title, what kind of change, when. The title loses a leading "v0.13: " when the
  // definition's own name already says so; the short id is in the tooltip only.
  const dayOf = iso => (iso || '').slice(0, 10)
  function cpWhen(iso, sharesDay) {
    const t = new Date(iso)
    if (isNaN(t)) return ''
    const days = (Date.now() - t) / 86400000
    const day = days < 1 ? 'today' : days < 14 ? `${Math.round(days)} d ago` : t.toLocaleDateString('en-GB', { day: 'numeric', month: 'short', ...(days > 300 ? { year: 'numeric' } : {}) })
    return sharesDay ? `${day} ${t.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })}` : day
  }
  function cpTitle(title, definition) {
    const m = /^([^\s:]{1,16}):\s+(.+)$/.exec(title || '')
    return m && (definition || '').includes(m[1]) ? m[2] : title
  }
  function cpResult(v) {
    const [head, cats] = (v || '').split(';').map(x => x.trim())
    if (!cats) return head
    return head.startsWith('logic unchanged') ? cats + ' only' : cats
  }
  $: cpRows = history.map((h, i) => ({ k: 'cp', n: cpTitle(h.title, s?.definition), sub: cpResult(h.verdict),
    mark: (h.verdict || '').startsWith('logic changed') ? 'dot' : (h.verdict || '').startsWith('logic unchanged') ? 'ring' : '',
    when: cpWhen(h.date, history.filter(x => dayOf(x.date) === dayOf(h.date)).length > 1),
    // the work that went into this checkpoint: since the one before it, when both recorded their time
    work: h.workMs != null && history[i + 1]?.workMs != null ? dur(h.workMs - history[i + 1].workMs) : '',
    tip: `${h.title}\n${h.verdict}\n${stamp(h.date)} · ${h.hash}${h.workMs != null ? `\n${dur(h.workMs)} worked on the definition up to here` : ''}` }))
  $: sinceCp = act && history[0]?.workMs != null ? Math.max(0, act.workMs - history[0].workMs) : null

  $: t = d?.timing
  $: maxSlow = Math.max(1, ...(t?.slowest || []).map(x => x.ms))
  $: maxCl = Math.max(1, ...(t?.clusters || []).map(x => x.ms))
  $: slowRows = (t?.slowest || []).map(x => ({ k: 'bar', n: x.name, sub: `${x.kind} · ${x.where}`, ms: x.ms, v: ms(x.ms), pct: 100 * x.ms / maxSlow, id: x.locate, layer: 'time' }))
  $: clusterRows = (t?.clusters || []).map(x => ({ k: 'bar', n: x.name, sub: '', ms: x.ms, v: ms(x.ms), pct: 100 * x.ms / maxCl, id: x.locate, layer: 'time' }))
  $: issues = d?.health?.issues || []
  $: issueRows = issues.map(i => ({ k: 'badge', kind: i.kind, n: i.name, sub: [i.detail, i.where].filter(Boolean).join(' · '), id: i.locate, layer: 'issues', inside: /^in /.test(i.where || '') }))
  $: typeRows = (d?.types || []).map(x => kv(KIND[x.kind] || x.kind, num(x.n)))
  $: pluginRows = (d?.plugins || []).map(p => kv(p.name, `${p.canvas} · ${p.inClusters}`))
  $: ws = d?.levels?.[0]?.wireStats
  $: wireRows = !ws ? [] : [
    kv('Visible', num(ws.visible)), kv('Hidden', num(ws.hidden)),
    kv('Straight', `${ws.visible ? Math.round(100 * ws.straight / ws.visible) : 0}% (${ws.straight})`),
    kv('Kinked (up to 8 px off)', num(ws.kinked)), kv('Sloped', num(ws.sloped)), kv('Backward', num(ws.backward)),
    kv(`Longer than ${ws.longOver} px`, num(ws.long)), kv('Through another object', num(ws.through)), kv('Crossings', num(ws.crossings)),
    kv('Relays', num(d.counts.relays)), kv('Gates', num(d.counts.gates)), kv('Groups · notes', `${d.counts.groups} · ${d.counts.notes}`)]

  // cluster tree: folded rows hide everything deeper below them
  let folded = {}
  $: tree = d?.tree || []
  $: maxNodes = Math.max(1, ...tree.map(x => x.nodes))
  $: treeRows = (() => {
    const out = [{ k: 'treehead' }]
    let hideBelow = -1
    tree.forEach((r, i) => {
      if (hideBelow >= 0 && r.depth > hideBelow) return
      hideBelow = -1
      const hasKids = i + 1 < tree.length && tree[i + 1].depth > r.depth
      if (hasKids && folded[r.key]) hideBelow = r.depth
      out.push({ k: 'tree', key: r.key, name: r.name, pad: (r.depth - 1) * 12, nodes: num(r.nodes), pct: 100 * Math.log(1 + r.nodes) / Math.log(1 + maxNodes),
        used: r.uses > 1 ? r.uses + '×' : '', time: r.ms != null ? ms(r.ms) : '', stored: r.bytes != null ? kb(r.bytes) : '',
        hasKids, folded: !!folded[r.key], toggle: () => folded = { ...folded, [r.key]: !folded[r.key] } })
    })
    return out
  })()
  $: topBySize = tree.filter(r => r.depth === 1 && r.bytes != null).sort((a, b) => b.bytes - a.bytes)
  $: fileRows = topBySize.slice(0, 3).map(r => kv(r.name || 'no name', kb(r.bytes)))
  $: ext = d?.levels?.[0]?.extent

  // a solution Strata's solve limit stopped: what was running, and how much it was fed
  $: stopped = act?.stopped || null
  // the limit just picked here, shown until Strata reports it back
  let limitS = null
  $: if (act && limitS === act.limitS) limitS = null
  function setLimit(e) { limitS = e.detail; postToCs({ type: 'strata_limit', seconds: e.detail }); postToCs({ type: 'strata_activity_request' }) }
  $: perfRows = !act ? [] : [
    ...(stopped ? [{ k: 'badge', kind: 'stopped', n: stopped.name, sub: stopped.detail }] : []),
    ...(act.solves ? [kv('Average', ms(act.avgMs)), kv('Shortest', ms(act.minMs)), kv('Longest', ms(act.maxMs)), kv('Solves this session', num(act.solves))] : []),
    ...(act.limitS != null ? [{ k: 'limit', s: limitS ?? act.limitS }, ...(act.aborts ? [kv('Stopped by the limit', num(act.aborts))] : [])] : [])]
  $: sessionRows = !act ? [] : [kv('This session', dur(act.sessionMs)),
    ...(act.todayMs != null ? [kv('Today', dur(act.todayMs)), kv('This week', dur(act.weekMs))] : []),
    kv('Total on this definition', dur(act.workMs)),
    kv('Pauses left out when longer than', act.idleLimitS >= 60 ? Math.round(act.idleLimitS / 60) + ' min' : act.idleLimitS + ' s'),
    ...(act.countsRhino != null ? [kv('Time in Rhino', act.countsRhino ? 'counted' : 'not counted')] : [])]

  // ---- home: the zones and their rows
  const DOT = 'dot', TRI = 'tri'
  $: live = [
    { id: 'changes', label: 'Changes',
      value: !s ? '–' : !hasPast ? 'No checkpoint yet' : verdictHead,
      context: !s || !hasPast ? '' : changed ? verdictCats : history[0] ? 'since ' + ago(history[0].date) : '',
      mark: changed ? DOT : '', rows: changed ? chgRows.slice(0, 3) : [], view: changed && chgRows.length ? 'changes' : '', waiting: plural(chgRows.length, 'change') },
    { id: 'checkpoint', label: 'Checkpoint',
      value: !s ? '–' : !hasPast ? 'None' : changed ? 'Not taken' : 'Taken',
      context: history[0] ? 'last ' + ago(history[0].date) : s?.continuesFrom ? 'continues ' + s.continuesFrom : '',
      mark: changed ? DOT : '', pill: s?.modified ? 'unsaved' : '', pillTip: 'The canvas has unsaved changes',
      rows: [...(sinceCp != null ? [kv('Worked since the last checkpoint', dur(sinceCp))] : []), ...cpRows.slice(0, 1)],
      view: history.length ? 'checkpoints' : '', waiting: plural(history.length, 'checkpoint') },
    { id: 'perf', label: 'Performance',
      value: stopped ? `Stopped at ${stopped.limitS} s` : act?.solves ? ms(act.lastMs) : '–',
      context: !act ? 'not counted by this Strata' : stopped ? 'outputs are incomplete' : act.solves ? 'average ' + ms(act.avgMs) + (act.limitS ? ` · limit ${act.limitS} s` : '') : 'no solve this session',
      mark: stopped ? TRI : '', rows: perfRows, view: '', act: stopped ? { label: 'Solve once without the limit', type: 'strata_solve_once' } : null },
    { id: 'session', label: 'Session',
      value: act ? dur(act.sessionMs) : '–', context: act ? 'total ' + dur(act.workMs) : 'not counted by this Strata',
      mark: '', rows: sessionRows, view: '' },
  ]
  $: analysis = [
    { id: 'health', label: 'Health',
      value: !d ? '–' : d.health.warnings ? plural(d.health.warnings, 'warning') : 'No warnings',
      context: !d ? '' : `${plural(d.health.errors, 'error')} on canvas`,
      mark: d && (d.health.warnings || d.health.errors) ? TRI : '', rows: issueRows.slice(0, 3), view: issueRows.length ? 'health' : '', waiting: plural(issueRows.length, 'issue') },
    { id: 'slow', label: 'Slowest',
      value: t?.slowest?.[0]?.name ?? '–', context: t?.slowest?.[0] ? ms(t.slowest[0].ms) : '',
      mark: '', rows: slowRows.slice(0, 3), view: slowRows.length ? 'performance' : '', waiting: `${plural(slowRows.length, 'component')} · ${plural(clusterRows.length, 'cluster')}` },
    { id: 'structure', label: 'Structure',
      value: !d ? '–' : `${num(d.counts.nodes)} objects`,
      context: !d ? '' : `${plural(d.counts.clustersOnCanvas, 'cluster')}, ${plural(d.counts.clusterDefinitions, 'definition')}`,
      mark: '', rows: typeRows.slice(0, 3), view: d ? 'structure' : '', waiting: `${plural(tree.length, 'cluster')} · ${plural(typeRows.length, 'type')}` },
    { id: 'file', label: 'File',
      value: d ? kb(d.fileBytes) : '–', context: topBySize[0] ? `${topBySize[0].name || 'no name'} ${kb(topBySize[0].bytes)}` : '',
      mark: '', rows: fileRows, view: fileRows.length ? 'structure' : '', waiting: 'size per cluster' },
    { id: 'map', label: 'Map',
      value: ext ? `${ext.w} × ${ext.h} px` : '–', context: d ? plural(d.levels.length, 'level') : '',
      mark: '', rows: [], view: d ? 'map' : '', direct: true },
  ]
  const TITLES = { changes: 'Changes', checkpoints: 'Checkpoints', performance: 'Performance', health: 'Health', structure: 'Structure', map: 'Map' }

  // ---- layers: rows opened in place, and the full view
  let open = {}
  let view = 'home'
  let width = 0
  $: wide = width >= 760
  // beside the home a view is open from the start (the first one that has something to show)
  // until it is closed; opening any view brings the side back
  let closed = false
  $: if (view !== 'home') closed = false
  $: shown = view !== 'home' ? view : !wide || closed ? 'home' : d ? 'performance' : history.length ? 'checkpoints' : 'home'
  function close() { view = 'home'; closed = true }
  // a view whose data went away (another definition on the canvas) falls back to the home
  $: if (view !== 'home' && !['checkpoints', 'changes'].includes(view) && !d) view = 'home'
  function rowClick(r) {
    if (r.direct) { if (r.view) view = r.view }
    else open = { ...open, [r.id]: !open[r.id] }
  }

  $: full = shown === 'home' ? null : ({
    changes: { head: `${verdict}${history[0] ? ` · since ${history[0].hash}, ${ago(history[0].date)}` : ''}`,
      groups: [{ label: 'Since the last checkpoint', count: chgRows.length, rows: chgRows }], note: '' },
    checkpoints: { head: `${plural(history.length, 'checkpoint')}${history[0] ? '; newest ' + ago(history[0].date) : ''}`,
      groups: [{ label: '', count: history.length, rows: [{ k: 'cphead' }, ...cpRows] }], note: '● logic changed   ○ layout or values only' },
    performance: { head: t ? `${ms(t.sumMs)} of component time${t.slowest[0] ? `; slowest ${t.slowest[0].name} ${ms(t.slowest[0].ms)}` : ''}` : 'No times were read',
      groups: [{ label: 'Slowest components', count: slowRows.length, rows: slowRows },
               ...(clusterRows.length ? [{ label: 'Time per top-level cluster (everything inside)', count: clusterRows.length, rows: clusterRows }] : [])],
      note: t ? `Times of the last solution (${t.source}); nothing was recomputed.` : '' },
    health: { head: d ? `${plural(d.health.errors, 'error')}, ${plural(d.health.warnings, 'warning')} on the canvas; ${d.health.errorsInClusters} / ${d.health.warningsInClusters} inside clusters; ${d.counts.disabled} disabled` : '',
      groups: [{ label: 'On the canvas', rows: issueRows.filter(r => !r.inside && r.kind !== 'disabled') },
               { label: 'Inside clusters', rows: issueRows.filter(r => r.inside && r.kind !== 'disabled') },
               { label: 'Disabled', rows: issueRows.filter(r => r.kind === 'disabled') }].filter(g => g.rows.length).map(g => ({ ...g, count: g.rows.length })),
      note: issueRows.length ? '' : 'Nothing to report.' },
    structure: { head: d ? `${num(d.counts.nodes)} objects; ${plural(d.counts.clusterDefinitions, 'cluster definition')}, ${d.counts.depth} levels deep; ${num(d.counts.wires)} wires` : '',
      groups: [...(tree.length ? [{ label: 'Cluster tree', count: plural(tree.length, 'definition'), rows: treeRows }] : []),
               { label: 'Node types', count: d ? num(d.counts.nodes) : '', rows: typeRows },
               ...(pluginRows.length ? [{ label: 'Plugins (on the canvas · inside clusters)', count: pluginRows.length, rows: pluginRows }] : []),
               ...(wireRows.length ? [{ label: 'Wires and layout', count: ws.wires, rows: wireRows }] : [])],
      note: wireRows.length ? 'Wire counts are for the main canvas.' : '' },
    map: { head: ext ? `${ext.w} × ${ext.h} px · ${num(d.counts.nodes)} objects` : '', groups: [], note: '' },
  })[shown]

  // a row of a list points at the map: an object of the main canvas, or the inside of a cluster
  let mapRef
  async function pick(e) {
    const r = e.detail
    if (!d || !(r.id || r.key)) return
    view = 'map'
    await tick()
    if (r.k === 'tree') mapRef?.inside(r.key)
    else mapRef?.locate(r.id, r.layer)
  }
</script>

<div class="strata" class:wide bind:clientWidth={width}>
  {#if !$strataAvailable}
    <div class="note">Strata is not installed.</div>
  {:else if !s}
    <div class="note">{loading ? 'Reading the history…' : 'No status yet.'}</div>
  {:else if !s.ok}
    <div class="note">{s.message}</div>
  {:else}
    {#if wide || shown === 'home'}
      <div class="home">
        <div class="title">
          <span class="def" title={s.path}>{s.definition}</span>
          <button class="quiet" on:click={refresh} title="Read the status again" aria-label="Refresh">⟳</button>
        </div>
        {#if s.message}<div class="note">{s.message}</div>{/if}

        {#each [{ key: 'live', label: 'Live', secs: live }, { key: 'analysis', label: 'Analysis', secs: analysis }] as z (z.key)}
          <div class="zone {z.key}">
            <div class="zhead">
              <span class="zlabel">{z.label}</span>
              {#if z.key === 'analysis'}
                <span class="zwhen" title={an?.folder}>{d ? `${stamp(d.analysed)} · ${index.length} saved` : failed || ($strataAnalysis?.supported === false ? 'not in this Strata' : 'none yet')}</span>
                {#if an?.report}<button class="btn" on:click={() => postToCs({ type: 'strata_open_report' })} title="Open the full report in the browser">Report</button>{/if}
                <button class="btn" on:click={analyse} disabled={busy || $strataAnalysis?.supported === false}
                  title="Measure the definition and write the result next to its file. Nothing is recomputed or saved.">{busy ? 'Analysing…' : 'Analyse'}</button>
              {/if}
            </div>
            {#each z.secs as r (r.id)}
              <button class="row" class:open={open[r.id] && !r.direct} aria-expanded={r.direct ? null : !!open[r.id]} on:click={() => rowClick(r)}>
                <span class="mark {r.mark}"></span>
                <span class="label">{r.label}</span>
                <span class="value" class:strong={r.mark}>{r.value}</span>
                <span class="context">{r.context}{#if r.pill}<span class="pill" title={r.pillTip}>{r.pill}</span>{/if}</span>
                <span class="sign">{r.direct ? '›' : open[r.id] ? '–' : '+'}</span>
              </button>
              {#if open[r.id] && !r.direct}
                <div class="box">
                  <div class="rows">
                    <StrataRows rows={r.rows} on:pick={pick} on:limit={setLimit} />
                    {#if !r.rows.length}<div class="empty">Nothing to show.</div>{/if}
                  </div>
                  {#if r.act}
                    <button class="strip" on:click={() => postToCs({ type: r.act.type })}><span>{r.act.label}</span></button>
                  {/if}
                  {#if r.view}
                    <button class="strip" on:click={() => view = r.view}>
                      <span>Open {TITLES[r.view]}</span>
                      <span class="waiting">{r.waiting}<b>›</b></span>
                    </button>
                  {/if}
                </div>
              {/if}
            {/each}
          </div>
        {/each}

        <div class="zone checkpoints">
          <div class="zhead">
            <span class="zlabel">Checkpoints</span>
            <span class="zwhen">{history.length || ''}</span>
            <button class="btn" on:click={() => postToCs({ type: 'strata_compare' })} disabled={!hasPast}
              title="Full report of the changes since the last checkpoint">Compare</button>
            <button class="btn" on:click={() => postToCs({ type: 'strata_checkpoint' })}
              title="Save the definition and record what changed (Strata asks for a title)">Checkpoint</button>
          </div>
          {#if history.length}
            <div class="box cps">
              <div class="rows"><StrataRows rows={[{ k: 'cphead' }, ...cpRows.slice(0, 3)]} /></div>
              <button class="strip" on:click={() => view = 'checkpoints'}>
                <span>Open Checkpoints</span>
                <span class="waiting">{history.length > 3 ? `all ${history.length}` : plural(history.length, 'checkpoint')}<b>›</b></span>
              </button>
            </div>
          {:else}
            <div class="cpnone">{s.hasRepo || s.continuesFrom ? 'No checkpoint of this definition yet.' : 'No history: Checkpoint starts one in this folder.'}</div>
          {/if}
        </div>
      </div>
    {/if}

    {#if full}
      <div class="full">
        {#if !wide}<button class="back" on:click={() => view = 'home'}>‹ Strata</button>{/if}
        <div class="fhead">
          <span class="ftitle">{TITLES[shown]}{#if wide}<button class="close" on:click={close} title="Close this view" aria-label="Close">✕</button>{/if}</span>
          <span class="fline">{full.head}</span>
        </div>
        {#if shown === 'map'}<StrataMap bind:this={mapRef} {d} />{/if}
        {#if shown === 'changes'}
          <button class="btn" style="align-self:flex-start; margin-bottom:10px" on:click={() => postToCs({ type: 'strata_compare' })}
            title="Strata's own report window, every difference listed">Full report</button>
        {/if}
        {#each full.groups as g (g.label)}
          <div class="group">
            {#if g.label}<div class="ghead"><span>{g.label}</span><span class="gcount">{g.count}</span></div>{/if}
            <StrataRows rows={g.rows} on:pick={pick} />
          </div>
        {/each}
        {#if full.note}<span class="fnote">{full.note}</span>{/if}
      </div>
    {/if}
  {/if}
</div>

<style>
  /* Colours come from Slate's theme, so the tab follows its dark / light mode and accent.
     Three visual languages that never share a colour: change (the dot, in the text colour),
     time (the orange-brown scale) and warnings / errors (blood red, with the triangle; an error is
     the solid badge, a warning the tinted one). The accent is
     only on things that can be clicked. */
  .strata {
    --ink: rgba(var(--text-rgb), 0.9);
    --grey: rgba(var(--text-rgb), 0.55);
    --line: rgba(var(--text-rgb), 0.12);
    --rule: rgba(var(--text-rgb), 0.38);   /* the line under a heading */
    --pane: var(--pane-bg-override, var(--bg));
    --band: var(--grid);   /* the tone of a text panel's body (PanelRow) */
    --neutral: rgba(var(--text-rgb), 0.4);
    --warn: #9b2226;
    --err: #9b2226;
    --h1: #edbe6a; --h2: #d98a1f; --h3: #a85a0b; --h4: #6e3605;
    display: flex; height: 100%; box-sizing: border-box; overflow: hidden;
    color: var(--ink); font-size: 12px; line-height: 1.4; font-variant-numeric: tabular-nums;
  }
  :global(:root[data-theme="dark"]) .strata { --warn: #e5837b; --err: #e5837b; --h1: #7a5a2a; --h2: #b8802e; --h3: #dd9a3c; --h4: #f3c77c; }

  .home, .full { min-width: 0; overflow-y: auto; box-sizing: border-box; display: flex; flex-direction: column; }
  .home { flex: 1; padding: 4px 10px 12px; }
  .full { flex: 1; padding: 6px 14px 14px; }
  .strata.wide .home { flex: none; width: 400px; border-right: 1px solid var(--line); }
  .home::-webkit-scrollbar, .full::-webkit-scrollbar             { width: 4px; }
  .home::-webkit-scrollbar-track, .full::-webkit-scrollbar-track { background: transparent; }
  .home::-webkit-scrollbar-thumb, .full::-webkit-scrollbar-thumb { background: var(--grid); border-radius: 2px; }
  .note { font-size: 12px; color: var(--grey); padding: 6px 4px; }

  button { font: inherit; color: inherit; background: none; border: 0; padding: 0; text-align: left; cursor: pointer; }
  button:disabled { opacity: 0.45; cursor: default; }
  .btn { flex: none; height: 22px; padding: 0 9px; border: 1px solid rgba(var(--text-rgb), 0.25); border-radius: 4px; font-size: 11px; }
  .btn:hover:not(:disabled) { background: var(--band); }
  .quiet { flex: none; color: var(--grey); padding: 0 4px; }

  .title { display: flex; align-items: center; gap: 6px; flex: none; padding: 4px 4px 8px; }
  .def { flex: 1; min-width: 0; font-size: 13px; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

  .zone { flex: none; display: flex; flex-direction: column; padding: 6px 0 8px; }
  .zone.live { background: var(--band); border-radius: 6px; }
  .zone.analysis { padding-top: 10px; }
  .zone.checkpoints { border-top: 1px solid var(--line); padding-top: 8px; }
  .zhead { display: flex; align-items: center; gap: 6px; min-height: 24px; padding: 0 8px 2px 22px; }
  .zlabel { font-size: 12px; font-weight: 700; }
  .zwhen { flex: 1; min-width: 0; font-size: 11px; color: var(--grey); padding-left: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

  .row { display: grid; grid-template-columns: 22px 76px minmax(0, 1fr) auto 12px; column-gap: 8px; align-items: baseline; width: 100%; padding: 4px 8px 4px 0; }
  .row:hover { background: rgba(var(--text-rgb), 0.04); }
  .mark { align-self: center; justify-self: center; width: 6px; height: 6px; box-sizing: border-box; }
  .mark.dot { border-radius: 50%; background: var(--ink); }
  .mark.tri { width: 11px; height: 10px; background: var(--warn); clip-path: polygon(50% 0, 100% 100%, 0 100%); }
  .label { font-weight: 500; }
  .row.open .label { color: var(--ink); font-weight: 600; }
  .value { min-width: 0; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .value.strong { font-weight: 600; }
  .context { display: flex; align-items: center; gap: 6px; font-size: 11px; color: var(--grey); white-space: nowrap; }
  .pill { padding: 0 5px; border-radius: 3px; background: var(--grey); color: var(--pane); font-size: 10px; line-height: 15px; }
  .sign { color: var(--grey); text-align: center; }

  /* a row opened in place: a borderless box that differs from its zone by tone only */
  .box { display: flex; flex-direction: column; margin: 2px 28px 8px 22px; border-radius: 6px; background: var(--band); min-width: 0; }
  .zone.live .box { background: var(--pane); }
  .rows { display: flex; flex-direction: column; padding: 5px 10px 6px; min-width: 0; }
  .empty { color: var(--grey); padding: 3px 0; }
  .strip { display: flex; align-items: center; justify-content: space-between; gap: 12px; height: 28px; padding: 0 10px; border-top: 1px solid var(--line); border-radius: 0 0 6px 6px; color: var(--accent-light); font-weight: 600; }
  .strip:hover { background: rgba(var(--accent-rgb), 0.18); }
  .waiting { display: flex; align-items: center; gap: 8px; font-weight: 400; font-size: 11px; color: var(--grey); }
  .waiting b { font-size: 14px; line-height: 1; font-weight: 400; color: var(--accent-light); }

  .box.cps { margin: 6px 8px 0; }
  .box.cps .rows { padding: 6px 10px 2px; }
  .cpnone { color: var(--grey); font-size: 11px; padding: 3px 8px 3px 22px; }

  .back { align-self: flex-start; height: 26px; color: var(--accent-light); font-weight: 600; }
  /* a view's own hierarchy, by size and weight and never by grey: the title is the largest thing on the page,
     the line under it is the quiet one, a group's name is a zone label, a table's column names are small and bold */
  .fhead { display: flex; flex-direction: column; gap: 1px; padding: 2px 0 14px; }
  .ftitle { display: flex; align-items: center; justify-content: space-between; font-family: 'Segoe UI Variable Display', 'Segoe UI', system-ui, sans-serif; font-size: 17px; font-weight: 600; line-height: 1.25; color: var(--ink); }
  .close { width: 22px; height: 22px; border-radius: 4px; text-align: center; font-size: 12px; color: var(--grey); }
  .close:hover { background: var(--band); color: var(--ink); }
  .fline { font-size: 11.5px; color: var(--grey); }
  .group { display: flex; flex-direction: column; padding-bottom: 14px; }
  .ghead { display: flex; justify-content: space-between; gap: 8px; padding-bottom: 4px; margin-bottom: 2px; border-bottom: 1px solid var(--rule); font-size: 12px; font-weight: 700; }
  .gcount { font-weight: 400; color: var(--grey); }
  .fnote { font-size: 11px; color: var(--grey); }
</style>
