<script setup lang="ts">
const props = defineProps<{
  stage: 'waiting' | 'revealing' | 'shown'
  dark: boolean
}>()

const emit = defineEmits<{
  revealed: []
}>()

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
  />
</template>
