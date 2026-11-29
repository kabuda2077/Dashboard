import { activeBackend } from '@/store/setup'
import { computed, ref } from 'vue'

export enum Core {
  Mihomo = 'mihomo',
  SingBox = 'sing-box',
  Unknown = 'unknown',
}

export const core = ref<Core>(Core.Unknown)

export const resetCore = () => {
  core.value = Core.Unknown
}

export type Cap =
  | 'coreUpgrade'
  | 'coreRestart'
  | 'dashboardUpgrade'
  | 'reloadConfigs'
  | 'updateConfigs'
  | 'updateGeoDatabase'
  | 'syncSettings'
  | 'independentLatency'
  | 'coreUpdateCheck'
  | 'configPatch'
  | 'traceLogLevel'
  | 'silentLogLevel'
  | 'runtimeStats'
  | 'latencyTest'
  | 'proxyProviderUpdate'
  | 'proxyProviderHealthCheck'
  | 'ruleProviders'
  | 'flushDNSCache'
  | 'flushFakeIP'
  | 'dnsQuery'
  | 'connectionsClose'
  | 'connectionsFilterClose'
  | 'customTestUrl'
  | 'nodeLatencyTest'
  | 'metricsHistory'
  | 'backendEvents'
  | 'flows'
  | 'dnsCache'
  | 'dnsLog'
  | 'dnsRules'
  | 'routingTrace'
  | 'datapath'
  | 'runtimeSettings'
  | 'geodataSettings'
  | 'configSources'
  | 'configCreate'
  | 'configEdit'
  | 'entryManage'
  | 'groupConfigPatch'
  | 'lifecycleControl'

type Caps = Partial<Record<Cap, boolean>>

const clashCaps = computed<Caps>(() => {
  const mihomo = core.value === Core.Mihomo

  return {
    coreUpgrade: false,
    coreRestart: false,
    dashboardUpgrade: false,
    reloadConfigs: mihomo,
    updateConfigs: false,
    updateGeoDatabase: mihomo,
    syncSettings: false,
    independentLatency: mihomo,
    coreUpdateCheck: false,
    configPatch: mihomo,

    traceLogLevel: false,
    silentLogLevel: mihomo,
    runtimeStats: false,

    latencyTest: true,
    proxyProviderUpdate: true,
    proxyProviderHealthCheck: true,
    ruleProviders: true,
    flushDNSCache: true,
    flushFakeIP: true,
    dnsQuery: false,
    connectionsClose: true,
    customTestUrl: true,
    nodeLatencyTest: true,
  }
})

export const can = (cap: Cap): boolean => {
  if (!activeBackend.value) return false

  return clashCaps.value[cap] === true
}
