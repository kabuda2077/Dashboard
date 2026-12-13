<script setup lang="ts">
import { computed } from 'vue'

declare const __APP_ICON_DATA_URI__: string

const props = defineProps<{
  stage: 'waiting' | 'revealing' | 'shown'
  dark: boolean
  phase: number | null
}>()

const emit = defineEmits<{
  revealed: []
}>()

const appIconSrc = __APP_ICON_DATA_URI__

const pillStyle = computed(() =>
  props.phase === null
    ? undefined
    : {
        animationDelay: `-${(props.phase * 1.25).toFixed(3)}s`,
      },
)

const onAnimationEnd = (event: AnimationEvent) => {
  if (props.stage !== 'revealing' || event.target !== event.currentTarget) return
  emit('revealed')
}
</script>

<template>
  <div
    v-if="stage !== 'shown'"
    :class="[
      'desktop-boot-splash',
      dark ? 'is-dark' : 'is-light',
      stage === 'revealing' && 'is-leaving',
    ]"
    aria-hidden="true"
    @animationend="onAnimationEnd"
  >
    <div class="desktop-boot-splash__stack">
      <img
        v-if="appIconSrc"
        :src="appIconSrc"
        alt=""
        width="48"
        height="48"
        decoding="sync"
        class="desktop-boot-splash__icon"
      />
      <div class="desktop-boot-splash__track">
        <div
          v-if="phase !== null"
          class="desktop-boot-splash__pill"
          :style="pillStyle"
        />
      </div>
    </div>
  </div>
</template>
