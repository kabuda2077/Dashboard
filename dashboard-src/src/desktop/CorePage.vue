<template>
  <div class="desktop-core-page flex h-full flex-col overflow-hidden">
    <!-- Differentiated Core Topbar (outside scroll area so scrolled cards never bleed behind) -->
    <div
      class="z-30 grid shrink-0 grid-cols-1 items-center gap-3 px-3 py-3 lg:grid-cols-2"
      data-window-drag
    >
      <div class="flex min-w-0 items-center gap-2 pr-[9.25rem] lg:pr-0">
        <!-- External Status Dot (outside status box) -->
        <span
          class="mr-0.5 ml-1 h-2.5 w-2.5 shrink-0 rounded-full transition-all"
          :class="externalDotClass"
          :title="`${hostState.activeCore} · ${statusLabel}`"
        />

        <!-- Widened Read-Only Status Box -->
        <div class="desktop-core-status-box text-sm">
          <div class="flex min-w-0 items-center gap-1.5 overflow-hidden">
            <span class="shrink-0 font-medium">{{ hostState.activeCore }}</span>
            <span
              v-if="hostState.coreStatus !== 'running'"
              class="text-base-content/60 shrink-0 text-xs"
            >
              {{ statusLabel }}
            </span>
            <span
              v-if="effectiveTunEnabled !== null"
              class="text-base-content/55 hidden truncate text-xs sm:inline"
              :title="
                hostState.activeCore === 'sing-box'
                  ? `${$t('desktop.tunStatus')} · ${$t('desktop.readOnly')}`
                  : $t('desktop.tunStatus')
              "
            >
              · TUN {{ tunStatusLabel }}
            </span>
            <span
              v-if="apiWarningLabel"
              class="text-warning hidden truncate text-xs sm:inline"
              :title="apiWarningLabel"
            >
              · {{ apiWarningLabel }}
            </span>
          </div>
          <div
            v-if="hostState.coreVersion || hostState.processId"
            class="text-base-content/55 flex shrink-0 items-center gap-2 font-mono text-xs tabular-nums"
            :title="hostState.processId ? `PID ${hostState.processId}` : undefined"
          >
            <span v-if="hostState.coreVersion">{{ hostState.coreVersion }}</span>
            <span
              v-if="hostState.processId"
              class="hidden 2xl:inline"
            >
              PID {{ hostState.processId }}
            </span>
          </div>
        </div>

        <!-- Segmented Core Actions Pill -->
        <div class="flex shrink-0 items-center gap-1.5">
          <div class="desktop-core-action-group">
            <button
              v-if="isRunning && hostState.activeCore === 'mihomo'"
              type="button"
              class="desktop-core-action-item"
              :disabled="!canReloadConfig"
              :title="reloadConfigTooltip"
              @click="onReloadConfig"
            >
              <span
                v-if="reloadingConfig"
                class="loading loading-spinner h-3.5 w-3.5"
              />
              <BoltIcon v-else />
              <span>{{ $t('desktop.reloadShort') }}</span>
            </button>

            <button
              v-if="isRunning"
              type="button"
              class="desktop-core-action-item"
              :disabled="busy"
              @click="onRestart"
            >
              <ArrowPathIcon />
              <span>{{ $t('desktop.restartShort') }}</span>
            </button>

            <div
              ref="switcherRef"
              class="relative shrink-0"
            >
              <button
                type="button"
                class="desktop-core-action-item"
                :disabled="busy"
                :title="$t('desktop.switchCoreTooltip')"
                @click="toggleSwitchConfirm"
              >
                <ArrowsRightLeftIcon />
                <span>{{ $t('desktop.switchCore') }}</span>
              </button>

              <div
                v-if="switchConfirmOpen"
                data-no-drag
                class="border-base-content/15 bg-base-100 absolute top-full right-0 z-50 mt-2 w-60 rounded-xl border p-3 text-xs shadow-lg sm:right-auto sm:left-0"
              >
                <div class="text-base-content/85 leading-5">
                  {{
                    isRunning
                      ? $t('desktop.switchCoreConfirm', {
                          current: hostState.activeCore,
                          target: otherCore,
                        })
                      : $t('desktop.switchCoreStoppedConfirm', {
                          target: otherCore,
                        })
                  }}
                </div>
                <div class="mt-2.5 flex justify-end gap-1.5">
                  <button
                    type="button"
                    class="text-base-content/60 hover:bg-base-200/70 hover:text-base-content cursor-pointer rounded-md px-2.5 py-1 text-xs transition-colors"
                    @click="closeSwitchConfirm"
                  >
                    {{ $t('desktop.cancelAction') }}
                  </button>
                  <button
                    type="button"
                    class="bg-primary text-primary-content cursor-pointer rounded-md px-2.5 py-1 text-xs font-medium"
                    :disabled="busy"
                    @click="confirmCoreSwitch"
                  >
                    {{ $t('desktop.confirmSwitch') }}
                  </button>
                </div>
              </div>
            </div>

            <template v-if="isRunning">
              <span
                class="desktop-core-action-divider"
                aria-hidden="true"
              />
              <button
                type="button"
                class="desktop-core-action-item desktop-core-action-stop"
                :disabled="busy"
                @click="onStop"
              >
                <PowerIcon />
                <span>{{ $t('desktop.stopShort') }}</span>
              </button>
            </template>
          </div>

          <button
            v-if="!isRunning"
            type="button"
            class="desktop-core-action-start"
            :disabled="busy"
            @click="onStart"
          >
            <PlayIcon />
            <span>{{ $t('desktop.startShort') }}</span>
          </button>
        </div>
      </div>

      <div class="hidden h-9 items-center pr-[9.25rem] lg:flex" />
    </div>

    <!-- 3-Row Full-Width Scrollable Content -->
    <div class="flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto px-3 pt-1 pb-6 text-sm">
      <!-- Row 1: Core Config + Desktop Behavior -->
      <div class="grid grid-cols-1 items-stretch gap-3 lg:grid-cols-2">
        <!-- Left Section: Core Config -->
        <section class="flex min-w-0 flex-col">
          <div class="desktop-section-header">
            <span class="desktop-section-title">
              {{ $t('desktop.coreConfigTitle') }}
            </span>
            <button
              v-if="pathsDirty"
              type="button"
              class="btn btn-primary btn-xs font-normal"
              :disabled="busy"
              @click="onSavePaths"
            >
              {{ $t('desktop.saveChanges') }}
            </button>
          </div>

          <div class="bg-base-100 flex flex-1 flex-col overflow-hidden rounded-xl">
            <div class="setting-item flex-col items-stretch! sm:flex-row sm:items-center!">
              <span class="w-20 shrink-0 text-sm">
                {{ $t('desktop.coreProgram') }}
              </span>
              <div class="flex min-w-0 flex-1 items-center gap-2">
                <input
                  v-model="exePathInput"
                  type="text"
                  class="input input-sm min-w-0 flex-1 font-mono text-sm"
                  :placeholder="
                    hostState.activeCore === 'sing-box'
                      ? 'C:\\path\\to\\sing-box.exe'
                      : 'C:\\path\\to\\mihomo.exe'
                  "
                />
                <button
                  type="button"
                  class="btn btn-sm shrink-0 font-normal"
                  :disabled="busy"
                  @click="onBrowse('exe')"
                >
                  {{ $t('desktop.choose') }}
                </button>
                <button
                  type="button"
                  class="btn btn-sm shrink-0 font-normal"
                  :disabled="!exePathInput"
                  @click="onOpenLocation('exe')"
                >
                  {{ $t('desktop.location') }}
                </button>
              </div>
            </div>

            <div class="setting-item flex-col items-stretch! sm:flex-row sm:items-center!">
              <span class="w-20 shrink-0 text-sm">
                {{ $t('desktop.coreConfigFile') }}
              </span>
              <div class="flex min-w-0 flex-1 items-center gap-2">
                <input
                  v-model="configPathInput"
                  type="text"
                  class="input input-sm min-w-0 flex-1 font-mono text-sm"
                  :placeholder="
                    hostState.activeCore === 'sing-box'
                      ? 'C:\\path\\to\\config.json'
                      : 'C:\\path\\to\\config.yaml'
                  "
                />
                <button
                  type="button"
                  class="btn btn-sm shrink-0 font-normal"
                  :disabled="busy"
                  @click="onBrowse('config')"
                >
                  {{ $t('desktop.choose') }}
                </button>
                <button
                  type="button"
                  class="btn btn-sm shrink-0 font-normal"
                  :disabled="!configPathInput"
                  @click="onOpenLocation('config')"
                >
                  {{ $t('desktop.location') }}
                </button>
              </div>
            </div>

            <div
              v-if="hostState.configError"
              class="setting-item bg-warning/10 text-warning min-h-0 py-2 text-xs"
            >
              {{ $t(configErrorKey) }}
            </div>

            <div class="setting-item flex-col items-stretch! sm:flex-row sm:items-center!">
              <span class="w-20 shrink-0 text-sm">
                {{ $t('desktop.apiController') }}
              </span>
              <button
                type="button"
                class="input input-sm flex min-w-0 flex-1 items-center gap-2 bg-[var(--desktop-inner-surface)] text-left transition-colors"
                :class="
                  hostState.apiUrl
                    ? 'cursor-pointer hover:bg-[var(--desktop-inner-surface-hover)]'
                    : 'cursor-default'
                "
                :disabled="!hostState.apiUrl"
                :title="hostState.apiUrl ? $t('desktop.apiCopyTip') : undefined"
                @click="copyApiUrl"
              >
                <span
                  class="min-w-0 flex-1 truncate font-mono text-sm tabular-nums"
                  :class="hostState.apiUrl ? '' : 'text-base-content/45'"
                >
                  {{ formattedApiHost || $t('desktop.notConfigured') }}
                </span>
                <span
                  class="shrink-0 text-xs select-none"
                  :class="
                    hostState.apiStatus === 'unauthorized' ? 'text-warning' : 'text-base-content/45'
                  "
                >
                  {{ apiSecretInlineLabel }}
                </span>
              </button>
            </div>
          </div>
        </section>

        <!-- Right Section: Desktop Behavior -->
        <section class="flex min-w-0 flex-col">
          <div class="desktop-section-header">
            <span class="desktop-section-title">
              {{ $t('desktop.desktopBehaviorTitle') }}
            </span>
            <AppUpdateAction only-when-available />
          </div>

          <div class="bg-base-100 flex flex-1 flex-col overflow-hidden rounded-xl">
            <label class="setting-item cursor-pointer">
              <div class="setting-item-label flex items-center gap-2">
                <span>{{ $t('desktop.autoStartTitle') }}</span>
                <span
                  v-if="hostState.autoStartUpdating || autoStartPending"
                  class="text-base-content/45 text-xs"
                >
                  {{ $t('desktop.autoStartUpdating') }}
                </span>
              </div>
              <input
                type="checkbox"
                class="toggle shrink-0"
                :checked="hostState.autoStart"
                :disabled="hostState.autoStartUpdating || autoStartPending"
                @change="onToggleAutoStart($event)"
              />
            </label>

            <label class="setting-item cursor-pointer">
              <div class="setting-item-label">
                {{ $t('desktop.startCoreOnLaunchTitle') }}
              </div>
              <input
                type="checkbox"
                class="toggle shrink-0"
                :checked="hostState.startCoreOnLaunch"
                @change="
                  onToggleOption('startCoreOnLaunch', ($event.target as HTMLInputElement).checked)
                "
              />
            </label>

            <label class="setting-item cursor-pointer">
              <div class="setting-item-label">
                {{ $t('desktop.closeToTrayTitle') }}
              </div>
              <input
                type="checkbox"
                class="toggle shrink-0"
                :checked="hostState.closeToTray"
                @change="onToggleOption('closeToTray', ($event.target as HTMLInputElement).checked)"
              />
            </label>
          </div>
        </section>
      </div>

      <!-- Row 2: Left (Core Upgrade + Current Downloads) + Right (Core Output aligned to left height) -->
      <div class="grid grid-cols-1 items-stretch gap-3 lg:grid-cols-2">
        <div class="flex min-w-0 flex-col gap-4">
          <CoreUpgradeCard
            :busy="busy"
            :paths-dirty="pathsDirty"
            @upgrade="onUpgradeCore"
            @check="onCheckCoreUpdate"
          />
          <TopDownloadConnections class="flex-1" />
        </div>

        <section class="flex min-w-0 flex-col">
          <div class="desktop-section-header">
            <span class="desktop-section-title">
              {{ $t('desktop.coreOutputTitle') }}
            </span>
            <div class="flex items-center gap-1">
              <button
                type="button"
                class="desktop-icon-mini"
                :disabled="!hostState.logs"
                :title="$t('desktop.copyLogs')"
                :aria-label="$t('desktop.copyLogs')"
                @click="copyLogs"
              >
                <ClipboardDocumentIcon class="h-3.5 w-3.5" />
              </button>
              <button
                type="button"
                class="desktop-icon-mini"
                :disabled="!hostState.logs"
                :title="$t('desktop.clearLogs')"
                :aria-label="$t('desktop.clearLogs')"
                @click="clearManagedCoreLogs"
              >
                <TrashIcon class="h-3.5 w-3.5" />
              </button>
            </div>
          </div>

          <div
            class="bg-base-100 relative flex min-w-0 flex-1 flex-col overflow-hidden rounded-xl p-2 lg:min-h-[300px]"
          >
            <pre
              ref="logsEl"
              class="desktop-bento-tile text-base-content/85 h-[240px] overflow-auto p-3 font-mono text-xs leading-5 break-words whitespace-pre-wrap lg:absolute lg:inset-2 lg:h-auto"
              >{{ hostState.logs || $t('desktop.noLogsYet') }}</pre>
          </div>
        </section>
      </div>

      <!-- Row 3: Network Diagnostics -->
      <NetworkDiagnostics />
    </div>
  </div>
</template>

<script setup lang="ts">
import { configs, fetchConfigs, reloadConfigs } from '@/assembly/config'
import { showNotification } from '@/helper/notification'
import { notifyRequestError } from '@/helper/request-error'
import {
  ArrowPathIcon,
  ArrowsRightLeftIcon,
  BoltIcon,
  ClipboardDocumentIcon,
  PowerIcon,
  TrashIcon,
} from '@heroicons/vue/24/outline'
import { PlayIcon } from '@heroicons/vue/24/solid'
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppUpdateAction from './AppUpdateAction.vue'
import CoreUpgradeCard from './CoreUpgradeCard.vue'
import NetworkDiagnostics from './diagnostics/NetworkDiagnostics.vue'
import {
  checkManagedCoreUpdate,
  chooseManagedFile,
  clearManagedCoreLogs,
  hostState,
  openCoreRelease,
  openManagedLocation,
  restartManagedCore,
  saveCoreProfile,
  setDesktopOption,
  startManagedCore,
  stopManagedCore,
  switchManagedCore,
  upgradeManagedCore,
  type ManagedCoreKind,
} from './hostBridge'
import { notifyHostError } from './hostNotice'
import { openSwitchCoreSetup } from './OnboardingWizard.vue'
import TopDownloadConnections from './TopDownloadConnections.vue'

const { t } = useI18n()

const localBusy = ref(false)
const busy = computed(() => localBusy.value || hostState.coreUpgrading)
const reloadingConfig = ref(false)
const autoStartPending = ref(false)
const exePathInput = ref('')
const configPathInput = ref('')
const logsEl = ref<HTMLPreElement>()
const switcherRef = ref<HTMLElement>()
const switchConfirmOpen = ref(false)

const otherCore = computed<ManagedCoreKind>(() =>
  hostState.activeCore === 'sing-box' ? 'mihomo' : 'sing-box',
)

const activeProfile = computed(() =>
  hostState.activeCore === 'sing-box' ? hostState.singBox : hostState.mihomo,
)

watch(
  activeProfile,
  (profile) => {
    exePathInput.value = profile.exePath
    configPathInput.value = profile.configPath
  },
  { immediate: true, deep: true },
)

watch(
  () => hostState.logs,
  async () => {
    const el = logsEl.value
    const wasNearBottom = !el || el.scrollHeight - el.scrollTop - el.clientHeight <= 32
    await nextTick()
    if (logsEl.value && wasNearBottom) {
      logsEl.value.scrollTop = logsEl.value.scrollHeight
    }
  },
)

const closeSwitchConfirm = () => {
  switchConfirmOpen.value = false
}

watch([() => hostState.runtimeEpoch, () => hostState.activeCore], () => {
  closeSwitchConfirm()
})

const onWindowMouseDown = (event: MouseEvent) => {
  if (!switchConfirmOpen.value) return
  if (switcherRef.value && switcherRef.value.contains(event.target as Node)) return
  closeSwitchConfirm()
}

const onWindowKeydown = (event: KeyboardEvent) => {
  if (event.key === 'Escape' && switchConfirmOpen.value) {
    closeSwitchConfirm()
  }
}

onMounted(() => {
  window.addEventListener('mousedown', onWindowMouseDown, true)
  window.addEventListener('keydown', onWindowKeydown)
  if (hostState.coreStatus === 'running' && hostState.apiStatus === 'ready') {
    void checkManagedCoreUpdate(false)
  }
})

onBeforeUnmount(() => {
  window.removeEventListener('mousedown', onWindowMouseDown, true)
  window.removeEventListener('keydown', onWindowKeydown)
})

const pathsDirty = computed(
  () =>
    exePathInput.value !== activeProfile.value.exePath ||
    configPathInput.value !== activeProfile.value.configPath,
)

const isRunning = computed(
  () => hostState.coreStatus === 'running' || hostState.coreStatus === 'starting',
)

const statusLabel = computed(() => {
  switch (hostState.coreStatus) {
    case 'running':
      return t('desktop.statusRunning')
    case 'starting':
      return t('desktop.statusStarting')
    case 'stopping':
      return t('desktop.statusStopping')
    default:
      return t('desktop.statusStopped')
  }
})

const apiWarningLabel = computed(() => {
  if (!isRunning.value) return ''
  if (hostState.apiStatus === 'unauthorized') return t('desktop.apiUnauthorized')
  if (hostState.apiStatus === 'unreachable') return t('desktop.apiUnreachable')
  return ''
})

const externalDotClass = computed(() => {
  if (hostState.coreStatus === 'starting' || hostState.coreStatus === 'stopping') {
    return 'bg-warning desktop-status-dot-warning'
  }
  if (hostState.coreStatus === 'running') {
    if (hostState.apiStatus === 'unauthorized' || hostState.apiStatus === 'unreachable') {
      return 'bg-warning desktop-status-dot-warning'
    }
    return 'bg-success desktop-status-dot-running'
  }
  return 'bg-base-content/30'
})

const apiSecretInlineLabel = computed(() => {
  if (hostState.apiStatus === 'unauthorized') return t('desktop.apiUnauthorized')
  return hostState.secret ? t('desktop.secretInlineSet') : t('desktop.secretInlineEmpty')
})

const formattedApiHost = computed(() => {
  if (!hostState.apiUrl) return ''
  return hostState.apiUrl.replace(/^https?:\/\//i, '').replace(/\/+$/, '')
})

const effectiveTunEnabled = computed<boolean | null>(() => {
  if (
    hostState.activeCore === 'mihomo' &&
    hostState.coreStatus === 'running' &&
    hostState.apiStatus === 'ready' &&
    typeof configs.value?.tun?.enable === 'boolean'
  ) {
    return configs.value.tun.enable
  }
  return hostState.tunEnabled
})

const tunStatusLabel = computed(() => {
  if (effectiveTunEnabled.value === true) return t('desktop.tunEnabled')
  if (effectiveTunEnabled.value === false) return t('desktop.tunDisabled')
  return t('desktop.tunUnknown')
})

const configErrorKey = computed(() => {
  switch (hostState.configError) {
    case 'config_path_empty':
      return 'desktop.errConfigPathEmpty'
    case 'config_not_found':
      return 'desktop.errConfigNotFound'
    case 'config_read_failed':
      return 'desktop.errConfigReadFailed'
    case 'config_invalid':
      return 'desktop.errConfigInvalid'
    case 'controller_missing':
      return 'desktop.errControllerMissing'
    case 'controller_invalid':
      return 'desktop.errControllerInvalid'
    default:
      return 'desktop.errUnknown'
  }
})

const runBusy = async (fn: () => Promise<void>) => {
  if (busy.value) return
  localBusy.value = true
  try {
    await fn()
  } finally {
    localBusy.value = false
  }
}

const canReloadConfig = computed(
  () =>
    hostState.activeCore === 'mihomo' &&
    hostState.coreStatus === 'running' &&
    hostState.apiStatus === 'ready' &&
    !busy.value &&
    !reloadingConfig.value,
)

const reloadConfigTooltip = computed(() => {
  if (hostState.activeCore === 'sing-box') return t('desktop.reloadConfigSingBoxUnsupported')
  if (hostState.coreStatus !== 'running' || hostState.apiStatus !== 'ready') {
    return t('desktop.reloadConfigNeedRunning')
  }
  return t('desktop.reloadConfig')
})

const onReloadConfig = async () => {
  if (!canReloadConfig.value) return
  reloadingConfig.value = true
  try {
    await reloadConfigs()
    await fetchConfigs()
    showNotification({ content: 'reloadConfigsSuccess', type: 'alert-success' })
  } catch (error) {
    notifyRequestError(error)
  } finally {
    reloadingConfig.value = false
  }
}

const onUpgradeCore = () => {
  if (busy.value) return
  closeSwitchConfirm()
  if (hostState.coreUpdateMode === 'manual') {
    if (!hostState.coreReleaseUrl) return
    void openCoreRelease().then(notifyHostError)
    return
  }
  if (
    hostState.coreUpdateMode !== 'automatic' ||
    pathsDirty.value ||
    hostState.coreStatus !== 'running' ||
    hostState.apiStatus !== 'ready'
  ) {
    return
  }
  void runBusy(async () => {
    const res = await upgradeManagedCore()
    notifyHostError(res)
  })
}

const onCheckCoreUpdate = () => {
  if (busy.value || hostState.coreUpdateChecking || pathsDirty.value) return
  closeSwitchConfirm()
  void checkManagedCoreUpdate(true).then(notifyHostError)
}

const SWITCH_CONFIG_ERROR_CODES = new Set([
  'core_exe_missing',
  'core_config_missing',
  'config_path_empty',
  'config_not_found',
  'config_read_failed',
  'config_invalid',
  'controller_missing',
  'controller_invalid',
])

const isOtherCoreConfigured = computed(() => {
  const profile = otherCore.value === 'sing-box' ? hostState.singBox : hostState.mihomo
  return profile.exePath.trim().length > 0 && profile.configPath.trim().length > 0
})

const toggleSwitchConfirm = () => {
  if (!isOtherCoreConfigured.value) {
    closeSwitchConfirm()
    openSwitchCoreSetup(otherCore.value)
    return
  }
  switchConfirmOpen.value = !switchConfirmOpen.value
}

const confirmCoreSwitch = () => {
  const target = otherCore.value
  closeSwitchConfirm()
  void runBusy(async () => {
    const res = await switchManagedCore(target)
    if (!res.ok && SWITCH_CONFIG_ERROR_CODES.has(res.errorCode ?? '')) {
      openSwitchCoreSetup(target)
    }
    notifyHostError(res)
  })
}

const onStart = () => {
  closeSwitchConfirm()
  void runBusy(async () => {
    if (pathsDirty.value) {
      await saveCoreProfile(hostState.activeCore, exePathInput.value, configPathInput.value)
    }
    const res = await startManagedCore()
    notifyHostError(res)
  })
}

const onStop = () => {
  closeSwitchConfirm()
  void runBusy(async () => {
    const res = await stopManagedCore()
    notifyHostError(res)
  })
}

const onRestart = () => {
  closeSwitchConfirm()
  void runBusy(async () => {
    if (pathsDirty.value) {
      await saveCoreProfile(hostState.activeCore, exePathInput.value, configPathInput.value)
    }
    const res = await restartManagedCore()
    if (res.ok && !res.errorCode) {
      showNotification({ content: 'desktop.coreRestarted', type: 'alert-success' })
    } else {
      notifyHostError(res)
    }
  })
}

const onSavePaths = () =>
  void runBusy(async () => {
    const res = await saveCoreProfile(
      hostState.activeCore,
      exePathInput.value,
      configPathInput.value,
    )
    if (res.ok) {
      showNotification({ content: 'desktop.pathsSaved', type: 'alert-success' })
    } else {
      notifyHostError(res)
    }
  })

const onBrowse = (target: 'exe' | 'config') =>
  void runBusy(async () => {
    const res = await chooseManagedFile(hostState.activeCore, target)
    notifyHostError(res)
  })

const onOpenLocation = (target: 'exe' | 'config') => {
  void openManagedLocation(hostState.activeCore, target)
}

const copyText = async (text: string): Promise<boolean> => {
  if (!text) return false
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text)
      return true
    }
  } catch {
    // Fallback below.
  }
  try {
    const textarea = document.createElement('textarea')
    textarea.value = text
    textarea.setAttribute('readonly', '')
    textarea.style.position = 'fixed'
    textarea.style.opacity = '0'
    document.body.appendChild(textarea)
    textarea.select()
    const copied = document.execCommand('copy')
    document.body.removeChild(textarea)
    return copied
  } catch {
    return false
  }
}

const copyApiUrl = async () => {
  if (!hostState.apiUrl) return
  if (await copyText(hostState.apiUrl)) {
    showNotification({ content: 'desktop.apiCopied', type: 'alert-success' })
  }
}

const copyLogs = async () => {
  if (!hostState.logs) return
  if (await copyText(hostState.logs)) {
    showNotification({ content: 'desktop.logsCopied', type: 'alert-success' })
  }
}

const onToggleOption = async (option: 'startCoreOnLaunch' | 'closeToTray', value: boolean) => {
  const res = await setDesktopOption(option, value)
  notifyHostError(res)
}

const onToggleAutoStart = async (event: Event) => {
  const input = event.target as HTMLInputElement
  const desired = input.checked
  if (autoStartPending.value || hostState.autoStartUpdating) {
    input.checked = hostState.autoStart
    return
  }

  autoStartPending.value = true
  try {
    const res = await setDesktopOption('autoStart', desired)
    if (!res.ok) {
      input.checked = hostState.autoStart
      notifyHostError(res)
    }
  } finally {
    autoStartPending.value = false
  }
}
</script>
