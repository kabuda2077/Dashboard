import {
  commandHost,
  hasHostBridge,
  hostState,
  type NetworkDiagnostics,
  type RoutingProbeResult,
} from '@/composables/hostBridge'
import { backendSessionGeneration, backendSessionReady } from '@/helper/backendSession'
import { computed, onScopeDispose, readonly, ref, watch, type Ref } from 'vue'

export type DiagnosticsKind = 'latency' | 'routing'
type LatencyEntry = NetworkDiagnostics['latency'][number]
type RoutingEntry = NetworkDiagnostics['routing'][number]
type Entry = LatencyEntry | RoutingEntry
export type DiagnosticsRunOptions = { shouldStart?: () => boolean }
type Adapter = {
  ids: string[]
  reset: () => void
  restore: (entry: Entry) => void
  run: (ids: string[], options: DiagnosticsRunOptions) => Promise<void>
}
const adapters = new Map<DiagnosticsKind, Adapter>()
const knownIds: Record<DiagnosticsKind, string[]> = {
  latency: [
    'bilibili',
    'tencent',
    'taobao',
    'github',
    'cloudflare',
    'google',
    'telegram',
    'youtube',
  ],
  routing: [
    'alibaba',
    'bilibili',
    'youtube',
    'google',
    'telegram',
    'cloudflare',
    'chatgpt',
    'github',
  ],
}
const records = {
  latency: new Map<string, LatencyEntry>(),
  routing: new Map<string, RoutingEntry>(),
}
const completed = { latency: new Map<string, number>(), routing: new Map<string, number>() }
// A cache GET may fill untouched rows, but cannot replace a task's display or result.
const touched = { latency: new Set<string>(), routing: new Set<string>() }
const retryAfter = { latency: new Map<string, number>(), routing: new Map<string, number>() }
const pages = new Set<{ kind: DiagnosticsKind; active: Ref<boolean | undefined> }>()
const MAX_AGE = 5 * 60_000
const ROUTING_AUTO_INTERVAL = 30_000
const exitGeneration = ref(0)
export const networkExitRevision = readonly(exitGeneration)
const contextGeneration = ref(0)
let session = 0
let pathGeneration = 0
let pathKey = ''
let contextReady = false
let contextStarted = false
let autoLatency = true
let hydrated = false
let cacheInvalidated = false
let readinessInvalidated = false
let hydrating: Promise<void> | undefined
const refreshTimers: Partial<Record<DiagnosticsKind, ReturnType<typeof setTimeout>>> = {}
let routingNotBefore = 0
let saveTimer: ReturnType<typeof setTimeout> | undefined
let savedSnapshot = ''
let listening = false

export const registerNetworkDiagnostics = (kind: DiagnosticsKind, adapter: Adapter) => {
  adapters.set(kind, adapter)
  for (const entry of records[kind].values()) adapter.restore(entry)
}

// Tasks outlive pages. Routing follows path changes; latency is an observation
// retained until its session changes. Neither uses the exit-IP refresh generation.
export const captureNetworkDiagnosticsTask = (kind?: DiagnosticsKind, ids: string[] = []) => {
  const capturedSession = session
  const capturedPath = pathGeneration
  if (kind) for (const id of ids) touched[kind].add(id)
  return {
    isCurrent: () =>
      capturedSession === session && (kind === 'latency' || capturedPath === pathGeneration),
  }
}
// Called at the actual host-command dispatch, after any routing queue wait.
export const noteRoutingProbeStarted = () => {
  routingNotBefore = Date.now() + ROUTING_AUTO_INTERVAL
}
export const deferAutomaticRouting = () => {
  if (Date.now() >= routingNotBefore) return false
  scheduleRefresh(['routing'])
  return true
}
export const captureNetworkExitTask = () => {
  const capturedSession = session
  const capturedExit = exitGeneration.value
  return { isCurrent: () => capturedSession === session && capturedExit === exitGeneration.value }
}
const generationFor = (kind: DiagnosticsKind) => (kind === 'latency' ? session : pathGeneration)
export const completeNetworkDiagnostic = (
  kind: DiagnosticsKind,
  entry: Entry,
  success: boolean,
) => {
  touched[kind].add(entry.id)
  if (kind === 'latency') records.latency.set(entry.id, entry as LatencyEntry)
  else records.routing.set(entry.id, entry as RoutingEntry)
  completed[kind].set(entry.id, generationFor(kind))
  if (success) retryAfter[kind].delete(entry.id)
  else retryAfter[kind].set(entry.id, Date.now() + 30_000)
  scheduleSave()
}

const visible = () => document.visibilityState !== 'hidden'
const active = (kind: DiagnosticsKind) =>
  visible() && [...pages].some((page) => page.kind === kind && page.active.value !== false)
const scheduleRefresh = (kinds: DiagnosticsKind[] = ['latency', 'routing']) => {
  for (const kind of kinds) {
    clearTimeout(refreshTimers[kind])
    delete refreshTimers[kind]
    if (!contextReady || !backendSessionReady.value || !active(kind)) continue
    void hydrate()
    const delay = kind === 'routing' ? Math.max(300, routingNotBefore - Date.now()) : 300
    refreshTimers[kind] = setTimeout(() => {
      delete refreshTimers[kind]
      refreshVisible(kind)
    }, delay)
  }
}
export const markNetworkDiagnosticsDirty = (change: 'routing' | 'exit' = 'routing') => {
  cacheInvalidated = true
  pathGeneration++
  if (change === 'exit') exitGeneration.value++
  retryAfter.routing.clear()
  scheduleSave()
  scheduleRefresh(['routing'])
}

const snapshot = (): NetworkDiagnostics => ({
  pathKey,
  // Persist old display values too; freshness belongs to each row, including
  // invalidations (such as rule writes) that do not change the fingerprint.
  latency: [...records.latency.values()].map((entry) => ({
    ...entry,
    invalidated: completed.latency.get(entry.id) !== generationFor('latency'),
  })),
  routing: [...records.routing.values()].map((entry) => ({
    ...entry,
    invalidated: completed.routing.get(entry.id) !== generationFor('routing'),
  })),
})
const scheduleSave = () => {
  clearTimeout(saveTimer)
  if (!hasHostBridge || !contextReady || !hydrated || !backendSessionReady.value) return
  const capturedSession = session
  saveTimer = setTimeout(() => {
    saveTimer = undefined
    if (capturedSession !== session || !backendSessionReady.value || !contextReady) return
    const networkDiagnostics = snapshot()
    const serialized = JSON.stringify(networkDiagnostics)
    if (serialized === savedSnapshot) return
    const { coreType, runtimeEpoch } = hostState.value
    if (!coreType || runtimeEpoch === undefined) return
    savedSnapshot = serialized
    void commandHost({
      type: 'setNetworkDiagnostics',
      coreType,
      expectedRuntimeEpoch: runtimeEpoch,
      networkDiagnostics,
    })
      .then((result) => {
        if (capturedSession === session && result.status !== 'completed') savedSnapshot = ''
      })
      .catch(() => {
        if (capturedSession === session) savedSnapshot = ''
      })
  }, 400)
}

export const validRoutingProbeResult = (value: unknown): value is RoutingProbeResult => {
  if (!value || typeof value !== 'object') return false
  const result = value as RoutingProbeResult
  if (!['matched', 'unconfirmed', 'unavailable', 'failed'].includes(result.status)) return false
  if (result.reason !== undefined && typeof result.reason !== 'string') return false
  if (result.status !== 'matched') return true
  return result.direct === true
    ? result.node === undefined
    : result.direct === false && typeof result.node === 'string' && !!result.node.trim()
}
const validTime = (time: number) => Number.isFinite(time) && time > 0 && time <= Date.now()
const restore = (cache: NetworkDiagnostics, sameGeneration: boolean) => {
  if (typeof cache.pathKey !== 'string' || cache.pathKey.length > 65536) return
  if (!Array.isArray(cache.latency) || !Array.isArray(cache.routing)) return
  if (cache.latency.length > 8 || cache.routing.length > 8) return
  const samePath = sameGeneration && !cacheInvalidated && cache.pathKey === pathKey
  for (const kind of ['latency', 'routing'] as const) {
    const seen = new Set<string>()
    for (const entry of cache[kind]) {
      if (!entry || !knownIds[kind].includes(entry.id) || seen.has(entry.id)) continue
      seen.add(entry.id)
      const protectedTarget = touched[kind].has(entry.id)
      if (!validTime(entry.testedAt) || (protectedTarget && records[kind].has(entry.id))) continue
      if (entry.invalidated !== undefined && typeof entry.invalidated !== 'boolean') continue
      if (kind === 'latency') {
        const samples = (entry as LatencyEntry).samples
        if (
          !Array.isArray(samples) ||
          samples.length !== 5 ||
          !samples.every((sample) => Number.isFinite(sample) && sample >= 0)
        )
          continue
        records.latency.set(entry.id, entry as LatencyEntry)
      } else {
        const result = (entry as RoutingEntry).result
        if (!validRoutingProbeResult(result) || result.id !== entry.id) continue
        records.routing.set(entry.id, entry as RoutingEntry)
      }
      // A protected target without a complete result still needs its historical
      // row in host memory. Keep it stale without replacing progressive samples.
      if (!protectedTarget) adapters.get(kind)?.restore(entry)
      const fresh =
        !protectedTarget &&
        !entry.invalidated &&
        (kind === 'latency' ? !readinessInvalidated : samePath)
      completed[kind].set(entry.id, fresh ? generationFor(kind) : -1)
      const successful =
        kind === 'latency'
          ? (entry as LatencyEntry).samples.some((sample) => sample > 0)
          : (entry as RoutingEntry).result.status === 'matched'
      if (fresh && !successful) retryAfter[kind].set(entry.id, entry.testedAt + 30_000)
    }
  }
}
const hydrate = (): Promise<void> => {
  if (hydrated) return Promise.resolve()
  if (hydrating) return hydrating
  if (!contextReady || !backendSessionReady.value) return Promise.resolve()
  if (!hasHostBridge) {
    hydrated = true
    return Promise.resolve()
  }
  const { coreType, runtimeEpoch } = hostState.value
  if (!coreType || runtimeEpoch === undefined) return Promise.resolve()
  const capturedSession = session
  const capturedPath = pathGeneration
  const pending = (async () => {
    try {
      const result = await commandHost({
        type: 'getNetworkDiagnostics',
        coreType,
        expectedRuntimeEpoch: runtimeEpoch,
      })
      if (capturedSession !== session) return
      if (result.status === 'completed' && result.networkDiagnostics) {
        if (!readinessInvalidated)
          restore(result.networkDiagnostics, capturedPath === pathGeneration)
        savedSnapshot = JSON.stringify(result.networkDiagnostics)
      } else if (result.status === 'completed' && !result.networkDiagnostics) {
        // A task may have completed while GET was pending; its result still needs saving.
        savedSnapshot = JSON.stringify({ pathKey, latency: [], routing: [] })
      }
    } catch {
      /* Cache availability does not block diagnostics. */
    } finally {
      if (capturedSession === session) {
        hydrated = true
        hydrating = undefined
        scheduleSave()
      }
    }
  })()
  hydrating = pending
  return pending
}
const refreshVisible = (kind: DiagnosticsKind) => {
  // Cache restoration gets the debounce window, but a slow host must not hold up checks.
  // hydrate() protects rows already touched by a new or manual task from late cache replies.
  void hydrate()
  if (
    !contextReady ||
    !backendSessionReady.value ||
    !active(kind) ||
    (kind === 'latency' && !autoLatency)
  )
    return
  if (kind === 'routing' && Date.now() < routingNotBefore) {
    scheduleRefresh(['routing'])
    return
  }
  const adapter = adapters.get(kind)
  if (!adapter) return
  const now = Date.now()
  const ids = adapter.ids.filter((id) => {
    if ((retryAfter[kind].get(id) ?? 0) > now) return false
    const entry = records[kind].get(id)
    return (
      !entry ||
      completed[kind].get(id) !== generationFor(kind) ||
      (kind === 'latency' && now - entry.testedAt > MAX_AGE) ||
      retryAfter[kind].has(id)
    )
  })
  if (ids.length)
    void adapter.run(ids, {
      shouldStart: () => contextReady && backendSessionReady.value && active(kind),
    })
}

// Loaded lazily from the page hook: api/clash can notify writes without importing
// config/proxy assembly modules during their own initialization.
const startContext = () => {
  if (contextStarted) return
  contextStarted = true
  void Promise.all([
    import('@/assembly/config'),
    import('@/assembly/proxies'),
    import('@/store/settings'),
    import('@/store/setup'),
    import('@/assembly/rules'),
  ]).then(([config, proxies, settings, setup, rules]) => {
    watch(
      settings.autoConnectionCheck,
      (value) => {
        autoLatency = value
        scheduleRefresh(['latency'])
      },
      { immediate: true },
    )
    type ObservedPath = { key: string; settings: string; groups: Map<string, string> }
    const fingerprint = computed<ObservedPath | undefined>((previous) => {
      if (
        !backendSessionReady.value ||
        !config.configsLoaded.value ||
        config.configsLoadedBackendUuid.value !== (setup.activeUuid.value ?? '') ||
        !Object.keys(proxies.proxyMap.value).length
      )
        return undefined
      const cfg = config.configs.value
      const map = proxies.proxyMap.value
      const groups: string[][] = []
      const visited = new Set<string>()
      const visit = (name: string) => {
        if (visited.has(name)) return
        visited.add(name)
        const proxy = map[name]
        if (!proxy || (proxy.now === undefined && proxy.all === undefined)) return
        groups.push([name, proxy.type, proxy.now ?? ''])
        if (proxy.now) visit(proxy.now)
        else for (const child of proxy.all ?? []) visit(child)
      }
      const configuredRules = rules.rules.value.filter(
        (rule) => !rule.disabled && !rule.extra?.disabled,
      )
      const roots =
        cfg.mode === 'direct'
          ? []
          : cfg.mode === 'global'
            ? ['GLOBAL']
            : configuredRules.length
              ? configuredRules.map((rule) => rule.proxy)
              : Object.keys(map)
      for (const root of roots) visit(root)
      groups.sort((a, b) => a[0]!.localeCompare(b[0]!))
      const pathSettings = {
        mode: cfg.mode,
        tun: {
          enable: cfg.tun?.enable ?? hostState.value.readOnlyTunEnabled,
          stack: cfg.tun?.stack,
        },
        ipv6: cfg.ipv6,
      }
      let key = JSON.stringify({ ...pathSettings, groups })
      // Keep large installations inside the bridge limit without adding credentials.
      if (key.length > 65536) {
        let a = 2166136261,
          b = 5381
        for (let i = 0; i < key.length; i++) {
          a = Math.imul(a ^ key.charCodeAt(i), 16777619)
          b = Math.imul(b, 33) ^ key.charCodeAt(i)
        }
        key = JSON.stringify({ length: key.length, hash: [a >>> 0, b >>> 0] })
      }
      return previous?.key === key
        ? previous
        : {
            key,
            settings: JSON.stringify(pathSettings),
            groups: new Map(
              groups.map(([name, ...selection]) => [name!, JSON.stringify(selection)]),
            ),
          }
    })
    watch(
      [contextGeneration, fingerprint],
      ([, path], previous) => {
        contextReady = !!path
        if (!path) return
        const changed = !!pathKey && pathKey !== path.key
        pathKey = path.key
        if (!changed) {
          scheduleRefresh()
          return
        }
        const before = previous?.[1]
        const exitChanged =
          before &&
          (before.settings !== path.settings ||
            [...path.groups].some(
              ([name, selection]) =>
                before.groups.has(name) && before.groups.get(name) !== selection,
            ))
        if (exitChanged) markNetworkDiagnosticsDirty('exit')
        // Rule-list readback changes membership, not an observed node selection.
        // Its write notification already invalidated routing; do not invalidate twice.
        else scheduleSave()
      },
      { immediate: true, flush: 'post' },
    )
  })
}
watch(
  [
    backendSessionGeneration,
    backendSessionReady,
    () => hostState.value.coreType,
    () => hostState.value.runtimeEpoch,
  ],
  (current, previous) => {
    if (previous && [0, 2, 3].some((index) => current[index] !== previous[index]))
      readinessInvalidated = false
    if (previous?.[1] === true && current[1] === false) readinessInvalidated = true
    session++
    contextGeneration.value++
    pathGeneration++
    pathKey = ''
    contextReady = false
    hydrated = false
    cacheInvalidated = readinessInvalidated
    hydrating = undefined
    savedSnapshot = ''
    for (const kind of ['latency', 'routing'] as const) {
      clearTimeout(refreshTimers[kind])
      delete refreshTimers[kind]
    }
    routingNotBefore = 0
    exitGeneration.value++
    clearTimeout(saveTimer)
    for (const kind of ['latency', 'routing'] as const) {
      records[kind].clear()
      completed[kind].clear()
      touched[kind].clear()
      retryAfter[kind].clear()
      adapters.get(kind)?.reset()
    }
    scheduleRefresh()
  },
  { flush: 'sync' },
)
watch(
  () => hostState.value.networkRevision,
  (value, previous) => {
    if (previous !== undefined && value !== previous) markNetworkDiagnosticsDirty('exit')
  },
  { flush: 'sync' },
)
const onVisibility = () => {
  if (!visible()) {
    for (const timer of Object.values(refreshTimers)) clearTimeout(timer)
  } else scheduleRefresh()
}
const onPageShow = (event: PageTransitionEvent) => {
  if (event.persisted) markNetworkDiagnosticsDirty('exit')
  scheduleRefresh()
}
const onOnline = () => markNetworkDiagnosticsDirty('exit')
export const useNetworkDiagnosticsPage = (
  kind: DiagnosticsKind,
  activePage: Ref<boolean | undefined>,
): void => {
  const page = { kind, active: activePage }
  pages.add(page)
  startContext()
  if (!listening) {
    listening = true
    document.addEventListener('visibilitychange', onVisibility)
    window.addEventListener('online', onOnline)
    window.addEventListener('pageshow', onPageShow)
  }
  const stop = watch(activePage, () => scheduleRefresh([kind]), { immediate: true, flush: 'sync' })
  onScopeDispose(() => {
    stop()
    pages.delete(page)
    scheduleRefresh([kind])
  })
}
