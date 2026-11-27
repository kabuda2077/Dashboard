import {
  deleteFixedProxyAPI,
  patchConfigsAPI,
  reloadConfigsAPI,
  selectProxyAPI,
  toggleRuleDisabledAPI,
  updateGeoDataAPI,
  updateProxyProviderAPI,
} from '@/api/clash'
import { markNetworkDiagnosticsDirty } from '@/helper/networkDiagnostics'
import axios from 'axios'
import { beforeEach, expect, it, vi } from 'vitest'

const current = vi.hoisted(() => ({ value: true }))
vi.mock('axios', () => ({
  default: { put: vi.fn(), patch: vi.fn(), post: vi.fn(), delete: vi.fn() },
}))
vi.mock('@/composables/hostBridge', () => ({ postHostMessage: vi.fn() }))
vi.mock('@/helper/backendSession', () => ({
  captureBackendSession: () => ({ isCurrent: () => current.value }),
}))
vi.mock('@/helper/networkDiagnostics', () => ({ markNetworkDiagnosticsDirty: vi.fn() }))
vi.mock('@/helper/connectivity', () => ({
  getBackendProbeUrl: vi.fn(),
  throwIfProbeAborted: vi.fn(),
}))
vi.mock('@/helper/utils', () => ({ getUrlFromBackend: vi.fn() }))
vi.mock('@/store/setup', () => ({ activeBackend: { value: undefined } }))

beforeEach(() => {
  vi.clearAllMocks()
  current.value = true
  for (const method of [axios.put, axios.patch, axios.post, axios.delete])
    vi.mocked(method).mockResolvedValue({ data: {} })
})

it('leaves unrelated edits and observed selection/config readbacks out of explicit invalidation', async () => {
  await patchConfigsAPI({ 'log-level': 'debug', 'allow-lan': true, 'mixed-port': 7890 })
  await patchConfigsAPI({ mode: 'global', tun: { enable: true }, ipv6: true })
  await selectProxyAPI('Select', 'Exit')
  await updateProxyProviderAPI('Provider')
  expect(markNetworkDiagnosticsDirty).not.toHaveBeenCalled()
})

it('invalidates routing for rules and exit information only for changes that can change the outlet', async () => {
  await toggleRuleDisabledAPI({ 1: true })
  await updateGeoDataAPI()
  expect(vi.mocked(markNetworkDiagnosticsDirty).mock.calls).toEqual([['routing'], ['routing']])
  await patchConfigsAPI({ 'interface-name': 'Ethernet' })
  await reloadConfigsAPI()
  await deleteFixedProxyAPI('Select')
  expect(vi.mocked(markNetworkDiagnosticsDirty).mock.calls.slice(2)).toEqual([
    ['exit'],
    ['exit'],
    ['exit'],
  ])
})

it('does not invalidate anything for a failed write or a reply from an obsolete session', async () => {
  vi.mocked(axios.patch).mockRejectedValueOnce(new Error('write rejected'))
  await expect(toggleRuleDisabledAPI({ 1: true })).rejects.toThrow('write rejected')
  current.value = false
  await reloadConfigsAPI()
  expect(markNetworkDiagnosticsDirty).not.toHaveBeenCalled()
})
