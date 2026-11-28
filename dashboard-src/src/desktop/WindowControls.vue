<template>
  <div
    class="desktop-window-controls flex shrink-0 items-center"
    @mousedown.stop
  >
    <button
      type="button"
      class="desktop-window-btn"
      :title="$t('desktop.windowMinimize')"
      :aria-label="$t('desktop.windowMinimize')"
      @click="postWindowCommand('windowMinimize')"
    >
      <MinusIcon class="h-4 w-4" />
    </button>
    <button
      type="button"
      class="desktop-window-btn"
      :title="
        hostState.windowMaximized ? $t('desktop.windowRestore') : $t('desktop.windowMaximize')
      "
      :aria-label="
        hostState.windowMaximized ? $t('desktop.windowRestore') : $t('desktop.windowMaximize')
      "
      @click="postWindowCommand('windowToggleMaximize')"
    >
      <Square2StackIcon
        v-if="hostState.windowMaximized"
        class="h-3.5 w-3.5"
      />
      <StopIcon
        v-else
        class="h-3.5 w-3.5"
      />
    </button>
    <button
      type="button"
      class="desktop-window-btn desktop-window-btn-close"
      :title="$t('desktop.windowClose')"
      :aria-label="$t('desktop.windowClose')"
      @click="postWindowCommand('windowClose')"
    >
      <XMarkIcon class="h-4 w-4" />
    </button>
  </div>
</template>

<script setup lang="ts">
import { hostState, postWindowCommand } from './hostBridge'
import { MinusIcon, Square2StackIcon, StopIcon, XMarkIcon } from '@heroicons/vue/24/outline'
</script>
