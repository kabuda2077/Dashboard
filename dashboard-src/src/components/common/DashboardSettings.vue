<template>
  <button
    class="btn btn-sm"
    @click="dashboardSettingsDialogShow = true"
  >
    <Cog6ToothIcon
      v-if="iconOnly"
      class="h-4 w-4"
    />
    <template v-else>{{ $t('dashboardSettings') }}</template>
  </button>
  <DialogWrapper
    v-model="dashboardSettingsDialogShow"
    :title="$t('dashboardSettings')"
  >
    <template #title-right>
      <button
        class="btn btn-xs absolute top-2 right-10"
        @click="handlerClickResetSettings"
      >
        {{ $t('resetSettings') }}
      </button>
    </template>

    <div class="settings-section-label">
      {{ $t('dashboardSettingsJsonFile') }}
    </div>
    <div class="settings-grid">
      <div class="setting-item">
        <div class="setting-item-label">
          {{ $t('exportSettings') }}
        </div>
        <button
          class="btn btn-sm"
          @click="exportSettings"
        >
          <ArrowUpTrayIcon class="h-4 w-4" />
        </button>
      </div>
      <div class="setting-item">
        <div class="setting-item-label">
          {{ $t('importFromFile') }}
        </div>
        <button
          class="btn btn-sm"
          @click="importSettingsFromFile"
        >
          <ArrowDownTrayIcon class="h-4 w-4" />
        </button>
      </div>
    </div>

    <input
      ref="inputRef"
      type="file"
      accept=".json"
      class="hidden"
      @change="handlerJsonUpload"
    />
  </DialogWrapper>
</template>

<script setup lang="ts">
import { showNotification } from '@/helper/notification'
import { applyDashboardSettingsToStorage, exportSettings, resetSettings } from '@/helper/utils'
import { ArrowDownTrayIcon, ArrowUpTrayIcon, Cog6ToothIcon } from '@heroicons/vue/24/outline'
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import DialogWrapper from './DialogWrapper.vue'

withDefaults(
  defineProps<{
    iconOnly?: boolean
  }>(),
  { iconOnly: false },
)

const inputRef = ref<HTMLInputElement>()
const dashboardSettingsDialogShow = ref(false)
const { t } = useI18n()

const handlerClickResetSettings = () => {
  if (!window.confirm(t('resetSettingsConfirm'))) return
  dashboardSettingsDialogShow.value = false
  resetSettings()
}

const handlerJsonUpload = () => {
  showNotification({
    content: 'importing',
  })
  const file = inputRef.value?.files?.[0]
  if (!file) return
  const reader = new FileReader()
  reader.onload = async () => {
    const settings = JSON.parse(reader.result as string)
    applyDashboardSettingsToStorage(settings)
    location.reload()
  }
  reader.readAsText(file)
}

const importSettingsFromFile = () => {
  inputRef.value?.click()
}
</script>
