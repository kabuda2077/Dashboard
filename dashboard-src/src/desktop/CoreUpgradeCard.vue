<template>
  <section class="flex min-w-0 flex-col">
    <div class="desktop-section-header">
      <span class="desktop-section-title">
        {{ $t('desktop.coreUpgradeTitle') }}
      </span>
    </div>

    <div class="bg-base-100 flex items-center justify-between gap-4 rounded-xl px-4 py-3.5">
      <div class="min-w-0 flex-1">
        <!-- Slot 1: Identity + Version (+ Target Version) + Single Status Pill -->
        <div class="flex flex-wrap items-center gap-x-2 gap-y-1 text-sm">
          <span class="font-medium">{{ hostState.activeCore }}</span>
          <span
            class="font-mono text-xs tabular-nums"
            :class="hostState.coreVersion ? 'text-base-content/70' : 'text-base-content/45'"
          >
            {{ hostState.coreVersion || $t('desktop.versionUnknown') }}
          </span>
          <template v-if="hasUpdate && hostState.latestCoreVersion">
            <span class="text-base-content/35 text-xs">→</span>
            <span class="text-primary font-mono text-xs font-medium tabular-nums">
              {{ hostState.latestCoreVersion }}
            </span>
          </template>
          <span
            v-if="hostState.coreUpgrading"
            class="bg-primary/10 text-primary rounded-full px-2 py-0.5 text-[11px] leading-4 font-medium"
          >
            {{ $t('desktop.upgradeBadgeUpgrading') }}
          </span>
          <span
            v-else-if="hasUpdate"
            class="bg-success/12 text-success inline-flex items-center gap-1.5 rounded-full px-2 py-0.5 text-[11px] leading-4 font-medium"
          >
            <span class="bg-success inline-flex h-1.5 w-1.5 rounded-full" />
            <span>{{ $t('desktop.upgradeBadgeAvailable') }}</span>
          </span>
          <span
            v-else-if="isUnknownWithExe"
            class="bg-base-200 text-base-content/60 rounded-full px-2 py-0.5 text-[11px] leading-4"
          >
            {{ $t('desktop.upgradeBadgeUnknown') }}
          </span>
          <span
            v-else-if="isUpToDate"
            class="bg-base-200 text-base-content/60 rounded-full px-2 py-0.5 text-[11px] leading-4"
          >
            {{ $t('desktop.upgradeBadgeLatest') }}
          </span>
        </div>

        <!-- Slot 2: Source / Build Info (+ Optional Constraint Hint) -->
        <div
          v-if="hasSecondaryLine"
          class="text-base-content/55 mt-1.5 flex flex-wrap items-center gap-x-1.5 gap-y-0.5 text-xs leading-5"
        >
          <template v-if="!activeProfile.exePath">
            <span>{{ $t('desktop.upgradeCoreMissingExeTip') }}</span>
          </template>
          <template v-else-if="hostState.coreUpdateMode !== 'unknown'">
            <button
              v-if="repositoryLabel"
              type="button"
              class="hover:text-primary inline-flex cursor-pointer items-center gap-1 font-mono transition-colors"
              :title="repositoryUrl"
              @click="onOpenRepository"
            >
              <span>{{ repositoryLabel }}</span>
              <ArrowTopRightOnSquareIcon class="h-3 w-3 opacity-60" />
            </button>
            <template v-if="secondaryHint">
              <span
                v-if="repositoryLabel"
                class="text-base-content/30"
                >·</span
              >
              <span>{{ secondaryHint }}</span>
            </template>
          </template>
          <template v-else-if="hostState.coreBuildInfo">
            <span class="font-mono">{{ hostState.coreBuildInfo }}</span>
          </template>
        </div>
      </div>

      <!-- Slot 3: Single Action Button -->
      <button
        type="button"
        class="btn btn-sm shrink-0 font-normal"
        :class="highlightActionButton ? 'btn-primary' : ''"
        :disabled="!canClickAction"
        :title="actionTooltip"
        @click="onActionClick"
      >
        <span
          v-if="hostState.coreUpgrading || hostState.coreUpdateChecking"
          class="loading loading-spinner h-3.5 w-3.5"
        />
        <ArrowTopRightOnSquareIcon
          v-else-if="hasUpdate && hostState.coreUpdateMode === 'manual'"
          class="h-4 w-4 shrink-0"
        />
        <ArrowUpCircleIcon
          v-else-if="hasUpdate && hostState.coreUpdateMode === 'automatic'"
          class="h-4 w-4 shrink-0"
        />
        <ArrowPathIcon
          v-else
          class="h-4 w-4 shrink-0"
        />
        <span>{{ actionButtonLabel }}</span>
      </button>
    </div>
  </section>
</template>

<script setup lang="ts">
import {
  ArrowPathIcon,
  ArrowTopRightOnSquareIcon,
  ArrowUpCircleIcon,
} from '@heroicons/vue/24/outline'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { hostState, openCoreRepository } from './hostBridge'
import { notifyHostError } from './hostNotice'

const props = defineProps<{
  busy: boolean
  pathsDirty: boolean
}>()

const emit = defineEmits<{
  upgrade: []
  check: []
}>()

const { t } = useI18n()

const activeProfile = computed(() =>
  hostState.activeCore === 'sing-box' ? hostState.singBox : hostState.mihomo,
)

const hasUpdate = computed(
  () =>
    hostState.coreUpdateMode !== 'unknown' &&
    hostState.coreUpdateAvailable &&
    !hostState.coreUpgrading,
)

const isUpToDate = computed(
  () =>
    hostState.coreUpdateMode !== 'unknown' &&
    hostState.coreUpdateChecked &&
    !hostState.coreUpdateAvailable &&
    !hostState.coreUpgrading,
)

const isUnknownWithExe = computed(
  () => hostState.coreUpdateMode === 'unknown' && Boolean(activeProfile.value.exePath),
)

const repositoryUrl = computed(() => {
  const release = hostState.coreReleaseUrl.trim()
  if (!release) return ''
  if (/^https:\/\/github\.com\/reF1nd\/sing-box-releases\/releases\/?$/i.test(release)) {
    return 'https://github.com/reF1nd/sing-box'
  }
  return release.replace(/\/releases\/?$/i, '')
})

const repositoryLabel = computed(() => {
  const match = /^https:\/\/github\.com\/([^/]+\/[^/]+)\/?$/i.exec(repositoryUrl.value)
  return match?.[1] ?? ''
})

const secondaryHint = computed(() => {
  if (hostState.coreUpgrading) return t('desktop.upgradeStatusRunning')
  if (hasUpdate.value && hostState.coreUpdateMode === 'manual') {
    return t('desktop.upgradeCapManual')
  }
  if (props.pathsDirty) return t('desktop.upgradeHintSaveFirst')
  if (hasUpdate.value && (hostState.coreStatus !== 'running' || hostState.apiStatus !== 'ready')) {
    return t('desktop.upgradeCapStartFirst')
  }
  return ''
})

const hasSecondaryLine = computed(() => {
  if (!activeProfile.value.exePath) return true
  if (hostState.coreUpdateMode !== 'unknown') {
    return Boolean(repositoryLabel.value || secondaryHint.value)
  }
  return Boolean(hostState.coreBuildInfo)
})

const canClickAction = computed(() => {
  if (props.busy || hostState.coreUpdateChecking || !activeProfile.value.exePath) return false
  if (hostState.coreUpdateMode === 'unknown') return false
  if (hasUpdate.value) {
    if (hostState.coreUpdateMode === 'manual') {
      return Boolean(hostState.coreReleaseUrl)
    }
    return (
      !props.pathsDirty && hostState.coreStatus === 'running' && hostState.apiStatus === 'ready'
    )
  }
  return !props.pathsDirty
})

const highlightActionButton = computed(() => hasUpdate.value && canClickAction.value)

const actionButtonLabel = computed(() => {
  if (hostState.coreUpgrading) return t('desktop.upgradingCore')
  if (hostState.coreUpdateChecking) return t('desktop.checkingUpdate')
  if (hasUpdate.value) {
    return hostState.coreUpdateMode === 'manual'
      ? t('desktop.openReleasesBtn')
      : t('desktop.upgradeNowBtn')
  }
  return t('desktop.checkUpdateBtn')
})

const actionTooltip = computed(() => {
  if (hostState.coreUpgrading) return t('desktop.upgradingCore')
  if (hostState.coreUpdateChecking) return t('desktop.checkingUpdate')
  if (!activeProfile.value.exePath) return t('desktop.upgradeCoreMissingExeTip')
  if (hostState.coreUpdateMode === 'unknown') return t('desktop.upgradeCoreUnknownTip')
  if (props.pathsDirty) return t('desktop.upgradeCoreSaveFirstTip')
  if (hasUpdate.value) {
    if (hostState.coreUpdateMode === 'manual') {
      return hostState.latestCoreVersion
        ? t('desktop.upgradeManualAvailableTip', { version: hostState.latestCoreVersion })
        : t('desktop.upgradeCoreManualTip')
    }
    if (hostState.coreStatus !== 'running' || hostState.apiStatus !== 'ready') {
      return t('desktop.upgradeCoreNeedRunningTip')
    }
    return hostState.latestCoreVersion
      ? t('desktop.upgradeCoreAvailableTip', { version: hostState.latestCoreVersion })
      : t('desktop.upgradeCoreAutoTip')
  }
  return t('desktop.checkUpdateTip')
})

const onActionClick = () => {
  if (!canClickAction.value) return
  if (hasUpdate.value) {
    emit('upgrade')
  } else {
    emit('check')
  }
}

const onOpenRepository = () => {
  void openCoreRepository().then(notifyHostError)
}
</script>
