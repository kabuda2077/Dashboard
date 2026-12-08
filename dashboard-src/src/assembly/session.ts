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
let streamsActive = false
let streamsPausedByVisibility = false
let pendingSessionRestart = false

const isDocumentHidden = () => typeof document !== 'undefined' && document.hidden

const stopLiveStreams = () => {
  stopConnections()
  stopLogs()
  stopSatistic()
  streamsActive = false
}

const startLiveStreams = () => {
  initConnections()
  initLogs()
  initSatistic()
  streamsActive = true
}

export const startBackendSession = async () => {
  const seq = ++sessionSeq
  pendingSessionRestart = false
  streamsPausedByVisibility = false
  stopLiveStreams()
  driver().reset?.()

  if (!activeBackend.value) {
    probeActiveBackend()
    return
  }

  if (isDocumentHidden()) {
    pendingSessionRestart = true
    return
  }

  await probeActiveBackend().catch(() => {})

  if (seq !== sessionSeq || !activeBackend.value) {
    return
  }

  if (isDocumentHidden()) {
    pendingSessionRestart = true
    return
  }

  fetchConfigs()
  fetchProxies()
  fetchRules()
  startLiveStreams()
}

if (typeof document !== 'undefined') {
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      if (streamsActive) {
        stopLiveStreams()
        streamsPausedByVisibility = true
      }
      return
    }

    if (pendingSessionRestart) {
      void startBackendSession()
      return
    }

    if (streamsPausedByVisibility && activeBackend.value) {
      streamsPausedByVisibility = false
      startLiveStreams()
    }
  })
}

watch(
  [activeBackend, () => hostState.runtimeEpoch],
  () => {
    void startBackendSession()
  },
  { immediate: true },
)
