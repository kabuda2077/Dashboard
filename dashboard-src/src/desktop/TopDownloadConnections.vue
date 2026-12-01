<template>
  <section class="flex min-w-0 flex-col">
    <div class="desktop-section-header">
      <span class="desktop-section-title">
        {{ $t('desktop.currentDownloads') }}
      </span>
      <button
        type="button"
        class="desktop-icon-mini"
        :title="$t('desktop.openConnections')"
        :aria-label="$t('desktop.openConnections')"
        @click="openConnectionsPage"
      >
        <ArrowUpRightIcon class="h-3.5 w-3.5" />
      </button>
    </div>

    <div class="bg-base-100 flex min-w-0 flex-1 flex-col overflow-hidden rounded-xl p-2">
      <div
        v-if="displayConnections.length"
        class="grid h-full min-h-[232px] w-full flex-1 grid-cols-1 grid-rows-4 gap-2"
      >
        <div
          v-for="(connection, index) in displayConnections"
          :key="`${index}-${connection.id}`"
          class="desktop-bento-tile flex min-h-0 items-center gap-3 px-3 py-1.5 text-sm"
        >
          <span
            class="bg-base-100/80 text-base-content/55 flex h-6 min-w-6 shrink-0 items-center justify-center rounded-full px-1.5 text-xs tabular-nums"
          >
            {{ index + 1 }}
          </span>
          <div class="min-w-0 flex-1">
            <div class="flex min-w-0 items-center gap-2 leading-5">
              <span class="truncate text-sm">
                {{ getDisplayValue(connection, CONNECTIONS_TABLE_ACCESSOR_KEY.Host) }}
              </span>
              <span class="text-base-content/45 shrink-0 text-xs">
                {{ getDisplayValue(connection, CONNECTIONS_TABLE_ACCESSOR_KEY.Type) }}
              </span>
            </div>
            <div
              class="text-base-content/60 mt-1 flex min-w-0 items-center gap-1.5 text-xs leading-4"
            >
              <span class="truncate">
                {{ getDisplayValue(connection, CONNECTIONS_TABLE_ACCESSOR_KEY.Rule) }}
              </span>
              <span class="text-base-content/40 shrink-0">→</span>
              <span class="truncate">
                {{ getDisplayValue(connection, CONNECTIONS_TABLE_ACCESSOR_KEY.Chains) }}
              </span>
            </div>
          </div>
          <div
            class="inline-flex shrink-0 items-center gap-1.5 text-sm leading-none font-medium tabular-nums"
            :class="connection.downloadSpeed > 0 ? 'text-success' : 'text-base-content/45'"
          >
            <ArrowDownCircleIcon class="h-4 w-4 shrink-0" />
            <span class="leading-none">
              {{ getDisplayValue(connection, CONNECTIONS_TABLE_ACCESSOR_KEY.DlSpeed) }}
            </span>
          </div>
        </div>
      </div>

      <div
        v-else
        class="desktop-bento-tile text-base-content/55 flex min-h-[232px] flex-1 items-center justify-center text-sm"
      >
        {{ $t('desktop.noCurrentDownloads') }}
      </div>
    </div>
  </section>
</template>

<script setup lang="ts">
import { activeConnections, getConnectionDisplayValue } from '@/assembly/connections'
import { CONNECTIONS_TABLE_ACCESSOR_KEY, ROUTE_NAME } from '@/constant'
import { proxyChainDirection, showFullProxyChain } from '@/store/settings'
import { activeBackend } from '@/store/setup'
import type { Connection } from '@/types'
import { ArrowDownCircleIcon, ArrowUpRightIcon } from '@heroicons/vue/24/outline'
import { computed, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { hostState } from './hostBridge'
import { selectTopDownloads } from './topDownloads'

const router = useRouter()

const displayOptions = computed(() => ({
  mode: 'card' as const,
  proxyChainDirection: proxyChainDirection.value,
  showFullProxyChain: showFullProxyChain.value,
}))

const displayConnections = ref<Connection[]>([])

watch(
  [() => hostState.runtimeEpoch, () => hostState.coreStatus, activeBackend],
  ([epoch, coreStatus, backend], [prevEpoch, , prevBackend]) => {
    if (epoch !== prevEpoch || backend !== prevBackend || coreStatus === 'stopped') {
      displayConnections.value = []
    }
  },
  { flush: 'sync' },
)

watch(
  activeConnections,
  (connections) => {
    displayConnections.value = selectTopDownloads(connections, displayConnections.value)
  },
  { immediate: true },
)

const getDisplayValue = (connection: Connection, key: CONNECTIONS_TABLE_ACCESSOR_KEY) => {
  return getConnectionDisplayValue(connection, key, displayOptions.value)
}

const openConnectionsPage = () => {
  void router.push({ name: ROUTE_NAME.connections })
}
</script>
