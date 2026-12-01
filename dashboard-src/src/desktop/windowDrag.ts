import { hostState, postWindowCommand } from './hostBridge'

const RESIZE_BORDER = 6
const DBLCLICK_WINDOW_MS = 350
const DBLCLICK_MAX_DELTA_PX = 6

const RESIZE_CURSORS: Record<string, string> = {
  topLeft: 'nwse-resize',
  bottomRight: 'nwse-resize',
  topRight: 'nesw-resize',
  bottomLeft: 'nesw-resize',
  left: 'ew-resize',
  right: 'ew-resize',
  top: 'ns-resize',
  bottom: 'ns-resize',
}

const NO_DRAG_SELECTOR = [
  'button',
  'a',
  'input',
  'select',
  'textarea',
  'label',
  'summary',
  '[role="button"]',
  '[role="tab"]',
  '[role="combobox"]',
  '[role="listbox"]',
  '[role="option"]',
  '[role="menuitem"]',
  '[role="menuitemradio"]',
  '[role="switch"]',
  '[contenteditable="true"]',
  '[data-no-drag]',
  '.desktop-window-controls',
  '.floating-menu-panel',
  '.modal-box',
].join(', ')

const getResizeEdge = (event: MouseEvent): string | null => {
  if (hostState.windowMaximized) return null
  const left = event.clientX <= RESIZE_BORDER
  const right = window.innerWidth - event.clientX <= RESIZE_BORDER
  const top = event.clientY <= RESIZE_BORDER
  const bottom = window.innerHeight - event.clientY <= RESIZE_BORDER
  if (top && left) return 'topLeft'
  if (top && right) return 'topRight'
  if (bottom && left) return 'bottomLeft'
  if (bottom && right) return 'bottomRight'
  if (left) return 'left'
  if (right) return 'right'
  if (top) return 'top'
  if (bottom) return 'bottom'
  return null
}

const canDragFromTarget = (target: EventTarget | null): boolean => {
  if (!(target instanceof Element)) return false
  if (!target.closest('[data-window-drag]')) return false
  return !target.closest(NO_DRAG_SELECTOR)
}

export const attachDesktopWindowChrome = (): (() => void) => {
  let lastClickAt = 0
  let lastX = 0
  let lastY = 0
  let lastScreenX = 0
  let lastScreenY = 0

  const onWindowMouseMove = (event: MouseEvent) => {
    const edge = getResizeEdge(event)
    document.documentElement.style.cursor = edge ? RESIZE_CURSORS[edge] : ''
  }

  const onWindowMouseDown = (event: MouseEvent) => {
    if (event.button !== 0) return

    const edge = getResizeEdge(event)
    if (edge) {
      event.preventDefault()
      postWindowCommand('windowResize', edge)
      return
    }

    if (!canDragFromTarget(event.target)) return

    const now = performance.now()
    const isDoubleClick =
      event.detail === 2 ||
      (now - lastClickAt <= DBLCLICK_WINDOW_MS &&
        Math.hypot(event.clientX - lastX, event.clientY - lastY) <= DBLCLICK_MAX_DELTA_PX &&
        window.screenX === lastScreenX &&
        window.screenY === lastScreenY)

    event.preventDefault()

    if (isDoubleClick) {
      lastClickAt = 0
      postWindowCommand('windowToggleMaximize')
      return
    }

    lastClickAt = now
    lastX = event.clientX
    lastY = event.clientY
    lastScreenX = window.screenX
    lastScreenY = window.screenY
    postWindowCommand('windowDrag')
  }

  window.addEventListener('mousemove', onWindowMouseMove, true)
  window.addEventListener('mousedown', onWindowMouseDown, true)

  return () => {
    window.removeEventListener('mousemove', onWindowMouseMove, true)
    window.removeEventListener('mousedown', onWindowMouseDown, true)
    document.documentElement.style.cursor = ''
  }
}
