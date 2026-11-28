import { HostBridgeError, type CommandResult } from '@/composables/hostBridge'
import { showNotification } from '@/helper/notification'
import { i18n } from '@/i18n'

export type HostNoticeSeverity = 'info' | 'warning' | 'error' | 'success'
export type HostNoticePayload =
  string | Pick<CommandResult, 'code' | 'message'> | { code?: string; message?: string }

// Dedicated codes whose translated copy already explains the full user-facing reason;
// raw diagnostic details stay in host logs rather than being appended to the UI toast.
const SELF_EXPLANATORY_CODES = new Set([
  'autostartElevationCancelled',
  'autostartOwnershipMismatch',
  'autostartSchedulerTimeout',
  'preferencesFlushPending',
])

const translateResultCode = (code: string | undefined): string | undefined => {
  if (!code || code === 'notice') return undefined
  const key = `desktop.result.${code}`
  return i18n.global.te(key) ? i18n.global.t(key) : undefined
}

const joinSummaryAndDetail = (summary: string, detail: string): string => {
  const separator = String(i18n.global.locale.value).startsWith('zh') ? '：' : ': '
  return `${summary}${separator}${detail}`
}

export const formatHostNotice = (payload: HostNoticePayload): string => {
  if (typeof payload === 'string') {
    const trimmed = payload.trim()
    if (!trimmed) return ''
    return translateResultCode(trimmed) ?? payload
  }

  const code = payload.code?.trim()
  const detail = payload.message?.trim()
  const translated = translateResultCode(code)

  if (translated) {
    if (!detail || SELF_EXPLANATORY_CODES.has(code!)) return translated
    if (detail === translated) return translated
    return joinSummaryAndDetail(translated, detail)
  }

  return detail || code || ''
}

export const formatHostError = (error: unknown): string => {
  if (error instanceof HostBridgeError) {
    return formatHostNotice({ code: error.code, message: error.detail })
  }
  if (error instanceof Error) {
    return formatHostNotice(error.message)
  }
  return formatHostNotice(String(error))
}

const noticeKeyFor = (payload: HostNoticePayload, content: string): string => {
  if (typeof payload === 'string') return `core-host-${payload}`
  return `core-host-${payload.code || content}`
}

export const showHostNotice = (
  payload: HostNoticePayload,
  severity: HostNoticeSeverity = 'info',
) => {
  const content = formatHostNotice(payload)
  if (!content) return
  showNotification({ content, key: noticeKeyFor(payload, content), type: `alert-${severity}` })
}
