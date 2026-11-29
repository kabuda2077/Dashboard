<script setup lang="ts">
import './assembly/session'
import './store/conn-history'
import { computed, onMounted, onUnmounted, ref, type Ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterView } from 'vue-router'
import ConfirmDialogHost from './components/common/ConfirmDialogHost.vue'
import { useAppearanceVars } from './composables/use-appearance-vars'
import { useKeyboard } from './composables/use-keyboard'
import { EMOJIS, FONTS, LANG } from './constant'
import {
  hostBridgeReady,
  hostState,
  initHostBridge,
  postWindowCommand,
  syncHostLanguage,
} from './desktop/hostBridge'
import WindowControls from './desktop/WindowControls.vue'
import { backgroundImage } from './helper/indexeddb'
import { initNotification } from './helper/notification'
import { emoji, font, language, theme } from './store/settings'

const toast = ref<HTMLElement>()

initNotification(toast as Ref<HTMLElement>)

const FONT_CLASS_MAP = {
  [EMOJIS.TWEMOJI]: {
    [FONTS.MI_SANS]: 'font-MiSans-Twemoji',
    [FONTS.SYSTEM_UI]: 'font-SystemUI-Twemoji',
  },
  [EMOJIS.NOTO_COLOR_EMOJI]: {
    [FONTS.MI_SANS]: 'font-MiSans-NotoEmoji',
    [FONTS.SYSTEM_UI]: 'font-SystemUI-NotoEmoji',
  },
} as const

const fontClassName = computed(() => {
  return (
    FONT_CLASS_MAP[emoji.value]?.[font.value] || FONT_CLASS_MAP[EMOJIS.TWEMOJI][FONTS.SYSTEM_UI]
  )
})

watch(
  theme,
  () => {
    document.documentElement.setAttribute('data-theme', theme.value)
  },
  {
    immediate: true,
  },
)

const { locale } = useI18n()
let languageSynced = false

watch(hostBridgeReady, (ready) => {
  if (!ready || languageSynced) return
  languageSynced = true
  if (hostState.languageConfigured) {
    const hostLang = hostState.language === LANG.EN_US ? LANG.EN_US : LANG.ZH_CN
    if (language.value !== hostLang) {
      language.value = hostLang
    }
    locale.value = hostLang
  } else {
    void syncHostLanguage(language.value)
  }
})

watch(language, (next) => {
  locale.value = next
  if (!languageSynced) return
  void syncHostLanguage(next)
})

const RESIZE_BORDER = 6
const RESIZE_CURSORS: Record<string, string> = {
  topLeft: 'nwse-resize',
  bottomRight: 'nwse-resize',
  topRight: 'nesw-resize',
  bottomLeft: 'nesw-resize',
  left: 'ew-resize',
  right: 'ew-resize',
  top: 'ns-resize',
  bottom: 'ns-resize',
}

const getResizeEdge = (event: MouseEvent): string | null => {
  if (hostState.windowMaximized) return null
  const left = event.clientX <= RESIZE_BORDER
  const right = window.innerWidth - event.clientX <= RESIZE_BORDER
  const top = event.clientY <= RESIZE_BORDER
  const bottom = window.innerHeight - event.clientY <= RESIZE_BORDER
  if (top && left) return 'topLeft'
  if (top && right) return 'topRight'
  if (bottom && left) return 'bottomLeft'
  if (bottom && right) return 'bottomRight'
  if (left) return 'left'
  if (right) return 'right'
  if (top) return 'top'
  if (bottom) return 'bottom'
  return null
}

const onWindowMouseMove = (event: MouseEvent) => {
  const edge = getResizeEdge(event)
  document.documentElement.style.cursor = edge ? RESIZE_CURSORS[edge] : ''
}

const onWindowMouseDown = (event: MouseEvent) => {
  if (event.button !== 0) return
  const edge = getResizeEdge(event)
  if (!edge) return
  event.preventDefault()
  postWindowCommand('windowResize', edge)
}

onMounted(() => {
  initHostBridge()
  window.addEventListener('mousemove', onWindowMouseMove, true)
  window.addEventListener('mousedown', onWindowMouseDown, true)
})

onUnmounted(() => {
  window.removeEventListener('mousemove', onWindowMouseMove, true)
  window.removeEventListener('mousedown', onWindowMouseDown, true)
  document.documentElement.style.cursor = ''
})

const onTitlebarMouseDown = (event: MouseEvent) => {
  if (event.button !== 0) return
  postWindowCommand('windowDrag')
}

const onTitlebarDblClick = () => {
  postWindowCommand('windowToggleMaximize')
}

useAppearanceVars()
useKeyboard()
</script>

<template>
  <div
    id="app-content"
    :class="[
      'bg-base-100 flex h-screen w-screen flex-col overflow-hidden',
      fontClassName,
      backgroundImage && 'custom-background bg-cover bg-center',
    ]"
    :style="[backgroundImage]"
  >
    <header
      class="desktop-titlebar border-base-300/40 bg-base-200/95 flex shrink-0 items-center justify-between border-b pl-3"
      @mousedown="onTitlebarMouseDown"
      @dblclick="onTitlebarDblClick"
    >
      <span class="text-base-content/75 text-xs font-semibold tracking-wide">Dashboard</span>
      <WindowControls />
    </header>
    <div class="relative min-h-0 flex-1 overflow-hidden">
      <RouterView />
    </div>
    <ConfirmDialogHost />
    <div
      ref="toast"
      class="app-toast-region"
    />
  </div>
</template>

<style>
.app-toast-region {
  position: fixed;
  top: 2.75rem;
  right: 1rem;
  z-index: 100000;
  display: flex;
  width: min(24rem, calc(100vw - 1.5rem));
  flex-direction: column;
  gap: 0.625rem;
  pointer-events: none;
}

.app-toast {
  --toast-accent: var(--color-primary);
  grid-template-columns: 0.25rem 1.75rem minmax(0, 1fr) 1.5rem;
  animation: appToastIn 0.22s cubic-bezier(0.32, 0.72, 0, 1) both;
}

.app-toast[data-toast-type='success'] {
  --toast-accent: var(--color-success);
}

.app-toast[data-toast-type='error'] {
  --toast-accent: var(--color-error);
}

.app-toast[data-toast-type='warning'] {
  --toast-accent: var(--color-warning);
}

.app-toast[data-toast-type='info'] {
  --toast-accent: var(--color-info);
}

.app-toast.is-leaving {
  pointer-events: none;
  animation: appToastOut 0.16s ease-in both;
}

.app-toast__content {
  min-width: 0;
  padding-top: 0.2rem;
  color: var(--color-base-content);
  font-size: 0.875rem;
  line-height: 1.4;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
}

@keyframes appToastIn {
  from {
    opacity: 0;
    transform: translateX(0.75rem) scale(0.98);
  }
  to {
    opacity: 1;
    transform: translateX(0) scale(1);
  }
}

@keyframes appToastOut {
  from {
    opacity: 1;
    transform: translateX(0) scale(1);
  }
  to {
    opacity: 0;
    transform: translateX(0.5rem) scale(0.98);
  }
}

@keyframes progressBar {
  from {
    width: 100%;
  }
  to {
    width: 0%;
  }
}

@media (prefers-reduced-motion: reduce) {
  .app-toast,
  .app-toast.is-leaving {
    animation-duration: 0.01ms;
  }
}
</style>
