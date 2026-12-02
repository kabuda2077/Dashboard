<template>
  <div
    v-if="hasVisibleItems"
    class="text-sm"
  >
    <template v-if="hasVisibleActions">
      <div class="settings-section-label">{{ $t('settingsSectionCoreOperations') }}</div>
      <div class="settings-grid">
        <SettingItem
          v-for="action in coreActions"
          :key="action.key"
          :setting-key="action.key"
        >
          <div class="setting-item-label">{{ $t(action.label) }}</div>
          <button
            class="btn btn-sm min-w-11"
            :disabled="action.running || action.disabled"
            :title="action.title"
            :aria-label="$t(action.label)"
            @click="action.run()"
          >
            <span
              v-if="action.running"
              class="loading loading-spinner h-4 w-4"
            ></span>
            <component
              :is="action.icon"
              v-else
              class="h-4 w-4"
            />
          </button>
        </SettingItem>
      </div>
    </template>

    <template v-if="hasVisibleNetworkSettings">
      <div class="settings-section-label">{{ $t('settingsSectionNetworkListening') }}</div>
      <div class="settings-grid">
        <SettingItem
          :setting-key="k.ports"
          class="py-3"
        >
          <div class="flex w-full flex-col gap-3">
            <div class="setting-item-label">{{ $t('ports') }}</div>
            <BackendPortsGrid />
          </div>
        </SettingItem>
        <SettingItem
          :setting-key="k.tunMode"
          :when="!!configs?.tun && !activeBackend?.disableTunMode"
        >
          <div class="setting-item-label">
            {{ $t('tunMode') }}
            <span
              v-if="tunRequiresAdmin"
              class="text-warning text-xs font-normal"
            >
              {{ $t('desktop.tunNeedsAdmin') }}
            </span>
          </div>
          <div class="flex items-center gap-2">
            <button
              v-if="tunRequiresAdmin"
              type="button"
              class="btn btn-xs btn-warning btn-soft"
              :disabled="relaunchingAdmin"
              @click="onRelaunchElevated"
            >
              {{ $t('desktop.relaunchAsAdmin') }}
            </button>
            <input
              v-model="configs!.tun.enable"
              class="toggle"
              type="checkbox"
              :disabled="tunRequiresAdmin"
              @change="handlerTunModeChange"
            />
          </div>
        </SettingItem>
        <SettingItem
          :setting-key="k.tunStack"
          :when="canShowTunStack"
          class="settings-dependent-item"
        >
          <div class="setting-item-label">{{ $t('tunStack') }}</div>
          <SelectInput
            v-model="tunStack"
            class="select select-sm min-w-24"
            :disabled="tunRequiresAdmin"
            :options="tunStackOptions"
          />
        </SettingItem>
        <SettingItem
          :setting-key="k.allowLan"
          :when="!!configs"
        >
          <div class="setting-item-label">{{ $t('allowLan') }}</div>
          <input
            v-model="configs!['allow-lan']"
            class="toggle"
            type="checkbox"
            @change="handlerAllowLanChange"
          />
        </SettingItem>
      </div>
    </template>

    <BackendStartupChecks />
  </div>
</template>

<script setup lang="ts">
import { can } from '@/assembly/backend'
import {
  configs,
  fetchConfigs,
  flushDNSCache,
  flushFakeIP,
  reloadConfigs,
  updateConfigs,
  updateGeoData,
} from '@/assembly/config'
import { flushSmartGroupWeights, hasSmartGroup } from '@/assembly/proxies'
import SelectInput, { type SelectOption } from '@/components/common/SelectInput.vue'
import BackendPortsGrid from '@/components/settings/backend/BackendPortsGrid.vue'
import SettingItem from '@/components/settings/SettingItem.vue'
import { useIsSettingVisible } from '@/composables/use-setting-visibility'
import { BACKEND_ITEM_KEYS } from '@/config/settings-items'
import { ROUTE_NAME, SETTINGS_MENU_KEY, TUN_STACK } from '@/constant'
import {
  useDesktopBackendSettings,
  type DesktopCoreActionItem as ActionItem,
} from '@/desktop/backendSettings'
import BackendStartupChecks from '@/desktop/BackendStartupChecks.vue'
import { notifyActionPending, showNotification } from '@/helper/notification'
import { notifyRequestError } from '@/helper/request-error'
import { isSettingVisible } from '@/helper/settings'
import { activeBackend } from '@/store/setup'
import {
  CircleStackIcon,
  CpuChipIcon,
  GlobeAltIcon,
  TrashIcon,
} from '@heroicons/vue/24/outline'
import { computed, reactive, watch } from 'vue'
import { useRoute } from 'vue-router'

const k = BACKEND_ITEM_KEYS
const route = useRoute()

watch(
  () => [route.name, route.query.section, activeBackend.value?.uuid],
  ([name, section, uuid]) => {
    if (uuid && name === ROUTE_NAME.settings && section === SETTINGS_MENU_KEY.backend) {
      void fetchConfigs().catch(() => {})
    }
  },
  { immediate: true },
)

const isVisiblePorts = useIsSettingVisible(k.ports)
const isVisibleTunMode = useIsSettingVisible(k.tunMode)
const isVisibleTunStack = useIsSettingVisible(k.tunStack)
const isVisibleAllowLan = useIsSettingVisible(k.allowLan)
const {
  tunRequiresAdmin,
  relaunchingAdmin,
  onRelaunchElevated,
  desktopUpgradeAction,
  hasVisibleStartupChecks,
} = useDesktopBackendSettings()

const runningMap = reactive<Record<string, boolean>>({})

const wrapAction = (key: string, label: string, fn: () => Promise<void>) => async () => {
  if (runningMap[key]) return
  runningMap[key] = true
  const notifyKey = notifyActionPending(label)
  try {
    await fn()
    showNotification({ key: notifyKey, content: 'operateSuccess', type: 'alert-success' })
  } catch (error) {
    notifyRequestError(error, notifyKey)
  } finally {
    runningMap[key] = false
  }
}

const coreActions = computed<ActionItem[]>(() => {
  const list: ActionItem[] = []
  if (can('reloadConfigs')) {
    list.push({
      key: k.reloadConfigs,
      label: 'reloadConfigs',
      icon: CpuChipIcon,
      running: !!runningMap[k.reloadConfigs],
      run: wrapAction(k.reloadConfigs, 'reloadConfigs', async () => {
        await reloadConfigs()
        await fetchConfigs()
      }),
    })
  }
  if (can('updateGeoDatabase')) {
    list.push({
      key: k.updateGeoDatabase,
      label: 'updateGeoDatabase',
      icon: GlobeAltIcon,
      running: !!runningMap[k.updateGeoDatabase],
      run: wrapAction(k.updateGeoDatabase, 'updateGeoDatabase', updateGeoData),
    })
  }
  if (can('flushDNSCache')) {
    list.push({
      key: k.flushDNSCache,
      label: 'flushDNSCache',
      icon: TrashIcon,
      running: !!runningMap[k.flushDNSCache],
      run: wrapAction(k.flushDNSCache, 'flushDNSCache', flushDNSCache),
    })
  }
  if (can('flushFakeIP')) {
    list.push({
      key: k.flushFakeIP,
      label: 'flushFakeIP',
      icon: CircleStackIcon,
      running: !!runningMap[k.flushFakeIP],
      run: wrapAction(k.flushFakeIP, 'flushFakeIP', flushFakeIP),
    })
  }
  if (desktopUpgradeAction.value) {
    list.push(desktopUpgradeAction.value)
  }
  if (hasSmartGroup.value) {
    list.push({
      key: k.flushSmartWeights,
      label: 'flushSmartWeights',
      icon: TrashIcon,
      running: !!runningMap[k.flushSmartWeights],
      run: wrapAction(k.flushSmartWeights, 'flushSmartWeights', flushSmartGroupWeights),
    })
  }
  return list
})

const canShowTunMode = computed(
  () => isVisibleTunMode.value && !activeBackend.value?.disableTunMode,
)
const canShowTunStack = computed(
  () =>
    !!configs.value?.tun?.stack && isVisibleTunStack.value && !activeBackend.value?.disableTunMode,
)

const hasVisibleActions = computed(() =>
  coreActions.value.some((action) => isSettingVisible(action.key)),
)
const hasVisibleNetworkSettings = computed(
  () =>
    can('configPatch') &&
    !!configs.value &&
    (isVisiblePorts.value ||
      (!!configs.value.tun && canShowTunMode.value) ||
      canShowTunStack.value ||
      isVisibleAllowLan.value),
)
const hasVisibleItems = computed(
  () =>
    hasVisibleActions.value || hasVisibleNetworkSettings.value || hasVisibleStartupChecks.value,
)

const handlerTunModeChange = async () => {
  try {
    await updateConfigs({ tun: { enable: configs.value?.tun.enable } })
  } catch (error) {
    notifyRequestError(error)
  }
}

const tunStackOptions = computed<SelectOption<string>[]>(() => {
  const options: SelectOption<string>[] = Object.values(TUN_STACK).map((value) => ({
    value,
    label: value,
  }))
  const current = configs.value?.tun?.stack
  if (current && !options.some((option) => option.value === current)) {
    options.unshift({ value: current, label: current })
  }
  return options
})

const tunStack = computed<string>({
  get: () => configs.value?.tun?.stack ?? '',
  set: (stack) => {
    if (!configs.value?.tun) return
    configs.value.tun.stack = stack
    void handlerTunStackChange(stack)
  },
})

const handlerTunStackChange = async (stack: string) => {
  try {
    await updateConfigs({ tun: { enable: configs.value?.tun.enable, stack } })
  } catch (error) {
    notifyRequestError(error)
  }
}

const handlerAllowLanChange = async () => {
  try {
    await updateConfigs({ ['allow-lan']: configs.value?.['allow-lan'] })
  } catch (error) {
    notifyRequestError(error)
  }
}
</script>
