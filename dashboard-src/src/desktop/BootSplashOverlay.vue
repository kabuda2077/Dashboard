<script setup lang="ts">
declare const __APP_ICON_DATA_URI__: string

const props = defineProps<{
  stage: 'waiting' | 'revealing' | 'shown'
  dark: boolean
}>()

const emit = defineEmits<{
  revealed: []
}>()

const appIconSrc = __APP_ICON_DATA_URI__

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
    <img
      v-if="appIconSrc"
      :src="appIconSrc"
      alt=""
      width="48"
      height="48"
      decoding="sync"
      class="desktop-boot-splash__icon"
    />
  </div>
</template>
