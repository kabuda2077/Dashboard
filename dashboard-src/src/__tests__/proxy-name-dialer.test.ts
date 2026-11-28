import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createApp, nextTick, ref } from 'vue'

const mockProxyMap = ref<Record<string, { icon?: string; 'dialer-proxy'?: string }>>({})

vi.mock('@/assembly/proxies', () => ({
  proxyMap: mockProxyMap,
}))

describe('ProxyName dialer proxy label', () => {
  beforeEach(() => {
    mockProxyMap.value = {}
  })

  afterEach(() => {
    document.body.replaceChildren()
  })

  it('renders dialer-proxy with an italic via label and supports filter highlighting', async () => {
    mockProxyMap.value = {
      'Relay-HK': { 'dialer-proxy': 'Entry-JP' },
      'Direct-US': {},
    }
    const { default: ProxyName } = await import('@/components/proxies/ProxyName.vue')

    const root = document.createElement('div')
    document.body.append(root)
    const app = createApp(ProxyName, { name: 'Relay-HK', filter: 'JP' })
    app.mount(root)
    await nextTick()
    try {
      const via = root.querySelector('span.italic')
      expect(via?.textContent).toBe('via')
      expect(root.textContent).toContain('Relay-HK')
      expect(root.textContent).toContain('Entry-JP')
      expect(root.textContent).not.toContain('(Entry-JP)')
      expect(root.querySelector('mark')?.textContent).toBe('JP')
    } finally {
      app.unmount()
      root.remove()
    }

    const plainRoot = document.createElement('div')
    document.body.append(plainRoot)
    const plainApp = createApp(ProxyName, { name: 'Direct-US' })
    plainApp.mount(plainRoot)
    await nextTick()
    try {
      expect(plainRoot.querySelector('span.italic')).toBeNull()
      expect(plainRoot.textContent?.trim()).toBe('Direct-US')
    } finally {
      plainApp.unmount()
      plainRoot.remove()
    }
  })
})
