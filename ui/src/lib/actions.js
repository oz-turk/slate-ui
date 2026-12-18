// Svelte action shared by every popup/menu that closes itself on an outside
// click or Escape (ContextMenu, SettingsPanel, ColourPickerPopup). Listens in
// the pointerdown CAPTURE phase so it fires before whatever click opened the
// popup — important for a popup opened by the same kind of pointerdown event
// it's now listening for.
//
// params.exclude (optional CSS selector) lets an always-visible toggle button
// live outside the popup's own DOM without the click that reopens it being
// read as an outside click that closes it first.
// Keeps a position:fixed menu/popup inside the window, whatever its real
// size turns out to be. Every opener places its popup from a guessed height
// (items * 24, POPUP_H, ...); when the guess was short, or the window is
// smaller than the popup, the bottom rows ended up past the window edge with
// nothing to scroll. Here the rendered box is measured instead: its height is
// capped to the window, it scrolls when capped, and it is nudged back inside.
//
// The parameter is only a re-run trigger: pass the position the component
// puts in its style attribute (Svelte rewrites that attribute when x/y
// change, which drops the top/left written here).
const FIT_MARGIN = 8
export function fitViewport(node, _position) {
  function fit() {
    // A max-height from the component's own CSS (Scenes: 320px) still wins
    // when it is the smaller one.
    node.style.maxHeight = ''
    const cssMax = parseFloat(getComputedStyle(node).maxHeight)
    const availH = window.innerHeight - 2 * FIT_MARGIN
    node.style.maxHeight = (cssMax < availH ? cssMax : availH) + 'px'
    if (node.scrollHeight > node.clientHeight + 1) node.style.overflowY = 'auto'
    const r = node.getBoundingClientRect()
    const top = Math.max(FIT_MARGIN, Math.min(r.top, window.innerHeight - FIT_MARGIN - r.height))
    if (Math.abs(top - r.top) > 0.5) node.style.top = top + 'px'
    // Right-anchored popups (style.right) are left alone horizontally.
    if (node.style.left) {
      const left = Math.max(FIT_MARGIN, Math.min(r.left, window.innerWidth - FIT_MARGIN - r.width))
      if (Math.abs(left - r.left) > 0.5) node.style.left = left + 'px'
    }
  }
  fit()
  // Content that changes size after opening (colour picker tabs, a list that
  // fills in) and a window resize both need the same pass again.
  const ro = new ResizeObserver(fit)
  ro.observe(node)
  window.addEventListener('resize', fit)
  return {
    update() { fit() },
    destroy() {
      ro.disconnect()
      window.removeEventListener('resize', fit)
    }
  }
}

export function clickOutside(node, { onClose, exclude } = {}) {
  function onPointerDown(e) {
    if (exclude && e.target.closest(exclude)) return
    if (!node.contains(e.target)) onClose()
  }
  function onKeydown(e) {
    if (e.key === 'Escape') onClose()
  }
  window.addEventListener('pointerdown', onPointerDown, true)
  window.addEventListener('keydown', onKeydown)
  return {
    destroy() {
      window.removeEventListener('pointerdown', onPointerDown, true)
      window.removeEventListener('keydown', onKeydown)
    }
  }
}
