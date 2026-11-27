import { getIPFromIpipnetAPI, getIPInfo } from '@/api/geoip'
import {
  getBilibiliLatencyAPI,
  getCloudflareLatencyAPI,
  getGithubLatencyAPI,
  getGoogleLatencyAPI,
  getTaobaoLatencyAPI,
  getTelegramLatencyAPI,
  getTencentLatencyAPI,
  getYouTubeLatencyAPI,
  LATENCY_URLS,
} from '@/api/latency'
import { IP_INFO_API } from '@/constant'
import { backendSessionGeneration, backendSessionReady } from '@/helper/backendSession'
import {
  captureNetworkDiagnosticsTask,
  captureNetworkExitTask,
  completeNetworkDiagnostic,
  networkExitRevision,
  registerNetworkDiagnostics,
} from '@/helper/networkDiagnostics'
import { i18n } from '@/i18n'
import { autoIPCheck, IPInfoAPI } from '@/store/settings'
import * as ipaddr from 'ipaddr.js'
import pLimit from 'p-limit'
import { onScopeDispose, ref, watch, type Ref } from 'vue'

export type IPDetails = {
  location: string
  organization: string
  asn: string
}
export type IPObservation = {
  ip: string[]
  ipWithPrivacy: string[]
  details: IPDetails
  detailsWithPrivacy: IPDetails
  state: 'idle' | 'loading' | 'ready' | 'failed'
  locationState: 'idle' | 'ready' | 'partial'
  stale?: boolean
}
const emptyDetails = (): IPDetails => ({ location: '', organization: '', asn: '' })
const emptyObservation = (): IPObservation => ({
  ip: [],
  ipWithPrivacy: [],
  details: emptyDetails(),
  detailsWithPrivacy: emptyDetails(),
  state: 'idle',
  locationState: 'idle',
})
export const ipForChina = ref(emptyObservation())
export const ipForGlobal = ref(emptyObservation())
export const isCheckingIPs = ref(false)
let ipQueryId = 0
let ipController: AbortController | undefined
let ipSource = IPInfoAPI.value
type IPOutlet = 'global' | 'ipip'
const ipOutlets = { global: ipForGlobal, ipip: ipForChina }
const ipPages = new Set<Ref<boolean | undefined>>()
const ipRetryDelays = [3_000, 10_000]
const ipRetryAttempts = new Map<IPOutlet, number>()
let ipRetryTimer: ReturnType<typeof setTimeout> | undefined
let ipAutomatic = false
let ipPath = captureNetworkExitTask()
const ipReturnTTL = 10 * 60_000
const ipPending = new Set<IPOutlet>(['global', 'ipip'])
const ipFailed = new Set<IPOutlet>()
const ipSuccessfulAt = new Map<IPOutlet, number>()
let ipRefreshAfter = 0
let ipStartTimer: ReturnType<typeof setTimeout> | undefined
const ipMessage = (
  key: 'getting' | 'networkIPQueryFailed',
  state: IPObservation['state'],
): IPObservation => ({
  ip: [i18n.global.t(key), ''],
  ipWithPrivacy: [i18n.global.t(key), ''],
  details: emptyDetails(),
  detailsWithPrivacy: emptyDetails(),
  state,
  locationState: 'idle',
})
// Services may naturally return either address format; mask without forcing a protocol.
const maskIP = (ip: string) => {
  if (!ipaddr.isValid(ip)) throw new Error('Invalid IP response')
  const address = ipaddr.parse(ip)
  return address.kind() === 'ipv6'
    ? address.toNormalizedString().split(':').slice(0, 4).join(':') + ':****:****:****:****'
    : address.toString().split('.').slice(0, 2).join('.') + '.***.***'
}
const maskLocation = (country: string) => `${country.trim() || '**'} ** ** **`
const maskDetail = (value: string) =>
  value
    .trim()
    .split(/\s+/)
    .map((field, index) => (index === 0 ? field : '**'))
    .join(' ')
const formatASN = (asn: string) => {
  const value = asn.trim()
  if (!value) return ''
  return /^AS/i.test(value) ? `AS${value.slice(2)}` : `AS${value}`
}

export const getIPs = async (
  ids: IPOutlet[] = ['global', 'ipip'],
  options: { automatic?: boolean } = {},
) => {
  if (!ipPath.isCurrent()) invalidateIPExit()
  if (isCheckingIPs.value && ipSource === IPInfoAPI.value) return
  clearIPTimers()
  ipAutomatic = options.automatic === true
  ipController?.abort()
  const controller = new AbortController()
  ipController = controller
  ipSource = IPInfoAPI.value
  const source = ipSource as IP_INFO_API
  const request = ++ipQueryId
  ipPath = captureNetworkExitTask()
  const path = ipPath
  const isCurrent = () => request === ipQueryId && !controller.signal.aborted && path.isCurrent()
  isCheckingIPs.value = true
  for (const id of ids) {
    ipPending.delete(id)
    ipFailed.delete(id)
    if (!ipAutomatic) ipRetryAttempts.delete(id)
    if (ipOutlets[id].value.state === 'ready') ipOutlets[id].value.stale = true
    else ipOutlets[id].value = ipMessage('getting', 'loading')
  }
  try {
    await Promise.all([
      (async () => {
        if (!ids.includes('global')) return
        try {
          // The selected service observes its own request's exit and returns its details together.
          const info = await getIPInfo('', source, controller.signal)
          if (!isCurrent()) return
          const masked = maskIP(info.ip)
          const parts = [info.country, info.region, info.city]
            .filter((part): part is string => typeof part === 'string' && part.trim().length > 0)
            .map((part) => part.trim())
          const location = [...new Set(parts)].join(' ')
          const asn = [formatASN(info.asn), info.asn.trim() ? info.asnOrganization?.trim() : '']
            .filter(Boolean)
            .join(' ')
          ipForGlobal.value = {
            ipWithPrivacy: [location, info.ip],
            ip: [maskLocation(info.country), masked],
            detailsWithPrivacy: { location, organization: info.organization, asn },
            details: {
              location: maskLocation(info.country),
              organization: maskDetail(info.organization),
              asn: maskDetail(asn),
            },
            state: 'ready',
            locationState: info.organization && info.asn && parts.length ? 'ready' : 'partial',
          }
          ipSuccessfulAt.set('global', Date.now())
          ipRetryAttempts.delete('global')
        } catch {
          if (isCurrent()) failIPOutlet('global')
        }
      })(),
      (async () => {
        if (!ids.includes('ipip')) return
        try {
          const res = await getIPFromIpipnetAPI(controller.signal)
          if (!isCurrent()) return
          if (
            !res.data ||
            !Array.isArray(res.data.location) ||
            res.data.location.some((part) => typeof part !== 'string')
          )
            throw new Error('Invalid IP response')
          const masked = maskIP(res.data.ip)
          const rawLocation = res.data.location.map((part) => part.trim())
          const parts = rawLocation.filter(Boolean)
          const hasTailISP = rawLocation.length >= 5 && Boolean(rawLocation.at(-1))
          const locationParts = (hasTailISP ? rawLocation.slice(0, -1) : rawLocation).filter(
            Boolean,
          )
          const organization = hasTailISP ? (rawLocation.at(-1) ?? '') : ''
          const locationText = locationParts.join(' ')
          const maskedCountry = maskLocation(res.data.location[0] ?? '')
          ipForChina.value = {
            ipWithPrivacy: [parts.join(' '), res.data.ip],
            details: {
              location: maskedCountry,
              organization: maskDetail(organization),
              asn: '',
            },
            detailsWithPrivacy: {
              location: locationText,
              organization,
              asn: '',
            },
            ip: [maskedCountry, masked],
            state: 'ready',
            locationState: parts.length > 1 ? 'ready' : 'partial',
          }
          ipSuccessfulAt.set('ipip', Date.now())
          ipRetryAttempts.delete('ipip')
        } catch {
          if (isCurrent()) failIPOutlet('ipip')
        }
      })(),
    ])
  } finally {
    if (request === ipQueryId && !controller.signal.aborted) {
      if (!path.isCurrent()) invalidateIPExit()
      else {
        isCheckingIPs.value = false
        ipController = undefined
      }
    }
  }
}

// Shared ownership keeps source changes and in-flight results independent of page lifetime.
watch(
  IPInfoAPI,
  () => {
    const observed = [ipForChina, ipForGlobal].some((item) => item.value.state !== 'idle')
    const manual = !ipAutomatic
    resetIPChecks()
    if (observed && manual) void getIPs()
  },
  { flush: 'sync' },
)

export const LATENCY_ROUNDS = 5
type LatencyTarget = {
  id: string
  name: string
  region: 'domestic' | 'international'
  url: string
  ref: Ref<number[]>
  checking: Ref<boolean>
  started: Ref<boolean>
  progress: Ref<number[] | undefined>
  attempt: Ref<number>
  api: (signal?: AbortSignal) => Promise<number>
}
export const latencyTargets: LatencyTarget[] = [
  {
    id: 'bilibili',
    name: 'Bilibili',
    region: 'domestic',
    url: LATENCY_URLS.bilibili,
    ref: ref([]),
    api: getBilibiliLatencyAPI,
  },
  {
    id: 'tencent',
    name: 'Tencent',
    region: 'domestic',
    url: LATENCY_URLS.tencent,
    ref: ref([]),
    api: getTencentLatencyAPI,
  },
  {
    id: 'taobao',
    name: 'Taobao',
    region: 'domestic',
    url: LATENCY_URLS.taobao,
    ref: ref([]),
    api: getTaobaoLatencyAPI,
  },
  {
    id: 'github',
    name: 'GitHub',
    region: 'international',
    url: LATENCY_URLS.github,
    ref: ref([]),
    api: getGithubLatencyAPI,
  },
  {
    id: 'cloudflare',
    name: 'Cloudflare',
    region: 'international',
    url: LATENCY_URLS.cloudflare,
    ref: ref([]),
    api: getCloudflareLatencyAPI,
  },
  {
    id: 'google',
    name: 'Google',
    region: 'international',
    url: LATENCY_URLS.google,
    ref: ref([]),
    api: getGoogleLatencyAPI,
  },
  {
    id: 'telegram',
    name: 'Telegram',
    region: 'international',
    url: LATENCY_URLS.telegram,
    ref: ref([]),
    api: getTelegramLatencyAPI,
  },
  {
    id: 'youtube',
    name: 'YouTube',
    region: 'international',
    url: LATENCY_URLS.youtube,
    ref: ref([]),
    api: getYouTubeLatencyAPI,
  },
].map((target) => ({
  ...target,
  checking: ref(false),
  started: ref(false),
  progress: ref<number[]>(),
  attempt: ref(0),
})) as LatencyTarget[]
export const isTestingLatency = ref(false)
// Share the same limit across automatic, single-target and whole-card checks.
const limitLatency = pLimit(4)
type LatencyTask = {
  promise: Promise<void>
  controller: AbortController
  isCurrent: () => boolean
}
const latencyTasks = new Map<string, LatencyTask>()
const resetLatency = () => {
  for (const task of latencyTasks.values()) task.controller.abort()
  latencyTasks.clear()
  isTestingLatency.value = false
  for (const target of latencyTargets) {
    target.ref.value = []
    target.checking.value = false
    target.started.value = false
    target.progress.value = undefined
  }
}
export const getLatency = (targetIds?: string[]): Promise<void> => {
  const targets = latencyTargets.filter((target) => !targetIds || targetIds.includes(target.id))
  return Promise.all(
    targets.map((target) => {
      const existing = latencyTasks.get(target.id)
      if (existing?.isCurrent()) return existing.promise
      existing?.controller.abort()
      const token = captureNetworkDiagnosticsTask('latency', [target.id])
      const controller = new AbortController()
      const current: LatencyTask = {
        promise: Promise.resolve(),
        controller,
        isCurrent: () => token.isCurrent() && !controller.signal.aborted,
      }
      latencyTasks.set(target.id, current)
      target.checking.value = true
      target.started.value = false
      target.progress.value = []
      target.attempt.value++
      isTestingLatency.value = true
      const hadResult = target.ref.value.length > 0
      current.promise = limitLatency(async () => {
        const samples: number[] = []
        try {
          // A queued task may have been cancelled or superseded before its slot opens.
          if (!current.isCurrent()) return
          target.started.value = true
          for (let i = 0; i < LATENCY_ROUNDS; i++) {
            if (!current.isCurrent()) return
            let result = 0
            try {
              result = await target.api(controller.signal)
            } catch {
              /* Failed round: zero. */
            }
            if (!current.isCurrent()) return
            samples.push(Number.isFinite(result) ? Math.max(0, Math.round(result)) : 0)
            target.progress.value = [...samples]
            if (!hadResult) target.ref.value = [...samples]
          }
          target.ref.value = samples
          completeNetworkDiagnostic(
            'latency',
            {
              id: target.id,
              samples,
              testedAt: Date.now(),
            },
            samples.some((sample) => sample > 0),
          )
        } finally {
          if (latencyTasks.get(target.id) === current) {
            latencyTasks.delete(target.id)
            target.checking.value = false
            target.started.value = false
            if (!current.isCurrent()) target.progress.value = undefined
            isTestingLatency.value = latencyTasks.size > 0
          }
        }
      })
      return current.promise
    }),
  ).then(() => undefined)
}
registerNetworkDiagnostics('latency', {
  ids: latencyTargets.map((target) => target.id),
  reset: resetLatency,
  restore: (entry) => {
    if ('samples' in entry) {
      const target = latencyTargets.find((target) => target.id === entry.id)
      if (target) {
        target.ref.value = [...entry.samples]
        target.progress.value = undefined
      }
    }
  },
  run: getLatency,
})

const clearIPTimers = () => {
  clearTimeout(ipRetryTimer)
  ipRetryTimer = undefined
  clearTimeout(ipStartTimer)
  ipStartTimer = undefined
}
const invalidateIPExit = () => {
  clearIPTimers()
  ipRetryAttempts.clear()
  ipPath = captureNetworkExitTask()
  ipQueryId++
  ipController?.abort()
  ipController = undefined
  isCheckingIPs.value = false
  ipFailed.clear()
  ipSuccessfulAt.clear()
  for (const id of Object.keys(ipOutlets) as IPOutlet[]) {
    ipPending.add(id)
    if (ipOutlets[id].value.state === 'ready') ipOutlets[id].value.stale = true
    else ipOutlets[id].value = emptyObservation()
  }
  // Coalesce bursts of outlet changes; session/source resets start idle immediately.
  ipRefreshAfter = Date.now() + 300
}
export const resetIPChecks = () => {
  invalidateIPExit()
  ipRefreshAfter = 0
  ipForChina.value = emptyObservation()
  ipForGlobal.value = emptyObservation()
}
const failIPOutlet = (id: IPOutlet) => {
  ipFailed.add(id)
  // Keep a usable last success even if refreshing the current exit fails.
  if (ipOutlets[id].value.state !== 'ready')
    ipOutlets[id].value = ipMessage('networkIPQueryFailed', 'failed')
}
const eligibleIPPage = () =>
  autoIPCheck.value &&
  backendSessionReady.value &&
  document.visibilityState !== 'hidden' &&
  [...ipPages].some((active) => active.value !== false)
const scheduleIPChecks = () => {
  if (!ipPath.isCurrent()) invalidateIPExit()
  if (!eligibleIPPage()) {
    clearIPTimers()
    return
  }
  if (isCheckingIPs.value) return
  const ids = [...ipPending]
  if (ids.length) {
    const delay = ipRefreshAfter - Date.now()
    if (delay > 0) {
      if (ipStartTimer === undefined)
        ipStartTimer = setTimeout(() => {
          ipStartTimer = undefined
          scheduleIPChecks()
        }, delay)
      return
    }
    void getIPs(ids, { automatic: true })
    return
  }
  const candidates = [...ipFailed].filter(
    (id) => (ipRetryAttempts.get(id) ?? 0) < ipRetryDelays.length,
  )
  if (!candidates.length || ipRetryTimer !== undefined) return
  const stage = Math.min(...candidates.map((id) => ipRetryAttempts.get(id) ?? 0))
  const retryIds = candidates.filter((id) => (ipRetryAttempts.get(id) ?? 0) === stage)
  ipRetryTimer = setTimeout(() => {
    ipRetryTimer = undefined
    if (!eligibleIPPage()) return
    if (!ipPath.isCurrent()) {
      invalidateIPExit()
      scheduleIPChecks()
      return
    }
    for (const id of retryIds) ipRetryAttempts.set(id, stage + 1)
    void getIPs(retryIds, { automatic: true })
  }, ipRetryDelays[stage])
}
const resumeIPChecks = () => {
  if (!ipPath.isCurrent()) invalidateIPExit()
  // Expiry is checked only on returning to an eligible page, never by a TTL timer
  // or by result/loading/settings watchers. Failed refreshes keep their retry budget.
  if (eligibleIPPage() && !isCheckingIPs.value) {
    for (const [id, testedAt] of ipSuccessfulAt) {
      if (!ipFailed.has(id) && Date.now() - testedAt >= ipReturnTTL) ipPending.add(id)
    }
  }
  scheduleIPChecks()
}

// Page ownership controls only automatic starts and retry timers. Requests and their
// bounded retry budget survive remounts; successful observations stay reusable.
export const useIPChecks = (active: Ref<boolean | undefined>) => {
  ipPages.add(active)
  if (ipPages.size === 1) {
    document.addEventListener('visibilitychange', resumeIPChecks)
    window.addEventListener('focus', resumeIPChecks)
  }
  const stop = watch(active, resumeIPChecks, { immediate: true, flush: 'post' })
  onScopeDispose(() => {
    stop()
    ipPages.delete(active)
    if (!ipPages.size) {
      document.removeEventListener('visibilitychange', resumeIPChecks)
      window.removeEventListener('focus', resumeIPChecks)
    }
    scheduleIPChecks()
  })
}

watch([backendSessionGeneration, backendSessionReady], resetIPChecks, { flush: 'sync' })
watch(
  networkExitRevision,
  () => {
    if (!ipPath.isCurrent()) invalidateIPExit()
  },
  { flush: 'sync' },
)
watch(
  [ipForChina, ipForGlobal, isCheckingIPs, autoIPCheck, backendSessionReady, networkExitRevision],
  scheduleIPChecks,
  { flush: 'post' },
)
