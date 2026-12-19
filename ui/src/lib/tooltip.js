// One styled tooltip for the whole app, in place of the browser's own `title`
// popup (which can't be styled). Every element keeps writing a plain `title`;
// on hover the text moves to `data-tip` so the native popup never shows, and
// this draws its own after a short delay.
//
// The element carries data-vp-overlay, so a native viewport underneath is cut
// out for it like for menus (see ViewportHost.svelte).

const DELAY_MS = 450
const GAP = 6
const MARGIN = 6

export function installTooltips() {
  const tip = document.createElement('div')
  tip.setAttribute('data-vp-overlay', '')
  tip.style.cssText = [
    'position: fixed', 'z-index: 10000', 'display: none', 'pointer-events: none',
    'max-width: 280px', 'padding: 5px 8px', 'border-radius: 5px',
    'background: var(--menu-bg)', 'color: var(--text)',
    'border: 1px solid rgba(var(--text-rgb), 0.14)',
    'box-shadow: 0 4px 14px rgba(0, 0, 0, 0.28)',
    'font-size: 11px', 'line-height: 1.45', 'white-space: pre-line',
  ].join('; ')
  document.body.appendChild(tip)

  let target = null
  let timer = null

  // Takes over the element's title. '' (Svelte cleared it) drops the old text.
  function claim(el) {
    if (el.hasAttribute('title')) {
      const t = el.getAttribute('title')
      el.removeAttribute('title')
      if (t) el.setAttribute('data-tip', t)
      else el.removeAttribute('data-tip')
    }
    return el.getAttribute('data-tip')
  }

  function hide() {
    clearTimeout(timer)
    timer = null
    target = null
    tip.style.display = 'none'
  }

  function show() {
    if (!target || !target.isConnected) return hide()
    const text = claim(target)
    if (!text) return hide()
    // "a  ·  b" hints read better as one line each in a narrow box.
    tip.textContent = text.split(/\s+·\s+/).join('\n')
    tip.style.display = 'block'
    const r = target.getBoundingClientRect()
    const w = tip.offsetWidth, h = tip.offsetHeight
    let x = r.left + r.width / 2 - w / 2
    x = Math.max(MARGIN, Math.min(x, window.innerWidth - w - MARGIN))
    let y = r.bottom + GAP
    if (y + h > window.innerHeight - MARGIN) y = r.top - GAP - h
    tip.style.left = Math.round(x) + 'px'
    tip.style.top = Math.round(Math.max(MARGIN, y)) + 'px'
  }

  function onOver(e) {
    const el = e.target instanceof Element ? e.target.closest('[title], [data-tip]') : null
    if (el === target) return
    hide()
    if (!el || !claim(el)) return
    target = el
    timer = setTimeout(show, DELAY_MS)
  }
  function onOut(e) {
    if (target && !(e.relatedTarget instanceof Node && target.contains(e.relatedTarget))) hide()
  }

  document.addEventListener('mouseover', onOver, true)
  document.addEventListener('mouseout', onOut, true)
  document.addEventListener('pointerdown', hide, true)
  document.addEventListener('keydown', hide, true)
  document.addEventListener('wheel', hide, { capture: true, passive: true })
  window.addEventListener('blur', hide)

  return () => {
    hide()
    document.removeEventListener('mouseover', onOver, true)
    document.removeEventListener('mouseout', onOut, true)
    document.removeEventListener('pointerdown', hide, true)
    document.removeEventListener('keydown', hide, true)
    document.removeEventListener('wheel', hide, { capture: true })
    window.removeEventListener('blur', hide)
    tip.remove()
  }
}
