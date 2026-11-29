<template>
  <div class="desktop-core-page mx-auto flex w-full max-w-5xl flex-col gap-4 p-4 pb-8">
    <section class="card bg-base-100 border-base-300/60 border shadow-xs">
      <div class="card-body gap-4 p-5">
        <div class="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h1 class="text-lg font-semibold">{{ $t('desktop.coreTitle') }}</h1>
            <p class="text-base-content/60 text-xs">{{ $t('desktop.coreSubtitle') }}</p>
          </div>
          <div class="flex flex-wrap items-center gap-2">
            <span
              class="badge gap-1.5"
              :class="statusBadgeClass"
            >
              <span class="h-2 w-2 rounded-full bg-current" />
              {{ statusLabel }}
            </span>
            <span
              class="badge badge-outline text-xs"
              :class="apiBadgeClass"
            >
              {{ apiStatusLabel }}
            </span>
            <span
              v-if="hostState.coreVersion"
              class="badge badge-ghost font-mono text-xs"
            >
              {{ hostState.coreVersion }}
            </span>
            <span
              v-if="hostState.processId"
              class="badge badge-ghost font-mono text-xs"
            >
              PID {{ hostState.processId }}
            </span>
          </div>
        </div>

        <div class="flex flex-wrap items-center justify-between gap-3">
          <div class="join">
            <button
              type="button"
              class="btn btn-sm join-item"
              :class="hostState.activeCore === 'mihomo' ? 'btn-primary' : 'btn-ghost'"
              :disabled="busy"
              @click="onSwitchCore('mihomo')"
            >
              mihomo
            </button>
            <button
              type="button"
              class="btn btn-sm join-item"
              :class="hostState.activeCore === 'sing-box' ? 'btn-primary' : 'btn-ghost'"
              :disabled="busy"
              @click="onSwitchCore('sing-box')"
            >
              sing-box
            </button>
          </div>

          <div class="flex flex-wrap items-center gap-2">
            <button
              v-if="!isRunning"
              type="button"
              class="btn btn-primary btn-sm"
              :disabled="busy"
              @click="onStart"
            >
              <PlayIcon class="h-4 w-4" />
              {{ $t('desktop.startCore') }}
            </button>
            <template v-else>
              <button
                type="button"
                class="btn btn-sm"
                :disabled="busy"
                @click="onRestart"
              >
                <ArrowPathIcon class="h-4 w-4" />
                {{ $t('desktop.restartCore') }}
              </button>
              <button
                type="button"
                class="btn btn-error btn-soft btn-sm"
                :disabled="busy"
                @click="onStop"
              >
                <StopIcon class="h-4 w-4" />
                {{ $t('desktop.stopCore') }}
              </button>
            </template>
          </div>
        </div>
      </div>
    </section>

    <NetworkDiagnostics />

    <section class="card bg-base-100 border-base-300/60 border shadow-xs">
      <div class="card-body gap-4 p-5">
        <div class="flex items-center justify-between">
          <h2 class="text-sm font-semibold">
            {{ $t('desktop.pathsTitle') }} ({{ hostState.activeCore }})
          </h2>
          <button
            type="button"
            class="btn btn-sm btn-primary btn-soft"
            :disabled="busy || !pathsDirty"
            @click="onSavePaths"
          >
            {{ $t('desktop.savePaths') }}
          </button>
        </div>

        <div class="grid gap-3">
          <label class="flex flex-col gap-1.5">
            <span class="text-base-content/70 text-xs font-medium">
              {{ $t('desktop.exePath') }}
            </span>
            <div class="flex gap-2">
              <input
                v-model="exePathInput"
                type="text"
                class="input input-sm input-bordered flex-1 font-mono text-xs"
                placeholder="C:\path\to\mihomo.exe"
              />
              <button
                type="button"
                class="btn btn-sm"
                :disabled="busy"
                @click="onBrowse('exe')"
              >
                {{ $t('desktop.browse') }}
              </button>
              <button
                type="button"
                class="btn btn-sm btn-ghost"
                :disabled="!exePathInput"
                @click="onOpenLocation('exe')"
              >
                <FolderOpenIcon class="h-4 w-4" />
                {{ $t('desktop.openLocation') }}
              </button>
            </div>
          </label>

          <label class="flex flex-col gap-1.5">
            <span class="text-base-content/70 text-xs font-medium">
              {{ $t('desktop.configPath') }}
            </span>
            <div class="flex gap-2">
              <input
                v-model="configPathInput"
                type="text"
                class="input input-sm input-bordered flex-1 font-mono text-xs"
                :placeholder="
                  hostState.activeCore === 'sing-box'
                    ? 'C:\\path\\to\\config.json'
                    : 'C:\\path\\to\\config.yaml'
                "
              />
              <button
                type="button"
                class="btn btn-sm"
                :disabled="busy"
                @click="onBrowse('config')"
              >
                {{ $t('desktop.browse') }}
              </button>
              <button
                type="button"
                class="btn btn-sm btn-ghost"
                :disabled="!configPathInput"
                @click="onOpenLocation('config')"
              >
                <FolderOpenIcon class="h-4 w-4" />
                {{ $t('desktop.openLocation') }}
              </button>
            </div>
          </label>
        </div>
      </div>
    </section>

    <div class="grid gap-4 md:grid-cols-2">
      <section class="card bg-base-100 border-base-300/60 border shadow-xs">
        <div class="card-body gap-3 p-5">
          <h2 class="text-sm font-semibold">{{ $t('desktop.parsedConfigTitle') }}</h2>

          <div class="flex items-center justify-between gap-2 text-sm">
            <span class="text-base-content/70">{{ $t('desktop.parsedApiUrl') }}</span>
            <span class="font-mono text-xs">
              {{ hostState.apiUrl || $t('desktop.notConfigured') }}
            </span>
          </div>

          <div class="flex items-center justify-between gap-2 text-sm">
            <span class="text-base-content/70">{{ $t('desktop.parsedSecret') }}</span>
            <span class="badge badge-sm badge-ghost">
              {{ hostState.secret ? $t('desktop.secretSet') : $t('desktop.secretEmpty') }}
            </span>
          </div>

          <div class="flex items-center justify-between gap-2 text-sm">
            <span class="text-base-content/70">{{ $t('desktop.parsedTun') }}</span>
            <span
              class="badge badge-sm"
              :class="hostState.tunEnabled === true ? 'badge-success badge-soft' : 'badge-ghost'"
            >
              {{
                hostState.tunEnabled === true
                  ? $t('desktop.tunEnabled')
                  : hostState.tunEnabled === false
                    ? $t('desktop.tunDisabled')
                    : $t('desktop.tunUnknown')
              }}
            </span>
          </div>

          <div
            v-if="hostState.configError"
            class="bg-warning/10 text-warning rounded-lg px-3 py-2 text-xs"
          >
            {{ $t(configErrorKey) }}
          </div>
        </div>
      </section>

      <section class="card bg-base-100 border-base-300/60 border shadow-xs">
        <div class="card-body gap-3 p-5">
          <h2 class="text-sm font-semibold">{{ $t('desktop.desktopOptionsTitle') }}</h2>

          <label class="flex cursor-pointer items-center justify-between gap-3 text-sm">
            <span class="flex items-center gap-2">
              <span>{{ $t('desktop.autoStart') }}</span>
              <span
                v-if="hostState.autoStartUpdating || autoStartPending"
                class="text-base-content/60 text-xs"
              >
                {{ $t('desktop.autoStartUpdating') }}
              </span>
            </span>
            <input
              type="checkbox"
              class="toggle toggle-sm"
              :checked="hostState.autoStart"
              :disabled="hostState.autoStartUpdating || autoStartPending"
              @change="onToggleAutoStart($event)"
            />
          </label>

          <label class="flex cursor-pointer items-center justify-between gap-3 text-sm">
            <span>{{ $t('desktop.startCoreOnLaunch') }}</span>
            <input
              type="checkbox"
              class="toggle toggle-sm"
              :checked="hostState.startCoreOnLaunch"
              @change="
                onToggleOption('startCoreOnLaunch', ($event.target as HTMLInputElement).checked)
              "
            />
          </label>

          <label class="flex cursor-pointer items-center justify-between gap-3 text-sm">
            <span>{{ $t('desktop.closeToTray') }}</span>
            <input
              type="checkbox"
              class="toggle toggle-sm"
              :checked="hostState.closeToTray"
              @change="onToggleOption('closeToTray', ($event.target as HTMLInputElement).checked)"
            />
          </label>
        </div>
      </section>
    </div>

    <section class="card bg-base-100 border-base-300/60 border shadow-xs">
      <div class="card-body gap-3 p-5">
        <div class="flex items-center justify-between">
          <h2 class="text-sm font-semibold">{{ $t('desktop.coreLogsTitle') }}</h2>
          <button
            type="button"
            class="btn btn-xs btn-ghost"
            :disabled="!hostState.logs"
            @click="clearManagedCoreLogs"
          >
            {{ $t('desktop.clearLogs') }}
          </button>
        </div>
        <pre
          ref="logsEl"
          class="bg-base-200/80 text-base-content/85 h-64 overflow-auto rounded-lg p-3 font-mono text-xs leading-5 whitespace-pre-wrap"
          >{{ hostState.logs || $t('desktop.noLogsYet') }}</pre>
      </div>
    </section>
  </div>
</template>

<script setup lang="ts">
import { showNotification } from '@/helper/notification'
import { ArrowPathIcon, FolderOpenIcon, PlayIcon, StopIcon } from '@heroicons/vue/24/outline'
import { computed, nextTick, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import NetworkDiagnostics from './diagnostics/NetworkDiagnostics.vue'
import {
  chooseManagedFile,
  clearManagedCoreLogs,
  hostState,
  openManagedLocation,
  restartManagedCore,
  saveCoreProfile,
  setDesktopOption,
  startManagedCore,
  stopManagedCore,
  switchManagedCore,
  type ManagedCoreKind,
} from './hostBridge'
import { notifyHostError } from './hostNotice'

const { t } = useI18n()
const busy = ref(false)
const autoStartPending = ref(false)
const exePathInput = ref('')
const configPathInput = ref('')
const logsEl = ref<HTMLPreElement>()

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

const statusBadgeClass = computed(() => {
  switch (hostState.coreStatus) {
    case 'running':
      return 'badge-success badge-soft'
    case 'starting':
    case 'stopping':
      return 'badge-warning badge-soft'
    default:
      return 'badge-ghost'
  }
})

const apiStatusLabel = computed(() => {
  switch (hostState.apiStatus) {
    case 'ready':
      return t('desktop.apiReady')
    case 'probing':
      return t('desktop.apiProbing')
    case 'unauthorized':
      return t('desktop.apiUnauthorized')
    case 'unreachable':
      return t('desktop.apiUnreachable')
    default:
      return t('desktop.apiStopped')
  }
})

const apiBadgeClass = computed(() => {
  switch (hostState.apiStatus) {
    case 'ready':
      return 'badge-success'
    case 'probing':
      return 'badge-warning'
    case 'unauthorized':
    case 'unreachable':
      return 'badge-error'
    default:
      return 'badge-ghost'
  }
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
  busy.value = true
  try {
    await fn()
  } finally {
    busy.value = false
  }
}

const onSwitchCore = (core: ManagedCoreKind) => {
  if (core === hostState.activeCore) return
  void runBusy(async () => {
    const res = await switchManagedCore(core)
    notifyHostError(res)
  })
}

const onStart = () =>
  void runBusy(async () => {
    if (pathsDirty.value) {
      await saveCoreProfile(hostState.activeCore, exePathInput.value, configPathInput.value)
    }
    const res = await startManagedCore()
    notifyHostError(res)
  })

const onStop = () =>
  void runBusy(async () => {
    const res = await stopManagedCore()
    notifyHostError(res)
  })

const onRestart = () =>
  void runBusy(async () => {
    if (pathsDirty.value) {
      await saveCoreProfile(hostState.activeCore, exePathInput.value, configPathInput.value)
    }
    const res = await restartManagedCore()
    notifyHostError(res)
  })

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
