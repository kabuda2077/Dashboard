<template>
  <DialogWrapper
    v-model="isOpen"
    :no-padding="true"
    box-class="max-w-[38rem] w-[calc(100vw-2rem)]"
  >
    <div class="flex flex-col">
      <!-- Header -->
      <div
        class="border-base-content/10 flex items-center justify-between gap-3 border-b px-4 py-3"
      >
        <div class="flex items-center gap-3">
          <span class="text-sm font-semibold">
            {{ $t('desktop.diagEditTitle') }}
          </span>
          <div
            class="bg-base-200/80 grid shrink-0 grid-cols-2 rounded-lg p-0.5"
            role="tablist"
            :aria-label="$t('desktop.diagTestsNavigation')"
          >
            <button
              type="button"
              role="tab"
              class="cursor-pointer rounded-md px-3 py-1 text-xs transition-all"
              :class="
                editingTab === 'latency'
                  ? 'bg-base-100 text-base-content font-medium shadow-xs'
                  : 'text-base-content/60 hover:text-base-content'
              "
              :aria-selected="editingTab === 'latency'"
              @click="editingTab = 'latency'"
            >
              {{ $t('desktop.diagTabLatency') }}
            </button>
            <button
              type="button"
              role="tab"
              class="cursor-pointer rounded-md px-3 py-1 text-xs transition-all"
              :class="
                editingTab === 'routing'
                  ? 'bg-base-100 text-base-content font-medium shadow-xs'
                  : 'text-base-content/60 hover:text-base-content'
              "
              :aria-selected="editingTab === 'routing'"
              @click="editingTab = 'routing'"
            >
              {{ $t('desktop.diagTabRouting') }}
            </button>
          </div>
        </div>
        <button
          type="button"
          class="btn btn-circle btn-ghost btn-xs"
          :aria-label="$t('desktop.windowClose')"
          @click="isOpen = false"
        >
          <XMarkIcon class="h-4 w-4" />
        </button>
      </div>

      <!-- Presets -->
      <div class="bg-base-200/50 border-base-content/10 flex flex-col gap-2 border-b px-4 py-3">
        <div class="flex items-center justify-between text-xs">
          <span class="text-base-content/55">{{ $t('desktop.diagPresetsLabel') }}</span>
          <span class="text-base-content/45 font-mono text-[11px] tabular-nums">
            {{ activeDraft.length }} / {{ DIAGNOSTICS_MAX_TARGETS }}
          </span>
        </div>

        <div class="flex flex-col gap-1.5">
          <div class="flex items-start gap-2">
            <span class="text-base-content/40 w-8 shrink-0 pt-1 text-[11px]">
              {{ $t('desktop.diagRegionDomestic') }}
            </span>
            <div class="flex flex-1 flex-wrap gap-1.5">
              <button
                v-for="preset in domesticPresets"
                :key="preset.id"
                type="button"
                class="diag-preset-chip"
                :class="{ selected: isPresetSelected(preset.id) }"
                :disabled="isPresetDisabled(preset.id)"
                @click="togglePreset(preset.id)"
              >
                <CheckIcon
                  v-if="isPresetSelected(preset.id)"
                  class="h-3 w-3 shrink-0"
                />
                <span>{{ presetDisplayName(preset) }}</span>
              </button>
            </div>
          </div>

          <div class="flex items-start gap-2">
            <span class="text-base-content/40 w-8 shrink-0 pt-1 text-[11px]">
              {{ $t('desktop.diagRegionInternational') }}
            </span>
            <div class="flex flex-1 flex-wrap gap-1.5">
              <button
                v-for="preset in internationalPresets"
                :key="preset.id"
                type="button"
                class="diag-preset-chip"
                :class="{ selected: isPresetSelected(preset.id) }"
                :disabled="isPresetDisabled(preset.id)"
                @click="togglePreset(preset.id)"
              >
                <CheckIcon
                  v-if="isPresetSelected(preset.id)"
                  class="h-3 w-3 shrink-0"
                />
                <span>{{ presetDisplayName(preset) }}</span>
              </button>
            </div>
          </div>
        </div>
      </div>

      <!-- Editable Target Rows -->
      <div class="flex max-h-[46dvh] flex-col gap-1.5 overflow-y-auto px-4 py-3">
        <div
          class="text-base-content/45 grid grid-cols-[6.5rem_3.5rem_minmax(0,1fr)_1.75rem] gap-2 px-0.5 pb-0.5 text-[11px]"
        >
          <span>{{ $t('desktop.diagColName') }}</span>
          <span>{{ $t('desktop.diagColRegion') }}</span>
          <span>
            {{ editingTab === 'latency' ? $t('desktop.diagColUrl') : $t('desktop.diagColHost') }}
          </span>
          <span />
        </div>

        <div
          v-for="(item, index) in activeDraft"
          :key="item.id"
          class="grid grid-cols-[6.5rem_3.5rem_minmax(0,1fr)_1.75rem] items-center gap-2"
        >
          <input
            v-model="item.label"
            type="text"
            :maxlength="DIAGNOSTICS_MAX_LABEL_LENGTH"
            class="diag-field-input"
            :class="{ invalid: showValidation && !isLabelValid(item.label) }"
            :placeholder="$t('desktop.diagNamePlaceholder')"
            @input="onLabelInput(item)"
          />
          <button
            type="button"
            class="diag-region-toggle"
            :class="item.region"
            :title="$t('desktop.diagRegionCycleTip')"
            @click="cycleRegion(item)"
          >
            {{ regionText(item.region) }}
          </button>
          <input
            v-model="item.endpoint"
            type="text"
            class="diag-field-input font-mono text-[12px]"
            :class="{
              invalid: showValidation && !isEndpointValid(editingTab, item.endpoint),
            }"
            :placeholder="editingTab === 'latency' ? 'https://example.com' : 'example.com'"
            @input="onEndpointInput(item)"
            @blur="normalizeEndpoint(editingTab, item)"
          />
          <button
            type="button"
            class="diag-remove-btn"
            :disabled="activeDraft.length <= DIAGNOSTICS_MIN_TARGETS"
            :aria-label="$t('desktop.diagRemoveTarget')"
            :title="$t('desktop.diagRemoveTarget')"
            @click="removeRow(index)"
          >
            <TrashIcon class="h-3.5 w-3.5" />
          </button>
        </div>

        <button
          v-if="activeDraft.length < DIAGNOSTICS_MAX_TARGETS"
          type="button"
          class="diag-add-btn mt-1"
          @click="addCustomRow"
        >
          <PlusIcon class="h-3.5 w-3.5" />
          <span>{{ $t('desktop.diagAddCustom') }}</span>
        </button>

        <div
          v-if="showValidation && validationMessage"
          class="text-error px-0.5 pt-0.5 text-xs"
          role="alert"
        >
          {{ validationMessage }}
        </div>
      </div>

      <!-- Footer -->
      <div
        class="border-base-content/10 flex items-center justify-between gap-2 border-t px-4 py-3"
      >
        <button
          type="button"
          class="btn btn-ghost btn-sm text-base-content/60 hover:text-base-content font-normal"
          @click="resetCurrentTab"
        >
          {{ $t('desktop.diagResetDefault') }}
        </button>
        <div class="flex items-center gap-2">
          <button
            type="button"
            class="btn btn-ghost btn-sm font-normal"
            @click="isOpen = false"
          >
            {{ $t('desktop.cancelAction') }}
          </button>
          <button
            type="button"
            class="btn btn-primary btn-sm font-normal"
            @click="onSave"
          >
            {{ $t('desktop.saveChanges') }}
          </button>
        </div>
      </div>
    </div>
  </DialogWrapper>
</template>

<script setup lang="ts">
import DialogWrapper from '@/components/common/DialogWrapper.vue'
import { CheckIcon, PlusIcon, TrashIcon, XMarkIcon } from '@heroicons/vue/24/outline'
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { latencyTargets, routingTargets, saveCustomDiagnosticsTargets } from './store'
import {
  createCustomTargetId,
  createPresetLatencyTarget,
  createPresetRoutingTarget,
  DIAGNOSTICS_MAX_LABEL_LENGTH,
  DIAGNOSTICS_MAX_TARGETS,
  DIAGNOSTICS_MIN_TARGETS,
  DIAGNOSTICS_PRESETS,
  getDefaultLatencyTargets,
  getDefaultRoutingTargets,
  isValidLatencyUrl,
  isValidRoutingHost,
  normalizeLatencyUrl,
  normalizeRoutingHost,
  PRESET_BY_ID,
  type DiagnosticsPreset,
  type DiagnosticsRegion,
  type LatencyTargetConfig,
  type RoutingTargetConfig,
} from './targets'

interface DraftRow {
  id: string
  label: string
  region: DiagnosticsRegion
  endpoint: string
  presetId?: string
  labelEdited: boolean
}

const isOpen = defineModel<boolean>({ required: true })
const props = defineProps<{
  initialTab: 'latency' | 'routing'
}>()

const { t, te } = useI18n()

const editingTab = ref<'latency' | 'routing'>(props.initialTab)
const latencyDraft = ref<DraftRow[]>([])
const routingDraft = ref<DraftRow[]>([])
const showValidation = ref(false)

const domesticPresets = DIAGNOSTICS_PRESETS.filter((p) => p.region === 'domestic')
const internationalPresets = DIAGNOSTICS_PRESETS.filter((p) => p.region === 'international')

const presetDisplayName = (preset: DiagnosticsPreset) => {
  const key = `desktop.diagTarget_${preset.id}`
  return te(key) ? t(key) : preset.label
}

const resolveInitialLabel = (label: string, presetId?: string) => {
  if (!presetId) return label
  const preset = PRESET_BY_ID[presetId]
  if (!preset) return label
  if (label === preset.label) {
    return presetDisplayName(preset)
  }
  return label
}

const toLatencyDraft = (targets: LatencyTargetConfig[]): DraftRow[] =>
  targets.map((item) => {
    const preset = item.presetId ? PRESET_BY_ID[item.presetId] : undefined
    const isDefaultLabel = Boolean(preset && item.label === preset.label)
    return {
      id: item.id,
      label: resolveInitialLabel(item.label, item.presetId),
      region: item.region,
      endpoint: item.url,
      presetId: item.presetId,
      labelEdited: !isDefaultLabel,
    }
  })

const toRoutingDraft = (targets: RoutingTargetConfig[]): DraftRow[] =>
  targets.map((item) => {
    const preset = item.presetId ? PRESET_BY_ID[item.presetId] : undefined
    const isDefaultLabel = Boolean(preset && item.label === preset.label)
    return {
      id: item.id,
      label: resolveInitialLabel(item.label, item.presetId),
      region: item.region,
      endpoint: item.host,
      presetId: item.presetId,
      labelEdited: !isDefaultLabel,
    }
  })

watch(isOpen, (open) => {
  if (!open) return
  editingTab.value = props.initialTab
  latencyDraft.value = toLatencyDraft(latencyTargets.value)
  routingDraft.value = toRoutingDraft(routingTargets.value)
  showValidation.value = false
})

const activeDraft = computed(() =>
  editingTab.value === 'latency' ? latencyDraft.value : routingDraft.value,
)

const isPresetSelected = (presetId: string) =>
  activeDraft.value.some((item) => item.presetId === presetId)

const isPresetDisabled = (presetId: string) => {
  const selected = isPresetSelected(presetId)
  if (selected) return activeDraft.value.length <= DIAGNOSTICS_MIN_TARGETS
  return activeDraft.value.length >= DIAGNOSTICS_MAX_TARGETS
}

const togglePreset = (presetId: string) => {
  const list = activeDraft.value
  const existingIndex = list.findIndex((item) => item.presetId === presetId)
  if (existingIndex >= 0) {
    if (list.length <= DIAGNOSTICS_MIN_TARGETS) return
    list.splice(existingIndex, 1)
    return
  }

  if (list.length >= DIAGNOSTICS_MAX_TARGETS) return
  const preset = PRESET_BY_ID[presetId]
  if (!preset) return

  const base =
    editingTab.value === 'latency'
      ? createPresetLatencyTarget(presetId)
      : createPresetRoutingTarget(presetId)

  // Avoid duplicate IDs if a custom item happens to carry the same id.
  const id = list.some((item) => item.id === base.id)
    ? createCustomTargetId(editingTab.value === 'latency' ? 'lat' : 'rt')
    : base.id

  list.push({
    id,
    label: presetDisplayName(preset),
    region: preset.region,
    endpoint: editingTab.value === 'latency' ? preset.url : preset.host,
    presetId: preset.id,
    labelEdited: false,
  })
}

const addCustomRow = () => {
  const list = activeDraft.value
  if (list.length >= DIAGNOSTICS_MAX_TARGETS) return
  list.push({
    id: createCustomTargetId(editingTab.value === 'latency' ? 'lat' : 'rt'),
    label: '',
    region: 'none',
    endpoint: '',
    labelEdited: true,
  })
}

const removeRow = (index: number) => {
  const list = activeDraft.value
  if (list.length <= DIAGNOSTICS_MIN_TARGETS) return
  list.splice(index, 1)
}

const REGION_NEXT: Record<DiagnosticsRegion, DiagnosticsRegion> = {
  none: 'domestic',
  domestic: 'international',
  international: 'none',
}

const cycleRegion = (item: DraftRow) => {
  item.region = REGION_NEXT[item.region]
}

const regionText = (region: DiagnosticsRegion) => {
  if (region === 'domestic') return t('desktop.diagRegionDomestic')
  if (region === 'international') return t('desktop.diagRegionInternational')
  return t('desktop.diagRegionNone')
}

const onLabelInput = (item: DraftRow) => {
  item.labelEdited = true
}

const onEndpointInput = (item: DraftRow) => {
  if (item.presetId) {
    const preset = PRESET_BY_ID[item.presetId]
    const presetEndpoint = editingTab.value === 'latency' ? preset?.url : preset?.host
    if (item.endpoint.trim() !== presetEndpoint) {
      item.presetId = undefined
      item.labelEdited = true
    }
  }
}

const normalizeEndpoint = (tab: 'latency' | 'routing', item: DraftRow) => {
  const raw = item.endpoint.trim()
  if (!raw) return
  item.endpoint = tab === 'latency' ? normalizeLatencyUrl(raw) : normalizeRoutingHost(raw)
}

const isLabelValid = (label: string) => label.trim().length > 0

const isEndpointValid = (tab: 'latency' | 'routing', endpoint: string) =>
  tab === 'latency' ? isValidLatencyUrl(endpoint) : isValidRoutingHost(endpoint)

const findTabError = (tab: 'latency' | 'routing', list: DraftRow[]): string | null => {
  if (list.length < DIAGNOSTICS_MIN_TARGETS || list.length > DIAGNOSTICS_MAX_TARGETS) {
    return t('desktop.diagValidationCount', {
      min: DIAGNOSTICS_MIN_TARGETS,
      max: DIAGNOSTICS_MAX_TARGETS,
    })
  }
  for (const row of list) {
    if (!isLabelValid(row.label)) {
      return t('desktop.diagValidationNameRequired')
    }
    if (!isEndpointValid(tab, row.endpoint)) {
      return t(
        tab === 'latency'
          ? 'desktop.diagValidationUrlInvalid'
          : 'desktop.diagValidationHostInvalid',
      )
    }
  }
  return null
}

const validationMessage = computed(() => {
  const currentError = findTabError(editingTab.value, activeDraft.value)
  if (currentError) return currentError
  const otherTab = editingTab.value === 'latency' ? 'routing' : 'latency'
  const otherList = otherTab === 'latency' ? latencyDraft.value : routingDraft.value
  return findTabError(otherTab, otherList)
})

const resetCurrentTab = () => {
  if (editingTab.value === 'latency') {
    latencyDraft.value = toLatencyDraft(getDefaultLatencyTargets())
  } else {
    routingDraft.value = toRoutingDraft(getDefaultRoutingTargets())
  }
  showValidation.value = false
}

const finalizeLabel = (row: DraftRow): string => {
  const trimmed = row.label.trim()
  if (!row.labelEdited && row.presetId) {
    const preset = PRESET_BY_ID[row.presetId]
    if (preset && trimmed === presetDisplayName(preset)) {
      return preset.label
    }
  }
  return trimmed
}

const onSave = () => {
  for (const row of latencyDraft.value) normalizeEndpoint('latency', row)
  for (const row of routingDraft.value) normalizeEndpoint('routing', row)

  const latencyErr = findTabError('latency', latencyDraft.value)
  const routingErr = findTabError('routing', routingDraft.value)
  if (latencyErr || routingErr) {
    showValidation.value = true
    if (latencyErr && editingTab.value !== 'latency') {
      editingTab.value = 'latency'
    } else if (!latencyErr && routingErr && editingTab.value !== 'routing') {
      editingTab.value = 'routing'
    }
    return
  }

  const nextLatency: LatencyTargetConfig[] = latencyDraft.value.map((row) => ({
    id: row.id,
    label: finalizeLabel(row),
    region: row.region,
    url: normalizeLatencyUrl(row.endpoint),
    ...(row.presetId ? { presetId: row.presetId } : {}),
  }))

  const nextRouting: RoutingTargetConfig[] = routingDraft.value.map((row) => ({
    id: row.id,
    label: finalizeLabel(row),
    region: row.region,
    host: normalizeRoutingHost(row.endpoint),
    ...(row.presetId ? { presetId: row.presetId } : {}),
  }))

  if (saveCustomDiagnosticsTargets(nextLatency, nextRouting)) {
    isOpen.value = false
  }
}
</script>

<style scoped>
.diag-preset-chip {
  display: inline-flex;
  align-items: center;
  gap: 0.25rem;
  height: 1.625rem;
  padding: 0 0.5625rem;
  border-radius: 0.5rem;
  border: 1px solid transparent;
  background: var(--color-base-100);
  color: color-mix(in srgb, var(--color-base-content) 70%, transparent);
  font-size: 0.75rem;
  line-height: 1;
  cursor: pointer;
  transition:
    background-color 120ms ease,
    border-color 120ms ease,
    color 120ms ease,
    opacity 120ms ease;
}
.diag-preset-chip:hover:not(:disabled) {
  border-color: color-mix(in srgb, var(--color-base-content) 14%, transparent);
  color: var(--color-base-content);
}
.diag-preset-chip.selected {
  background: var(--color-primary);
  border-color: transparent;
  color: var(--color-primary-content);
  font-weight: 500;
}
.diag-preset-chip.selected:hover:not(:disabled) {
  border-color: transparent;
  color: var(--color-primary-content);
  opacity: 0.88;
}
.diag-preset-chip:disabled {
  opacity: 0.45;
  cursor: default;
}
.diag-field-input {
  height: 2rem;
  width: 100%;
  min-width: 0;
  padding: 0 0.625rem;
  border-radius: 0.5rem;
  border: 1px solid transparent;
  background: var(--desktop-inner-surface);
  color: var(--color-base-content);
  font-size: 0.78125rem;
  outline: none;
  transition:
    background-color 120ms ease,
    border-color 120ms ease;
}
.diag-field-input::placeholder {
  color: color-mix(in srgb, var(--color-base-content) 34%, transparent);
}
.diag-field-input:hover {
  background: var(--desktop-inner-surface-hover);
}
.diag-field-input:focus {
  background: var(--color-base-100);
  border-color: color-mix(in srgb, var(--color-base-content) 24%, transparent);
}
.diag-field-input.invalid {
  background: var(--color-base-100);
  border-color: var(--color-error);
}
.diag-region-toggle {
  height: 2rem;
  border-radius: 0.5rem;
  border: 1px solid transparent;
  background: var(--desktop-inner-surface);
  color: var(--color-base-content);
  font-size: 0.75rem;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  transition:
    background-color 120ms ease,
    color 120ms ease;
}
.diag-region-toggle:hover {
  background: var(--desktop-inner-surface-hover);
}
.diag-region-toggle.international {
  color: color-mix(in srgb, var(--color-base-content) 68%, transparent);
}
.diag-region-toggle.none {
  color: color-mix(in srgb, var(--color-base-content) 38%, transparent);
}
.diag-remove-btn {
  width: 1.75rem;
  height: 1.75rem;
  border: none;
  border-radius: 0.5rem;
  background: transparent;
  color: color-mix(in srgb, var(--color-base-content) 40%, transparent);
  display: inline-grid;
  place-items: center;
  cursor: pointer;
  transition:
    background-color 120ms ease,
    color 120ms ease,
    opacity 120ms ease;
}
.diag-remove-btn:hover:not(:disabled) {
  background: color-mix(in srgb, var(--color-error) 12%, transparent);
  color: var(--color-error);
}
.diag-remove-btn:disabled {
  opacity: 0.25;
  cursor: default;
}
.diag-add-btn {
  height: 2rem;
  border-radius: 0.5rem;
  border: none;
  background: var(--desktop-inner-surface);
  color: color-mix(in srgb, var(--color-base-content) 65%, transparent);
  font-size: 0.75rem;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 0.3125rem;
  cursor: pointer;
  transition:
    background-color 120ms ease,
    color 120ms ease;
}
.diag-add-btn:hover {
  background: var(--desktop-inner-surface-hover);
  color: var(--color-base-content);
}
</style>
