import { getPublicIPInfo, type IPInfo } from '@/api/geoip'
import { configs } from '@/assembly/config'
import { proxyGroupList, proxyMap } from '@/assembly/proxies/state'
import { GLOBAL, IP_INFO_API } from '@/constant'
import {
  hostState,
  testManagedRouting,
  type RoutingProbeItem,
  type RoutingProbeItemStatus,
} from '@/desktop/hostBridge'
import { autoConnectionCheck, autoIPCheck, IPInfoAPI } from '@/store/settings'
import pLimit from 'p-limit'
import { computed, reactive, ref, watch } from 'vue'
import {
  LATENCY_CONCURRENCY,
  LATENCY_SAMPLE_COUNT,
  LATENCY_SAMPLE_INTERVAL_MS,
  LATENCY_SAMPLE_TIMEOUT_MS,
  LATENCY_TARGETS,
  ROUTING_TARGETS,
  type LatencyTargetConfig,
} from './targets'

export interface LatencySample {
  ok: boolean
  ms: number | null
}

export interface LatencyTargetState {
  id: string
  status: 'idle' | 'ok' | 'failed'
  testing: boolean
  started: boolean
  attempt: number
  medianMs: number | null
  samples: LatencySample[]
  progress: LatencySample[] | undefined
  updatedAt: number | null
}

export interface RoutingTargetState {
  id: string
  status: 'idle' | RoutingProbeItemStatus
  testing: boolean
  outbound: string
  chain: string[]
  rule: string
  detail: string
  updatedAt: number | null
}

export interface ExitIpChannelState {
  status: 'idle' | 'ok' | 'error'
  loading: boolean
  service: IP_INFO_API
  info: IPInfo | null
  error: string
  updatedAt: number | null
}

const createInitialLatencyMap = (): Record<string, LatencyTargetState> =>
  Object.fromEntries(
    LATENCY_TARGETS.map((target) => [
      target.id,
      {
        id: target.id,
        status: 'idle' as const,
        testing: false,
        started: false,
        attempt: 0,
        medianMs: null,
        samples: [],
        progress: undefined,
        updatedAt: null,
      },
    ]),
  )

const createInitialRoutingMap = (): Record<string, RoutingTargetState> =>
  Object.fromEntries(
    ROUTING_TARGETS.map((target) => [
      target.id,
      {
        id: target.id,
        status: 'idle' as const,
        testing: false,
        outbound: '',
        chain: [],
        rule: '',
        detail: '',
        updatedAt: null,
      },
    ]),
  )

export const latencyStates = reactive<Record<string, LatencyTargetState>>(createInitialLatencyMap())
export const routingStates = reactive<Record<string, RoutingTargetState>>(createInitialRoutingMap())
export const routingOverallStatus = ref<RoutingProbeItemStatus | null>(null)

export const exitIpState = reactive<{
  domestic: ExitIpChannelState
  international: ExitIpChannelState
  privacyMasked: boolean
}>({
  domestic: {
    status: 'idle',
    loading: false,
    service: IP_INFO_API.IPIP,
    info: null,
    error: '',
    updatedAt: null,
  },
  international: {
    status: 'idle',
    loading: false,
    service: IPInfoAPI.value,
    info: null,
    error: '',
    updatedAt: null,
  },
  privacyMasked: true,
})

const EXIT_IP_AUTO_RETRY_DELAY_MS = 3_000
const PATH_CHANGE_DEBOUNCE_MS = 300
const ROUTING_MIN_FEEDBACK_MS = 250

let latencyAutoDone = false
let routingAutoDone = false
let exitIpAutoDone = false

const latencyRunControllers = new Map<string, AbortController>()
let routingBatchSeq = 0
let domesticIpSeq = 0
let internationalIpSeq = 0
let corePageVisible = false
let activeDiagnosticsTab: 'latency' | 'routing' = 'latency'
let lastObservedEpoch = hostState.runtimeEpoch
let lastObservedPathSignature = ''
let internationalApiChanged = false
let domesticAutoRetried = false
let internationalAutoRetried = false
let domesticRetryTimer: ReturnType<typeof setTimeout> | undefined
let internationalRetryTimer: ReturnType<typeof setTimeout> | undefined
let pathRefreshTimer: ReturnType<typeof setTimeout> | undefined

export const isCoreApiReady = computed(
  () => hostState.coreStatus === 'running' && hostState.apiStatus === 'ready',
)

export const isLatencyAnyTesting = computed(() =>
  LATENCY_TARGETS.some((t) => latencyStates[t.id]?.testing),
)

export const isRoutingAnyTesting = computed(() =>
  ROUTING_TARGETS.some((t) => routingStates[t.id]?.testing),
)

export const isExitIpAnyLoading = computed(
  () => exitIpState.domestic.loading || exitIpState.international.loading,
)

const calculateMedian = (values: number[]): number | null => {
  if (values.length === 0) return null
  const sorted = [...values].sort((a, b) => a - b)
  const mid = Math.floor(sorted.length / 2)
  if (sorted.length % 2 === 1) {
    return Math.round(sorted[mid])
  }
  return Math.round((sorted[mid - 1] + sorted[mid]) / 2)
}

const waitWithSignal = (ms: number, signal: AbortSignal): Promise<void> =>
  new Promise((resolve) => {
    if (signal.aborted || ms <= 0) {
      resolve()
      return
    }
    const onAbort = () => {
      clearTimeout(timer)
      resolve()
    }
    const timer = setTimeout(() => {
      signal.removeEventListener('abort', onAbort)
      resolve()
    }, ms)
    signal.addEventListener('abort', onAbort, { once: true })
  })

const sampleSingleFetch = async (
  url: string,
  parentSignal: AbortSignal,
): Promise<LatencySample> => {
  const controller = new AbortController()
  const onParentAbort = () => controller.abort()
  parentSignal.addEventListener('abort', onParentAbort, { once: true })
  const timer = setTimeout(() => controller.abort(), LATENCY_SAMPLE_TIMEOUT_MS)

  const sep = url.includes('?') ? '&' : '?'
  const probeUrl = `${url}${sep}_t=${Date.now()}_${Math.random().toString(36).slice(2, 7)}`
  const start = performance.now()

  try {
    await fetch(probeUrl, {
      method: 'GET',
      mode: 'no-cors',
      cache: 'no-store',
      credentials: 'omit',
      referrerPolicy: 'no-referrer',
      signal: controller.signal,
    })
    const elapsed = Math.max(1, Math.round(performance.now() - start))
    return { ok: true, ms: elapsed }
  } catch {
    return { ok: false, ms: null }
  } finally {
    clearTimeout(timer)
    parentSignal.removeEventListener('abort', onParentAbort)
  }
}

const runLatencyTarget = async (target: LatencyTargetConfig, epochAtStart: number) => {
  const prev = latencyRunControllers.get(target.id)
  prev?.abort()

  const controller = new AbortController()
  latencyRunControllers.set(target.id, controller)

  const state = latencyStates[target.id]
  state.testing = true
  state.started = true
  state.attempt += 1
  state.progress = []

  const samples: LatencySample[] = []
  try {
    for (let i = 0; i < LATENCY_SAMPLE_COUNT; i++) {
      if (controller.signal.aborted || hostState.runtimeEpoch !== epochAtStart) {
        return
      }
      const sample = await sampleSingleFetch(target.url, controller.signal)
      if (controller.signal.aborted || hostState.runtimeEpoch !== epochAtStart) {
        return
      }
      samples.push(sample)
      state.progress = [...samples]
      if (i + 1 < LATENCY_SAMPLE_COUNT) {
        await waitWithSignal(LATENCY_SAMPLE_INTERVAL_MS, controller.signal)
      }
    }

    const okValues = samples.filter((s) => s.ok && s.ms !== null).map((s) => s.ms as number)
    const median = calculateMedian(okValues)

    state.samples = samples
    state.medianMs = median
    state.status = median !== null ? 'ok' : 'failed'
    state.updatedAt = Date.now()
  } finally {
    if (latencyRunControllers.get(target.id) === controller) {
      latencyRunControllers.delete(target.id)
      state.testing = false
      state.started = false
      state.progress = undefined
    }
  }
}

export const runLatencyTest = async (targetIds?: string[], manual = true) => {
  if (!isCoreApiReady.value) return

  if (!manual && latencyAutoDone) {
    return
  }

  const selected =
    targetIds && targetIds.length > 0
      ? LATENCY_TARGETS.filter((t) => targetIds.includes(t.id))
      : [...LATENCY_TARGETS]

  if (selected.length === 0) return

  if (!targetIds || targetIds.length === 0) {
    latencyAutoDone = true
  }

  // Mark all queued targets as testing (waiting until concurrency slot starts them).
  for (const target of selected) {
    latencyStates[target.id].testing = true
    latencyStates[target.id].started = false
  }

  const epochAtStart = hostState.runtimeEpoch
  const limit = pLimit(LATENCY_CONCURRENCY)
  try {
    await Promise.all(selected.map((target) => limit(() => runLatencyTarget(target, epochAtStart))))
  } finally {
    if (hostState.runtimeEpoch === epochAtStart) {
      for (const target of selected) {
        if (!latencyRunControllers.has(target.id)) {
          latencyStates[target.id].testing = false
          latencyStates[target.id].started = false
        }
      }
    }
  }
}

const applyRoutingItem = (item: RoutingProbeItem, timestamp: number) => {
  const state = routingStates[item.id]
  if (!state) return
  if (item.status === 'cancelled' || item.status === 'staleEpoch') {
    return
  }

  state.status = item.status
  state.outbound = item.outbound ?? ''
  state.chain = Array.isArray(item.chain) ? [...item.chain] : []
  state.rule = item.rule ?? ''
  state.detail = item.detail ?? ''
  state.updatedAt = timestamp
}

export const runRoutingTest = async (targetIds?: string[], manual = true) => {
  if (!isCoreApiReady.value) return

  if (!manual && routingAutoDone) {
    return
  }

  const selected =
    targetIds && targetIds.length > 0
      ? ROUTING_TARGETS.filter((t) => targetIds.includes(t.id))
      : [...ROUTING_TARGETS]

  if (selected.length === 0) return

  if (!targetIds || targetIds.length === 0) {
    routingAutoDone = true
  }

  const seq = ++routingBatchSeq
  const epochAtStart = hostState.runtimeEpoch
  const selectedIds = new Set(selected.map((t) => t.id))
  const startedAt = performance.now()

  // Host RoutingProbe cancels any previous in-flight batch; clear stale testing flags
  // from superseded targets so none can get stuck disabled.
  for (const target of ROUTING_TARGETS) {
    routingStates[target.id].testing = selectedIds.has(target.id)
  }

  try {
    const response = await testManagedRouting(
      targetIds && targetIds.length > 0 ? selected.map((t) => t.id) : undefined,
      epochAtStart,
    )

    if (seq !== routingBatchSeq || hostState.runtimeEpoch !== epochAtStart) {
      return
    }

    const remaining = ROUTING_MIN_FEEDBACK_MS - (performance.now() - startedAt)
    if (remaining > 0) {
      await new Promise((resolve) => setTimeout(resolve, remaining))
      if (seq !== routingBatchSeq || hostState.runtimeEpoch !== epochAtStart) {
        return
      }
    }

    if (!response.ok || !response.routing) {
      const ts = Date.now()
      for (const target of selected) {
        routingStates[target.id].status = 'unconfirmed'
        routingStates[target.id].detail = response.errorCode ?? 'host_error'
        routingStates[target.id].updatedAt = ts
      }
      return
    }

    const payload = response.routing
    if (payload.runtimeEpoch !== epochAtStart || payload.overallStatus === 'staleEpoch') {
      return
    }

    if (payload.overallStatus === 'cancelled') {
      return
    }

    routingOverallStatus.value = payload.overallStatus ?? null
    const ts = Date.now()
    for (const item of payload.results) {
      applyRoutingItem(item, ts)
    }
  } finally {
    if (seq === routingBatchSeq) {
      for (const target of selected) {
        routingStates[target.id].testing = false
      }
    }
  }
}

const clearChannelRetryTimer = (kind: 'domestic' | 'international', resetBudget: boolean) => {
  if (kind === 'domestic') {
    if (domesticRetryTimer !== undefined) {
      clearTimeout(domesticRetryTimer)
      domesticRetryTimer = undefined
    }
    if (resetBudget) domesticAutoRetried = false
  } else {
    if (internationalRetryTimer !== undefined) {
      clearTimeout(internationalRetryTimer)
      internationalRetryTimer = undefined
    }
    if (resetBudget) internationalAutoRetried = false
  }
}

const clearAllExitIpRetryTimers = (resetBudget: boolean) => {
  clearChannelRetryTimer('domestic', resetBudget)
  clearChannelRetryTimer('international', resetBudget)
}

const getEffectiveInternationalApi = () =>
  IPInfoAPI.value === IP_INFO_API.IPWHOIS ? IP_INFO_API.IPWHOIS : IP_INFO_API.IPSB

const scheduleExitIpAutoRetry = (kind: 'domestic' | 'international', epochAtStart: number) => {
  const alreadyRetried = kind === 'domestic' ? domesticAutoRetried : internationalAutoRetried
  if (alreadyRetried) return

  clearChannelRetryTimer(kind, false)
  if (kind === 'domestic') domesticAutoRetried = true
  else internationalAutoRetried = true

  const timer = setTimeout(() => {
    if (kind === 'domestic') domesticRetryTimer = undefined
    else internationalRetryTimer = undefined

    if (
      hostState.runtimeEpoch !== epochAtStart ||
      !corePageVisible ||
      !isCoreApiReady.value ||
      !autoIPCheck.value
    ) {
      return
    }
    if (typeof document !== 'undefined' && document.visibilityState === 'hidden') return

    const api = kind === 'domestic' ? IP_INFO_API.IPIP : getEffectiveInternationalApi()
    void fetchExitIpChannel(kind, api, epochAtStart, false)
  }, EXIT_IP_AUTO_RETRY_DELAY_MS)

  if (kind === 'domestic') domesticRetryTimer = timer
  else internationalRetryTimer = timer
}

const fetchExitIpChannel = async (
  kind: 'domestic' | 'international',
  api: IP_INFO_API,
  epochAtStart: number,
  allowAutoRetry = false,
) => {
  const channel = exitIpState[kind]
  const seq = kind === 'domestic' ? ++domesticIpSeq : ++internationalIpSeq
  const isCurrent = () =>
    (kind === 'domestic' ? domesticIpSeq : internationalIpSeq) === seq &&
    hostState.runtimeEpoch === epochAtStart

  clearChannelRetryTimer(kind, false)
  channel.loading = true
  channel.service = api

  try {
    const info = await getPublicIPInfo(api)
    if (!isCurrent()) {
      return
    }
    channel.info = info
    channel.status = 'ok'
    channel.error = ''
    channel.updatedAt = Date.now()
    if (kind === 'domestic') domesticAutoRetried = false
    else internationalAutoRetried = false
  } catch (err) {
    if (!isCurrent()) {
      return
    }
    channel.status = 'error'
    channel.error = err instanceof Error ? err.message : String(err)
    if (allowAutoRetry) {
      scheduleExitIpAutoRetry(kind, epochAtStart)
    }
  } finally {
    if (isCurrent()) {
      channel.loading = false
    }
  }
}

export const runExitIpCheck = async (manual = true) => {
  if (!isCoreApiReady.value) return

  if (!manual && exitIpAutoDone) {
    if (internationalApiChanged) {
      internationalApiChanged = false
      clearChannelRetryTimer('international', true)
      await fetchExitIpChannel(
        'international',
        getEffectiveInternationalApi(),
        hostState.runtimeEpoch,
        true,
      )
    }
    return
  }

  exitIpAutoDone = true
  internationalApiChanged = false
  clearAllExitIpRetryTimers(true)

  const epochAtStart = hostState.runtimeEpoch
  const intlService = getEffectiveInternationalApi()

  await Promise.all([
    fetchExitIpChannel('domestic', IP_INFO_API.IPIP, epochAtStart, !manual),
    fetchExitIpChannel('international', intlService, epochAtStart, !manual),
  ])
}

export const toggleExitIpPrivacy = () => {
  exitIpState.privacyMasked = !exitIpState.privacyMasked
}

export const resetDiagnosticsForEpochChange = () => {
  if (pathRefreshTimer !== undefined) {
    clearTimeout(pathRefreshTimer)
    pathRefreshTimer = undefined
  }
  clearAllExitIpRetryTimers(true)

  for (const controller of latencyRunControllers.values()) {
    controller.abort()
  }
  latencyRunControllers.clear()
  routingBatchSeq++
  domesticIpSeq++
  internationalIpSeq++

  latencyAutoDone = false
  routingAutoDone = false
  exitIpAutoDone = false
  lastObservedPathSignature = ''
  internationalApiChanged = false
  routingOverallStatus.value = null

  for (const target of LATENCY_TARGETS) {
    Object.assign(latencyStates[target.id], {
      status: 'idle',
      testing: false,
      started: false,
      attempt: 0,
      medianMs: null,
      samples: [],
      progress: undefined,
      updatedAt: null,
    })
  }

  for (const target of ROUTING_TARGETS) {
    Object.assign(routingStates[target.id], {
      status: 'idle',
      testing: false,
      outbound: '',
      chain: [],
      rule: '',
      detail: '',
      updatedAt: null,
    })
  }

  Object.assign(exitIpState.domestic, {
    status: 'idle',
    loading: false,
    service: IP_INFO_API.IPIP,
    info: null,
    error: '',
    updatedAt: null,
  })
  Object.assign(exitIpState.international, {
    status: 'idle',
    loading: false,
    service: getEffectiveInternationalApi(),
    info: null,
    error: '',
    updatedAt: null,
  })
}

export const triggerAutoDiagnosticsIfEligible = () => {
  if (!corePageVisible || !isCoreApiReady.value) return
  if (typeof document !== 'undefined' && document.visibilityState === 'hidden') return

  if (autoConnectionCheck.value) {
    if (activeDiagnosticsTab === 'latency') {
      void runLatencyTest(undefined, false)
    } else {
      void runRoutingTest(undefined, false)
    }
  }

  if (autoIPCheck.value) {
    void runExitIpCheck(false)
  } else if (internationalApiChanged && exitIpState.international.status !== 'idle') {
    internationalApiChanged = false
    clearChannelRetryTimer('international', true)
    void fetchExitIpChannel(
      'international',
      getEffectiveInternationalApi(),
      hostState.runtimeEpoch,
      false,
    )
  }
}

export const setCoreDiagnosticsVisible = (visible: boolean) => {
  corePageVisible = visible
  if (visible) {
    triggerAutoDiagnosticsIfEligible()
  }
}

export const setCoreDiagnosticsTab = (tab: 'latency' | 'routing') => {
  activeDiagnosticsTab = tab
  if (corePageVisible) {
    triggerAutoDiagnosticsIfEligible()
  }
}

const invalidateRoutingAndExitIp = () => {
  clearAllExitIpRetryTimers(true)
  routingAutoDone = false
  exitIpAutoDone = false

  if (pathRefreshTimer !== undefined) {
    clearTimeout(pathRefreshTimer)
    pathRefreshTimer = undefined
  }

  if (!corePageVisible || !isCoreApiReady.value) return
  pathRefreshTimer = setTimeout(() => {
    pathRefreshTimer = undefined
    triggerAutoDiagnosticsIfEligible()
  }, PATH_CHANGE_DEBOUNCE_MS)
}

const networkPathSignature = computed(() => {
  if (!isCoreApiReady.value) return ''
  const mode = configs.value?.mode ?? ''
  const proxies = proxyMap.value
  const proxyKeys = Object.keys(proxies)
  if (!mode || proxyKeys.length === 0) return ''

  const groupNames = new Set(proxyGroupList.value)
  if (proxies[GLOBAL]) groupNames.add(GLOBAL)

  const selections = [...groupNames]
    .sort()
    .map((name) => `${name}=${proxies[name]?.now ?? ''}`)
    .join(',')
  const tun = configs.value?.tun?.enable ? '1' : '0'
  return `mode=${mode}|tun=${tun}|${selections}`
})

watch(networkPathSignature, (next) => {
  if (!next) {
    lastObservedPathSignature = ''
    return
  }
  if (!lastObservedPathSignature) {
    lastObservedPathSignature = next
    return
  }
  if (next !== lastObservedPathSignature) {
    lastObservedPathSignature = next
    invalidateRoutingAndExitIp()
  }
})

if (typeof window !== 'undefined') {
  window.addEventListener('online', () => {
    if (isCoreApiReady.value) {
      invalidateRoutingAndExitIp()
    }
  })
}

watch(
  () => hostState.runtimeEpoch,
  (nextEpoch) => {
    if (nextEpoch !== lastObservedEpoch) {
      lastObservedEpoch = nextEpoch
      resetDiagnosticsForEpochChange()
      if (isCoreApiReady.value) {
        triggerAutoDiagnosticsIfEligible()
      }
    }
  },
)

watch(isCoreApiReady, (ready) => {
  if (ready) {
    triggerAutoDiagnosticsIfEligible()
  }
})

watch(IPInfoAPI, () => {
  const effective = getEffectiveInternationalApi()
  exitIpState.international.service = effective
  clearChannelRetryTimer('international', true)
  internationalApiChanged = true

  if (
    corePageVisible &&
    isCoreApiReady.value &&
    (autoIPCheck.value || exitIpState.international.status !== 'idle')
  ) {
    internationalApiChanged = false
    void fetchExitIpChannel('international', effective, hostState.runtimeEpoch, autoIPCheck.value)
  }
})
