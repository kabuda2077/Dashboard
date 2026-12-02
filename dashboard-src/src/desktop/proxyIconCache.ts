import { proxyMap } from '@/assembly/proxies/state'
import { iconReflectList } from '@/store/settings'
import { reactive, watch } from 'vue'
import {
  fetchHostIconCacheSnapshot,
  hostBridgeReady,
  isDesktopHostAvailable,
  onHostIconCacheEvent,
  requestHostIconCache,
  type HostIconCacheEvent,
} from './hostBridge'

const STORAGE_KEY = 'desktop/proxy-icon-map-v1'
const LEGACY_INDEXEDDB_NAME = 'desktop-proxy-icon-cache'
const LOCAL_ICON_PREFIX = 'http://icons.dashboard.app.invalid/'
const MAX_PREDECODED_IMAGES = 512
const BATCH_DEBOUNCE_MS = 16

const resolvedUrls = reactive<Record<string, string>>({})
const failedUrls = reactive<Record<string, boolean>>({})
const predecodedImages = new Map<string, HTMLImageElement>()
const pendingBatch = new Set<string>()
const requestedInSession = new Set<string>()

let batchTimer: ReturnType<typeof setTimeout> | undefined
let hostSnapshotReceived = false
let warmupInitialized = false

const isRemoteHttpUrl = (icon: string): boolean => {
  if (!icon) return false
  return /^https?:\/\//i.test(icon.trim())
}

const isLocalIconUrl = (url: string): boolean => url.startsWith(LOCAL_ICON_PREFIX)

const normalizeKey = (rawIcon: string): string => rawIcon.trim()

const persistMirror = () => {
  try {
    const snapshot: Record<string, string> = {}
    for (const [remote, local] of Object.entries(resolvedUrls)) {
      if (isLocalIconUrl(local)) {
        snapshot[remote] = local
      }
    }
    localStorage.setItem(STORAGE_KEY, JSON.stringify(snapshot))
  } catch {
    // Ignore storage quota or privacy-mode errors.
  }
}

const predecodeLocalUrl = (localUrl: string): Promise<void> => {
  if (!isLocalIconUrl(localUrl) || typeof Image === 'undefined') {
    return Promise.resolve()
  }

  let img = predecodedImages.get(localUrl)
  if (!img) {
    if (predecodedImages.size >= MAX_PREDECODED_IMAGES) {
      const oldestKey = predecodedImages.keys().next().value
      if (oldestKey) {
        predecodedImages.delete(oldestKey)
      }
    }

    img = new Image()
    img.decoding = 'sync'
    img.src = localUrl
    predecodedImages.set(localUrl, img)
  }

  if (typeof img.decode === 'function') {
    return img.decode().catch(() => {})
  }
  return Promise.resolve()
}

const predecodeAllKnown = () => {
  for (const localUrl of Object.values(resolvedUrls)) {
    void predecodeLocalUrl(localUrl)
  }
}

const hydrateSyncMirror = () => {
  if (!isDesktopHostAvailable()) return

  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    if (!raw) return
    const parsed = JSON.parse(raw) as unknown
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return

    for (const [remote, local] of Object.entries(parsed as Record<string, unknown>)) {
      if (
        typeof remote === 'string' &&
        typeof local === 'string' &&
        isRemoteHttpUrl(remote) &&
        isLocalIconUrl(local)
      ) {
        const key = normalizeKey(remote)
        resolvedUrls[key] = local
        void predecodeLocalUrl(local)
      }
    }
  } catch {
    // Ignore corrupt local mirror; host snapshot will reconcile.
  }
}

const applyIconsMap = (
  icons: Record<string, string> | undefined,
  failed: string[] | undefined,
  replace: boolean,
) => {
  let dirty = false

  if (replace) {
    hostSnapshotReceived = true
    const incoming = icons ?? {}
    const incomingKeys = new Set<string>()
    const activeLocalUrls = new Set<string>()

    for (const [remote, local] of Object.entries(incoming)) {
      if (!isLocalIconUrl(local)) continue
      const key = normalizeKey(remote)
      incomingKeys.add(key)
      activeLocalUrls.add(local)
      if (resolvedUrls[key] !== local) {
        resolvedUrls[key] = local
        dirty = true
      }
      if (failedUrls[key]) {
        delete failedUrls[key]
      }
      void predecodeLocalUrl(local)
    }

    for (const key of Object.keys(resolvedUrls)) {
      if (!incomingKeys.has(key)) {
        delete resolvedUrls[key]
        dirty = true
      }
    }

    for (const cachedLocal of [...predecodedImages.keys()]) {
      if (!activeLocalUrls.has(cachedLocal)) {
        predecodedImages.delete(cachedLocal)
      }
    }
  } else {
    if (icons) {
      for (const [remote, local] of Object.entries(icons)) {
        if (!isLocalIconUrl(local)) continue
        const key = normalizeKey(remote)
        const previousLocal = resolvedUrls[key]
        if (failedUrls[key]) {
          delete failedUrls[key]
        }

        if (previousLocal === local) {
          void predecodeLocalUrl(local)
          continue
        }

        // Pre-decode on local disk first so swapping into <img> never flickers.
        void predecodeLocalUrl(local).finally(() => {
          if (previousLocal && previousLocal !== local) {
            predecodedImages.delete(previousLocal)
          }
          resolvedUrls[key] = local
          persistMirror()
        })
      }
    }

    if (failed) {
      for (const remote of failed) {
        const key = normalizeKey(remote)
        if (!resolvedUrls[key]) {
          failedUrls[key] = true
        }
      }
    }
  }

  if (dirty) {
    persistMirror()
  }
}

const flushHostBatch = () => {
  batchTimer = undefined
  if (pendingBatch.size === 0 || !isDesktopHostAvailable()) return

  const urls = [...pendingBatch]
  pendingBatch.clear()

  void requestHostIconCache(urls).then((res) => {
    if (!res.ok) {
      for (const url of urls) {
        if (!resolvedUrls[url]) {
          failedUrls[url] = true
        }
      }
      return
    }

    if (res.icons || res.failed) {
      applyIconsMap(res.icons, res.failed, false)
    }
  })
}

const enqueueHostCache = (rawUrls: Iterable<string>) => {
  if (!isDesktopHostAvailable()) return

  let added = false
  for (const raw of rawUrls) {
    if (!isRemoteHttpUrl(raw)) continue
    const key = normalizeKey(raw)
    if (resolvedUrls[key]) {
      void predecodeLocalUrl(resolvedUrls[key])
      if (requestedInSession.has(key)) continue
    } else if (requestedInSession.has(key) && !failedUrls[key]) {
      continue
    }

    requestedInSession.add(key)
    pendingBatch.add(key)
    added = true
  }

  if (added && batchTimer === undefined) {
    batchTimer = setTimeout(flushHostBatch, BATCH_DEBOUNCE_MS)
  }
}

const collectKnownProxyIcons = (): string[] => {
  const urls = new Set<string>()
  for (const proxy of Object.values(proxyMap.value)) {
    if (proxy?.icon && isRemoteHttpUrl(proxy.icon)) {
      urls.add(normalizeKey(proxy.icon))
    }
  }
  for (const item of iconReflectList.value) {
    if (item?.icon && isRemoteHttpUrl(item.icon)) {
      urls.add(normalizeKey(item.icon))
    }
  }
  return [...urls]
}

const cleanupLegacyIndexedDb = () => {
  try {
    if (typeof indexedDB !== 'undefined' && typeof indexedDB.deleteDatabase === 'function') {
      indexedDB.deleteDatabase(LEGACY_INDEXEDDB_NAME)
    }
  } catch {
    // Ignore cleanup errors.
  }
}

// Hydrate local URL mirror synchronously before the first component renders.
hydrateSyncMirror()

export const warmupProxyIconCache = () => {
  if (warmupInitialized) return
  warmupInitialized = true

  cleanupLegacyIndexedDb()

  if (!isDesktopHostAvailable()) return

  onHostIconCacheEvent((event: HostIconCacheEvent) => {
    applyIconsMap(event.icons, event.failed, event.replace)
  })

  watch(
    [proxyMap, iconReflectList, hostBridgeReady],
    () => {
      if (hostBridgeReady.value && !hostSnapshotReceived) {
        void fetchHostIconCacheSnapshot().then((res) => {
          if (res.ok && res.icons) {
            applyIconsMap(res.icons, undefined, true)
          }
        })
      }

      const urls = collectKnownProxyIcons()
      if (urls.length > 0) {
        enqueueHostCache(urls)
      }
    },
    { immediate: true, deep: true },
  )

  if (typeof document !== 'undefined') {
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'visible') {
        predecodeAllKnown()
      }
    })
  }
}

export const ensureProxyIconCached = (rawIcon: string) => {
  if (!isRemoteHttpUrl(rawIcon)) return

  const key = normalizeKey(rawIcon)
  const existing = resolvedUrls[key]
  if (existing) {
    void predecodeLocalUrl(existing)
  }

  enqueueHostCache([key])
}

export const resolveProxyIconSrc = (rawIcon: string): string => {
  if (!isRemoteHttpUrl(rawIcon)) return rawIcon

  const key = normalizeKey(rawIcon)
  const cached = resolvedUrls[key]
  if (cached) return cached

  if (!isDesktopHostAvailable() || failedUrls[key]) {
    return rawIcon
  }

  return ''
}

export const handleProxyIconError = (rawIcon: string, failedSrc: string) => {
  if (!isRemoteHttpUrl(rawIcon) || !isLocalIconUrl(failedSrc)) return

  const key = normalizeKey(rawIcon)
  if (resolvedUrls[key] === failedSrc) {
    delete resolvedUrls[key]
    predecodedImages.delete(failedSrc)
    requestedInSession.delete(key)
    persistMirror()
    enqueueHostCache([key])
  }
}
