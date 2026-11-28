import { showNotification } from '@/helper/notification'
import type { BridgeResponse } from './hostBridge'

const ERROR_KEY_MAP: Record<string, string> = {
  core_exe_missing: 'desktop.errCoreExeMissing',
  core_config_missing: 'desktop.errCoreConfigMissing',
  config_path_empty: 'desktop.errConfigPathEmpty',
  config_not_found: 'desktop.errConfigNotFound',
  config_read_failed: 'desktop.errConfigReadFailed',
  config_invalid: 'desktop.errConfigInvalid',
  controller_missing: 'desktop.errControllerMissing',
  controller_invalid: 'desktop.errControllerInvalid',
  core_start_failed: 'desktop.errCoreStartFailed',
  host_unavailable: 'desktop.errHostUnavailable',
  host_timeout: 'desktop.errHostTimeout',
}

export const notifyHostError = (response: BridgeResponse) => {
  if (response.ok) return
  const key = (response.errorCode && ERROR_KEY_MAP[response.errorCode]) || 'desktop.errUnknown'
  showNotification({
    content: key,
    params: response.detail ? { detail: response.detail } : undefined,
    type: 'alert-error',
  })
}
