<template>
  <div
    ref="card"
    class="network-card w-full"
  >
    <div class="network-card-grid">
      <!-- Left: Latency | Routing -->
      <section class="network-column network-card-tests">
        <div class="desktop-section-header">
          <div
            class="network-switch-tabs"
            role="tablist"
            :aria-label="$t('desktop.diagTestsNavigation')"
          >
            <button
              type="button"
              role="tab"
              class="network-divider-tab"
              :class="{ active: activeTab === 'latency' }"
              :aria-selected="activeTab === 'latency'"
              :title="$t('desktop.diagLatencyTip')"
              @click="activeTab = 'latency'"
            >
              {{ $t('desktop.diagTabLatency') }}
            </button>
            <span
              class="network-tabs-divider"
              aria-hidden="true"
            />
            <button
              type="button"
              role="tab"
              class="network-divider-tab"
              :class="{ active: activeTab === 'routing' }"
              :aria-selected="activeTab === 'routing'"
              :title="$t('desktop.diagRoutingTip')"
              @click="activeTab = 'routing'"
            >
              {{ $t('desktop.diagTabRouting') }}
            </button>
          </div>
          <div class="network-header-actions">
            <button
              class="network-icon-button"
              type="button"
              :aria-label="$t('desktop.diagEditTargets')"
              :title="$t('desktop.diagEditTargets')"
              @click="openTargetEditor"
            >
              <PencilSquareIcon class="h-3.5 w-3.5" />
            </button>
            <button
              class="network-icon-button"
              type="button"
              :disabled="isActiveTabBusy || !isCoreApiReady"
              :aria-label="
                activeTab === 'latency'
                  ? $t('desktop.diagTestAllLatency')
                  : $t('desktop.diagTestAllRouting')
              "
              :title="
                activeTab === 'latency'
                  ? $t('desktop.diagTestAllLatency')
                  : $t('desktop.diagTestAllRouting')
              "
              @click="triggerActiveTest"
            >
              <BoltIcon
                class="h-3.5 w-3.5"
                :class="isActiveTabTesting ? 'animate-pulse' : ''"
              />
            </button>
          </div>
        </div>

        <div
          class="bg-base-100 network-panel-surface flex flex-1 flex-col overflow-hidden rounded-xl p-2"
        >
          <!-- Latency Bento Tiles -->
          <section
            v-if="activeTab === 'latency'"
            class="network-test-page"
          >
            <div
              class="network-test-grid network-latency-grid"
              :style="{ '--diag-cols': latencyGridCols }"
            >
              <button
                v-for="target in latencyTargets"
                :key="target.id"
                :data-network-target="target.id"
                type="button"
                class="network-bento-tile"
                :disabled="latencyStateFor(target.id).testing || !isCoreApiReady"
                :aria-label="$t('desktop.diagTestTarget', { name: targetName(target) })"
                :aria-busy="latencyStateFor(target.id).testing"
                @click="runLatencyTest([target.id], true)"
              >
                <div class="network-tile-top">
                  <div class="network-tile-title-wrap">
                    <span
                      class="network-tile-dot"
                      :class="latencyDotColor(latencyStateFor(target.id))"
                    />
                    <span
                      class="network-tile-name"
                      :title="target.url"
                    >
                      {{ targetName(target) }}
                    </span>
                  </div>
                  <span
                    v-if="target.region !== 'none'"
                    class="network-tile-badge"
                  >
                    {{
                      $t(
                        target.region === 'domestic'
                          ? 'desktop.diagRegionDomestic'
                          : 'desktop.diagRegionInternational',
                      )
                    }}
                  </span>
                </div>
                <LatencyChart
                  :data="toNumericSamples(latencyStateFor(target.id).samples)"
                  :progress="
                    latencyStateFor(target.id).progress
                      ? toNumericSamples(latencyStateFor(target.id).progress!)
                      : undefined
                  "
                  :status="
                    latencyStateFor(target.id).testing
                      ? latencyStateFor(target.id).started
                        ? 'checking'
                        : 'waiting'
                      : undefined
                  "
                  :attempt="latencyStateFor(target.id).attempt"
                  :rounds="LATENCY_SAMPLE_COUNT"
                  :name="targetName(target)"
                />
              </button>
            </div>
          </section>

          <!-- Routing Bento Tiles -->
          <section
            v-else
            class="network-test-page"
          >
            <div
              class="network-test-grid network-routing-grid"
              :style="{ '--diag-cols': routingGridCols }"
            >
              <button
                v-for="target in routingTargets"
                :key="target.id"
                :data-routing-target="target.id"
                type="button"
                class="network-bento-tile"
                :disabled="routingStateFor(target.id).testing || !isCoreApiReady"
                :aria-label="$t('desktop.diagTestTarget', { name: targetName(target) })"
                :aria-busy="routingStateFor(target.id).testing"
                @click="runRoutingTest([target.id], true)"
              >
                <div class="network-tile-top">
                  <div class="network-tile-title-wrap">
                    <span
                      class="network-tile-dot"
                      :class="routingDotColor(routingStateFor(target.id))"
                    />
                    <span
                      class="network-tile-name"
                      :title="`https://${target.host}`"
                    >
                      {{ targetName(target) }}
                    </span>
                  </div>
                  <span
                    v-if="target.region !== 'none'"
                    class="network-tile-badge"
                  >
                    {{
                      $t(
                        target.region === 'domestic'
                          ? 'desktop.diagRegionDomestic'
                          : 'desktop.diagRegionInternational',
                      )
                    }}
                  </span>
                </div>
                <span
                  v-if="routingStateFor(target.id).testing"
                  class="network-tile-route-val network-route-probing text-base-content/40"
                  role="status"
                >
                  {{ $t('desktop.diagProbing') }}
                </span>
                <span
                  v-else
                  class="network-tile-route-val"
                  :class="[
                    routingStateFor(target.id).status === 'confirmed'
                      ? 'text-base-content'
                      : 'text-base-content/45',
                    routingStateFor(target.id).status !== 'idle' && 'network-route-reveal',
                  ]"
                  :title="routingTooltip(routingStateFor(target.id))"
                  role="status"
                >
                  {{ routingValueText(routingStateFor(target.id)) }}
                </span>
              </button>
            </div>
          </section>
        </div>
      </section>

      <!-- Right: Domestic & International Exit IP -->
      <div class="network-ip-card flex min-w-0 flex-col">
        <div class="desktop-section-header">
          <span class="desktop-section-title">
            {{ $t('desktop.diagExitIpTitle') }}
          </span>
          <div class="network-header-actions">
            <button
              class="network-icon-button"
              type="button"
              :aria-label="
                exitIpState.privacyMasked ? $t('desktop.diagShowIp') : $t('desktop.diagHideIp')
              "
              @click="toggleExitIpPrivacy"
              @mouseenter="showPrivacyTip"
            >
              <EyeSlashIcon
                v-if="exitIpState.privacyMasked"
                class="h-3.5 w-3.5"
              />
              <EyeIcon
                v-else
                class="h-3.5 w-3.5"
              />
            </button>
            <button
              class="network-icon-button"
              type="button"
              :disabled="isExitIpAnyLoading || !isCoreApiReady"
              :aria-label="$t('desktop.diagTestIps')"
              :title="$t('desktop.diagTestIps')"
              @click="runExitIpCheck(true)"
            >
              <BoltIcon
                class="h-3.5 w-3.5"
                :class="isExitIpAnyLoading ? 'animate-pulse' : ''"
              />
            </button>
          </div>
        </div>

        <div
          class="bg-base-100 network-panel-surface flex flex-1 flex-col overflow-hidden rounded-xl p-2"
        >
          <div class="network-ip-groups">
            <div
              v-for="entry in ipEntries"
              :key="entry.id"
              class="network-ip-group"
              :data-ip-service="entry.id"
            >
              <div class="network-ip-exit">
                <div
                  class="network-ip-provider"
                  :title="$t('desktop.diagExitIpTip')"
                >
                  <span class="network-ip-provider-name">{{ entry.name }}</span>
                  <span class="network-tile-badge">
                    {{
                      $t(
                        entry.id === 'ipip'
                          ? 'desktop.diagRegionDomestic'
                          : 'desktop.diagRegionInternational',
                      )
                    }}
                  </span>
                </div>
                <div
                  class="network-ip-address"
                  :class="entry.hasInfo ? '' : 'text-base-content/45'"
                  :title="entry.hasInfo ? entry.address : undefined"
                  role="status"
                >
                  <template v-if="entry.hasInfo">
                    {{ entry.address }}
                    <span
                      v-if="entry.stale"
                      class="text-base-content/45 ml-2 text-xs"
                    >
                      {{ $t('desktop.diagPreviousResult') }}
                    </span>
                  </template>
                  <template v-else>
                    {{ entry.placeholder }}
                  </template>
                </div>
              </div>

              <div
                v-if="entry.hasInfo"
                class="network-ip-inline-meta"
              >
                <template
                  v-for="(item, idx) in entry.metaItems"
                  :key="idx"
                >
                  <span
                    v-if="idx > 0"
                    class="network-ip-sep"
                    aria-hidden="true"
                  >
                    |
                  </span>
                  <span
                    class="network-ip-value"
                    :class="item.shrink ? 'min-w-0 truncate' : 'shrink-0'"
                    :title="item.title"
                  >
                    {{ item.text }}
                  </span>
                </template>
                <span
                  v-if="entry.partial"
                  class="text-base-content/45 shrink-0 text-xs"
                  :title="$t('desktop.diagLocationPartialHelp')"
                >
                  · {{ $t('desktop.diagLocationPartial') }}
                </span>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>

    <DiagnosticsTargetsDialog
      v-model="targetEditorOpen"
      :initial-tab="activeTab"
    />
  </div>
</template>

<script setup lang="ts">
import type { IPInfo } from '@/api/geoip'
import { useTooltip } from '@/composables/use-tooltip'
import { getColorForLatency } from '@/helper'
import { BoltIcon, EyeIcon, EyeSlashIcon, PencilSquareIcon } from '@heroicons/vue/24/outline'
import { computed, onActivated, onDeactivated, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import DiagnosticsTargetsDialog from './DiagnosticsTargetsDialog.vue'
import LatencyChart from './LatencyChart.vue'
import {
  exitIpState,
  isCoreApiReady,
  isExitIpAnyLoading,
  isLatencyAnyTesting,
  isRoutingAnyTesting,
  latencyStates,
  latencyTargets,
  routingStates,
  routingTargets,
  runExitIpCheck,
  runLatencyTest,
  runRoutingTest,
  setCoreDiagnosticsTab,
  setCoreDiagnosticsVisible,
  toggleExitIpPrivacy,
  triggerAutoDiagnosticsIfEligible,
  type ExitIpChannelState,
  type LatencySample,
  type LatencyTargetState,
  type RoutingTargetState,
} from './store'
import {
  LATENCY_SAMPLE_COUNT,
  PRESET_BY_ID,
  type LatencyTargetConfig,
  type RoutingTargetConfig,
} from './targets'

const { t, te } = useI18n()
const { showTip } = useTooltip()

const card = ref<HTMLElement>()
const activeTab = ref<'latency' | 'routing'>('latency')
const targetEditorOpen = ref(false)

watch(
  activeTab,
  (tab) => {
    setCoreDiagnosticsTab(tab)
  },
  { immediate: true },
)

const computeGridCols = (count: number) => {
  if (count <= 2) return 1
  if (count <= 4) return 2
  if (count <= 6) return 3
  return 4
}

const latencyGridCols = computed(() => computeGridCols(latencyTargets.value.length))
const routingGridCols = computed(() => computeGridCols(routingTargets.value.length))

const IDLE_LATENCY_STATE: LatencyTargetState = {
  id: '',
  status: 'idle',
  testing: false,
  started: false,
  attempt: 0,
  medianMs: null,
  samples: [],
  progress: undefined,
  updatedAt: null,
}

const IDLE_ROUTING_STATE: RoutingTargetState = {
  id: '',
  status: 'idle',
  testing: false,
  outbound: '',
  chain: [],
  rule: '',
  detail: '',
  updatedAt: null,
}

const latencyStateFor = (id: string) => latencyStates[id] ?? IDLE_LATENCY_STATE
const routingStateFor = (id: string) => routingStates[id] ?? IDLE_ROUTING_STATE

const isActiveTabBusy = computed(() =>
  activeTab.value === 'latency'
    ? latencyTargets.value.length > 0 &&
      latencyTargets.value.every((target) => latencyStates[target.id]?.testing)
    : routingTargets.value.length > 0 &&
      routingTargets.value.every((target) => routingStates[target.id]?.testing),
)
const isActiveTabTesting = computed(() =>
  activeTab.value === 'latency' ? isLatencyAnyTesting.value : isRoutingAnyTesting.value,
)

const openTargetEditor = () => {
  targetEditorOpen.value = true
}

const triggerActiveTest = () => {
  if (activeTab.value === 'latency') {
    void runLatencyTest(undefined, true)
  } else {
    void runRoutingTest(undefined, true)
  }
}

const targetName = (target: LatencyTargetConfig | RoutingTargetConfig) => {
  if (target.presetId) {
    const preset = PRESET_BY_ID[target.presetId]
    if (preset && target.label === preset.label) {
      const key = `desktop.diagTarget_${target.presetId}`
      if (te(key)) return t(key)
    }
  }
  return target.label
}

const toNumericSamples = (samples: LatencySample[]): number[] =>
  samples.map((sample) => (sample.ok && sample.ms !== null ? sample.ms : 0))

const latencyDotColor = (state: LatencyTargetState) => {
  if (!state.medianMs || state.medianMs <= 0) return 'bg-base-content/20'
  return getColorForLatency(state.medianMs).replace('text-', 'bg-')
}

const routingDotColor = (state: RoutingTargetState) => {
  if (state.testing) return 'bg-base-content/20 animate-pulse'
  return state.status === 'confirmed' ? 'bg-low-latency' : 'bg-base-content/20'
}

const routingValueText = (state: RoutingTargetState) => {
  if (state.status === 'confirmed') {
    if (state.outbound.trim().toUpperCase() === 'DIRECT') {
      return `🇨🇳 ${t('desktop.diagRoutingDirect')}`
    }
    return state.outbound || t('desktop.diagRoutingUnconfirmed')
  }
  if (state.status === 'noInbound') return t('desktop.diagRoutingNoInbound')
  if (state.status === 'proxyAuthRequired') return t('desktop.diagRoutingAuthRequired')
  if (state.status === 'idle') return t('desktop.diagNotTestedYet')
  return t('desktop.diagRoutingUnconfirmed')
}

const routingTooltip = (state: RoutingTargetState) => {
  if (state.status === 'confirmed') {
    const parts: string[] = []
    if (state.chain.length > 0) parts.push(state.chain.join(' → '))
    else if (state.outbound) parts.push(state.outbound)
    if (state.rule) parts.push(state.rule)
    parts.push(t('desktop.diagRoutingObservedTip'))
    return parts.join('\n')
  }
  return routingValueText(state)
}

const maskAddress = (ip: string) => {
  if (!ip) return '—'
  if (ip.includes(':')) {
    const segs = ip.split(':')
    return `${segs.slice(0, 2).join(':')}:****:****`
  }
  const parts = ip.split('.')
  return parts.length === 4 ? `${parts[0]}.${parts[1]}.*.*` : '***'
}

const getLocationParts = (info: IPInfo) => {
  const parts = [info.country, info.region, info.city]
    .map((part) => part?.trim())
    .filter((part): part is string => Boolean(part))
  const deduped: string[] = []
  for (const part of parts) {
    if (!deduped.includes(part)) deduped.push(part)
  }
  return deduped
}

const formatLocation = (info: IPInfo) => getLocationParts(info).join(' · ')

const maskLocation = (info: IPInfo | null) => {
  if (!info) return '—'
  const parts = getLocationParts(info)
  if (parts.length === 0) return '—'
  if (parts.length === 1) return parts[0]
  return `${parts[0]} · **`
}

const formatAsn = (asn: string) => {
  if (!asn) return ''
  return asn.toUpperCase().startsWith('AS') ? asn : `AS${asn}`
}

const maskAsn = (rawAsn: string) => {
  if (!rawAsn) return ''
  const token = rawAsn.split(/\s+/, 1)[0] ?? ''
  const digits = token.replace(/^AS/i, '')
  if (!digits) return 'AS**'
  const keep = digits.length >= 4 ? 2 : digits.length >= 2 ? 1 : 0
  if (keep === 0) return 'AS**'
  return `AS${digits.slice(0, keep)}${'*'.repeat(digits.length - keep)}`
}

const maskIsp = (rawIsp: string) => {
  const trimmed = rawIsp.trim()
  if (!trimmed) return ''
  const words = trimmed.split(/\s+/)
  if (words.length > 1) {
    return `${words[0]} **`
  }
  const chars = Array.from(trimmed)
  const keep = Math.min(3, Math.max(1, Math.floor(chars.length / 2)))
  return `${chars.slice(0, keep).join('')}**`
}

const buildIpEntry = (id: 'ipip' | 'global', name: string, channel: ExitIpChannelState) => {
  const info = channel.info
  const masked = exitIpState.privacyMasked
  const hasInfo = info !== null
  const rawLocation = info ? formatLocation(info) : ''
  const rawAsn = info ? formatAsn(info.asn) : ''
  const rawIsp = info?.organization ?? ''
  const location = masked ? maskLocation(info) : rawLocation || '—'
  const asn = masked ? maskAsn(rawAsn) : rawAsn
  const asnNumber = asn.split(/\s+/, 1)[0] ?? ''
  const isp = masked ? maskIsp(rawIsp) : rawIsp
  const partial = hasInfo && !masked && (!rawLocation || (id === 'global' && !rawAsn && !rawIsp))

  const metaItems: Array<{ text: string; title: string; shrink: boolean }> = [
    { text: location, title: location, shrink: true },
  ]
  if (id === 'global' && asnNumber) {
    metaItems.push({ text: asnNumber, title: asn, shrink: false })
  }
  if (isp) {
    metaItems.push({ text: isp, title: isp, shrink: true })
  }

  let placeholder = t('desktop.diagNotTestedYet')
  if (channel.loading) placeholder = t('desktop.diagChecking')
  else if (channel.status === 'error') placeholder = t('desktop.diagLookupFailed')

  return {
    id,
    name,
    hasInfo,
    stale: hasInfo && (channel.loading || channel.status === 'error'),
    address: info ? (masked ? maskAddress(info.ip) : info.ip) : '—',
    placeholder,
    metaItems,
    partial,
  }
}

const ipEntries = computed(() => [
  buildIpEntry('ipip', 'ipip.net', exitIpState.domestic),
  buildIpEntry('global', exitIpState.international.service, exitIpState.international),
])

const showPrivacyTip = (event: Event) => {
  showTip(event, t('desktop.diagHideIp'))
}

const onDocumentVisibilityChange = () => {
  if (document.visibilityState === 'visible') {
    triggerAutoDiagnosticsIfEligible()
  }
}

let visibilityObserver: IntersectionObserver | undefined
onMounted(() => {
  setCoreDiagnosticsVisible(true)
  document.addEventListener('visibilitychange', onDocumentVisibilityChange)
  if (card.value && typeof IntersectionObserver !== 'undefined') {
    visibilityObserver = new IntersectionObserver(([entry]) => {
      setCoreDiagnosticsVisible(entry?.isIntersecting ?? true)
    })
    visibilityObserver.observe(card.value)
  }
})

onActivated(() => {
  setCoreDiagnosticsVisible(true)
})

onDeactivated(() => {
  setCoreDiagnosticsVisible(false)
})

onUnmounted(() => {
  visibilityObserver?.disconnect()
  document.removeEventListener('visibilitychange', onDocumentVisibilityChange)
  setCoreDiagnosticsVisible(false)
})
</script>

<style>
.network-card {
  --color-low-latency: light-dark(#3b866b, #55b490);
  --color-medium-latency: light-dark(#b88636, #dba950);
  --color-high-latency: light-dark(#bf5b56, #df746e);
  --network-surface: var(--desktop-inner-surface);
  --network-surface-hover: var(--desktop-inner-surface-hover);
  --network-subtle: color-mix(in srgb, var(--color-base-content) 5%, transparent);
  container-type: inline-size;
  color: var(--color-base-content);
  line-height: normal;
}
.network-card-grid {
  display: grid;
  grid-template-columns: 1fr;
  gap: 0.75rem;
}
.network-column {
  display: flex;
  flex-direction: column;
  min-width: 0;
}
.network-card-tests {
  container-type: inline-size;
  container-name: network-tests;
}
.network-header-actions {
  display: flex;
  align-items: center;
  gap: 0.25rem;
}
.network-icon-button {
  display: inline-grid;
  place-items: center;
  width: 1.5rem;
  height: 1.5rem;
  border: none;
  border-radius: 999px;
  padding: 0;
  background: transparent;
  color: var(--color-base-content);
  opacity: 0.72;
  cursor: pointer;
  transition:
    background-color 150ms ease,
    opacity 150ms ease;
}
.network-icon-button:hover:not(:disabled) {
  background: var(--network-subtle);
  opacity: 1;
}
.network-icon-button:disabled {
  cursor: default;
  opacity: 0.3;
}
.network-icon-button:focus-visible {
  outline: 1px solid var(--color-primary);
  outline-offset: 2px;
}
.network-icon-button svg {
  width: 0.875rem;
  height: 0.875rem;
  stroke-width: 1.75;
}
.network-switch-tabs {
  display: inline-flex;
  align-items: center;
  gap: 0.625rem;
}
.network-divider-tab {
  border: none;
  background: none;
  padding: 0;
  font-family: inherit;
  font-size: 0.75rem;
  line-height: 1rem;
  font-weight: 400;
  letter-spacing: 0.05em;
  text-transform: uppercase;
  color: color-mix(in srgb, var(--color-base-content) 30%, transparent);
  cursor: pointer;
  transition: color 150ms ease;
}
.network-divider-tab:hover {
  color: color-mix(in srgb, var(--color-base-content) 55%, transparent);
}
.network-divider-tab.active {
  font-weight: 500;
  color: color-mix(in srgb, var(--color-base-content) 75%, transparent);
}
.network-tabs-divider {
  width: 1px;
  height: 11px;
  background: color-mix(in srgb, var(--color-base-content) 14%, transparent);
  flex-shrink: 0;
}
.network-test-page {
  display: flex;
  flex-direction: column;
  flex: 1;
  min-width: 0;
}
.network-test-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  grid-auto-rows: minmax(0, 1fr);
  flex: 1;
  gap: 0.5rem;
  min-height: 0;
}
.network-bento-tile {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  width: 100%;
  min-width: 0;
  padding: 0.5rem 0.75rem 0.4375rem;
  border-radius: 0.5rem;
  border: none;
  background: var(--network-surface);
  font-family: inherit;
  color: inherit;
  text-align: left;
  cursor: pointer;
  transition: background-color 150ms ease;
}
.network-bento-tile:hover:not(:disabled),
.network-bento-tile:focus-visible {
  background: var(--network-surface-hover);
}
.network-bento-tile:focus-visible {
  outline: 1px solid var(--color-primary);
  outline-offset: 2px;
}
.network-bento-tile:disabled {
  cursor: default;
}
.network-tile-top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.375rem;
  min-width: 0;
}
.network-tile-title-wrap {
  display: flex;
  align-items: center;
  gap: 0.375rem;
  min-width: 0;
}
.network-tile-dot {
  width: 5.5px;
  height: 5.5px;
  border-radius: 999px;
  flex-shrink: 0;
}
.network-tile-name {
  font-size: 0.8125rem;
  line-height: 1.125rem;
  font-weight: 400;
  color: var(--color-base-content);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.network-tile-badge {
  font-size: 0.625rem;
  line-height: 1;
  padding: 2.5px 5.5px;
  border-radius: 0.25rem;
  background: var(--network-subtle);
  color: color-mix(in srgb, var(--color-base-content) 42%, transparent);
  flex-shrink: 0;
}
.network-tile-route-val {
  font-size: 0.8125rem;
  line-height: 1.4375rem;
  font-weight: 400;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  margin-top: 0.25rem;
}
.network-tile-route-val.network-route-probing {
  font-size: 0.75rem;
}
.network-route-reveal {
  animation: network-route-fade-in 180ms ease-out;
}
@keyframes network-route-fade-in {
  from {
    opacity: 0.35;
  }
  to {
    opacity: 1;
  }
}
@media (prefers-reduced-motion: reduce) {
  .network-route-reveal {
    animation: none;
  }
}
.network-ip-card {
  container-type: inline-size;
  container-name: network-ip;
}
.network-ip-groups {
  display: grid;
  flex: 1;
  grid-template-rows: repeat(2, minmax(0, 1fr));
  gap: 0.5rem;
}
.network-ip-group {
  display: flex;
  flex: 1;
  min-width: 0;
  flex-direction: column;
  justify-content: center;
  border-radius: 0.5rem;
  padding: 0.5625rem 0.875rem;
  background: var(--network-surface);
  gap: 0.375rem;
}
.network-ip-exit {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.75rem;
  min-width: 0;
}
.network-ip-provider {
  display: flex;
  align-items: center;
  gap: 0.375rem;
  flex-shrink: 0;
}
.network-ip-provider-name {
  font-size: 0.875rem;
  line-height: 1.25rem;
  font-weight: 400;
}
.network-ip-address {
  min-width: 0;
  font-size: 0.875rem;
  line-height: 1.25rem;
  font-weight: 400;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.network-ip-inline-meta {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  min-width: 0;
}
.network-ip-sep {
  flex-shrink: 0;
  color: color-mix(in srgb, var(--color-base-content) 22%, transparent);
  font-size: 0.75rem;
  line-height: 1rem;
  user-select: none;
}
.network-ip-value {
  color: color-mix(in srgb, var(--color-base-content) 60%, transparent);
  font-size: 0.78125rem;
  line-height: 1.125rem;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
@container network-tests (min-width: 500px) {
  .network-test-grid {
    grid-template-columns: repeat(var(--diag-cols, 4), minmax(0, 1fr));
    grid-template-rows: repeat(2, minmax(0, 1fr));
  }
}
@container (min-width: 768px) {
  .network-card-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 0.75rem;
  }
}
</style>
