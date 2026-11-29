<template>
  <div class="relative flex flex-col text-sm">
    <div class="flex items-center gap-2 px-1">
      <a
        href="https://github.com/kabuda2077/Dashboard"
        target="_blank"
        class="text-lg font-semibold"
      >
        Dashboard
        <span class="text-sm font-normal opacity-50">
          {{ appVersion }}
          <span
            v-if="commitId"
            class="text-xs"
          >
            {{ commitId }}
          </span>
        </span>
      </a>
    </div>

    <StyleSettings />
    <GeneralSettings />
  </div>
</template>

<script setup lang="ts">
import GeneralSettings from './GeneralSettings.vue'
import StyleSettings from './StyleSettings.vue'

const appVersion = __APP_VERSION__
const commitId = __COMMIT_ID__
</script>
