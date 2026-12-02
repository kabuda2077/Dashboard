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
  upgrade_not_running: 'desktop.errUpgradeNotRunning',
  upgrade_api_not_ready: 'desktop.errUpgradeApiNotReady',
  upgrade_manual_only: 'desktop.errUpgradeManualOnly',
  upgrade_unknown_source: 'desktop.errUpgradeUnknownSource',
  upgrade_unauthorized: 'desktop.errUpgradeUnauthorized',
  upgrade_forbidden: 'desktop.errUpgradeForbidden',
  upgrade_unsupported: 'desktop.errUpgradeUnsupported',
  upgrade_timeout: 'desktop.errUpgradeTimeout',
  upgrade_unconfirmed: 'desktop.errUpgradeUnconfirmed',
  upgrade_failed: 'desktop.errUpgradeFailed',
  update_check_failed: 'desktop.errUpdateCheckFailed',
  busy: 'desktop.errBusy',
  closing: 'desktop.errClosing',
  host_unavailable: 'desktop.errHostUnavailable',
  host_timeout: 'desktop.errHostTimeout',
}

const WARNING_CODES = new Set([
  'elevation_cancelled',
  'autostart_elevation_cancelled',
  'busy',
  'upgrade_manual_only',
  'upgrade_not_running',
  'upgrade_api_not_ready',
])

export const resolveHostErrorKey = (code?: string | null) =>
  (code && ERROR_KEY_MAP[code]) || 'desktop.errUnknown'

export const notifyHostResult = (response: BridgeResponse) => {
  if (response.ok) {
    if (response.errorCode === 'elevation_relaunching') {
      showNotification({
        content: 'desktop.elevationRelaunching',
        type: 'alert-info',
      })
    } else if (response.errorCode === 'upgraded') {
      showNotification({
        content: response.detail ? 'desktop.coreUpgraded' : 'desktop.coreUpgradedDone',
        params: response.detail ? { version: response.detail } : undefined,
        type: 'alert-success',
      })
    } else if (response.errorCode === 'upgrade_already_latest') {
      showNotification({
        content: 'desktop.coreAlreadyLatest',
        type: 'alert-info',
      })
    } else if (response.errorCode === 'update_available') {
      showNotification({
        content: response.detail ? 'desktop.coreUpdateFound' : 'desktop.coreUpdateFoundNoVersion',
        params: response.detail ? { version: response.detail } : undefined,
        type: 'alert-success',
      })
    }
    return
  }

  const code = response.errorCode ?? ''
  const key = ERROR_KEY_MAP[code] || 'desktop.errUnknown'
  showNotification({
    content: key,
    params:
      (code === 'core_start_failed' ||
        code === 'upgrade_failed' ||
        code === 'update_check_failed') &&
      response.detail
        ? { detail: response.detail }
        : undefined,
    type: WARNING_CODES.has(code) ? 'alert-warning' : 'alert-error',
  })
}

export const notifyHostError = notifyHostResult
