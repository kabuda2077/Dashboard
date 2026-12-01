<template>
  <div
    class="desktop-window-controls fixed top-3 right-3 z-50 flex shrink-0 items-center gap-2 select-none"
    @mousedown.stop
    @dblclick.stop
  >
    <button
      type="button"
      class="desktop-window-btn btn btn-circle bg-base-100 hover:bg-base-200 h-9 min-h-9 w-9 p-0 shadow-xs transition-colors active:scale-95"
      :title="$t('desktop.windowMinimize')"
      :aria-label="$t('desktop.windowMinimize')"
      @click="postWindowCommand('windowMinimize')"
    >
      <MinusIcon class="h-4 w-4" />
    </button>
    <button
      type="button"
      class="desktop-window-btn btn btn-circle bg-base-100 hover:bg-base-200 h-9 min-h-9 w-9 p-0 shadow-xs transition-colors active:scale-95"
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
      class="desktop-window-btn desktop-window-btn-close btn btn-circle bg-base-100 h-9 min-h-9 w-9 p-0 shadow-xs transition-colors active:scale-95"
      :title="$t('desktop.windowClose')"
      :aria-label="$t('desktop.windowClose')"
      @click="postWindowCommand('windowClose')"
    >
      <XMarkIcon class="h-4 w-4" />
    </button>
  </div>
</template>

<script setup lang="ts">
import { MinusIcon, Square2StackIcon, StopIcon, XMarkIcon } from '@heroicons/vue/24/outline'
import { hostState, postWindowCommand } from './hostBridge'
</script>
