<script>
  // The row styles of the Strata tab, shared by a home row opened in place and by the full
  // views: name / value, time (bar on the time scale), issue (badge), text line, checkpoint,
  // cluster tree. A row with a target (`id` on the map, or a cluster `key`) is a button and
  // dispatches `pick` with the row.
  import { createEventDispatcher } from 'svelte'
  export let rows = []
  const dispatch = createEventDispatcher()
  const heat = v => v >= 300 ? 'var(--h4)' : v >= 150 ? 'var(--h3)' : v >= 60 ? 'var(--h2)' : 'var(--h1)'
</script>

{#each rows as r}
  {#if r.k === 'kv'}
    <div class="kv"><span class="n">{r.n}</span><span class="v">{r.v}</span></div>
  {:else if r.k === 'bar'}
    <button class="bar" disabled={!r.id} on:click={() => dispatch('pick', r)} title={r.id ? 'Show on the map' : null}>
      <span class="two"><span class="n1">{r.n}</span>{#if r.sub}<small>{r.sub}</small>{/if}</span>
      <span class="track"><span style="width:{r.pct}%; background:{heat(r.ms)}"></span></span>
      <span class="v">{r.v}</span>
    </button>
  {:else if r.k === 'badge'}
    <button class="badge" disabled={!r.id} on:click={() => dispatch('pick', r)} title={r.id ? 'Show on the map' : null}>
      <span class="kind {r.kind}">{r.kind}</span>
      <span class="two wrap"><span>{r.n}</span>{#if r.sub}<small>{r.sub}</small>{/if}</span>
    </button>
  {:else if r.k === 'chg'}
    <div class="chg">
      <span class="sign">{r.sign}</span>
      <span class="what">{#if r.where}<b>{r.where}</b>{/if}{#if r.head}<span class="head">{r.head}</span>{/if}{r.n}</span>
      <span class="cls">{r.cls}</span>
      {#each r.lines as l}
        <span class="line">{l.n}{#if l.was != null}<span class="was">{l.was}</span><i>→</i><span class="now">{l.now}</span>{/if}</span>
      {/each}
    </div>
  {:else if r.k === 'limit'}
    <div class="kv limit">
      <span class="n" title="A solution that runs longer is stopped between two components; what was running is named here.">Solve limit</span>
      <span class="seg">
        {#each [0, 3, 5, 10, 30, 60].includes(r.s) ? [0, 3, 5, 10, 30, 60] : [0, 3, 5, 10, 30, 60, r.s].sort((a, b) => a - b) as v}
          <button class:on={v === r.s} on:click={() => dispatch('limit', v)} title={v ? `Stop a solution after ${v} seconds` : 'Never stop a solution'}>{v ? v + ' s' : 'Off'}</button>
        {/each}
      </span>
    </div>
  {:else if r.k === 'text'}
    <div class="text">{r.n}</div>
  {:else if r.k === 'cp'}
    <div class="cp" title={r.tip}>
      <span class="mark {r.mark}"></span>
      <span class="t">{r.n}</span>
      <span class="c">{r.sub}</span>
      <span class="when">{r.when}{#if r.work}<small title="Time worked between the checkpoint before it and this one">{r.work}</small>{/if}</span>
    </div>
  {:else if r.k === 'cphead'}
    <div class="cp head"><span></span><span>Checkpoint</span><span>Change</span><span class="when">When</span></div>
  {:else if r.k === 'treehead'}
    <div class="tree head"><span>Cluster</span><span>Nodes</span><span>Used</span><span>Time</span><span>Stored</span></div>
  {:else if r.k === 'tree'}
    <div class="tree">
      <span class="tn" style="padding-left:{r.pad}px">
        {#if r.hasKids}<button class="fold" on:click={r.toggle} aria-label="Fold or unfold">{r.folded ? '+' : '–'}</button>{:else}<span class="fold"></span>{/if}
        <button class="name" class:unnamed={!r.name} class:top={r.pad === 0} on:click={() => dispatch('pick', r)} title="Show the inside on the map">{r.name || 'no name'}</button>
      </span>
      <span class="nodes"><span class="track"><span style="width:{r.pct}%"></span></span><b>{r.nodes}</b></span>
      <span>{#if r.used}<i class="used">{r.used}</i>{/if}</span>
      <span>{r.time}</span>
      <span>{r.stored}</span>
    </div>
  {/if}
{/each}

<style>
  button { font: inherit; color: inherit; background: none; border: 0; padding: 0; text-align: left; cursor: pointer; }
  button:disabled { cursor: default; }
  small { font-size: 10.5px; color: var(--grey); }
  .v { white-space: nowrap; }

  .kv { display: flex; align-items: baseline; justify-content: space-between; gap: 12px; padding: 3px 0; }
  .kv .n { min-width: 0; font-weight: 500; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

  /* the solve limit: one of a few values, the one in use filled like a pressed button */
  .kv.limit { align-items: center; }
  .seg { display: flex; flex: none; border: 1px solid rgba(var(--text-rgb), 0.25); border-radius: 4px; overflow: hidden; }
  .seg button { padding: 0 7px; height: 20px; font-size: 11px; border-left: 1px solid var(--line); }
  .seg button:first-child { border-left: 0; }
  .seg button:hover { background: rgba(var(--text-rgb), 0.06); }
  .seg button.on { background: var(--ink); color: var(--pane, var(--bg)); font-weight: 600; }

  .two { display: flex; flex-direction: column; min-width: 0; }
  .two > * { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .two.wrap > * { white-space: normal; overflow-wrap: anywhere; }

  .bar { display: grid; grid-template-columns: minmax(0, 1fr) 30% 50px; column-gap: 10px; align-items: center; width: 100%; padding: 3px 0; }
  .bar .v { text-align: right; }
  .track { height: 4px; border-radius: 2px; background: var(--line); overflow: hidden; }
  .track span { display: block; height: 4px; border-radius: 2px; background: var(--neutral); }

  .badge { display: grid; grid-template-columns: 56px minmax(0, 1fr); column-gap: 8px; align-items: start; width: 100%; padding: 4px 0; }
  .kind { justify-self: start; margin-top: 1px; padding: 0 5px; border-radius: 3px; font-size: 10px; font-weight: 600; line-height: 15px; background: var(--line); color: var(--ink); }
  .kind.warning { background: color-mix(in srgb, var(--warn) 18%, transparent); color: var(--warn); }
  .kind.error, .kind.stopped { background: var(--err); color: var(--pane, var(--bg)); }

  .text { padding: 3px 0; overflow-wrap: anywhere; }

  /* a change: sign, what, its class at the right; the details under it, old value struck out of the way in grey */
  .chg { display: grid; grid-template-columns: 12px minmax(0, 1fr) auto; column-gap: 6px; row-gap: 1px; align-items: baseline; padding: 4px 0; }
  .chg .sign { font-weight: 700; text-align: center; }
  .chg .what { overflow-wrap: anywhere; }
  .chg .what b { font-weight: 600; margin-right: 6px; }
  .chg .head { color: var(--grey); margin-right: 5px; }
  .chg .cls { font-size: 10.5px; color: var(--grey); white-space: nowrap; }
  .chg .line { grid-column: 2 / 4; font-size: 11px; color: var(--grey); overflow-wrap: anywhere; }
  .chg .line .was { margin-left: 8px; }
  .chg .line i { font-style: normal; padding: 0 5px; }
  .chg .line .now { color: var(--ink); font-weight: 600; }

  /* a small table: marker, title (two lines at most) with the kind of change under it, date */
  .cp { display: grid; grid-template-columns: 14px minmax(0, 1fr) minmax(0, 30%) 62px; column-gap: 8px; align-items: baseline; padding: 6px 0; border-top: 1px solid var(--line); }
  .cp.head { border-top: 0; padding: 2px 0 5px; font-size: 11px; font-weight: 700; color: var(--ink); }
  .cp.head + .cp, .tree.head + .tree { border-top-color: var(--rule); }
  .cp .c { font-size: 11px; color: var(--grey); overflow-wrap: anywhere; }
  .cp .mark { align-self: start; justify-self: center; margin-top: 5px; width: 6px; height: 6px; border-radius: 50%; box-sizing: border-box; }
  .cp .mark.dot { background: var(--ink); }
  .cp .mark.ring { border: 1.5px solid var(--grey); }
  .cp .t { display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; line-clamp: 2; overflow: hidden; line-height: 1.35; }
  .cp .when { font-size: 11px; color: var(--grey); white-space: nowrap; text-align: right; }
  .cp .when small { display: block; }

  .tree { display: grid; grid-template-columns: minmax(0, 1fr) 78px 26px 50px 46px; column-gap: 6px; align-items: center; min-height: 24px; border-top: 1px solid var(--line); font-size: 11px; }
  .tree.head { border-top: 0; min-height: 0; padding: 2px 0 4px; font-size: 11px; font-weight: 700; color: var(--ink); }
  .tree > span { text-align: right; white-space: nowrap; }
  .tree > span:first-child { text-align: left; }
  .tn { display: flex; align-items: center; gap: 2px; min-width: 0; }
  .fold { flex: none; width: 16px; height: 20px; color: var(--grey); text-align: center; }
  .name { min-width: 0; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .name.top { font-weight: 600; }
  .name.unnamed { font-style: italic; color: var(--grey); }
  .nodes { display: flex; align-items: center; gap: 5px; }
  .nodes .track { flex: 1; }
  .nodes b { width: 26px; font-weight: 400; }
  .used { font-style: normal; padding: 0 4px; border-radius: 3px; background: var(--ink); color: var(--pane, var(--bg)); font-size: 10.5px; }
</style>
