<template>
  <button
    v-if="hasUpdate"
    type="button"
    class="bg-base-100 text-base-content/85 border-base-content/10 hover:bg-base-200 hover:text-base-content inline-flex cursor-pointer items-center gap-1.5 rounded-full border px-3 py-1 text-xs leading-4 font-medium transition-[background-color,color,transform] active:scale-[0.98]"
    :title="updateTooltip"
    @click="onOpenRelease"
  >
    <span class="bg-success inline-flex h-1.5 w-1.5 shrink-0 rounded-full" />
    <span>{{ $t('desktop.appUpdateBadge') }}</span>
    <span
      v-if="hostState.latestAppVersion"
      class="tabular-nums"
    >
      {{ hostState.latestAppVersion }}
    </span>
  </button>

  <span
    v-else-if="!onlyWhenAvailable && checking"
    class="text-base-content/55 inline-flex items-center gap-1.5 px-2 py-1 text-xs leading-4"
  >
    <span class="loading loading-spinner h-3 w-3" />
    <span>{{ $t('desktop.checkingUpdate') }}</span>
  </span>

  <button
    v-else-if="!onlyWhenAvailable"
    type="button"
    class="text-base-content/55 hover:bg-base-200 hover:text-base-content inline-flex cursor-pointer items-center gap-1 rounded-md px-2 py-1 text-xs leading-4 transition-[background-color,color,transform] active:scale-[0.98]"
    :title="$t('desktop.checkAppUpdateTip')"
    @click="onCheckUpdate"
  >
    <ArrowPathIcon class="h-3 w-3 shrink-0" />
    <span>{{ $t('desktop.checkUpdateBtn') }}</span>
  </button>
</template>

<script setup lang="ts">
import { showNotification } from '@/helper/notification'
import { ArrowPathIcon } from '@heroicons/vue/24/outline'
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { checkAppUpdate, hostState, openAppRelease } from './hostBridge'
import { notifyHostError } from './hostNotice'

withDefaults(
  defineProps<{
    onlyWhenAvailable?: boolean
  }>(),
  {
    onlyWhenAvailable: false,
  },
)

const { t } = useI18n()
const localChecking = ref(false)

const checking = computed(() => localChecking.value || hostState.appUpdateChecking)
const hasUpdate = computed(() => hostState.appUpdateAvailable)

const updateTooltip = computed(() =>
  t('desktop.appUpdateTip', {
    version: hostState.latestAppVersion || '',
  }).trim(),
)

const onOpenRelease = () => {
  void openAppRelease()
}

const onCheckUpdate = () => {
  if (checking.value) return
  localChecking.value = true
  void checkAppUpdate(true)
    .then((res) => {
      if (!res.ok) {
        notifyHostError(res)
        return
      }
      if (res.errorCode === 'update_available') {
        showNotification({
          content: 'desktop.appUpdateFound',
          params: { version: res.detail || hostState.latestAppVersion },
          type: 'alert-info',
        })
      } else if (res.errorCode === 'app_already_latest') {
        showNotification({ content: 'desktop.appAlreadyLatest', type: 'alert-success' })
      }
    })
    .finally(() => {
      localChecking.value = false
    })
}
</script>
