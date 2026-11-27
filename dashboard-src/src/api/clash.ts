import { postHostMessage } from '@/composables/hostBridge'
import { captureBackendSession } from '@/helper/backendSession'
import { getBackendProbeUrl, throwIfProbeAborted, type ProbeResult } from '@/helper/connectivity'
import { markNetworkDiagnosticsDirty } from '@/helper/networkDiagnostics'
import { getUrlFromBackend } from '@/helper/utils'
import { activeBackend } from '@/store/setup'
import type { Backend, Config, NodeRank, Proxy, ProxyProvider, Rule, RuleProvider } from '@/types'
import axios from 'axios'
import { debounce } from 'lodash'
import ReconnectingWebSocket from 'reconnectingwebsocket'
import { shallowRef } from 'vue'

const notifyPathWrite = <T>(
  request: Promise<T>,
  change: 'routing' | 'exit' = 'routing',
): Promise<T> => {
  const session = captureBackendSession()
  return request.then((response) => {
    if (session.isCurrent()) markNetworkDiagnosticsDirty(change)
    return response
  })
}

export const fetchClashVersion = () => axios.get<{ version: string }>('/version')

export const queryDNSAPI = (params: { name: string; type: string }, signal?: AbortSignal) =>
  axios.get<{ Answer?: { type: number; data: string }[] }>('/dns/query', {
    params,
    signal,
    timeout: 5000,
  })

export const fetchProxiesAPI = () => {
  return axios.get<{ proxies: Record<string, Proxy> }>('/proxies')
}

export const selectProxyAPI = (proxyGroup: string, name: string) => {
  // The selection readback drives path changes, avoiding a second invalidation for the same edit.
  return axios.put(`/proxies/${encodeURIComponent(proxyGroup)}`, { name })
}

export const deleteFixedProxyAPI = (proxyGroup: string) => {
  return notifyPathWrite(axios.delete(`/proxies/${encodeURIComponent(proxyGroup)}`), 'exit')
}

const latencyRequestBudget = (timeout: number) =>
  Number.isFinite(timeout) && timeout > 0 ? Math.min(600000, Math.max(1000, timeout)) + 5000 : 30000

export const fetchProxyLatencyAPI = (proxyName: string, url: string, timeout: number) => {
  return axios.get<{ delay: number }>(`/proxies/${encodeURIComponent(proxyName)}/delay`, {
    params: {
      url,
      timeout,
    },
    timeout: latencyRequestBudget(timeout),
  })
}

// Provider nodes can be absent from the global /proxies map, or collide with
// same-name nodes from other providers. When we know the provider, use the
// provider-scoped healthcheck endpoint for a single node.
export const fetchProxyProviderLatencyAPI = (
  providerName: string,
  proxyName: string,
  url: string,
  timeout: number,
) => {
  return axios.get<{ delay: number }>(
    `/providers/proxies/${encodeURIComponent(providerName)}/${encodeURIComponent(proxyName)}/healthcheck`,
    {
      params: {
        url,
        timeout,
      },
      timeout: latencyRequestBudget(timeout),
    },
  )
}

export const fetchProxyGroupLatencyAPI = (proxyName: string, url: string, timeout: number) => {
  return axios.get<Record<string, number>>(`/group/${encodeURIComponent(proxyName)}/delay`, {
    params: {
      url,
      timeout,
    },
    timeout: latencyRequestBudget(timeout),
  })
}

export const fetchSmartWeightsAPI = () => {
  return axios.get<{
    message: string
    weights: Record<string, NodeRank[]>
  }>(`/group/weights`, {
    // Smart cores predating the aggregate endpoint report it as not found.
    // Keep every other transport/HTTP failure on Axios's rejection path.
    validateStatus: (status) => status === 404 || (status >= 200 && status < 300),
  })
}

// deprecated
export const fetchSmartGroupWeightsAPI = (proxyName: string) => {
  return axios.get<{
    message: string
    weights: NodeRank[]
  }>(`/group/${encodeURIComponent(proxyName)}/weights`)
}

export const flushSmartGroupWeightsAPI = () => {
  return axios.post(`/cache/smart/flush`)
}

export const fetchProxyProviderAPI = () => {
  return axios.get<{ providers: Record<string, ProxyProvider> }>('/providers/proxies')
}

export const updateProxyProviderAPI = (name: string) => {
  // Membership alone does not change an exit; the following proxy readback observes active selections.
  return axios.put(`/providers/proxies/${encodeURIComponent(name)}`)
}

export const proxyProviderHealthCheckAPI = (name: string) => {
  return axios.get<Record<string, number>>(
    `/providers/proxies/${encodeURIComponent(name)}/healthcheck`,
    {
      timeout: 15000,
    },
  )
}

export const fetchRulesAPI = () => {
  return axios.get<{ rules: Rule[] }>('/rules')
}

export const toggleRuleDisabledAPI = (data: Record<number, boolean>) => {
  return notifyPathWrite(axios.patch(`/rules/disable`, data))
}

// reFind-compatible rules expose stable UUIDs at PUT /rules/{uuid}.
export const toggleRuleDisabledRefindAPI = (uuid: string) => {
  return notifyPathWrite(axios.put(`/rules/${encodeURIComponent(uuid)}`))
}

// Compatibility alias for existing desktop callers; this is not sing-box native API.
export const toggleRuleDisabledSingBoxAPI = toggleRuleDisabledRefindAPI

export const fetchRuleProvidersAPI = () => {
  return axios.get<{ providers: Record<string, RuleProvider> }>('/providers/rules')
}

export const updateRuleProviderAPI = (name: string) => {
  return notifyPathWrite(axios.put(`/providers/rules/${encodeURIComponent(name)}`))
}

export const blockConnectionByIdAPI = (id: string) => {
  return axios.delete(`/connections/smart/${id}`)
}

export const disconnectClashByIdAPI = (id: string) => {
  return axios.delete(`/connections/${id}`)
}

export const disconnectAllClashAPI = () => {
  return axios.delete('/connections')
}

export const getConfigsAPI = (signal?: AbortSignal) => {
  return axios.get<Config>('/configs', { signal })
}

export const patchConfigsAPI = (configs: Record<string, string | boolean | object | number>) => {
  const request = axios.patch('/configs', configs)
  // Mode, TUN and IPv6 changes are observed once their actual state is read back.
  // Log levels, LAN access and listener ports do not invalidate measurements.
  if (['dns', 'interface-name', 'routing-mark'].some((key) => key in configs))
    return notifyPathWrite(request, 'exit')
  if (['sniffing', 'find-process-mode'].some((key) => key in configs))
    return notifyPathWrite(request)
  return request
}

export const flushFakeIPAPI = () => {
  return axios.post('/cache/fakeip/flush')
}

export const flushDNSCacheAPI = () => {
  return axios.post('/cache/dns/flush')
}

export const reloadConfigsAPI = () => {
  return notifyPathWrite(axios.put('/configs?reload=true', { path: '', payload: '' }), 'exit')
}

export const updateGeoDataAPI = () => {
  return notifyPathWrite(axios.post('/configs/geo', undefined, { timeout: 120000 }))
}

export const upgradeCoreAPI = (type: 'release' | 'alpha' | 'auto') => {
  const url = type === 'auto' ? '/upgrade' : `/upgrade?channel=${type}`

  return axios.post(url, undefined, { timeout: 600000 })
}

export const restartCoreAPI = () => {
  return axios.post('/restart')
}

export const getStorageAPI = () => {
  return axios.get<Record<string, unknown>>(`/storage/zashboard`)
}

export const setStorageAPI = (value: Record<string, string>) => {
  return axios.put(`/storage/zashboard`, value)
}

export const deleteStorageAPI = () => {
  return axios.delete(`/storage/zashboard`)
}

export const createClashWebSocket = <T>(url: string, searchParams?: Record<string, string>) => {
  const startedAt = performance.now()
  let firstMessage = true
  let closed = false
  const session = captureBackendSession()
  const backend = activeBackend.value!
  const resurl = new URL(`${getUrlFromBackend(backend).replace('http', 'ws')}/${url}`)

  resurl.searchParams.append('token', backend.password || '')

  if (searchParams) {
    Object.entries(searchParams).forEach(([key, value]) => {
      resurl.searchParams.append(key, value)
    })
  }

  const data = shallowRef<T>()
  const websocket = new ReconnectingWebSocket(resurl.toString())

  const messageHandler = ({ data: message }: { data: string }) => {
    if (closed || !session.isCurrent()) return
    if (firstMessage) {
      firstMessage = false
      postHostMessage({
        type: 'performance',
        name: `ws:${url}:firstMessage`,
        durationMs: Math.round(performance.now() - startedAt),
      })
    }
    data.value = JSON.parse(message)
  }

  const delayedMessage = debounce(messageHandler, 100)
  websocket.onmessage = url === 'logs' ? messageHandler : delayedMessage
  const close = () => {
    closed = true
    delayedMessage.cancel()
    websocket.onmessage = () => {}
    websocket.close()
  }

  return {
    data,
    close,
  }
}

export type ClashProbeResult = ProbeResult

export const probeClashChannel = async (
  backend: Backend,
  timeout: number,
  signal?: AbortSignal,
): Promise<ClashProbeResult> => {
  throwIfProbeAborted(signal)
  const controller = new AbortController()
  const timeoutId = setTimeout(() => controller.abort(), timeout)
  const onAbort = () => controller.abort()
  signal?.addEventListener('abort', onAbort, { once: true })
  try {
    const res = await fetch(getBackendProbeUrl(backend), {
      method: 'GET',
      headers: backend.password ? { Authorization: `Bearer ${backend.password}` } : {},
      credentials: 'omit',
      signal: controller.signal,
    })
    throwIfProbeAborted(signal)
    if (res.ok) {
      const data = await res.json().catch((error) => {
        if (controller.signal.aborted || !(error instanceof SyntaxError)) throw error
        return null
      })
      throwIfProbeAborted(signal)
      return typeof data?.version === 'string' && data.version.length > 0
        ? { ok: true }
        : { ok: false, kind: 'http', message: 'Invalid Clash API version response' }
    }
    return {
      ok: false,
      kind: res.status === 401 ? 'unauthorized' : 'http',
      message: `HTTP ${res.status}`,
    }
  } catch {
    throwIfProbeAborted(signal)
    return { ok: false, kind: controller.signal.aborted ? 'timeout' : 'network' }
  } finally {
    clearTimeout(timeoutId)
    signal?.removeEventListener('abort', onAbort)
  }
}
