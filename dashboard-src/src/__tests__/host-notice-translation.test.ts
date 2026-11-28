import { HostBridgeError } from '@/composables/hostBridge'
import { LANG } from '@/constant'
import { formatHostError, formatHostNotice, showHostNotice } from '@/helper/hostNotice'
import { initNotification } from '@/helper/notification'
import { i18n } from '@/i18n'
import { desktopEn, desktopZh } from '@/i18n/desktop'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ref } from 'vue'

describe('host notice translation', () => {
  beforeEach(() => {
    vi.useFakeTimers()
    i18n.global.locale.value = LANG.ZH_CN
  })

  afterEach(() => {
    vi.clearAllTimers()
    vi.useRealTimers()
    i18n.global.locale.value = LANG.ZH_CN
    document.body.replaceChildren()
  })

  it('keeps desktopZh.result and desktopEn.result key sets identical', () => {
    expect(Object.keys(desktopZh.result).sort()).toEqual(Object.keys(desktopEn.result).sort())
  })

  it.each([
    [LANG.ZH_CN, desktopZh.result.autostartElevationCancelled],
    [LANG.EN_US, desktopEn.result.autostartElevationCancelled],
  ])('translates cancelled UAC without appending raw English text (%s)', (locale, expected) => {
    i18n.global.locale.value = locale
    const text = formatHostNotice({
      code: 'autostartElevationCancelled',
      message: 'UAC request was cancelled.',
    })
    expect(text).toBe(expected)
    expect(text).not.toContain('UAC request was cancelled.')
  })

  it.each([
    [LANG.ZH_CN, '：'],
    [LANG.EN_US, ': '],
  ])('prefixes generic failure detail with translated summary (%s)', (locale, separator) => {
    i18n.global.locale.value = locale
    const text = formatHostNotice({
      code: 'operationFailed',
      message: 'Access to the path is denied.',
    })
    expect(text).toBe(
      `${i18n.global.t('desktop.result.operationFailed')}${separator}Access to the path is denied.`,
    )
  })

  it('translates dedicated scheduler and elevation errors while preserving diagnostic detail', () => {
    i18n.global.locale.value = LANG.EN_US
    expect(
      formatHostNotice({
        code: 'autostartElevationFailed',
        message: 'Elevated autostart manager exited with code 2.',
      }),
    ).toBe(
      `${desktopEn.result.autostartElevationFailed}: Elevated autostart manager exited with code 2.`,
    )
    expect(
      formatHostNotice({
        code: 'autostartSchedulerFailed',
        message: 'ERROR: Access is denied.',
      }),
    ).toBe(`${desktopEn.result.autostartSchedulerFailed}: ERROR: Access is denied.`)
  })

  it('translates HostBridgeError instances in both Chinese and English', () => {
    const err = new HostBridgeError('invalidHostResult')
    i18n.global.locale.value = LANG.ZH_CN
    expect(formatHostError(err)).toBe(desktopZh.result.invalidHostResult)
    i18n.global.locale.value = LANG.EN_US
    expect(formatHostError(err)).toBe(desktopEn.result.invalidHostResult)

    const timeoutErr = new HostBridgeError('hostTimeout')
    i18n.global.locale.value = LANG.ZH_CN
    expect(formatHostError(timeoutErr)).toBe(desktopZh.result.hostTimeout)
    i18n.global.locale.value = LANG.EN_US
    expect(formatHostError(timeoutErr)).toBe(desktopEn.result.hostTimeout)
  })

  it('renders structured notices safely in toast notifications', () => {
    const root = document.createElement('div')
    document.body.append(root)
    initNotification(ref(root))
    i18n.global.locale.value = LANG.ZH_CN
    showHostNotice({ code: 'operationFailed', message: '<img src=x onerror=alert(1)>' }, 'error')
    expect(root.querySelector('img')).toBeNull()
    expect(root.querySelector('.app-toast__content')?.textContent).toBe(
      `${desktopZh.result.operationFailed}：<img src=x onerror=alert(1)>`,
    )
  })
})
