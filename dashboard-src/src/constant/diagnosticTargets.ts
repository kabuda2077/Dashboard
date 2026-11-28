export type DiagnosticRegion = 'domestic' | 'international'

export type LatencyTargetDefinition = {
  readonly id: LatencyTargetId
  readonly name: string
  readonly region: DiagnosticRegion
  readonly url: string
}

export type RoutingTargetDefinition = {
  readonly id: RoutingTargetId
  readonly name: string
  readonly region: DiagnosticRegion
  readonly url: string
}

export const LATENCY_TARGET_DEFINITIONS = [
  {
    id: 'bilibili',
    name: 'Bilibili',
    region: 'domestic',
    url: 'https://www.bilibili.com/robots.txt',
  },
  {
    id: 'tencent',
    name: 'Tencent',
    region: 'domestic',
    url: 'https://www.qq.com/robots.txt',
  },
  {
    id: 'taobao',
    name: 'Taobao',
    region: 'domestic',
    url: 'https://www.taobao.com/robots.txt',
  },
  {
    id: 'github',
    name: 'GitHub',
    region: 'international',
    url: 'https://github.com/robots.txt',
  },
  {
    id: 'cloudflare',
    name: 'Cloudflare',
    region: 'international',
    url: 'https://cp.cloudflare.com/generate_204',
  },
  {
    id: 'google',
    name: 'Google',
    region: 'international',
    url: 'https://www.google.com/generate_204',
  },
  {
    id: 'telegram',
    name: 'Telegram',
    region: 'international',
    url: 'https://telegram.org/robots.txt',
  },
  {
    id: 'youtube',
    name: 'YouTube',
    region: 'international',
    url: 'https://www.youtube.com/generate_204',
  },
] as const

export const ROUTING_TARGET_DEFINITIONS = [
  {
    id: 'alibaba',
    name: 'Alibaba',
    region: 'domestic',
    url: 'https://www.aliyun.com/robots.txt',
  },
  {
    id: 'bilibili',
    name: 'Bilibili',
    region: 'domestic',
    url: 'https://www.bilibili.com/robots.txt',
  },
  {
    id: 'youtube',
    name: 'YouTube',
    region: 'international',
    url: 'https://www.youtube.com/robots.txt',
  },
  {
    id: 'google',
    name: 'Google',
    region: 'international',
    url: 'https://www.google.com/robots.txt',
  },
  {
    id: 'telegram',
    name: 'Telegram',
    region: 'international',
    url: 'https://telegram.org/robots.txt',
  },
  {
    id: 'cloudflare',
    name: 'Cloudflare',
    region: 'international',
    url: 'https://www.cloudflare.com/cdn-cgi/trace',
  },
  {
    id: 'chatgpt',
    name: 'ChatGPT',
    region: 'international',
    url: 'https://chatgpt.com/robots.txt',
  },
  {
    id: 'github',
    name: 'GitHub',
    region: 'international',
    url: 'https://github.com/robots.txt',
  },
] as const

export type LatencyTargetId = (typeof LATENCY_TARGET_DEFINITIONS)[number]['id']
export type RoutingTargetId = (typeof ROUTING_TARGET_DEFINITIONS)[number]['id']

export const LATENCY_TARGET_IDS: readonly LatencyTargetId[] = LATENCY_TARGET_DEFINITIONS.map(
  ({ id }) => id,
)
export const ROUTING_TARGET_IDS: readonly RoutingTargetId[] = ROUTING_TARGET_DEFINITIONS.map(
  ({ id }) => id,
)
