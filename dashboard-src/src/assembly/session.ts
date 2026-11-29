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

let sessionSeq = 0

export const startBackendSession = async () => {
  const seq = ++sessionSeq
  stopConnections()
  stopLogs()
  stopSatistic()
  driver().reset?.()

  if (!activeBackend.value) {
    probeActiveBackend()
    return
  }

  await probeActiveBackend().catch(() => {})

  if (seq !== sessionSeq || !activeBackend.value) {
    return
  }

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
