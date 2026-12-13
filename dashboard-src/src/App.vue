<script setup lang="ts">
import './assembly/session'
import './store/conn-history'
import { computed, nextTick, onMounted, onUnmounted, ref, type Ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterView, useRouter } from 'vue-router'
import ConfirmDialogHost from './components/common/ConfirmDialogHost.vue'
import { useAppearanceVars } from './composables/use-appearance-vars'
import { useKeyboard } from './composables/use-keyboard'
import { EMOJIS, FONTS, LANG } from './constant'
import BootSplashOverlay from './desktop/BootSplashOverlay.vue'
import {
  hostBridgeReady,
  hostState,
  initHostBridge,
  isWebViewHost,
  onHostReveal,
  postWindowCommand,
  syncHostLanguage,
  syncHostTheme,
} from './desktop/hostBridge'
import { warmupProxyIconCache } from './desktop/proxyIconCache'
import OnboardingWizard from './desktop/OnboardingWizard.vue'
import { attachDesktopWindowChrome } from './desktop/windowDrag'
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

const resolvedDark = ref(false)

const syncResolvedTheme = () => {
  const scheme = getComputedStyle(document.documentElement).colorScheme || ''
  const isDark = scheme.includes('dark')
  resolvedDark.value = isDark
  if (!hostBridgeReady.value) return
  void syncHostTheme(isDark)
}

watch(
  theme,
  () => {
    document.documentElement.setAttribute('data-theme', theme.value)
    syncResolvedTheme()
  },
  {
    immediate: true,
  },
)

const { locale } = useI18n()
let languageSynced = false

watch(hostBridgeReady, (ready) => {
  if (!ready) return
  syncResolvedTheme()
  if (languageSynced) return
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

let detachWindowChrome: (() => void) | undefined
let detachRevealHandlers: (() => void) | undefined
let paintRafId: number | undefined
let revealFallbackTimer: ReturnType<typeof setTimeout> | undefined
const router = useRouter()

// Ensure WebView2 DirectComposition commits the rasterized splash frame even on 144Hz–360Hz displays.
const MIN_PAINT_SETTLE_MS = 64

type RevealStage = 'waiting' | 'revealing' | 'shown'
const revealStage = ref<RevealStage>('waiting')
const splashPhase = ref<number | null>(null)

const clearRevealTimers = () => {
  if (paintRafId !== undefined) {
    cancelAnimationFrame(paintRafId)
    paintRafId = undefined
  }
  if (revealFallbackTimer !== undefined) {
    clearTimeout(revealFallbackTimer)
    revealFallbackTimer = undefined
  }
}

const finishReveal = () => {
  clearRevealTimers()
  revealStage.value = 'shown'
}

const beginReveal = () => {
  if (revealStage.value !== 'waiting') return
  clearRevealTimers()
  if (window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) {
    revealStage.value = 'shown'
    return
  }
  revealStage.value = 'revealing'
  revealFallbackTimer = setTimeout(finishReveal, 450)
}

const prepareRevealPaint = (phase?: number) => {
  const startedAt = performance.now()
  if (paintRafId !== undefined) {
    cancelAnimationFrame(paintRafId)
    paintRafId = undefined
  }
  if (typeof phase === 'number' && Number.isFinite(phase)) {
    splashPhase.value = ((phase % 1) + 1) % 1
  }

  let frames = 0
  const waitForPresentedFrame = () => {
    frames += 1
    if (frames >= 2 && performance.now() - startedAt >= MIN_PAINT_SETTLE_MS) {
      paintRafId = undefined
      postWindowCommand('paintReady')
      return
    }
    paintRafId = requestAnimationFrame(waitForPresentedFrame)
  }
  paintRafId = requestAnimationFrame(waitForPresentedFrame)
}

const waitForInitialHostState = (timeoutMs = 400): Promise<void> => {
  if (hostBridgeReady.value) return Promise.resolve()
  return new Promise((resolve) => {
    const timer = setTimeout(() => {
      stop()
      resolve()
    }, timeoutMs)
    const stop = watch(hostBridgeReady, (ready) => {
      if (!ready) return
      clearTimeout(timer)
      stop()
      resolve()
    })
  })
}

const notifyWindowReady = async () => {
  await router.isReady()
  await waitForInitialHostState()
  await nextTick()
  postWindowCommand('windowReady')
}

onMounted(() => {
  initHostBridge()
  warmupProxyIconCache()
  detachWindowChrome = attachDesktopWindowChrome()

  if (isWebViewHost()) {
    detachRevealHandlers = onHostReveal({
      onPrepare: prepareRevealPaint,
      onReveal: beginReveal,
    })
  } else {
    beginReveal()
  }

  void notifyWindowReady()
})

onUnmounted(() => {
  detachWindowChrome?.()
  detachWindowChrome = undefined
  detachRevealHandlers?.()
  detachRevealHandlers = undefined
  clearRevealTimers()
})

useAppearanceVars()
useKeyboard()
</script>

<template>
  <div
    id="app-content"
    :class="[
      'bg-base-100 relative h-screen w-screen overflow-hidden',
      fontClassName,
      backgroundImage && 'custom-background bg-cover bg-center',
      revealStage === 'waiting' && 'desktop-app-waiting',
      revealStage === 'waiting' && (resolvedDark ? 'is-splash-dark' : 'is-splash-light'),
    ]"
    :style="[backgroundImage]"
  >
    <RouterView />
    <WindowControls />
    <ConfirmDialogHost />
    <OnboardingWizard />
    <BootSplashOverlay
      :stage="revealStage"
      :dark="resolvedDark"
      :phase="splashPhase"
      @revealed="finishReveal"
    />
    <div
      ref="toast"
      class="app-toast-region"
    />
  </div>
</template>

<style>
.app-toast-region {
  position: fixed;
  top: 3.75rem;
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
