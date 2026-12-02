<template>
  <DialogWrapper
    v-if="isMounted"
    :model-value="isOpen"
    :no-padding="true"
    box-class="max-w-[30rem] w-[calc(100vw-2rem)]"
    @update:model-value="onDialogToggle"
  >
    <div class="flex flex-col">
      <!-- Header -->
      <div class="border-base-content/10 relative border-b px-4 py-3">
        <div class="pr-7">
          <div class="text-base leading-snug font-semibold">
            {{
              isSwitchMode
                ? $t('desktop.switchSetupTitle', { core: selectedCore })
                : $t('desktop.onboardingTitle')
            }}
          </div>
          <div class="text-base-content/50 mt-0.5 text-xs">
            {{
              isSwitchMode
                ? isCurrentCoreRunning
                  ? $t('desktop.switchSetupSubtitle', { core: selectedCore })
                  : $t('desktop.switchSetupStoppedSubtitle', { core: selectedCore })
                : $t('desktop.onboardingSubtitle')
            }}
          </div>
        </div>
        <button
          type="button"
          class="btn btn-circle btn-ghost btn-xs absolute top-2.5 right-2.5"
          :disabled="submitting"
          aria-label="close"
          @click="onSkip"
        >
          <XMarkIcon class="h-4 w-4" />
        </button>
      </div>

      <!-- Unified Settings Rows -->
      <div>
        <!-- Core Kind (only shown in first-launch onboarding) -->
        <div
          v-if="!isSwitchMode"
          class="setting-item justify-between"
        >
          <span class="text-sm">{{ $t('desktop.onboardingCoreKind') }}</span>
          <div class="bg-base-200/80 grid shrink-0 grid-cols-2 rounded-lg p-0.5">
            <button
              v-for="core in CORE_OPTIONS"
              :key="core"
              type="button"
              class="cursor-pointer rounded-md px-3 py-1 text-xs transition-all"
              :class="
                selectedCore === core
                  ? 'bg-base-100 text-base-content font-medium shadow-xs'
                  : 'text-base-content/60 hover:text-base-content'
              "
              :disabled="submitting"
              @click="selectedCore = core"
            >
              {{ core }}
            </button>
          </div>
        </div>

        <!-- Core Binary -->
        <div class="setting-item flex-col items-stretch! sm:flex-row sm:items-center!">
          <span class="w-20 shrink-0 text-sm">
            {{ $t('desktop.coreProgram') }}
          </span>
          <div class="flex min-w-0 flex-1 items-center gap-2">
            <input
              v-model="activeProfile.exePath"
              type="text"
              class="input input-sm min-w-0 flex-1 font-mono text-sm"
              :disabled="submitting"
              :placeholder="
                selectedCore === 'sing-box'
                  ? 'C:\\path\\to\\sing-box.exe'
                  : 'C:\\path\\to\\mihomo.exe'
              "
            />
            <button
              type="button"
              class="btn btn-sm shrink-0 font-normal"
              :disabled="submitting || choosing"
              @click="onChoose('exe')"
            >
              {{ $t('desktop.choose') }}
            </button>
          </div>
        </div>

        <!-- Config File -->
        <div class="setting-item flex-col items-stretch! sm:flex-row sm:items-center!">
          <span class="w-20 shrink-0 text-sm">
            {{ $t('desktop.coreConfigFile') }}
          </span>
          <div class="flex min-w-0 flex-1 items-center gap-2">
            <input
              v-model="activeProfile.configPath"
              type="text"
              class="input input-sm min-w-0 flex-1 font-mono text-sm"
              :disabled="submitting"
              :placeholder="
                selectedCore === 'sing-box'
                  ? 'C:\\path\\to\\config.json'
                  : 'C:\\path\\to\\config.yaml'
              "
            />
            <button
              type="button"
              class="btn btn-sm shrink-0 font-normal"
              :disabled="submitting || choosing"
              @click="onChoose('config')"
            >
              {{ $t('desktop.choose') }}
            </button>
          </div>
        </div>

        <!-- Live Config Pre-flight -->
        <div
          v-if="configPreview?.errorCode"
          class="setting-item bg-warning/10 text-warning min-h-0 py-2 text-xs"
        >
          {{ $t(resolveHostErrorKey(configPreview.errorCode)) }}
        </div>
        <div
          v-else-if="formattedPreviewHost"
          class="setting-item flex-col items-stretch! sm:flex-row sm:items-center!"
        >
          <span class="w-20 shrink-0 text-sm">
            {{ $t('desktop.apiController') }}
          </span>
          <div
            class="flex h-8 min-w-0 flex-1 items-center justify-between gap-2 rounded-lg bg-[var(--desktop-inner-surface)] px-2.5"
          >
            <div class="flex min-w-0 items-center gap-1.5">
              <span class="bg-success h-1.5 w-1.5 shrink-0 rounded-full" />
              <span class="truncate font-mono text-xs tabular-nums">
                {{ formattedPreviewHost }}
              </span>
            </div>
            <span class="text-base-content/45 shrink-0 text-xs select-none">
              {{ previewMetaLabel }}
            </span>
          </div>
        </div>

        <!-- Start Core On Launch (only shown in first-launch onboarding) -->
        <label
          v-if="!isSwitchMode"
          class="setting-item cursor-pointer justify-between"
        >
          <span class="setting-item-label">
            {{ $t('desktop.startCoreOnLaunchTitle') }}
          </span>
          <input
            v-model="startCoreOnLaunch"
            type="checkbox"
            class="toggle shrink-0"
            :disabled="submitting"
          />
        </label>
      </div>

      <!-- Footer -->
      <div
        class="border-base-content/10 flex items-center justify-between gap-3 border-t px-4 py-3"
      >
        <button
          type="button"
          class="btn btn-ghost btn-sm text-base-content/60 hover:text-base-content font-normal"
          :disabled="submitting"
          @click="onSkip"
        >
          {{ isSwitchMode ? $t('desktop.cancelAction') : $t('desktop.onboardingSkip') }}
        </button>

        <button
          type="button"
          class="btn btn-primary btn-sm font-normal"
          :disabled="!canSubmit || submitting"
          @click="onSubmit"
        >
          <span
            v-if="submitting"
            class="loading loading-spinner h-3.5 w-3.5"
          />
          <ArrowsRightLeftIcon
            v-else-if="isSwitchMode"
            class="h-3.5 w-3.5"
          />
          <PlayIcon
            v-else
            class="h-3.5 w-3.5"
          />
          <span>
            {{
              isSwitchMode
                ? submitting
                  ? $t('desktop.switchSetupSwitching', { core: selectedCore })
                  : $t('desktop.switchSetupSaveAndSwitch')
                : submitting
                  ? $t('desktop.onboardingStarting', { core: selectedCore })
                  : $t('desktop.onboardingSaveAndStart')
            }}
          </span>
        </button>
      </div>
    </div>
  </DialogWrapper>
</template>

<script lang="ts">
import { ref as vueRef } from 'vue'
import type { ManagedCoreKind } from './hostBridge'

const switchSetupTarget = vueRef<ManagedCoreKind | null>(null)

export const openSwitchCoreSetup = (core: ManagedCoreKind) => {
  switchSetupTarget.value = core
}
</script>

<script setup lang="ts">
import DialogWrapper from '@/components/common/DialogWrapper.vue'
import { ROUTE_NAME } from '@/constant'
import { ArrowsRightLeftIcon, PlayIcon, XMarkIcon } from '@heroicons/vue/24/outline'
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import {
  chooseManagedFile,
  completeOnboarding,
  dismissOnboarding,
  hostBridgeReady,
  hostState,
  previewManagedConfig,
  saveCoreProfile,
  switchManagedCore,
  type ConfigPreviewResult,
} from './hostBridge'
import { notifyHostError, notifyHostResult, resolveHostErrorKey } from './hostNotice'

const CORE_OPTIONS: readonly ManagedCoreKind[] = ['mihomo', 'sing-box']

const { t } = useI18n()
const router = useRouter()

const isMounted = ref(false)
const selectedCore = ref<ManagedCoreKind>('mihomo')
const profiles = reactive<Record<ManagedCoreKind, { exePath: string; configPath: string }>>({
  mihomo: { exePath: '', configPath: '' },
  'sing-box': { exePath: '', configPath: '' },
})
const startCoreOnLaunch = ref(true)
const choosing = ref(false)
const submitting = ref(false)
const configPreview = ref<ConfigPreviewResult | null>(null)

let previewTimer: ReturnType<typeof setTimeout> | undefined
let previewSeq = 0

const isSwitchMode = computed(() => switchSetupTarget.value !== null)
const isCurrentCoreRunning = computed(
  () => hostState.coreStatus === 'running' || hostState.coreStatus === 'starting',
)

const isOpen = computed(
  () =>
    isSwitchMode.value ||
    (hostBridgeReady.value &&
      hostState.needsOnboarding &&
      (submitting.value || hostState.coreStatus === 'stopped')),
)

const activeProfile = computed(() => profiles[selectedCore.value])

const canSubmit = computed(
  () =>
    activeProfile.value.exePath.trim().length > 0 &&
    activeProfile.value.configPath.trim().length > 0,
)

const formattedPreviewHost = computed(() => {
  const url = configPreview.value?.apiUrl
  if (!url) return ''
  return url.replace(/^https?:\/\//i, '').replace(/\/+$/, '')
})

const previewMetaLabel = computed(() => {
  const preview = configPreview.value
  if (!preview) return ''
  const parts = [preview.hasSecret ? t('desktop.secretInlineSet') : t('desktop.secretInlineEmpty')]
  if (preview.tunEnabled === true) {
    parts.push(`TUN ${t('desktop.tunEnabled')}`)
  }
  return parts.join(' · ')
})

const syncInitialForm = () => {
  selectedCore.value = switchSetupTarget.value ?? hostState.activeCore
  profiles.mihomo.exePath = hostState.mihomo.exePath
  profiles.mihomo.configPath = hostState.mihomo.configPath
  profiles['sing-box'].exePath = hostState.singBox.exePath
  profiles['sing-box'].configPath = hostState.singBox.configPath
  startCoreOnLaunch.value = true
  configPreview.value = null
}

watch(
  [isOpen, switchSetupTarget],
  ([open, target], [wasOpen, prevTarget]) => {
    if ((open && !wasOpen) || (open && target !== prevTarget)) {
      syncInitialForm()
    }
  },
  { immediate: true },
)

const runConfigPreview = async (core: ManagedCoreKind, configPath: string, seq: number) => {
  const res = await previewManagedConfig(core, configPath)
  if (seq !== previewSeq) return
  configPreview.value = res.ok && res.configPreview ? res.configPreview : null
}

watch(
  [isOpen, selectedCore, () => activeProfile.value.configPath],
  ([open, core, rawPath]) => {
    if (previewTimer !== undefined) {
      clearTimeout(previewTimer)
      previewTimer = undefined
    }
    const trimmed = rawPath.trim()
    if (!open || !trimmed) {
      previewSeq += 1
      configPreview.value = null
      return
    }
    const seq = ++previewSeq
    previewTimer = setTimeout(() => {
      void runConfigPreview(core, trimmed, seq)
    }, 180)
  },
  { immediate: true },
)

onMounted(() => {
  isMounted.value = true
})

onBeforeUnmount(() => {
  if (previewTimer !== undefined) {
    clearTimeout(previewTimer)
  }
})

const onDialogToggle = (next: boolean | undefined) => {
  if (next === false) {
    void onSkip()
  }
}

const onChoose = async (target: 'exe' | 'config') => {
  if (submitting.value || choosing.value) return
  choosing.value = true
  try {
    const res = await chooseManagedFile(selectedCore.value, target, false)
    if (res.ok && res.path) {
      if (target === 'exe') {
        activeProfile.value.exePath = res.path
      } else {
        activeProfile.value.configPath = res.path
      }
    } else if (!res.ok) {
      notifyHostError(res)
    }
  } finally {
    choosing.value = false
  }
}

const onSkip = async () => {
  if (submitting.value) return
  if (isSwitchMode.value) {
    switchSetupTarget.value = null
    return
  }
  const res = await dismissOnboarding()
  if (!res.ok) {
    notifyHostError(res)
  }
}

const onSubmit = async () => {
  if (!canSubmit.value || submitting.value) return
  submitting.value = true
  try {
    const target = selectedCore.value
    const exePath = activeProfile.value.exePath.trim()
    const configPath = activeProfile.value.configPath.trim()

    if (isSwitchMode.value) {
      const saveRes = await saveCoreProfile(target, exePath, configPath)
      if (!saveRes.ok) {
        notifyHostError(saveRes)
        return
      }
      const switchRes = await switchManagedCore(target)
      if (switchRes.ok) {
        switchSetupTarget.value = null
        if (switchRes.errorCode === 'elevation_relaunching') {
          notifyHostResult(switchRes)
        }
      } else {
        notifyHostError(switchRes)
      }
      return
    }

    const res = await completeOnboarding(target, exePath, configPath, startCoreOnLaunch.value)
    if (res.ok) {
      if (res.errorCode === 'elevation_relaunching') {
        notifyHostResult(res)
      } else if (router.currentRoute.value.name !== ROUTE_NAME.core) {
        await router.replace({ name: ROUTE_NAME.core })
      }
    } else {
      notifyHostError(res)
    }
  } finally {
    submitting.value = false
  }
}
</script>
