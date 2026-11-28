import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createApp, defineComponent, nextTick } from 'vue'

describe('DashboardSettings dialog', () => {
  beforeEach(() => {
    vi.resetModules()
    localStorage.clear()
    Reflect.deleteProperty(window, 'chrome')
  })

  afterEach(() => {
    Reflect.deleteProperty(window, 'chrome')
    vi.doUnmock('@/components/common/DialogWrapper.vue')
  })

  const mountDialog = async (desktop: boolean) => {
    if (desktop) {
      Object.defineProperty(window, 'chrome', {
        configurable: true,
        value: {
          webview: {
            postMessage: vi.fn(),
            addEventListener: vi.fn(),
            removeEventListener: vi.fn(),
          },
        },
      })
    } else {
      Reflect.deleteProperty(window, 'chrome')
    }
    vi.doMock('@/components/common/DialogWrapper.vue', () => ({
      default: defineComponent({
        props: { modelValue: { type: Boolean, default: false } },
        template: '<div v-if="modelValue" class="dialog-mock"><slot /></div>',
      }),
    }))

    const [{ default: DashboardSettings }, { i18n }] = await Promise.all([
      import('@/components/common/DashboardSettings.vue'),
      import('@/i18n'),
    ])
    const root = document.createElement('div')
    document.body.append(root)
    const app = createApp(DashboardSettings)
    app.use(i18n)
    app.mount(root)
    await nextTick()

    const trigger = root.querySelector<HTMLButtonElement>('button')
    expect(trigger).not.toBeNull()
    trigger!.click()
    await nextTick()

    return {
      root,
      cleanup: () => {
        app.unmount()
        root.remove()
      },
    }
  }

  it('hides core sync and URL import controls in desktop mode while keeping file export/import', async () => {
    const { root, cleanup } = await mountDialog(true)
    try {
      const { i18n } = await import('@/i18n')
      const t = i18n.global.t
      const text = root.textContent ?? ''
      expect(text).toContain(t('dashboardSettingsJsonFile'))
      expect(text).toContain(t('exportSettings'))
      expect(text).toContain(t('importFromFile'))
      expect(text).not.toContain(t('dashboardSettingsCore'))
      expect(text).not.toContain(t('dashboardSettingsUrl'))
      expect(text).not.toContain(t('importFromUrl'))
      expect(text).not.toContain(t('autoImportFromUrl'))
    } finally {
      cleanup()
    }
  })

  it('shows core sync, file export/import, and URL import controls in browser mode', async () => {
    const { root, cleanup } = await mountDialog(false)
    try {
      const { i18n } = await import('@/i18n')
      const t = i18n.global.t
      const text = root.textContent ?? ''
      expect(text).toContain(t('dashboardSettingsCore'))
      expect(text).toContain(t('dashboardSettingsJsonFile'))
      expect(text).toContain(t('exportSettings'))
      expect(text).toContain(t('importFromFile'))
      expect(text).toContain(t('dashboardSettingsUrl'))
      expect(text).toContain(t('importFromUrl'))
      expect(text).toContain(t('autoImportFromUrl'))
    } finally {
      cleanup()
    }
  })
})

describe('importStartupSettings', () => {
  beforeEach(() => {
    vi.resetModules()
  })

  afterEach(() => {
    vi.doUnmock('@/composables/hostBridge')
    vi.doUnmock('@/helper/auto-import-settings')
    vi.doUnmock('@/helper/request-error')
  })

  it('skips automatic URL import on startup in desktop mode even when enabled', async () => {
    const importSettingsFromUrl = vi.fn().mockResolvedValue(true)
    const notifyRequestError = vi.fn()
    vi.doMock('@/composables/hostBridge', () => ({ hasHostBridge: true }))
    vi.doMock('@/helper/auto-import-settings', () => ({
      autoImportSettings: { value: true },
      importSettingsFromUrl,
    }))
    vi.doMock('@/helper/request-error', () => ({ notifyRequestError }))

    const { importStartupSettings } = await import('@/helper/appStartup')
    await importStartupSettings()

    expect(importSettingsFromUrl).not.toHaveBeenCalled()
    expect(notifyRequestError).not.toHaveBeenCalled()
  })

  it('runs automatic URL import once on startup in browser mode when enabled', async () => {
    const importSettingsFromUrl = vi.fn().mockResolvedValue(true)
    const notifyRequestError = vi.fn()
    vi.doMock('@/composables/hostBridge', () => ({ hasHostBridge: false }))
    vi.doMock('@/helper/auto-import-settings', () => ({
      autoImportSettings: { value: true },
      importSettingsFromUrl,
    }))
    vi.doMock('@/helper/request-error', () => ({ notifyRequestError }))

    const { importStartupSettings } = await import('@/helper/appStartup')
    await importStartupSettings()
    await importStartupSettings()

    expect(importSettingsFromUrl).toHaveBeenCalledOnce()
    expect(notifyRequestError).not.toHaveBeenCalled()
  })
})
