<template>
  <div
    ref="card"
    class="network-card base-container w-full p-4"
  >
    <div class="network-card-grid">
      <!-- Left: Latency | Routing Bento Grid -->
      <section class="network-column network-card-tests">
        <div class="network-panel-header">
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

        <!-- Latency Bento Tiles -->
        <section
          v-if="activeTab === 'latency'"
          class="network-test-page"
        >
          <div class="network-test-grid network-latency-grid">
            <button
              v-for="target in LATENCY_TARGETS"
              :key="target.id"
              :data-network-target="target.id"
              type="button"
              class="network-bento-tile"
              :disabled="latencyStates[target.id].testing || !isCoreApiReady"
              :aria-label="
                $t('desktop.diagTestTarget', { name: targetName(target.id, target.label) })
              "
              :aria-busy="latencyStates[target.id].testing"
              @click="runLatencyTest([target.id], true)"
            >
              <div class="network-tile-top">
                <div class="network-tile-title-wrap">
                  <span
                    class="network-tile-dot"
                    :class="latencyDotColor(latencyStates[target.id])"
                  />
                  <span
                    class="network-tile-name"
                    :title="target.url"
                  >
                    {{ targetName(target.id, target.label) }}
                  </span>
                </div>
                <span class="network-tile-badge">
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
                :data="toNumericSamples(latencyStates[target.id].samples)"
                :progress="
                  latencyStates[target.id].progress
                    ? toNumericSamples(latencyStates[target.id].progress!)
                    : undefined
                "
                :status="
                  latencyStates[target.id].testing
                    ? latencyStates[target.id].started
                      ? 'checking'
                      : 'waiting'
                    : undefined
                "
                :attempt="latencyStates[target.id].attempt"
                :rounds="LATENCY_SAMPLE_COUNT"
                :name="targetName(target.id, target.label)"
              />
            </button>
          </div>
        </section>

        <!-- Routing Bento Tiles -->
        <section
          v-else
          class="network-test-page"
        >
          <div class="network-test-grid network-routing-grid">
            <button
              v-for="target in ROUTING_TARGETS"
              :key="target.id"
              :data-routing-target="target.id"
              type="button"
              class="network-bento-tile"
              :disabled="routingStates[target.id].testing || !isCoreApiReady"
              :aria-label="
                $t('desktop.diagTestTarget', { name: targetName(target.id, target.label) })
              "
              :aria-busy="routingStates[target.id].testing"
              @click="runRoutingTest([target.id], true)"
            >
              <div class="network-tile-top">
                <div class="network-tile-title-wrap">
                  <span
                    class="network-tile-dot"
                    :class="routingDotColor(routingStates[target.id])"
                  />
                  <span
                    class="network-tile-name"
                    :title="`https://${target.host}`"
                  >
                    {{ targetName(target.id, target.label) }}
                  </span>
                </div>
                <span class="network-tile-badge">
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
                v-if="
                  routingStates[target.id].testing && routingStates[target.id].status === 'idle'
                "
                class="text-base-content/45 mt-2 flex h-5 items-center gap-2 text-xs"
                role="status"
              >
                <span class="loading loading-spinner loading-xs" />{{ $t('desktop.diagProbing') }}
              </span>
              <span
                v-else
                class="network-tile-route-val"
                :class="
                  routingStates[target.id].status === 'confirmed'
                    ? 'text-base-content'
                    : 'text-base-content/45'
                "
                :title="routingTooltip(routingStates[target.id])"
                role="status"
              >
                {{ routingValueText(routingStates[target.id]) }}
              </span>
              <div
                class="network-tile-track relative"
                aria-hidden="true"
              >
                <div
                  v-if="routingStates[target.id].status === 'confirmed'"
                  class="network-tile-track-fill bg-low-latency w-full"
                />
                <div
                  v-if="routingStates[target.id].testing"
                  class="network-routing-activity"
                />
              </div>
            </button>
          </div>
        </section>
      </section>

      <!-- Right: Domestic & International Exit IP Bento Card -->
      <div class="network-ip-card flex min-w-0 flex-col">
        <div class="network-panel-header">
          <div class="text-base-content/60 text-xs font-semibold tracking-wider uppercase">
            {{ $t('desktop.diagExitIpTitle') }}
          </div>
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
              :class="entry.id === 'global' || entry.isp ? 'network-ip-details' : 'network-ip-row'"
            >
              <div class="network-ip-detail network-ip-location">
                <span class="network-ip-label">{{ $t('desktop.diagLocationLabel') }}</span>
                <span
                  class="network-ip-value"
                  :title="entry.location"
                >
                  {{ entry.location }}
                </span>
              </div>
              <div
                v-if="entry.id === 'global' && entry.asn"
                class="network-ip-detail network-ip-asn"
              >
                <span class="network-ip-label">{{ $t('desktop.diagAsnLabel') }}</span>
                <span
                  class="network-ip-value"
                  :title="entry.asn"
                >
                  {{ entry.asnNumber }}
                </span>
              </div>
              <div
                v-if="entry.isp"
                class="network-ip-detail network-ip-isp"
              >
                <span class="network-ip-label">{{ $t('desktop.diagIspLabel') }}</span>
                <span
                  class="network-ip-value"
                  :title="entry.isp"
                >
                  {{ entry.isp }}
                </span>
              </div>
              <span
                v-if="entry.partial"
                class="text-base-content/45 network-ip-status"
                :title="$t('desktop.diagLocationPartialHelp')"
              >
                {{ $t('desktop.diagLocationPartial') }}
              </span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import type { IPInfo } from '@/api/geoip'
import { useTooltip } from '@/composables/use-tooltip'
import { getColorForLatency } from '@/helper'
import { BoltIcon, EyeIcon, EyeSlashIcon } from '@heroicons/vue/24/outline'
import { computed, onActivated, onDeactivated, onMounted, onUnmounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import LatencyChart from './LatencyChart.vue'
import {
  exitIpState,
  isCoreApiReady,
  isExitIpAnyLoading,
  isLatencyAnyTesting,
  isRoutingAnyTesting,
  latencyStates,
  routingStates,
  runExitIpCheck,
  runLatencyTest,
  runRoutingTest,
  setCoreDiagnosticsVisible,
  toggleExitIpPrivacy,
  triggerAutoDiagnosticsIfEligible,
  type ExitIpChannelState,
  type LatencySample,
  type LatencyTargetState,
  type RoutingTargetState,
} from './store'
import { LATENCY_SAMPLE_COUNT, LATENCY_TARGETS, ROUTING_TARGETS } from './targets'

const { t, te } = useI18n()
const { showTip } = useTooltip()

const card = ref<HTMLElement>()
const activeTab = ref<'latency' | 'routing'>('latency')

const isActiveTabBusy = computed(() =>
  activeTab.value === 'latency'
    ? LATENCY_TARGETS.every((target) => latencyStates[target.id]?.testing)
    : ROUTING_TARGETS.every((target) => routingStates[target.id]?.testing),
)
const isActiveTabTesting = computed(() =>
  activeTab.value === 'latency' ? isLatencyAnyTesting.value : isRoutingAnyTesting.value,
)

const triggerActiveTest = () => {
  if (activeTab.value === 'latency') {
    void runLatencyTest(undefined, true)
  } else {
    void runRoutingTest(undefined, true)
  }
}

const targetName = (id: string, fallback: string) => {
  const key = `desktop.diagTarget_${id}`
  return te(key) ? t(key) : fallback
}

const toNumericSamples = (samples: LatencySample[]): number[] =>
  samples.map((sample) => (sample.ok && sample.ms !== null ? sample.ms : 0))

const latencyDotColor = (state: LatencyTargetState) => {
  if (!state.medianMs || state.medianMs <= 0) return 'bg-base-content/20'
  return getColorForLatency(state.medianMs).replace('text-', 'bg-')
}

const routingDotColor = (state: RoutingTargetState) =>
  state.status === 'confirmed' ? 'bg-low-latency' : 'bg-base-content/20'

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

const formatLocation = (info: IPInfo) => {
  const parts = [info.country, info.region, info.city].filter(Boolean)
  const deduped: string[] = []
  for (const part of parts) {
    if (!deduped.includes(part)) deduped.push(part)
  }
  return deduped.join(' · ')
}

const formatAsn = (asn: string) => {
  if (!asn) return ''
  return asn.toUpperCase().startsWith('AS') ? asn : `AS${asn}`
}

const buildIpEntry = (id: 'ipip' | 'global', name: string, channel: ExitIpChannelState) => {
  const info = channel.info
  const masked = exitIpState.privacyMasked
  const hasInfo = info !== null
  const rawLocation = info ? formatLocation(info) : ''
  const rawAsn = info ? formatAsn(info.asn) : ''
  const rawIsp = info?.organization ?? ''
  const location = masked ? '***' : rawLocation || '—'
  const asn = masked ? (rawAsn ? 'AS***' : '') : rawAsn
  const isp = masked ? (rawIsp ? '***' : '') : rawIsp
  const partial = hasInfo && !masked && (!rawLocation || (id === 'global' && !rawAsn && !rawIsp))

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
    location,
    asn,
    asnNumber: asn.split(/\s+/, 1)[0] ?? '',
    isp,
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
  --color-base-content: light-dark(#1d1d1f, #ececef);
  --color-low-latency: light-dark(#3b866b, #55b490);
  --color-medium-latency: light-dark(#b88636, #dba950);
  --color-high-latency: light-dark(#bf5b56, #df746e);
  --network-surface: light-dark(#fafafb, #2b2b2f);
  --network-surface-hover: light-dark(#f3f3f6, #323237);
  --network-subtle: light-dark(rgba(29, 29, 31, 0.045), rgba(255, 255, 255, 0.06));
  container-type: inline-size;
  background: light-dark(#ffffff, #232326);
  color: var(--color-base-content);
  line-height: normal;
  box-shadow:
    0 1px 2px light-dark(rgba(0, 0, 0, 0.03), transparent),
    0 1px 3px light-dark(transparent, rgba(0, 0, 0, 0.28));
}
.network-card-grid {
  display: grid;
  grid-template-columns: 1fr;
  gap: 1rem;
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
.network-panel-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.75rem;
  height: 1.625rem;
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
  position: relative;
  border: none;
  background: none;
  padding: 0;
  font-family: inherit;
  font-size: 0.75rem;
  line-height: 1rem;
  font-weight: 600;
  letter-spacing: 0.05em;
  text-transform: uppercase;
  color: color-mix(in srgb, var(--color-base-content) 30%, transparent);
  cursor: pointer;
  transition: color 150ms ease;
}
.network-divider-tab:hover,
.network-divider-tab.active {
  color: color-mix(in srgb, var(--color-base-content) 60%, transparent);
}
.network-divider-tab.active::after {
  content: '';
  position: absolute;
  left: 0;
  right: 0;
  bottom: -4px;
  height: 1.5px;
  border-radius: 999px;
  background: color-mix(in srgb, var(--color-base-content) 60%, transparent);
}
.network-tabs-divider {
  width: 1px;
  height: 11px;
  background: light-dark(rgba(29, 29, 31, 0.12), rgba(255, 255, 255, 0.14));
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
  grid-template-rows: repeat(4, minmax(0, 1fr));
  flex: 1;
  gap: 0.625rem;
  margin-top: 0.625rem;
  min-height: 0;
}
.network-bento-tile {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  width: 100%;
  min-width: 0;
  padding: 0.75rem 0.875rem 0.625rem;
  border-radius: 0.6875rem;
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
  font-weight: 500;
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
  line-height: 1.625rem;
  font-weight: 450;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  margin-top: 0.5rem;
}
.network-tile-track {
  height: 2px;
  width: 100%;
  background: var(--network-subtle);
  border-radius: 999px;
  margin-top: 0.5rem;
  overflow: hidden;
}
.network-tile-track-fill {
  height: 100%;
  border-radius: 999px;
  opacity: 0.78;
  transition: width 300ms ease;
}
.network-routing-activity {
  position: absolute;
  top: 0;
  left: 0;
  width: 35%;
  height: 100%;
  border-radius: inherit;
  background: color-mix(in srgb, var(--color-base-content) 25%, transparent);
  transform: translateX(93%);
  animation: network-routing-scan 1.3s ease-in-out infinite;
}
@keyframes network-routing-scan {
  from {
    transform: translateX(-100%);
  }
  to {
    transform: translateX(286%);
  }
}
@media (prefers-reduced-motion: reduce) {
  .network-routing-activity {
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
  gap: 0.625rem;
  margin-top: 0.625rem;
}
.network-ip-group {
  display: flex;
  flex: 1;
  min-width: 0;
  flex-direction: column;
  justify-content: space-between;
  border-radius: 0.6875rem;
  padding: 0.75rem 1rem 0.625rem;
  background: var(--network-surface);
  gap: 0.5rem;
}
.network-ip-exit {
  display: flex;
  align-items: baseline;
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
  font-size: 0.84375rem;
  font-weight: 500;
}
.network-ip-address {
  min-width: 0;
  font-size: 0.84375rem;
  font-weight: 450;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.network-ip-details,
.network-ip-row {
  display: grid;
  grid-template-columns: minmax(0, 1.6fr) minmax(0, 5.5rem) minmax(0, 1fr);
  gap: 0.75rem;
  align-items: end;
}
.network-ip-detail {
  display: flex;
  flex-direction: column;
  gap: 0.125rem;
  min-width: 0;
}
.network-ip-location {
  grid-column: 1;
}
.network-ip-asn {
  grid-column: 2;
}
.network-ip-isp {
  grid-column: 3;
  text-align: right;
  align-items: flex-end;
}
.network-ip-label {
  display: block;
  color: color-mix(in srgb, var(--color-base-content) 42%, transparent);
  font-size: 0.6875rem;
}
.network-ip-value {
  display: block;
  color: color-mix(in srgb, var(--color-base-content) 60%, transparent);
  font-size: 0.78125rem;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  max-width: 100%;
}
.network-ip-status {
  grid-column: 1 / -1;
  font-size: 0.75rem;
  line-height: 1rem;
}
@container network-tests (min-width: 500px) {
  .network-test-grid {
    grid-template-columns: repeat(4, minmax(0, 1fr));
    grid-template-rows: repeat(2, minmax(0, 1fr));
  }
}
@container (min-width: 768px) {
  .network-card-grid {
    grid-template-columns: minmax(0, 11fr) minmax(0, 9fr);
    gap: 1.25rem;
  }
}
</style>
