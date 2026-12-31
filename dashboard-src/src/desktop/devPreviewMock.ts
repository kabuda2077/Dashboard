import { core, Core } from '@/assembly/backend'
import { configs } from '@/assembly/config'
import { activeConnections } from '@/assembly/connections'
import { IP_INFO_API } from '@/constant'
import type { Connection } from '@/types'
import { nextTick } from 'vue'
import { exitIpState, latencyStates, routingStates } from './diagnostics/store'
import type { BridgeResponse, HostRuntimeState, ManagedCoreKind } from './hostBridge'

const MOCK_LOGS = [
  'time="2026-11-30T15:10:02+08:00" level=info msg="Start initial configuration in progress"',
  'time="2026-11-30T15:10:02+08:00" level=info msg="Geodata Loader mode: memconservative"',
  'time="2026-11-30T15:10:02+08:00" level=info msg="RESTful API listening at: 127.0.0.1:9090"',
  'time="2026-11-30T15:10:02+08:00" level=info msg="Mixed(http+socks) proxy listening at: 127.0.0.1:7897"',
  'time="2026-11-30T15:10:03+08:00" level=info msg="Tun adapter listening at: Meta(198.18.0.1), mtu: 9000, auto route: true"',
  'time="2026-11-30T15:10:03+08:00" level=info msg="Initial configuration complete, total time: 312ms"',
  ...Array.from(
    { length: 24 },
    (_, i) =>
      `time="2026-11-30T15:${String(11 + i).padStart(2, '0')}:08+08:00" level=info msg="[TCP] 198.18.0.1:${52000 + i} --> example-${i + 1}.com:443 match RuleSet(proxy) using 香港Y05 | IEPL"`,
  ),
].join('\n')

const makeMockConnection = (
  id: string,
  host: string,
  port: string,
  rule: string,
  rulePayload: string,
  chains: string[],
  downloadSpeed: number,
): Connection => ({
  id,
  download: Math.max(downloadSpeed * 24, 65536),
  upload: 12288,
  chains,
  rule,
  rulePayload,
  start: new Date(Date.now() - 180_000).toISOString(),
  downloadSpeed,
  uploadSpeed: Math.round(downloadSpeed * 0.1),
  metadata: {
    destinationGeoIP: '',
    destinationIP: host.match(/^\d/) ? host : '142.250.196.106',
    destinationIPASN: '',
    destinationPort: port,
    dnsMode: 'fake-ip',
    dscp: 0,
    host: host.match(/^\d/) ? '' : host,
    inboundIP: '127.0.0.1',
    inboundName: 'Tun',
    inboundPort: '0',
    inboundUser: '',
    network: 'tcp',
    process: 'chrome.exe',
    processPath: 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    remoteDestination: host,
    sniffHost: host.match(/^\d/) ? '' : host,
    sourceGeoIP: '',
    sourceIP: '198.18.0.1',
    sourceIPASN: '',
    sourcePort: '54321',
    specialProxy: '',
    specialRules: '',
    type: 'Tun',
    uid: 0,
    smartBlock: '',
  },
})

const MOCK_CONNECTIONS: Connection[] = [
  makeMockConnection(
    'mock-1',
    'daily-cloudcode-pa.googleapis.com',
    '443',
    'RuleSet',
    'ai',
    ['🇯🇵 Japan SoftBank家宽 神秘优化 3x', 'AI'],
    14234,
  ),
  makeMockConnection(
    'mock-2',
    '149.154.175.54',
    '80',
    'RuleSet',
    'telegramip',
    ['🇭🇰 香港Y11 | IEPL', 'MEDIA'],
    267,
  ),
  makeMockConnection(
    'mock-3',
    '149.154.175.54',
    '80',
    'RuleSet',
    'telegramip',
    ['🇭🇰 香港Y11 | IEPL', 'MEDIA'],
    0,
  ),
  makeMockConnection(
    'mock-4',
    '149.154.167.92',
    '80',
    'RuleSet',
    'telegramip',
    ['🇭🇰 香港Y11 | IEPL', 'MEDIA'],
    0,
  ),
]

const getMockPreset = (): string => {
  if (typeof window === 'undefined') return 'running'
  const search = new URLSearchParams(window.location.search)
  const hashQuery = window.location.hash.includes('?')
    ? new URLSearchParams(window.location.hash.split('?')[1])
    : null
  return (search.get('mock') ?? hashQuery?.get('mock') ?? 'running').toLowerCase()
}

const seedMockDiagnostics = (stopped: boolean) => {
  if (stopped) return

  const latencySeed: Record<string, number[]> = {
    bilibili: [28, 31, 27, 29, 30],
    tencent: [24, 26, 25, 29, 24],
    taobao: [34, 36, 33, 35, 34],
    github: [148, 152, 145, 160, 149],
    cloudflare: [92, 88, 95, 90, 91],
    google: [118, 122, 115, 120, 117],
    telegram: [132, 128, 136, 130, 131],
    youtube: [124, 129, 121, 126, 125],
  }
  const now = Date.now()

  for (const [id, values] of Object.entries(latencySeed)) {
    const target = latencyStates[id]
    if (!target) continue
    const sorted = [...values].sort((a, b) => a - b)
    target.status = 'ok'
    target.testing = false
    target.started = false
    target.samples = values.map((ms) => ({ ok: true, ms }))
    target.medianMs = sorted[Math.floor(sorted.length / 2)]
    target.updatedAt = now
  }

  const routingSeed: Record<string, { outbound: string; rule: string; chain: string[] }> = {
    alibaba: { outbound: 'DIRECT', rule: 'GEOSITE:cn', chain: ['DIRECT'] },
    bilibili: { outbound: 'DIRECT', rule: 'GEOSITE:bilibili', chain: ['DIRECT'] },
    github: {
      outbound: '🇭🇰 香港Y11 | IEPL',
      rule: 'RuleSet:proxy',
      chain: ['Proxy', '🇭🇰 香港Y11 | IEPL'],
    },
    google: {
      outbound: '🇭🇰 香港Y11 | IEPL',
      rule: 'RuleSet:google',
      chain: ['Proxy', '🇭🇰 香港Y11 | IEPL'],
    },
    youtube: {
      outbound: '🇭🇰 香港Y11 | IEPL',
      rule: 'RuleSet:youtube',
      chain: ['MEDIA', '🇭🇰 香港Y11 | IEPL'],
    },
    chatgpt: {
      outbound: '🇯🇵 Japan SoftBank家宽 神秘优化 3x',
      rule: 'RuleSet:ai',
      chain: ['AI', '🇯🇵 Japan SoftBank家宽 神秘优化 3x'],
    },
  }

  for (const [id, item] of Object.entries(routingSeed)) {
    const target = routingStates[id]
    if (!target) continue
    target.status = 'confirmed'
    target.testing = false
    target.outbound = item.outbound
    target.rule = item.rule
    target.chain = item.chain
    target.updatedAt = now
  }

  exitIpState.domestic.status = 'ok'
  exitIpState.domestic.loading = false
  exitIpState.domestic.service = IP_INFO_API.IPIP
  exitIpState.domestic.info = {
    ip: '112.96.188.42',
    country: '中国',
    region: '广东',
    city: '深圳',
    organization: 'China Unicom',
    asn: 'AS17623',
    latitude: null,
    longitude: null,
  }
  exitIpState.domestic.updatedAt = now

  exitIpState.international.status = 'ok'
  exitIpState.international.loading = false
  exitIpState.international.service = IP_INFO_API.IPSB
  exitIpState.international.info = {
    ip: '103.145.106.28',
    country: 'Japan',
    region: 'Tokyo',
    city: 'Tokyo',
    organization: 'SoftBank BB Corp.',
    asn: 'AS17676',
    latitude: null,
    longitude: null,
  }
  exitIpState.international.updatedAt = now
}

const seedMockConnections = async (isSingBox = false) => {
  core.value = isSingBox ? Core.SingBox : Core.Mihomo
  configs.value = {
    ...configs.value,
    'mixed-port': 7897,
    mode: 'rule',
    'allow-lan': false,
    tun: {
      enable: true,
      stack: 'mixed',
    },
  }
  activeConnections.value = MOCK_CONNECTIONS.map((conn, index) => ({
    ...conn,
    downloadSpeed: conn.downloadSpeed > 0 ? conn.downloadSpeed : Math.max(1, 10 - index),
  }))
  await nextTick()
  activeConnections.value = MOCK_CONNECTIONS.map((conn) => ({ ...conn }))
}

export const installDevPreviewMock = (
  hostState: HostRuntimeState & { logs: string },
  applyState: (next: HostRuntimeState) => void,
) => {
  const preset = getMockPreset()
  if (preset === 'off' || preset === 'none') return false

  const isSingBox = preset === 'sing-box' || preset === 'singbox'
  const isSmart = preset === 'smart'
  const isUnknown = preset === 'unknown'
  const isLatest = preset === 'latest'
  const isOnboarding = preset === 'onboarding'
  const isStopped = preset === 'stopped' || isOnboarding

  const coreVersion = isStopped
    ? ''
    : isSingBox
      ? 'v1.11.4'
      : isSmart
        ? 'alpha-smart-3a9c12e'
        : isUnknown
          ? 'custom-build'
          : isLatest
            ? 'v1.19.2'
            : 'v1.19.0'
  const coreUpdateMode = isUnknown ? 'unknown' : isSingBox || isSmart ? 'manual' : 'automatic'
  const coreReleaseUrl = isUnknown
    ? ''
    : isSingBox
      ? 'https://github.com/SagerNet/sing-box/releases'
      : isSmart
        ? 'https://github.com/vernesong/mihomo/releases'
        : 'https://github.com/MetaCubeX/mihomo/releases'
  const coreUpdateAvailable = !isStopped && !isUnknown && !isLatest && !isSmart
  const coreUpdateChecked = !isStopped && !isUnknown
  const latestCoreVersion = coreUpdateAvailable ? (isSingBox ? 'v1.11.6' : 'v1.19.2') : ''

  const initial: HostRuntimeState = {
    activeCore: isSingBox ? 'sing-box' : 'mihomo',
    mihomo: {
      exePath: isOnboarding
        ? ''
        : isSmart
          ? 'D:\\Cores\\mihomo-smart\\mihomo.exe'
          : 'D:\\Cores\\mihomo\\mihomo.exe',
      configPath: isOnboarding ? '' : 'D:\\Cores\\mihomo\\config.yaml',
    },
    singBox: {
      exePath: isOnboarding ? '' : 'D:\\Cores\\sing-box\\sing-box.exe',
      configPath: isOnboarding ? '' : 'D:\\Cores\\sing-box\\config.json',
    },
    autoStart: false,
    autoStartUpdating: false,
    startCoreOnLaunch: false,
    closeToTray: true,
    needsOnboarding: isOnboarding,
    language: 'zh-CN',
    languageConfigured: false,
    coreStatus: isStopped ? 'stopped' : 'running',
    apiStatus: isStopped ? 'stopped' : 'ready',
    apiUrl: 'http://127.0.0.1:9090',
    secret: 'mock-secret',
    coreVersion,
    tunEnabled: true,
    configError: preset === 'error' ? 'controller_missing' : null,
    runtimeEpoch: 1,
    processId: isStopped ? null : 14820,
    coreUpdateMode,
    coreReleaseUrl,
    coreUpdateAvailable,
    coreUpdateChecked,
    coreUpdateChecking: false,
    latestCoreVersion,
    coreBuildInfo: 'windows/amd64 · go1.24.0',
    coreUpgrading: false,
    appUpdateAvailable: false,
    appUpdateChecking: false,
    latestAppVersion: '',
    appReleaseUrl: 'https://github.com/kabuda2077/Dashboard/releases',
    windowMaximized: false,
    isAdministrator: true,
    logs: isStopped ? '' : MOCK_LOGS,
  }

  applyState(initial)
  if (!isStopped && preset !== 'empty') {
    void nextTick().then(async () => {
      seedMockDiagnostics(false)
      await seedMockConnections(isSingBox)
    })
  }
  return true
}

export const handleDevPreviewCommand = (
  id: string,
  type: string,
  payload: Record<string, unknown>,
  hostState: HostRuntimeState & { logs: string },
): BridgeResponse => {
  switch (type) {
    case 'setOption': {
      const option = payload.option as 'autoStart' | 'startCoreOnLaunch' | 'closeToTray'
      const value = Boolean(payload.value)
      if (option in hostState) {
        hostState[option] = value
      }
      return { id, ok: true }
    }
    case 'saveProfile': {
      const core = payload.core as ManagedCoreKind
      const target = core === 'sing-box' ? hostState.singBox : hostState.mihomo
      target.exePath = String(payload.exePath ?? '')
      target.configPath = String(payload.configPath ?? '')
      return { id, ok: true }
    }
    case 'startCore':
    case 'restartCore': {
      hostState.coreStatus = 'running'
      hostState.apiStatus = 'ready'
      hostState.coreVersion = hostState.activeCore === 'sing-box' ? 'v1.11.4' : 'v1.19.0'
      hostState.processId = 14820
      hostState.runtimeEpoch += 1
      hostState.logs = MOCK_LOGS
      void nextTick().then(async () => {
        seedMockDiagnostics(false)
        await seedMockConnections()
      })
      return { id, ok: true }
    }
    case 'stopCore': {
      hostState.coreStatus = 'stopped'
      hostState.apiStatus = 'stopped'
      hostState.coreVersion = ''
      hostState.processId = null
      hostState.runtimeEpoch += 1
      activeConnections.value = []
      return { id, ok: true }
    }
    case 'switchCore': {
      const core = payload.core as ManagedCoreKind
      hostState.activeCore = core
      hostState.coreVersion =
        hostState.coreStatus === 'running' ? (core === 'sing-box' ? 'v1.11.4' : 'v1.19.0') : ''
      hostState.coreUpdateMode = core === 'sing-box' ? 'manual' : 'automatic'
      hostState.coreReleaseUrl =
        core === 'sing-box'
          ? 'https://github.com/SagerNet/sing-box/releases'
          : 'https://github.com/MetaCubeX/mihomo/releases'
      hostState.coreUpdateAvailable = core === 'mihomo' && hostState.coreStatus === 'running'
      hostState.latestCoreVersion = core === 'mihomo' ? 'v1.19.2' : ''
      hostState.runtimeEpoch += 1
      if (hostState.coreStatus === 'running') {
        void nextTick().then(async () => {
          seedMockDiagnostics(false)
          await seedMockConnections()
        })
      }
      return { id, ok: true }
    }
    case 'upgradeCore': {
      hostState.coreVersion = 'v1.19.2'
      hostState.coreUpdateAvailable = false
      hostState.coreUpdateChecked = true
      hostState.latestCoreVersion = ''
      hostState.runtimeEpoch += 1
      return { id, ok: true, errorCode: 'upgraded', detail: 'v1.19.2' }
    }
    case 'checkCoreUpdate': {
      const manual = payload.manual === true
      if (!manual) return { id, ok: true, errorCode: 'update_check_skipped' }
      if (hostState.coreUpdateMode === 'unknown') {
        return { id, ok: false, errorCode: 'upgrade_unknown_source' }
      }
      hostState.coreUpdateChecked = true
      if (hostState.coreUpdateAvailable) {
        return { id, ok: true, errorCode: 'update_available', detail: hostState.latestCoreVersion }
      }
      return { id, ok: true, errorCode: 'upgrade_already_latest', detail: hostState.coreVersion }
    }
    case 'openCoreRelease':
    case 'openCoreRepository': {
      return { id, ok: true }
    }
    case 'testRouting': {
      const requested = Array.isArray(payload.targets)
        ? (payload.targets as Array<{ id: string; host: string }>)
        : [
            { id: 'alibaba', host: 'www.aliyun.com' },
            { id: 'bilibili', host: 'www.bilibili.com' },
            { id: 'github', host: 'github.com' },
            { id: 'google', host: 'www.google.com' },
            { id: 'youtube', host: 'www.youtube.com' },
            { id: 'chatgpt', host: 'chatgpt.com' },
          ]

      const results = requested.map(({ id, host }) => {
        const lower = (host || '').toLowerCase()
        if (
          lower.endsWith('aliyun.com') ||
          lower.endsWith('bilibili.com') ||
          lower.endsWith('qq.com') ||
          lower.endsWith('taobao.com') ||
          lower.endsWith('baidu.com') ||
          lower.endsWith('163.com') ||
          lower.endsWith('douyin.com')
        ) {
          return {
            id,
            status: 'confirmed' as const,
            outbound: 'DIRECT',
            rule: `GEOSITE:cn (${lower})`,
            chain: ['DIRECT'],
          }
        }
        if (lower.includes('chatgpt') || lower.includes('claude') || lower.includes('gemini')) {
          return {
            id,
            status: 'confirmed' as const,
            outbound: '🇯🇵 Japan SoftBank家宽 神秘优化 3x',
            rule: 'RuleSet:ai',
            chain: ['AI', '🇯🇵 Japan SoftBank家宽 神秘优化 3x'],
          }
        }
        return {
          id,
          status: 'confirmed' as const,
          outbound: '🇭🇰 香港Y11 | IEPL',
          rule: 'RuleSet:proxy',
          chain: ['Proxy', '🇭🇰 香港Y11 | IEPL'],
        }
      })

      return {
        id,
        ok: true,
        routing: {
          runtimeEpoch: hostState.runtimeEpoch,
          overallStatus: 'confirmed',
          results,
        },
      }
    }
    case 'chooseFile': {
      const core = payload.core as ManagedCoreKind
      const isConfig = payload.target === 'config'
      const picked =
        core === 'sing-box'
          ? isConfig
            ? 'D:\\Cores\\sing-box\\config.json'
            : 'D:\\Cores\\sing-box\\sing-box.exe'
          : isConfig
            ? 'D:\\Cores\\mihomo\\config.yaml'
            : 'D:\\Cores\\mihomo\\mihomo.exe'
      if (payload.persist !== false) {
        const target = core === 'sing-box' ? hostState.singBox : hostState.mihomo
        if (isConfig) target.configPath = picked
        else target.exePath = picked
      }
      return { id, ok: true, path: picked }
    }
    case 'previewConfig': {
      const configPath = String(payload.configPath ?? '').trim()
      if (!configPath) {
        return {
          id,
          ok: true,
          configPreview: {
            apiUrl: '',
            hasSecret: false,
            tunEnabled: null,
            errorCode: 'config_path_empty',
          },
        }
      }
      return {
        id,
        ok: true,
        configPreview: {
          apiUrl: 'http://127.0.0.1:9090',
          hasSecret: true,
          tunEnabled: true,
          errorCode: null,
        },
      }
    }
    case 'completeOnboarding': {
      const core = payload.core as ManagedCoreKind
      const target = core === 'sing-box' ? hostState.singBox : hostState.mihomo
      target.exePath = String(payload.exePath ?? '')
      target.configPath = String(payload.configPath ?? '')
      hostState.activeCore = core
      hostState.startCoreOnLaunch = payload.startCoreOnLaunch === true
      hostState.needsOnboarding = false
      hostState.coreStatus = 'running'
      hostState.apiStatus = 'ready'
      hostState.coreVersion = core === 'sing-box' ? 'v1.11.4' : 'v1.19.0'
      hostState.processId = 14820
      hostState.runtimeEpoch += 1
      hostState.logs = MOCK_LOGS
      return { id, ok: true }
    }
    case 'dismissOnboarding': {
      hostState.needsOnboarding = false
      return { id, ok: true }
    }
    case 'clearCoreLogs': {
      hostState.logs = ''
      return { id, ok: true }
    }
    default:
      return { id, ok: true }
  }
}
