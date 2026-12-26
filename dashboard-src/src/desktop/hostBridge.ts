import { reactive, ref } from 'vue'

export type ManagedCoreKind = 'mihomo' | 'sing-box'

export interface ManagedCoreProfile {
  exePath: string
  configPath: string
}

export interface ConfigPreviewResult {
  apiUrl: string
  hasSecret: boolean
  tunEnabled: boolean | null
  errorCode: string | null
}

export interface HostRuntimeState {
  activeCore: ManagedCoreKind
  mihomo: ManagedCoreProfile
  singBox: ManagedCoreProfile
  autoStart: boolean
  autoStartUpdating: boolean
  startCoreOnLaunch: boolean
  closeToTray: boolean
  needsOnboarding: boolean
  language: string
  languageConfigured: boolean
  coreStatus: 'stopped' | 'starting' | 'running' | 'stopping'
  apiStatus: 'stopped' | 'probing' | 'ready' | 'unauthorized' | 'unreachable'
  apiUrl: string
  secret: string
  coreVersion: string
  tunEnabled: boolean | null
  configError: string | null
  runtimeEpoch: number
  processId: number | null
  coreUpdateMode: 'automatic' | 'manual' | 'unknown'
  coreReleaseUrl: string
  coreUpdateAvailable: boolean
  coreUpdateChecked: boolean
  coreUpdateChecking: boolean
  latestCoreVersion: string
  coreBuildInfo: string
  coreUpgrading: boolean
  appUpdateAvailable: boolean
  appUpdateChecking: boolean
  latestAppVersion: string
  appReleaseUrl: string
  windowMaximized: boolean
  isAdministrator: boolean
  logs?: string | null
}

export type RoutingProbeItemStatus =
  | 'confirmed'
  | 'unconfirmed'
  | 'noInbound'
  | 'proxyAuthRequired'
  | 'coreNotReady'
  | 'staleEpoch'
  | 'cancelled'

export interface RoutingProbeItem {
  id: string
  status: RoutingProbeItemStatus
  outbound?: string
  chain?: string[]
  rule?: string
  detail?: string
}

export interface RoutingProbeResponse {
  runtimeEpoch: number
  overallStatus?: RoutingProbeItemStatus
  results: RoutingProbeItem[]
}

export interface BridgeResponse {
  id: string
  ok: boolean
  errorCode?: string
  detail?: string
  path?: string
  state?: HostRuntimeState
  configPreview?: ConfigPreviewResult
  routing?: RoutingProbeResponse
  icons?: Record<string, string>
  failed?: string[]
}

export interface HostIconCacheEvent {
  icons?: Record<string, string>
  failed?: string[]
  replace: boolean
}

interface BridgeEnvelope {
  type:
    | 'hostState'
    | 'coreLog'
    | 'windowState'
    | 'iconCache'
    | 'prepareReveal'
    | 'revealApp'
    | 'response'
  id?: string
  ok?: boolean
  errorCode?: string
  detail?: string
  path?: string
  state?: HostRuntimeState
  configPreview?: ConfigPreviewResult
  routing?: RoutingProbeResponse
  icons?: Record<string, string>
  failed?: string[]
  replace?: boolean
  chunk?: string
  maximized?: boolean
}

interface WebView2Bridge {
  postMessage: (message: unknown) => void
  addEventListener: (event: 'message', listener: (event: { data: unknown }) => void) => void
}

declare global {
  interface Window {
    chrome?: {
      webview?: WebView2Bridge
    }
  }
}

export const hostState = reactive<HostRuntimeState & { logs: string }>({
  activeCore: 'mihomo',
  mihomo: { exePath: '', configPath: '' },
  singBox: { exePath: '', configPath: '' },
  autoStart: false,
  autoStartUpdating: false,
  startCoreOnLaunch: false,
  closeToTray: true,
  needsOnboarding: false,
  language: 'zh-CN',
  languageConfigured: false,
  coreStatus: 'stopped',
  apiStatus: 'stopped',
  apiUrl: '',
  secret: '',
  coreVersion: '',
  tunEnabled: null,
  configError: null,
  runtimeEpoch: 0,
  processId: null,
  coreUpdateMode: 'unknown',
  coreReleaseUrl: '',
  coreUpdateAvailable: false,
  coreUpdateChecked: false,
  coreUpdateChecking: false,
  latestCoreVersion: '',
  coreBuildInfo: '',
  coreUpgrading: false,
  appUpdateAvailable: false,
  appUpdateChecking: false,
  latestAppVersion: '',
  appReleaseUrl: '',
  windowMaximized: false,
  isAdministrator: false,
  logs: '',
})

export const hostBridgeReady = ref(false)

const MAX_LOG_CHARS = 120_000
let requestSeq = 0
let initialized = false
let devPreviewActive = false
let devCommandHandler:
  | ((
      id: string,
      type: string,
      payload: Record<string, unknown>,
      state: HostRuntimeState & { logs: string },
    ) => BridgeResponse)
  | null = null
const pending = new Map<
  string,
  { resolve: (res: BridgeResponse) => void; timer?: ReturnType<typeof setTimeout> }
>()
const iconCacheListeners = new Set<(event: HostIconCacheEvent) => void>()
let lastIconCacheSnapshot: HostIconCacheEvent | null = null
let prepareRevealHandler: (() => void) | undefined
let revealAppHandler: (() => void) | undefined
let pendingPrepareReveal = false
let pendingRevealApp = false

export const isWebViewHost = () => Boolean(getWebView())

export const onHostReveal = (handlers: { onPrepare: () => void; onReveal: () => void }) => {
  prepareRevealHandler = handlers.onPrepare
  revealAppHandler = handlers.onReveal
  if (pendingPrepareReveal) {
    pendingPrepareReveal = false
    handlers.onPrepare()
  }
  if (pendingRevealApp) {
    pendingRevealApp = false
    handlers.onReveal()
  }
  return () => {
    if (prepareRevealHandler === handlers.onPrepare) prepareRevealHandler = undefined
    if (revealAppHandler === handlers.onReveal) revealAppHandler = undefined
  }
}

const applyState = (next: HostRuntimeState) => {
  hostState.activeCore = next.activeCore
  hostState.mihomo = { ...next.mihomo }
  hostState.singBox = { ...next.singBox }
  hostState.autoStart = next.autoStart
  hostState.autoStartUpdating = next.autoStartUpdating
  hostState.startCoreOnLaunch = next.startCoreOnLaunch
  hostState.closeToTray = next.closeToTray
  hostState.needsOnboarding = next.needsOnboarding === true
  hostState.language = next.language
  hostState.languageConfigured = next.languageConfigured === true
  hostState.coreStatus = next.coreStatus
  hostState.apiStatus = next.apiStatus
  hostState.apiUrl = next.apiUrl
  hostState.secret = next.secret
  hostState.coreVersion = next.coreVersion
  hostState.tunEnabled = next.tunEnabled ?? null
  hostState.configError = next.configError ?? null
  hostState.runtimeEpoch = next.runtimeEpoch
  hostState.processId = next.processId ?? null
  hostState.coreUpdateMode = next.coreUpdateMode ?? 'unknown'
  hostState.coreReleaseUrl = next.coreReleaseUrl ?? ''
  hostState.coreUpdateAvailable = next.coreUpdateAvailable === true
  hostState.coreUpdateChecked = next.coreUpdateChecked === true
  hostState.coreUpdateChecking = next.coreUpdateChecking === true
  hostState.latestCoreVersion = next.latestCoreVersion ?? ''
  hostState.coreBuildInfo = next.coreBuildInfo ?? ''
  hostState.coreUpgrading = next.coreUpgrading === true
  hostState.appUpdateAvailable = next.appUpdateAvailable === true
  hostState.appUpdateChecking = next.appUpdateChecking === true
  hostState.latestAppVersion = next.latestAppVersion ?? ''
  hostState.appReleaseUrl = next.appReleaseUrl ?? ''
  hostState.windowMaximized = next.windowMaximized
  hostState.isAdministrator = next.isAdministrator
  if (typeof next.logs === 'string') {
    hostState.logs = next.logs
  }
  hostBridgeReady.value = true
}

const getWebView = (): WebView2Bridge | undefined => window.chrome?.webview

export const isDesktopHostAvailable = (): boolean => Boolean(getWebView())

export const onHostIconCacheEvent = (
  listener: (event: HostIconCacheEvent) => void,
): (() => void) => {
  iconCacheListeners.add(listener)
  if (lastIconCacheSnapshot) {
    listener(lastIconCacheSnapshot)
  }
  return () => {
    iconCacheListeners.delete(listener)
  }
}

const handleEnvelope = (raw: unknown) => {
  const msg = (typeof raw === 'string' ? JSON.parse(raw) : raw) as BridgeEnvelope | null
  if (!msg || typeof msg !== 'object') return

  if (msg.type === 'hostState' && msg.state) {
    applyState(msg.state)
    return
  }

  if (msg.type === 'coreLog' && typeof msg.chunk === 'string') {
    const combined = hostState.logs + msg.chunk
    hostState.logs =
      combined.length > MAX_LOG_CHARS ? combined.slice(combined.length - MAX_LOG_CHARS) : combined
    return
  }

  if (msg.type === 'windowState' && typeof msg.maximized === 'boolean') {
    hostState.windowMaximized = msg.maximized
    return
  }

  if (msg.type === 'prepareReveal') {
    if (prepareRevealHandler) {
      prepareRevealHandler()
    } else {
      pendingPrepareReveal = true
    }
    return
  }

  if (msg.type === 'revealApp') {
    if (revealAppHandler) {
      revealAppHandler()
    } else {
      pendingRevealApp = true
    }
    return
  }

  if (msg.type === 'iconCache') {
    const event: HostIconCacheEvent = {
      icons: msg.icons,
      failed: msg.failed,
      replace: msg.replace === true,
    }
    if (event.replace) {
      lastIconCacheSnapshot = event
    }
    for (const listener of iconCacheListeners) {
      listener(event)
    }
    return
  }

  if (msg.type === 'response' && msg.id) {
    const waiter = pending.get(msg.id)
    if (msg.state) applyState(msg.state)
    if (waiter) {
      if (waiter.timer !== undefined) clearTimeout(waiter.timer)
      pending.delete(msg.id)
      waiter.resolve({
        id: msg.id,
        ok: msg.ok === true,
        errorCode: msg.errorCode,
        detail: msg.detail,
        path: msg.path,
        state: msg.state,
        configPreview: msg.configPreview,
        routing: msg.routing,
        icons: msg.icons,
        failed: msg.failed,
      })
    }
  }
}

export const initHostBridge = () => {
  if (initialized) return
  initialized = true

  const webview = getWebView()
  if (!webview) {
    if (import.meta.env.DEV) {
      void import('./devPreviewMock').then((mod) => {
        if (mod.installDevPreviewMock(hostState, applyState)) {
          devPreviewActive = true
          devCommandHandler = mod.handleDevPreviewCommand
        }
      })
    }
    return
  }

  webview.addEventListener('message', (event) => {
    try {
      handleEnvelope(event.data)
    } catch {
      // Ignore malformed messages.
    }
  })

  void sendHostCommand('getState')
}

export const sendHostCommand = (
  type: string,
  payload: Record<string, unknown> = {},
  timeoutMs = 15_000,
): Promise<BridgeResponse> => {
  const webview = getWebView()
  const id = `req-${++requestSeq}`

  if (!webview) {
    if (import.meta.env.DEV && devPreviewActive && devCommandHandler) {
      return Promise.resolve(devCommandHandler(id, type, payload, hostState))
    }
    return Promise.resolve({ id, ok: false, errorCode: 'host_unavailable' })
  }

  return new Promise<BridgeResponse>((resolve) => {
    const timer =
      timeoutMs > 0
        ? setTimeout(() => {
            pending.delete(id)
            resolve({ id, ok: false, errorCode: 'host_timeout' })
          }, timeoutMs)
        : undefined

    pending.set(id, { resolve, timer })
    webview.postMessage({ id, type, ...payload })
  })
}

export const postWindowCommand = (type: string, edge?: string) => {
  getWebView()?.postMessage(edge ? { type, edge } : { type })
}

export const saveCoreProfile = (core: ManagedCoreKind, exePath: string, configPath: string) =>
  sendHostCommand('saveProfile', { core, exePath, configPath })

export const setDesktopOption = (
  option: 'startCoreOnLaunch' | 'closeToTray' | 'autoStart',
  value: boolean,
) => sendHostCommand('setOption', { option, value }, option === 'autoStart' ? 60_000 : 15_000)

export const syncHostLanguage = (language: string) => sendHostCommand('setLanguage', { language })
export const syncHostTheme = (dark: boolean) => sendHostCommand('setTheme', { value: dark })

export const startManagedCore = () => sendHostCommand('startCore', {}, 45_000)
export const stopManagedCore = () => sendHostCommand('stopCore')
export const restartManagedCore = () => sendHostCommand('restartCore', {}, 45_000)
export const switchManagedCore = (core: ManagedCoreKind) =>
  sendHostCommand('switchCore', { core }, 45_000)
export const upgradeManagedCore = () => sendHostCommand('upgradeCore', {}, 660_000)
export const checkManagedCoreUpdate = (manual: boolean) =>
  sendHostCommand('checkCoreUpdate', { manual }, 25_000)
export const openCoreRelease = () => sendHostCommand('openCoreRelease')
export const openCoreRepository = () => sendHostCommand('openCoreRepository')
export const checkAppUpdate = (manual: boolean) =>
  sendHostCommand('checkAppUpdate', { manual }, 25_000)
export const openAppRelease = () => sendHostCommand('openAppRelease')
export const relaunchElevated = () => sendHostCommand('relaunchElevated', {}, 45_000)
export const clearManagedCoreLogs = async () => {
  hostState.logs = ''
  return sendHostCommand('clearCoreLogs')
}
export const chooseManagedFile = (
  core: ManagedCoreKind,
  target: 'exe' | 'config',
  persist = true,
) => sendHostCommand('chooseFile', { core, target, persist }, 0)
export const previewManagedConfig = (core: ManagedCoreKind, configPath: string) =>
  sendHostCommand('previewConfig', { core, configPath })
export const completeOnboarding = (
  core: ManagedCoreKind,
  exePath: string,
  configPath: string,
  startCoreOnLaunch: boolean,
) => sendHostCommand('completeOnboarding', { core, exePath, configPath, startCoreOnLaunch }, 45_000)
export const dismissOnboarding = () => sendHostCommand('dismissOnboarding')
export const openManagedLocation = (core: ManagedCoreKind, target: 'exe' | 'config') =>
  sendHostCommand('openLocation', { core, target })

export const testManagedRouting = (targetIds?: string[], expectedRuntimeEpoch?: number) => {
  const payload: Record<string, unknown> = {}
  if (targetIds && targetIds.length > 0) {
    payload.targetIds = targetIds
  }
  if (typeof expectedRuntimeEpoch === 'number') {
    payload.expectedRuntimeEpoch = expectedRuntimeEpoch
  }
  return sendHostCommand('testRouting', payload, 25_000)
}

export const fetchHostIconCacheSnapshot = () => sendHostCommand('getIconCache', {}, 10_000)

export const requestHostIconCache = (urls: string[]) =>
  sendHostCommand('cacheIcons', { urls }, 15_000)
