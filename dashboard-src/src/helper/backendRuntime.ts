import {
  fetchConfigs,
  resetConfigs,
  startConfigRuntime,
  stopConfigRuntime,
} from '@/assembly/config'
import { initLogs, resetLogs, stopLogs } from '@/assembly/logs'
import { fetchProxies, proxyGroupList, proxyMap, resetProxies } from '@/assembly/proxies'
import { fetchRules, resetRules } from '@/assembly/rules'
import { hasHostBridge, hostState, requestHost } from '@/composables/hostBridge'
import { closeProxyGroupChain } from '@/helper/proxy-group-chain'
import { initConnections, resetConnections, stopConnections } from '@/store/connections'
import { initSatistic, resetStatistics, stopSatistic } from '@/store/overview'
import { smartOrderMap, smartWeightsMap } from '@/store/smart'
import { onScopeDispose, toValue, watch, type MaybeRefOrGetter } from 'vue'
import {
  backendSessionGeneration,
  backendSessionReady,
  captureBackendSession,
} from './backendSession'
import { notifyRequestErrorForSession } from './request-error'

export const resetBackendRuntime = () => {
  resetConnections()
  resetLogs()
  resetStatistics()
  resetConfigs()
  resetProxies()
  resetRules()
  smartOrderMap.value = {}
  smartWeightsMap.value = {}
  closeProxyGroupChain()
}

// Called once by the root App. Views consume stores; they do not own global streams.
export const startBackendRuntime = (route: MaybeRefOrGetter<unknown>) => {
  const started = new Set<string>()
  const pending = new Map<string, Promise<unknown>>()
  let rulesAttempt = 0
  const ensure = (key: string, action: () => unknown) => {
    if (!backendSessionReady.value || started.has(key) || pending.has(key)) return
    started.add(key)
    const epoch = backendSessionGeneration.value
    const session = captureBackendSession()
    const attempt = key === 'rules' ? ++rulesAttempt : 0
    const task: Promise<unknown> = Promise.resolve()
      .then(() => {
        if (
          pending.get(key) === task &&
          epoch === backendSessionGeneration.value &&
          backendSessionReady.value
        )
          return action()
      })
      .catch(async (error) => {
        if (pending.get(key) !== task) return
        started.delete(key)
        pending.delete(key)
        if (key === 'rules')
          await notifyRequestErrorForSession(error, {
            isCurrent: () => session.isCurrent() && attempt === rulesAttempt,
          })
      })
      .finally(() => {
        if (pending.get(key) === task) pending.delete(key)
      })
    pending.set(key, task)
  }
  const ensureSessionData = () => {
    ensure('connections', initConnections)
    ensure('rules', fetchRules)
    ensure('proxies', fetchProxies)
    ensure('statistics', initSatistic)
    ensure('logs', initLogs)
  }
  const stopSession = watch(
    [backendSessionGeneration, backendSessionReady],
    () => {
      started.clear()
      pending.clear()
      resetBackendRuntime()
      if (!backendSessionReady.value) return
      startConfigRuntime()
      ensureSessionData()
    },
    { immediate: true, flush: 'sync' },
  )
  const stopIconCache = watch(
    // fetchProxies has already applied custom overrides to the same map used by the views.
    () => proxyGroupList.value.map((name) => proxyMap.value[name]?.icon),
    (icons) => {
      const { coreType, runtimeEpoch } = hostState.value
      if (!hasHostBridge || !backendSessionReady.value || !coreType || runtimeEpoch === undefined)
        return
      const iconUrls = [
        ...new Set(
          icons.flatMap((icon) => {
            if (!icon) return []
            try {
              const url = new URL(icon)
              return /^https?:$/.test(url.protocol) && url.href.length <= 8192 ? [url.href] : []
            } catch {
              return []
            }
          }),
        ),
      ].slice(0, 256)
      void requestHost({
        type: 'cacheProxyIcons',
        coreType,
        expectedRuntimeEpoch: runtimeEpoch,
        iconUrls,
      }).catch((error) => console.warn('Proxy icon cache request failed.', error))
    },
  )
  const refreshConfigs = () => {
    if (document.visibilityState !== 'hidden' && backendSessionReady.value)
      return fetchConfigs(false, true).catch(() => {})
  }
  const stopRoute = watch(
    () => toValue(route),
    (name, previous) => {
      if (name === 'core') void refreshConfigs()
      // Re-entering proxies refreshes the snapshot, but reuses any in-flight load.
      if (name === 'proxies') {
        if (previous !== undefined && !pending.has('proxies')) started.delete('proxies')
        ensure('proxies', fetchProxies)
      }
      if (name === 'rules') ensure('rules', fetchRules)
    },
  )
  const visible = () => {
    if (document.visibilityState !== 'hidden' && backendSessionReady.value) {
      void refreshConfigs()
      ensureSessionData()
    }
  }
  document.addEventListener('visibilitychange', visible)
  window.addEventListener('focus', visible)
  const stop = () => {
    rulesAttempt++
    stopSession()
    stopIconCache()
    stopRoute()
    pending.clear()
    document.removeEventListener('visibilitychange', visible)
    window.removeEventListener('focus', visible)
    stopConfigRuntime()
    stopConnections()
    stopLogs()
    stopSatistic()
  }
  onScopeDispose(stop)
  return stop
}
