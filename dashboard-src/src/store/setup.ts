import { hostState } from '@/desktop/hostBridge'
import type { Backend } from '@/types'
import { computed } from 'vue'

export const MANAGED_BACKEND_UUID = 'managed-local-core'

const parseManagedBackend = (): Backend | undefined => {
  const apiUrl = hostState.apiUrl?.trim()
  if (!apiUrl || hostState.apiStatus !== 'ready') {
    return undefined
  }

  try {
    const parsed = new URL(apiUrl)
    const protocol = parsed.protocol.replace(':', '') || 'http'
    const defaultPort = protocol === 'https' ? '443' : '80'
    return {
      type: 'clash',
      protocol,
      host: parsed.hostname,
      port: parsed.port || defaultPort,
      secondaryPath: parsed.pathname === '/' ? '' : parsed.pathname.replace(/^\/+|\/+$/g, ''),
      password: hostState.secret || '',
      uuid: `${MANAGED_BACKEND_UUID}:${hostState.activeCore}:${hostState.runtimeEpoch}`,
      label: `${hostState.activeCore} (${parsed.host})`,
      disableUpgradeCore: true,
      disableTunMode: hostState.activeCore === 'sing-box',
    }
  } catch {
    return undefined
  }
}

export const activeBackend = computed<Backend | undefined>(() => parseManagedBackend())

export const activeUuid = computed<string>(() => activeBackend.value?.uuid ?? '')

export const backendList = computed<Backend[]>(() =>
  activeBackend.value ? [activeBackend.value] : [],
)

export const setActiveBackend = (uuid: string) => {
  void uuid
}
