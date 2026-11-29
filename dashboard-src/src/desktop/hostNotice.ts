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
  elevation_cancelled: 'desktop.errElevationCancelled',
  elevation_account_mismatch: 'desktop.errElevationAccountMismatch',
  elevation_failed: 'desktop.errElevationFailed',
  autostart_ownership_mismatch: 'desktop.errAutostartOwnershipMismatch',
  autostart_elevation_cancelled: 'desktop.errAutostartElevationCancelled',
  autostart_elevation_failed: 'desktop.errAutostartElevationFailed',
  autostart_scheduler_timeout: 'desktop.errAutostartSchedulerTimeout',
  autostart_scheduler_failed: 'desktop.errAutostartSchedulerFailed',
  autostart_verification_failed: 'desktop.errAutostartVerificationFailed',
  autostart_not_saved: 'desktop.errAutostartNotSaved',
  autostart_rollback_failed: 'desktop.errAutostartRollbackFailed',
  busy: 'desktop.errBusy',
  closing: 'desktop.errClosing',
  host_unavailable: 'desktop.errHostUnavailable',
  host_timeout: 'desktop.errHostTimeout',
}

const WARNING_CODES = new Set(['elevation_cancelled', 'autostart_elevation_cancelled', 'busy'])

export const notifyHostResult = (response: BridgeResponse) => {
  if (response.ok) {
    if (response.errorCode === 'elevation_relaunching') {
      showNotification({
        content: 'desktop.elevationRelaunching',
        type: 'alert-info',
      })
    }
    return
  }

  const code = response.errorCode ?? ''
  const key = ERROR_KEY_MAP[code] || 'desktop.errUnknown'
  showNotification({
    content: key,
    params:
      code === 'core_start_failed' && response.detail ? { detail: response.detail } : undefined,
    type: WARNING_CODES.has(code) ? 'alert-warning' : 'alert-error',
  })
}

export const notifyHostError = notifyHostResult
