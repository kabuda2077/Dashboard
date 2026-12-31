export type DiagnosticsRegion = 'domestic' | 'international' | 'none'

export interface DiagnosticsPreset {
  id: string
  label: string
  region: Exclude<DiagnosticsRegion, 'none'>
  url: string
  host: string
}

export interface LatencyTargetConfig {
  id: string
  label: string
  region: DiagnosticsRegion
  url: string
  presetId?: string
}

export interface RoutingTargetConfig {
  id: string
  label: string
  region: DiagnosticsRegion
  host: string
  presetId?: string
}

export const DIAGNOSTICS_MIN_TARGETS = 1
export const DIAGNOSTICS_MAX_TARGETS = 8
export const DIAGNOSTICS_MAX_LABEL_LENGTH = 32
export const DIAGNOSTICS_MAX_ID_LENGTH = 64

export const LATENCY_TARGETS_STORAGE_KEY = 'config/desktop-diagnostics-latency-targets'
export const ROUTING_TARGETS_STORAGE_KEY = 'config/desktop-diagnostics-routing-targets'

export const DIAGNOSTICS_PRESETS: readonly DiagnosticsPreset[] = [
  // Domestic
  {
    id: 'bilibili',
    label: 'Bilibili',
    region: 'domestic',
    url: 'https://www.bilibili.com/robots.txt',
    host: 'www.bilibili.com',
  },
  {
    id: 'tencent',
    label: 'Tencent',
    region: 'domestic',
    url: 'https://www.qq.com/robots.txt',
    host: 'www.qq.com',
  },
  {
    id: 'taobao',
    label: 'Taobao',
    region: 'domestic',
    url: 'https://www.taobao.com/robots.txt',
    host: 'www.taobao.com',
  },
  {
    id: 'alibaba',
    label: 'Alibaba',
    region: 'domestic',
    url: 'https://www.aliyun.com/robots.txt',
    host: 'www.aliyun.com',
  },
  {
    id: 'baidu',
    label: 'Baidu',
    region: 'domestic',
    url: 'https://www.baidu.com/robots.txt',
    host: 'www.baidu.com',
  },
  {
    id: 'netease',
    label: 'NetEase',
    region: 'domestic',
    url: 'https://www.163.com/robots.txt',
    host: 'www.163.com',
  },
  {
    id: 'douyin',
    label: 'Douyin',
    region: 'domestic',
    url: 'https://www.douyin.com/robots.txt',
    host: 'www.douyin.com',
  },
  // International
  {
    id: 'google',
    label: 'Google',
    region: 'international',
    url: 'https://www.google.com/generate_204',
    host: 'www.google.com',
  },
  {
    id: 'youtube',
    label: 'YouTube',
    region: 'international',
    url: 'https://www.youtube.com/generate_204',
    host: 'www.youtube.com',
  },
  {
    id: 'github',
    label: 'GitHub',
    region: 'international',
    url: 'https://github.com/robots.txt',
    host: 'github.com',
  },
  {
    id: 'cloudflare',
    label: 'Cloudflare',
    region: 'international',
    url: 'https://cp.cloudflare.com/generate_204',
    host: 'www.cloudflare.com',
  },
  {
    id: 'telegram',
    label: 'Telegram',
    region: 'international',
    url: 'https://telegram.org/robots.txt',
    host: 'telegram.org',
  },
  {
    id: 'chatgpt',
    label: 'ChatGPT',
    region: 'international',
    url: 'https://chatgpt.com/robots.txt',
    host: 'chatgpt.com',
  },
  {
    id: 'claude',
    label: 'Claude',
    region: 'international',
    url: 'https://claude.ai/robots.txt',
    host: 'claude.ai',
  },
  {
    id: 'gemini',
    label: 'Gemini',
    region: 'international',
    url: 'https://gemini.google.com/robots.txt',
    host: 'gemini.google.com',
  },
  {
    id: 'x',
    label: 'X',
    region: 'international',
    url: 'https://x.com/robots.txt',
    host: 'x.com',
  },
  {
    id: 'netflix',
    label: 'Netflix',
    region: 'international',
    url: 'https://www.netflix.com/robots.txt',
    host: 'www.netflix.com',
  },
  {
    id: 'spotify',
    label: 'Spotify',
    region: 'international',
    url: 'https://open.spotify.com/robots.txt',
    host: 'open.spotify.com',
  },
  {
    id: 'discord',
    label: 'Discord',
    region: 'international',
    url: 'https://discord.com/robots.txt',
    host: 'discord.com',
  },
  {
    id: 'steam',
    label: 'Steam',
    region: 'international',
    url: 'https://store.steampowered.com/robots.txt',
    host: 'store.steampowered.com',
  },
] as const

export const PRESET_BY_ID: Readonly<Record<string, DiagnosticsPreset>> = Object.fromEntries(
  DIAGNOSTICS_PRESETS.map((preset) => [preset.id, preset]),
)

const DEFAULT_LATENCY_IDS = [
  'bilibili',
  'tencent',
  'taobao',
  'github',
  'cloudflare',
  'google',
  'telegram',
  'youtube',
] as const

const DEFAULT_ROUTING_IDS = [
  'alibaba',
  'bilibili',
  'youtube',
  'google',
  'telegram',
  'cloudflare',
  'chatgpt',
  'github',
] as const

export const createPresetLatencyTarget = (presetId: string): LatencyTargetConfig => {
  const preset = PRESET_BY_ID[presetId]
  if (!preset) {
    throw new Error(`Unknown diagnostics preset: ${presetId}`)
  }
  return {
    id: preset.id,
    label: preset.label,
    region: preset.region,
    url: preset.url,
    presetId: preset.id,
  }
}

export const createPresetRoutingTarget = (presetId: string): RoutingTargetConfig => {
  const preset = PRESET_BY_ID[presetId]
  if (!preset) {
    throw new Error(`Unknown diagnostics preset: ${presetId}`)
  }
  return {
    id: preset.id,
    label: preset.label,
    region: preset.region,
    host: preset.host,
    presetId: preset.id,
  }
}

export const getDefaultLatencyTargets = (): LatencyTargetConfig[] =>
  DEFAULT_LATENCY_IDS.map((id) => createPresetLatencyTarget(id))

export const getDefaultRoutingTargets = (): RoutingTargetConfig[] =>
  DEFAULT_ROUTING_IDS.map((id) => createPresetRoutingTarget(id))

const normalizeRegion = (value: unknown): DiagnosticsRegion => {
  if (value === 'domestic' || value === 'international' || value === 'none') {
    return value
  }
  return 'none'
}

export const normalizeLatencyUrl = (raw: string): string => {
  const trimmed = raw.trim()
  if (!trimmed) return ''
  if (/^[a-zA-Z][a-zA-Z0-9+.-]*:\/\//.test(trimmed)) {
    return trimmed
  }
  return `https://${trimmed}`
}

export const isValidLatencyUrl = (raw: string): boolean => {
  const normalized = normalizeLatencyUrl(raw)
  if (!normalized || /\s/.test(normalized)) return false
  try {
    const parsed = new URL(normalized)
    return (parsed.protocol === 'http:' || parsed.protocol === 'https:') && Boolean(parsed.hostname)
  } catch {
    return false
  }
}

const DNS_LABEL_RE = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/

export const normalizeRoutingHost = (raw: string): string => {
  const trimmed = raw.trim()
  if (!trimmed) return ''

  const withScheme = /^[a-zA-Z][a-zA-Z0-9+.-]*:\/\//.test(trimmed) ? trimmed : `https://${trimmed}`
  try {
    const parsed = new URL(withScheme)
    if (parsed.hostname) {
      return parsed.hostname.replace(/\.+$/, '').toLowerCase()
    }
  } catch {
    // Fall through to raw cleanup for validation to reject.
  }

  return trimmed.replace(/\.+$/, '').toLowerCase()
}

export const isValidRoutingHost = (raw: string): boolean => {
  const host = normalizeRoutingHost(raw)
  if (!host || host.length > 253) return false
  if (host === 'localhost' || host.endsWith('.localhost')) return false
  const labels = host.split('.')
  if (labels.length < 2) return false
  return labels.every((label) => DNS_LABEL_RE.test(label))
}

export const createCustomTargetId = (prefix: 'lat' | 'rt'): string =>
  `${prefix}_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 6)}`

const sanitizeTargetId = (
  rawId: unknown,
  fallbackPrefix: 'lat' | 'rt',
  used: Set<string>,
): string => {
  const candidate = typeof rawId === 'string' ? rawId.trim() : ''
  if (
    candidate.length > 0 &&
    candidate.length <= DIAGNOSTICS_MAX_ID_LENGTH &&
    !used.has(candidate)
  ) {
    used.add(candidate)
    return candidate
  }

  let next = createCustomTargetId(fallbackPrefix)
  while (used.has(next)) {
    next = createCustomTargetId(fallbackPrefix)
  }
  used.add(next)
  return next
}

export const sanitizeLatencyTargets = (items: unknown): LatencyTargetConfig[] | null => {
  if (!Array.isArray(items)) return null
  const result: LatencyTargetConfig[] = []
  const usedIds = new Set<string>()

  for (const raw of items) {
    if (result.length >= DIAGNOSTICS_MAX_TARGETS) break
    if (!raw || typeof raw !== 'object') continue
    const rec = raw as Record<string, unknown>
    const label =
      typeof rec.label === 'string' ? rec.label.trim().slice(0, DIAGNOSTICS_MAX_LABEL_LENGTH) : ''
    const url = typeof rec.url === 'string' ? normalizeLatencyUrl(rec.url) : ''
    if (!label || !isValidLatencyUrl(url)) continue

    const presetId =
      typeof rec.presetId === 'string' && PRESET_BY_ID[rec.presetId] ? rec.presetId : undefined
    result.push({
      id: sanitizeTargetId(rec.id, 'lat', usedIds),
      label,
      region: normalizeRegion(rec.region),
      url,
      ...(presetId ? { presetId } : {}),
    })
  }

  return result.length >= DIAGNOSTICS_MIN_TARGETS ? result : null
}

export const sanitizeRoutingTargets = (items: unknown): RoutingTargetConfig[] | null => {
  if (!Array.isArray(items)) return null
  const result: RoutingTargetConfig[] = []
  const usedIds = new Set<string>()

  for (const raw of items) {
    if (result.length >= DIAGNOSTICS_MAX_TARGETS) break
    if (!raw || typeof raw !== 'object') continue
    const rec = raw as Record<string, unknown>
    const label =
      typeof rec.label === 'string' ? rec.label.trim().slice(0, DIAGNOSTICS_MAX_LABEL_LENGTH) : ''
    const host = typeof rec.host === 'string' ? normalizeRoutingHost(rec.host) : ''
    if (!label || !isValidRoutingHost(host)) continue

    const presetId =
      typeof rec.presetId === 'string' && PRESET_BY_ID[rec.presetId] ? rec.presetId : undefined
    result.push({
      id: sanitizeTargetId(rec.id, 'rt', usedIds),
      label,
      region: normalizeRegion(rec.region),
      host,
      ...(presetId ? { presetId } : {}),
    })
  }

  return result.length >= DIAGNOSTICS_MIN_TARGETS ? result : null
}

export const loadLatencyTargets = (): LatencyTargetConfig[] => {
  if (typeof localStorage === 'undefined') return getDefaultLatencyTargets()
  try {
    const raw = localStorage.getItem(LATENCY_TARGETS_STORAGE_KEY)
    if (!raw) return getDefaultLatencyTargets()
    const parsed = sanitizeLatencyTargets(JSON.parse(raw))
    return parsed ?? getDefaultLatencyTargets()
  } catch {
    return getDefaultLatencyTargets()
  }
}

export const loadRoutingTargets = (): RoutingTargetConfig[] => {
  if (typeof localStorage === 'undefined') return getDefaultRoutingTargets()
  try {
    const raw = localStorage.getItem(ROUTING_TARGETS_STORAGE_KEY)
    if (!raw) return getDefaultRoutingTargets()
    const parsed = sanitizeRoutingTargets(JSON.parse(raw))
    return parsed ?? getDefaultRoutingTargets()
  } catch {
    return getDefaultRoutingTargets()
  }
}

export const saveLatencyTargetsToStorage = (targets: LatencyTargetConfig[]) => {
  if (typeof localStorage === 'undefined') return
  localStorage.setItem(LATENCY_TARGETS_STORAGE_KEY, JSON.stringify(targets))
}

export const saveRoutingTargetsToStorage = (targets: RoutingTargetConfig[]) => {
  if (typeof localStorage === 'undefined') return
  localStorage.setItem(ROUTING_TARGETS_STORAGE_KEY, JSON.stringify(targets))
}

export const LATENCY_SAMPLE_COUNT = 5
export const LATENCY_CONCURRENCY = 4
export const LATENCY_SAMPLE_TIMEOUT_MS = 4_000
export const LATENCY_SAMPLE_INTERVAL_MS = 150
