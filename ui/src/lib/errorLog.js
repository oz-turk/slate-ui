// An uncaught error can leave the UI dead with nothing on screen to say why,
// and the console is out of reach inside the host window. Every error is sent
// to the host, which appends it to a log file (see "js_error" in
// SlateWindow.cs); the most recent host messages go with it as context.
//
// Imported first in main.js, so it is listening before the app mounts.
const t0 = performance.now()
const stamp = () => Math.round(performance.now() - t0)

const trace = []    // recent host message types, oldest first
const errors = []

function report(kind, message, stack) {
  const entry = {
    type: 'js_error',
    kind,
    message: String(message).slice(0, 500),
    stack: String(stack || '').slice(0, 2000),
    at: stamp(),
    trace: trace.slice(-30),
  }
  errors.push(entry)
  if (errors.length > 50) return    // an error loop must not flood the host
  try { window.chrome?.webview?.postMessage(entry) } catch { /* no host */ }
}

window.addEventListener('error', e =>
  report('error', e.message, e.error?.stack || `${e.filename}:${e.lineno}:${e.colno}`))
window.addEventListener('unhandledrejection', e =>
  report('rejection', e.reason?.message ?? e.reason, e.reason?.stack))

const consoleError = console.error
console.error = (...args) => {
  report('console', args.map(a => a?.message ?? String(a)).join(' '), args.find(a => a?.stack)?.stack)
  consoleError.apply(console, args)
}

window.chrome?.webview?.addEventListener('message', e => {
  let type = e.data?.type
  if (!type && typeof e.data === 'string') type = e.data.match(/"type":"([^"]+)"/)?.[1]
  trace.push(`${stamp()} ${type ?? '?'}`)
  if (trace.length > 60) trace.shift()
})

window.__slateDiag = { errors, trace }
