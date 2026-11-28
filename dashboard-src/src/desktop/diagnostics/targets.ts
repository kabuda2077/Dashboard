export type DiagnosticsRegion = 'domestic' | 'international'

export interface LatencyTargetConfig {
  id: string
  label: string
  region: DiagnosticsRegion
  url: string
}

export interface RoutingTargetConfig {
  id: string
  label: string
  region: DiagnosticsRegion
  host: string
}

export const LATENCY_TARGETS: readonly LatencyTargetConfig[] = [
  {
    id: 'bilibili',
    label: 'Bilibili',
    region: 'domestic',
    url: 'https://www.bilibili.com/robots.txt',
  },
  {
    id: 'tencent',
    label: 'Tencent',
    region: 'domestic',
    url: 'https://www.qq.com/robots.txt',
  },
  {
    id: 'taobao',
    label: 'Taobao',
    region: 'domestic',
    url: 'https://www.taobao.com/robots.txt',
  },
  {
    id: 'github',
    label: 'GitHub',
    region: 'international',
    url: 'https://github.com/robots.txt',
  },
  {
    id: 'cloudflare',
    label: 'Cloudflare',
    region: 'international',
    url: 'https://cp.cloudflare.com/generate_204',
  },
  {
    id: 'google',
    label: 'Google',
    region: 'international',
    url: 'https://www.google.com/generate_204',
  },
  {
    id: 'telegram',
    label: 'Telegram',
    region: 'international',
    url: 'https://telegram.org/robots.txt',
  },
  {
    id: 'youtube',
    label: 'YouTube',
    region: 'international',
    url: 'https://www.youtube.com/generate_204',
  },
] as const

export const ROUTING_TARGETS: readonly RoutingTargetConfig[] = [
  {
    id: 'alibaba',
    label: 'Alibaba',
    region: 'domestic',
    host: 'www.aliyun.com',
  },
  {
    id: 'bilibili',
    label: 'Bilibili',
    region: 'domestic',
    host: 'www.bilibili.com',
  },
  {
    id: 'youtube',
    label: 'YouTube',
    region: 'international',
    host: 'www.youtube.com',
  },
  {
    id: 'google',
    label: 'Google',
    region: 'international',
    host: 'www.google.com',
  },
  {
    id: 'telegram',
    label: 'Telegram',
    region: 'international',
    host: 'telegram.org',
  },
  {
    id: 'cloudflare',
    label: 'Cloudflare',
    region: 'international',
    host: 'www.cloudflare.com',
  },
  {
    id: 'chatgpt',
    label: 'ChatGPT',
    region: 'international',
    host: 'chatgpt.com',
  },
  {
    id: 'github',
    label: 'GitHub',
    region: 'international',
    host: 'github.com',
  },
] as const

export const LATENCY_SAMPLE_COUNT = 5
export const LATENCY_CONCURRENCY = 4
export const LATENCY_SAMPLE_TIMEOUT_MS = 4_000

export const LATENCY_AUTO_COOLDOWN_MS = 5 * 60 * 1000
export const ROUTING_AUTO_DEBOUNCE_MS = 30 * 1000
export const EXIT_IP_AUTO_COOLDOWN_MS = 10 * 60 * 1000
