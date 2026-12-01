import { reactive, ref } from 'vue'

const DB_NAME = 'desktop-proxy-icon-cache'
const DB_VERSION = 1
const STORE_NAME = 'icons'
const MAX_ICON_BYTES = 2 * 1024 * 1024
const MAX_CACHE_ENTRIES = 256
const STALE_REFRESH_MS = 7 * 24 * 60 * 60 * 1000
const FAILURE_RETRY_COOLDOWN_MS = 60 * 1000
const REVOKE_DELAY_MS = 5 * 1000

interface IconRecord {
  url: string
  blob: Blob
  updatedAt: number
}

const resolvedUrls = reactive<Record<string, string>>({})
const updatedAtMap = new Map<string, number>()
const inflightRequests = new Map<string, Promise<void>>()
const failedUntilMap = new Map<string, number>()
const refreshedInSession = new Set<string>()
const cacheHydrated = ref(false)

let dbPromise: Promise<IDBDatabase | null> | null = null

const isRemoteHttpUrl = (icon: string): boolean => {
  if (!icon) return false
  return /^https?:\/\//i.test(icon)
}

const normalizeUrl = (icon: string): string => {
  try {
    return new URL(icon).href
  } catch {
    return icon
  }
}

const setResolvedObjectUrl = (url: string, blob: Blob, updatedAt: number) => {
  const nextUrl = URL.createObjectURL(blob)
  const prevUrl = resolvedUrls[url]
  resolvedUrls[url] = nextUrl
  updatedAtMap.set(url, updatedAt)

  if (prevUrl && prevUrl !== nextUrl) {
    setTimeout(() => {
      URL.revokeObjectURL(prevUrl)
    }, REVOKE_DELAY_MS)
  }
}

const openIconDb = (): Promise<IDBDatabase | null> => {
  if (dbPromise) return dbPromise
  if (typeof indexedDB === 'undefined') {
    cacheHydrated.value = true
    dbPromise = Promise.resolve(null)
    return dbPromise
  }

  dbPromise = new Promise<IDBDatabase | null>((resolve) => {
    try {
      const request = indexedDB.open(DB_NAME, DB_VERSION)
      request.onupgradeneeded = () => {
        const db = request.result
        if (!db.objectStoreNames.contains(STORE_NAME)) {
          db.createObjectStore(STORE_NAME, { keyPath: 'url' })
        }
      }
      request.onsuccess = () => {
        const db = request.result
        try {
          const tx = db.transaction(STORE_NAME, 'readonly')
          const store = tx.objectStore(STORE_NAME)
          const cursorReq = store.openCursor()
          cursorReq.onsuccess = (event) => {
            const cursor = (event.target as IDBRequest<IDBCursorWithValue | null>).result
            if (cursor) {
              const record = cursor.value as IconRecord | undefined
              if (record?.url && record.blob instanceof Blob && record.blob.size > 0) {
                setResolvedObjectUrl(record.url, record.blob, record.updatedAt || 0)
              }
              cursor.continue()
            } else {
              cacheHydrated.value = true
              resolve(db)
            }
          }
          cursorReq.onerror = () => {
            cacheHydrated.value = true
            resolve(db)
          }
        } catch {
          cacheHydrated.value = true
          resolve(db)
        }
      }
      request.onerror = () => {
        cacheHydrated.value = true
        resolve(null)
      }
    } catch {
      cacheHydrated.value = true
      resolve(null)
    }
  })

  return dbPromise
}

const pruneOverflowEntries = async (db: IDBDatabase) => {
  if (updatedAtMap.size <= MAX_CACHE_ENTRIES) return

  const victims = [...updatedAtMap.entries()]
    .sort((a, b) => a[1] - b[1])
    .slice(0, updatedAtMap.size - MAX_CACHE_ENTRIES)

  if (victims.length === 0) return

  await new Promise<void>((resolve) => {
    try {
      const tx = db.transaction(STORE_NAME, 'readwrite')
      const store = tx.objectStore(STORE_NAME)
      for (const [url] of victims) {
        store.delete(url)
        updatedAtMap.delete(url)
        const objUrl = resolvedUrls[url]
        delete resolvedUrls[url]
        if (objUrl) {
          setTimeout(() => {
            URL.revokeObjectURL(objUrl)
          }, REVOKE_DELAY_MS)
        }
      }
      tx.oncomplete = () => resolve()
      tx.onerror = () => resolve()
      tx.onabort = () => resolve()
    } catch {
      resolve()
    }
  })
}

const persistRecord = async (record: IconRecord) => {
  const db = await openIconDb()
  if (!db) return

  await new Promise<void>((resolve) => {
    try {
      const tx = db.transaction(STORE_NAME, 'readwrite')
      tx.objectStore(STORE_NAME).put(record)
      tx.oncomplete = () => resolve()
      tx.onerror = () => resolve()
      tx.onabort = () => resolve()
    } catch {
      resolve()
    }
  })

  await pruneOverflowEntries(db)
}

const isAcceptableImageBlob = (blob: Blob, contentType: string): boolean => {
  if (blob.size <= 0 || blob.size > MAX_ICON_BYTES) return false
  const normalizedType = (contentType || blob.type || '').toLowerCase()
  if (!normalizedType) return true
  if (normalizedType.includes('text/html') || normalizedType.includes('application/json')) {
    return false
  }
  return (
    normalizedType.startsWith('image/') ||
    normalizedType.includes('svg') ||
    normalizedType.includes('octet-stream')
  )
}

const fetchAndCacheIcon = (url: string) => {
  if (inflightRequests.has(url)) return

  const failedUntil = failedUntilMap.get(url) ?? 0
  if (Date.now() < failedUntil) return

  const task = (async () => {
    try {
      const response = await fetch(url, {
        mode: 'cors',
        credentials: 'omit',
        cache: 'default',
      })
      if (!response.ok) {
        failedUntilMap.set(url, Date.now() + FAILURE_RETRY_COOLDOWN_MS)
        return
      }

      const contentType = response.headers.get('content-type') ?? ''
      const blob = await response.blob()
      if (!isAcceptableImageBlob(blob, contentType)) {
        failedUntilMap.set(url, Date.now() + FAILURE_RETRY_COOLDOWN_MS)
        return
      }

      const now = Date.now()
      failedUntilMap.delete(url)
      setResolvedObjectUrl(url, blob, now)
      await persistRecord({ url, blob, updatedAt: now })
    } catch {
      // CORS-restricted or unreachable hosts fall back seamlessly to native <img> loading.
      failedUntilMap.set(url, Date.now() + FAILURE_RETRY_COOLDOWN_MS)
    } finally {
      inflightRequests.delete(url)
    }
  })()

  inflightRequests.set(url, task)
}

export const warmupProxyIconCache = () => {
  void openIconDb()
}

// Begin hydrating persisted icons as soon as the cache module is loaded.
warmupProxyIconCache()

export const ensureProxyIconCached = (rawIcon: string) => {
  if (!isRemoteHttpUrl(rawIcon)) return

  const url = normalizeUrl(rawIcon)
  const scheduleCheck = () => {
    const existing = resolvedUrls[url]
    if (!existing) {
      fetchAndCacheIcon(url)
      return
    }

    const updatedAt = updatedAtMap.get(url) ?? 0
    if (Date.now() - updatedAt > STALE_REFRESH_MS && !refreshedInSession.has(url)) {
      refreshedInSession.add(url)
      fetchAndCacheIcon(url)
    }
  }

  if (cacheHydrated.value) {
    scheduleCheck()
  } else {
    void openIconDb().then(scheduleCheck)
  }
}

export const resolveProxyIconSrc = (rawIcon: string): string => {
  if (!isRemoteHttpUrl(rawIcon)) return rawIcon

  const url = normalizeUrl(rawIcon)
  const cached = resolvedUrls[url]
  if (cached) return cached

  if (!cacheHydrated.value) {
    return ''
  }

  return rawIcon
}
