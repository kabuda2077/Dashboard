import { useIsSettingVisible } from '@/composables/use-setting-visibility'
import { BACKEND_ITEM_KEYS } from '@/config/settings-items'
import {
  hostBridgeReady,
  hostState,
  openCoreRelease,
  relaunchElevated,
  upgradeManagedCore,
} from '@/desktop/hostBridge'
import { notifyHostResult } from '@/desktop/hostNotice'
import { ArrowTopRightOnSquareIcon, ArrowUpCircleIcon } from '@heroicons/vue/24/outline'
import { computed, ref, type Component } from 'vue'

export interface DesktopCoreActionItem {
  key: string
  label: string
  icon: Component
  running: boolean
  disabled?: boolean
  title?: string
  run: () => Promise<void>
}

export const useDesktopBackendSettings = () => {
  const k = BACKEND_ITEM_KEYS
  const isVisibleIPCheck = useIsSettingVisible(k.autoIPCheckWhenStart)
  const isVisibleConnectionCheck = useIsSettingVisible(k.autoConnectionCheckWhenStart)

  const tunRequiresAdmin = computed(
    () => hostBridgeReady.value && hostState.activeCore === 'mihomo' && !hostState.isAdministrator,
  )
  const relaunchingAdmin = ref(false)

  const onRelaunchElevated = async () => {
    if (relaunchingAdmin.value) return
    relaunchingAdmin.value = true
    try {
      const res = await relaunchElevated()
      notifyHostResult(res)
    } finally {
      relaunchingAdmin.value = false
    }
  }

  const desktopUpgradeAction = computed<DesktopCoreActionItem | null>(() => {
    if (!hostBridgeReady.value) return null
    const manual = hostState.coreUpdateMode === 'manual'
    const canRun = manual
      ? Boolean(hostState.coreReleaseUrl)
      : hostState.coreUpdateMode === 'automatic' &&
        hostState.coreStatus === 'running' &&
        hostState.apiStatus === 'ready'

    return {
      key: k.upgradeCore,
      label: 'upgradeCore',
      icon: manual ? ArrowTopRightOnSquareIcon : ArrowUpCircleIcon,
      running: hostState.coreUpgrading,
      disabled: !canRun,
      run: async () => {
        if (!canRun || hostState.coreUpgrading) return
        const res = manual ? await openCoreRelease() : await upgradeManagedCore()
        notifyHostResult(res)
      },
    }
  })

  const hasVisibleStartupChecks = computed(
    () => isVisibleIPCheck.value || isVisibleConnectionCheck.value,
  )

  return {
    tunRequiresAdmin,
    relaunchingAdmin,
    onRelaunchElevated,
    desktopUpgradeAction,
    hasVisibleStartupChecks,
  }
}
