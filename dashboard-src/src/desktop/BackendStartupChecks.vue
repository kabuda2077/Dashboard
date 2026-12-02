<template>
  <template v-if="hasVisibleStartupChecks">
    <div class="settings-section-label">{{ $t('settingsSectionStartupChecks') }}</div>
    <div class="settings-grid">
      <SettingItem :setting-key="k.autoIPCheckWhenStart">
        <div class="setting-item-label">{{ $t('autoIPCheckWhenStart') }}</div>
        <input
          v-model="autoIPCheck"
          class="toggle"
          type="checkbox"
        />
      </SettingItem>
      <SettingItem :setting-key="k.autoConnectionCheckWhenStart">
        <div class="setting-item-label">{{ $t('autoConnectionCheckWhenStart') }}</div>
        <input
          v-model="autoConnectionCheck"
          class="toggle"
          type="checkbox"
        />
      </SettingItem>
    </div>
  </template>
</template>

<script setup lang="ts">
import SettingItem from '@/components/settings/SettingItem.vue'
import { useIsSettingVisible } from '@/composables/use-setting-visibility'
import { BACKEND_ITEM_KEYS } from '@/config/settings-items'
import { autoConnectionCheck, autoIPCheck } from '@/store/settings'
import { computed } from 'vue'

const k = BACKEND_ITEM_KEYS
const isVisibleIPCheck = useIsSettingVisible(k.autoIPCheckWhenStart)
const isVisibleConnectionCheck = useIsSettingVisible(k.autoConnectionCheckWhenStart)
const hasVisibleStartupChecks = computed(
  () => isVisibleIPCheck.value || isVisibleConnectionCheck.value,
)
</script>
