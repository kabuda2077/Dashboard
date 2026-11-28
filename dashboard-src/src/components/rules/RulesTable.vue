<template>
  <VirtualTable
    v-if="rulesTabShow === RULE_TAB_TYPE.PROVIDER"
    key="rule-providers"
    :data="renderRulesProvider"
    :columns="providerColumns"
    sorting-key="config/rule-providers-table-sorting"
    :estimate-size="36"
    :get-row-key="(provider: RuleProvider) => provider.name"
  />
  <VirtualTable
    v-else
    key="rules"
    :data="renderRules"
    :columns="ruleColumns"
    :column-visibility="ruleColumnVisibility"
    sorting-key="config/rules-table-sorting"
    :estimate-size="36"
    :get-row-key="ruleRowKey"
    :row-class="ruleRowClass"
    @row-click="handlerRuleClick"
  />
  <DialogWrapper
    v-model="groupDialogVisible"
    :title="groupDialogTitle"
    :no-padding="true"
    box-class="max-w-160"
  >
    <div
      v-if="selectedRule"
      class="flex h-[70dvh] max-h-142 flex-col overflow-hidden"
    >
      <div class="shrink-0 p-3 pb-0">
        <ProxyChainPath
          :proxy="selectedRule.proxy"
          :selected="selectedGroup"
          :show-now-node="displayNowNodeInRule"
          :show-latency="displayLatencyInRule"
          @update:selected="selectedGroup = $event"
        />
      </div>
      <div
        class="flex flex-1 flex-col overflow-y-auto"
        :class="PROXIES_PARENT_CLASS"
      >
        <ProxyGroupPanel :name="selectedGroup" />
      </div>
    </div>
  </DialogWrapper>
</template>

<script setup lang="ts">
import { captureBackendSession } from '@/helper/backendSession'
import { notifyRequestErrorForSession } from '@/helper/request-error'
import { proxyGroupList } from '@/assembly/proxies'
import {
  fetchRules,
  renderRules,
  renderRulesProvider,
  rules,
  rulesFilter,
  rulesTabShow,
  updateRuleProviderAPI,
} from '@/assembly/rules'
import DialogWrapper from '@/components/common/DialogWrapper.vue'
import HighlightText from '@/components/common/HighlightText.vue'
import ProxyChainPath from '@/components/common/ProxyChainPath.vue'
import VirtualTable from '@/components/common/VirtualTable.vue'
import ProxyGroupPanel from '@/components/proxies/ProxyGroupPanel.vue'
import {
  EMPTY_CELL,
  formatRuleHitCount,
  formatRuleHitTime,
  getRuleSize,
  isRuleDisabled,
  isUpdateableRuleSet,
  toggleRuleDisabledWithSideEffects,
  useRuleHitTooltip,
} from '@/helper/rules'
import { RULE_TAB_TYPE } from '@/constant'
import { fromNow, PROXIES_PARENT_CLASS } from '@/helper/utils'
import { displayLatencyInRule, displayNowNodeInRule } from '@/store/settings'
import type { Rule, RuleProvider } from '@/types'
import { ArrowPathIcon } from '@heroicons/vue/24/outline'
import type { ColumnDef } from '@tanstack/vue-table'
import dayjs from 'dayjs'
import { computed, h, ref } from 'vue'
import { useI18n } from 'vue-i18n'

const { t } = useI18n()
const { showRuleHitTip } = useRuleHitTooltip()
const ruleIndexMap = computed(() => new Map(rules.value.map((rule, index) => [rule, index + 1])))
const hasRuleExtra = computed(() => rules.value.some((rule) => rule.extra))
const ruleColumnVisibility = computed(() => ({
  hitCount: hasRuleExtra.value,
  missCount: hasRuleExtra.value,
}))
const ruleRowKey = (rule: Rule) => rule.uuid || `${rule.type}:${rule.payload}:${rule.proxy}`
const updatingProviders = ref<string[]>([])
const togglingRules = ref<string[]>([])
const selectedRule = ref<Rule | null>(null)
const selectedGroup = ref('')
const groupDialogVisible = ref(false)
const groupDialogTitle = computed(() => {
  const rule = selectedRule.value

  return rule ? (rule.payload ? `${rule.type}: ${rule.payload}` : rule.type) : ''
})

const isRuleSelectable = (rule: Rule) =>
  proxyGroupList.value.includes(rule.proxy) && !isRuleDisabled(rule)
const ruleRowClass = (rule: Rule) => {
  const classes = []

  if (isRuleDisabled(rule)) classes.push('opacity-50')
  if (isRuleSelectable(rule)) classes.push('cursor-pointer')

  return classes.join(' ') || undefined
}

const handlerRuleClick = (rule: Rule) => {
  if (!isRuleSelectable(rule)) return

  selectedRule.value = rule
  selectedGroup.value = rule.proxy
  groupDialogVisible.value = true
}

const updateProviderHandler = async (name: string) => {
  if (updatingProviders.value.includes(name)) return

  updatingProviders.value.push(name)
  const session = captureBackendSession()
  try {
    await updateRuleProviderAPI(name)
    if (session.isCurrent()) await fetchRules()
  } catch (error) {
    notifyRequestErrorForSession(error, session)
  } finally {
    updatingProviders.value = updatingProviders.value.filter((item) => item !== name)
  }
}

const toggleRuleHandler = async (rule: Rule) => {
  const key = `${rule.type}-${rule.payload}`

  if (togglingRules.value.includes(key)) return
  togglingRules.value.push(key)
  const session = captureBackendSession()
  try {
    await toggleRuleDisabledWithSideEffects(rule)
  } catch (error) {
    notifyRequestErrorForSession(error, session)
  } finally {
    togglingRules.value = togglingRules.value.filter((item) => item !== key)
  }
}

const updateButton = (name: string, onClick: () => void) =>
  h(
    'button',
    {
      class: `btn btn-circle btn-ghost btn-xs ${updatingProviders.value.includes(name) ? 'animate-spin' : ''}`,
      disabled: updatingProviders.value.includes(name),
      onClick: (event: MouseEvent) => {
        event.stopPropagation()
        onClick()
      },
    },
    h(ArrowPathIcon, { class: 'h-3.5 w-3.5 opacity-60' }),
  )

const ruleColumns: ColumnDef<Rule>[] = [
  {
    header: '#',
    id: 'index',
    accessorFn: (rule) => ruleIndexMap.value.get(rule) ?? 0,
    cell: ({ row }) =>
      h('span', { class: 'tabular-nums opacity-50' }, ruleIndexMap.value.get(row.original) ?? ''),
    meta: { cellClass: 'w-12 text-right', headerClass: 'text-right' },
  },
  {
    header: () => t('type'),
    id: 'type',
    accessorFn: (rule) => rule.type,
    cell: ({ row }) => h(HighlightText, { text: row.original.type, filter: rulesFilter.value }),
    meta: { cellClass: 'w-40' },
  },
  {
    header: () => t('content'),
    id: 'payload',
    accessorFn: (rule) => rule.payload,
    cell: ({ row }) =>
      row.original.payload
        ? h(HighlightText, { text: row.original.payload, filter: rulesFilter.value })
        : h('span', { class: 'opacity-40' }, EMPTY_CELL),
  },
  {
    header: () => t('proxyGroup'),
    id: 'proxy',
    accessorFn: (rule) => rule.proxy,
    cell: ({ row }) =>
      h(ProxyChainPath, {
        proxy: row.original.proxy,
        collapsed: true,
        interactive: false,
        showNowNode: displayNowNodeInRule.value,
        showLatency: displayLatencyInRule.value,
        filter: rulesFilter.value,
      }),
  },
  {
    header: () => t('ruleCount'),
    id: 'size',
    accessorFn: (rule) => {
      const size = getRuleSize(rule)

      return typeof size === 'number' && size !== -1 ? size : ''
    },
    sortingFn: (prev, next) =>
      (getRuleSize(prev.original) ?? -1) - (getRuleSize(next.original) ?? -1),
    cell: ({ getValue }) => {
      const size = getValue<number | ''>()

      return size === ''
        ? h('span', { class: 'opacity-40' }, EMPTY_CELL)
        : h('span', { class: 'tabular-nums' }, size.toLocaleString())
    },
    meta: { cellClass: 'w-24 text-right', headerClass: 'text-right' },
  },
  {
    header: () => t('hitCount'),
    id: 'hitCount',
    accessorFn: (rule) => rule.extra?.hitCount ?? 0,
    cell: ({ row }) => {
      const time = formatRuleHitTime(
        row.original.extra?.hitCount,
        row.original.extra?.hitAt,
        'MM-DD HH:mm',
      )

      return h(
        'span',
        {
          class: 'tabular-nums',
          onMouseenter: (event: MouseEvent) => showRuleHitTip(event, row.original),
        },
        [
          h(
            'span',
            { class: row.original.extra?.hitCount ? '' : 'opacity-40' },
            formatRuleHitCount(row.original.extra?.hitCount),
          ),
          time ? h('span', { class: 'ml-1 text-xs opacity-40' }, time) : null,
        ],
      )
    },
    meta: { cellClass: 'w-40 text-right', headerClass: 'text-right', noCellTitle: true },
  },
  {
    header: () => t('missCount'),
    id: 'missCount',
    accessorFn: (rule) => rule.extra?.missCount ?? 0,
    cell: ({ row }) =>
      h(
        'span',
        {
          class: row.original.extra?.missCount ? 'tabular-nums' : 'tabular-nums opacity-40',
          onMouseenter: (event: MouseEvent) => showRuleHitTip(event, row.original),
        },
        formatRuleHitCount(row.original.extra?.missCount),
      ),
    meta: { cellClass: 'w-24 text-right', headerClass: 'text-right', noCellTitle: true },
  },
  {
    header: () => t('statusLabel'),
    id: 'status',
    enableSorting: false,
    cell: ({ row }) => {
      const rule = row.original
      if (!rule.uuid && !rule.extra) return null

      return h('input', {
        type: 'checkbox',
        class: 'toggle toggle-sm',
        checked: !isRuleDisabled(rule),
        disabled: togglingRules.value.includes(`${rule.type}-${rule.payload}`),
        onClick: (event: MouseEvent) => event.stopPropagation(),
        onChange: (event: Event) => {
          // The browser toggles checked before change; wait for the backend value.
          const input = event.currentTarget as HTMLInputElement
          input.checked = !isRuleDisabled(rule)
          void toggleRuleHandler(rule)
        },
      })
    },
    meta: { cellClass: 'w-20' },
  },
  {
    header: () => t('actions'),
    id: 'actions',
    enableSorting: false,
    cell: ({ row }) =>
      isUpdateableRuleSet(row.original)
        ? updateButton(row.original.payload, () => updateProviderHandler(row.original.payload))
        : null,
    meta: { cellClass: 'w-20' },
  },
]

const providerColumns: ColumnDef<RuleProvider>[] = [
  {
    header: '#',
    id: 'index',
    accessorFn: (provider) => renderRulesProvider.value.indexOf(provider) + 1,
    cell: ({ getValue }) =>
      h('span', { class: 'tabular-nums opacity-50' }, String(getValue() ?? '')),
    meta: { cellClass: 'w-12 text-right', headerClass: 'text-right' },
  },
  {
    header: () => t('name'),
    id: 'name',
    accessorFn: (provider) => provider.name,
    cell: ({ row }) => h(HighlightText, { text: row.original.name, filter: rulesFilter.value }),
  },
  {
    header: () => t('ruleCount'),
    id: 'ruleCount',
    accessorFn: (provider) => provider.ruleCount,
    cell: ({ getValue }) =>
      h('span', { class: 'tabular-nums' }, (getValue<number>() ?? 0).toLocaleString()),
    meta: { cellClass: 'w-24 text-right', headerClass: 'text-right' },
  },
  {
    header: () => t('behavior'),
    id: 'behavior',
    accessorFn: (provider) => provider.behavior,
    cell: ({ row }) => h(HighlightText, { text: row.original.behavior, filter: rulesFilter.value }),
    meta: { cellClass: 'w-40' },
  },
  {
    header: () => t('vehicleType'),
    id: 'vehicleType',
    accessorFn: (provider) => provider.vehicleType,
    cell: ({ row }) =>
      h(HighlightText, { text: row.original.vehicleType, filter: rulesFilter.value }),
    meta: { cellClass: 'w-32' },
  },
  {
    header: () => t('updated'),
    id: 'updatedAt',
    accessorFn: (provider) => fromNow(provider.updatedAt),
    sortingFn: (prev, next) =>
      dayjs(prev.original.updatedAt).valueOf() - dayjs(next.original.updatedAt).valueOf(),
    cell: ({ getValue }) => h('span', {}, String(getValue() ?? '')),
    meta: { cellClass: 'w-40' },
  },
  {
    header: () => t('actions'),
    id: 'actions',
    enableSorting: false,
    cell: ({ row }) =>
      row.original.vehicleType === 'Inline'
        ? null
        : updateButton(row.original.name, () => updateProviderHandler(row.original.name)),
    meta: { cellClass: 'w-20' },
  },
]
</script>
