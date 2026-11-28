import { hostState } from '@/desktop/hostBridge'
import { activeBackend } from '@/store/setup'
import { watch } from 'vue'
import { fetchConfigs } from './config'
import { initConnections, stopConnections } from './connections'
import { driver } from './driver'
import { initLogs, stopLogs } from './logs'
import { initSatistic, stopSatistic } from './overview'
import { fetchProxies } from './proxies'
import { fetchRules } from './rules'
import { probeActiveBackend } from './version'

export const startBackendSession = async () => {
  stopConnections()
  stopLogs()
  stopSatistic()
  driver().reset?.()

  if (!activeBackend.value) {
    probeActiveBackend()
    return
  }

  await probeActiveBackend().catch(() => {})

  fetchConfigs()
  fetchProxies()
  fetchRules()
  initConnections()
  initLogs()
  initSatistic()
}

watch(
  [activeBackend, () => hostState.runtimeEpoch],
  () => {
    void startBackendSession()
  },
  { immediate: true },
)
