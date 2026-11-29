<script>
  // Strata tab content: the active definition's checkpoint history and what changed since
  // the last checkpoint, from the separate Strata plugin (StrataLink.cs). Read-only here;
  // Checkpoint / Compare open Strata's own dialog and report window. The status is fetched
  // when the tab is shown and after each checkpoint (not on every solve: it reads git).
  import { onMount } from 'svelte'
  import { strataAvailable, strataStatus } from '../stores/uiState.js'
  import { postToCs } from './ipc.js'
  import StrataAnalysis from './StrataAnalysis.svelte'

  let loading = false
  function refresh() { loading = true; postToCs({ type: 'strata_request' }) }
  onMount(refresh)
  $: if ($strataStatus) loading = false

  $: s = $strataStatus
  $: tone = !s?.verdict ? 'none'
    : s.verdict.startsWith('no changes') ? 'same'
    : s.verdict.startsWith('logic unchanged') ? 'light'
    : s.verdict.startsWith('logic changed') ? 'logic' : 'none'

  let showSummary = false

  function when(iso) {
    const t = Date.parse(iso)
    if (isNaN(t)) return ''
    const m = Math.round((Date.now() - t) / 60000)
    if (m < 1) return 'just now'
    if (m < 60) return `${m} min ago`
    const h = Math.round(m / 60)
    if (h < 24) return `${h} h ago`
    const d = Math.round(h / 24)
    if (d < 14) return `${d} d ago`
    return new Date(t).toLocaleDateString()
  }
</script>

<div class="strata">
  {#if !$strataAvailable}
    <div class="note">Strata is not installed.</div>
  {:else if !s}
    <div class="note">{loading ? 'Reading the history…' : 'No status yet.'}</div>
  {:else if !s.ok}
    <div class="note">{s.message}</div>
  {:else}
    <div class="head">
      <div class="title">
        <span class="def" title={s.path}>{s.definition}</span>
        {#if s.continuesFrom}<span class="cont">continues {s.continuesFrom}</span>{/if}
      </div>
      <div class="actions">
        <button class="primary" on:click={() => postToCs({ type: 'strata_checkpoint' })}
          title="Save the definition and record what changed (Strata asks for a title)">Checkpoint</button>
        <button on:click={() => postToCs({ type: 'strata_compare' })}
          disabled={!s.hasHistory && !s.continuesFrom} title="Full report of the changes since the last checkpoint">Compare</button>
        <button class="icon" on:click={refresh} title="Read the status again" aria-label="Refresh">⟳</button>
      </div>
    </div>

    {#if s.message}
      <div class="note">{s.message}</div>
    {:else}
      <button class="since {tone}" on:click={() => showSummary = !showSummary} title="Show the summary">
        <span class="label">{s.hasHistory || s.continuesFrom ? 'Since the last checkpoint' : 'No checkpoint yet'}</span>
        <span class="verdict">{s.hasRepo || s.continuesFrom ? s.verdict : 'no history: Checkpoint starts one in this folder'}</span>
        {#if s.modified}<span class="unsaved" title="The canvas has unsaved changes">unsaved</span>{/if}
      </button>
      {#if showSummary}<pre class="summary">{s.summary}</pre>{/if}

      {#if s.history?.length}
        <div class="list-head">History</div>
        <ul class="history">
          {#each s.history as h (h.hash)}
            <li>
              <div class="h-title">{h.title}</div>
              <div class="h-meta">
                <span class="h-verdict">{h.verdict}</span>
                <span class="h-when" title={h.date}>{when(h.date)}</span>
                <span class="h-hash">{h.hash}</span>
              </div>
            </li>
          {/each}
        </ul>
      {/if}
    {/if}
    <StrataAnalysis />
  {/if}
</div>

<style>
  .strata { padding: 10px 12px; display: flex; flex-direction: column; gap: 8px; height: 100%; overflow-y: auto; box-sizing: border-box; }
  /* the thin scrollbar of a pane's own content (Pane.svelte .content) */
  .strata::-webkit-scrollbar, .history::-webkit-scrollbar             { width: 4px; }
  .strata::-webkit-scrollbar-track, .history::-webkit-scrollbar-track { background: transparent; }
  .strata::-webkit-scrollbar-thumb, .history::-webkit-scrollbar-thumb { background: var(--grid); border-radius: 2px; }
  .note { font-size: 12px; color: rgba(var(--text-rgb), 0.55); padding: 6px 0; }

  .head { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
  .title { min-width: 0; display: flex; flex-direction: column; }
  .def { font-size: 12px; font-weight: 600; color: rgba(var(--text-rgb), 0.9); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .cont { font-size: 11px; color: rgba(var(--text-rgb), 0.5); }
  .actions { display: flex; gap: 4px; flex-shrink: 0; }
  button {
    font: inherit; font-size: 11px; color: rgba(var(--text-rgb), 0.8);
    background: rgba(var(--text-rgb), 0.07); border: 1px solid var(--edge-tint); border-radius: 4px;
    padding: 3px 8px; cursor: pointer;
  }
  button:hover:not(:disabled) { background: rgba(var(--text-rgb), 0.12); }
  button:disabled { opacity: 0.4; cursor: default; }
  button.primary { background: rgba(var(--accent-rgb), 0.2); border-color: rgba(var(--accent-rgb), 0.45); color: rgba(var(--text-rgb), 0.95); }
  button.primary:hover { background: rgba(var(--accent-rgb), 0.3); }
  button.icon { padding: 3px 6px; }

  .since {
    display: flex; align-items: baseline; gap: 8px; width: 100%; text-align: left;
    padding: 6px 8px; border-left: 3px solid rgba(var(--text-rgb), 0.2);
  }
  .since .label { font-size: 11px; color: rgba(var(--text-rgb), 0.55); flex-shrink: 0; }
  .since .verdict { font-size: 12px; color: rgba(var(--text-rgb), 0.9); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; flex: 1; }
  .since.same  { border-left-color: rgba(var(--text-rgb), 0.25); }
  .since.light { border-left-color: rgba(var(--accent-rgb), 0.5); }
  .since.logic { border-left-color: rgba(var(--accent-rgb), 1); }
  .unsaved { font-size: 10px; padding: 0 5px; border-radius: 3px; background: rgba(var(--text-rgb), 0.1); color: rgba(var(--text-rgb), 0.6); flex-shrink: 0; }
  .summary {
    margin: 0; padding: 6px 8px; font-size: 11px; line-height: 1.45; white-space: pre-wrap;
    color: rgba(var(--text-rgb), 0.8); background: rgba(var(--text-rgb), 0.04); border-radius: 4px;
  }

  .list-head { font-size: 11px; color: rgba(var(--text-rgb), 0.5); margin-top: 4px; }
  /* the list scrolls on its own so the analysis below stays within reach */
  .history { list-style: none; margin: 0; padding: 0; max-height: 170px; overflow-y: auto; flex-shrink: 0; }
  .history li { padding: 6px 0; border-bottom: 1px solid var(--edge-tint); }
  .h-title { font-size: 12px; color: rgba(var(--text-rgb), 0.88); }
  .h-meta { display: flex; gap: 8px; font-size: 11px; color: rgba(var(--text-rgb), 0.5); margin-top: 2px; }
  .h-verdict { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .h-hash { font-family: ui-monospace, Consolas, monospace; }
</style>
