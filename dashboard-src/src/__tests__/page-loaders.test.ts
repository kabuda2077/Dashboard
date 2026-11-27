import { loadConnectionsPage, loadOverviewPage, loadProxiesPage } from '@/router/pageLoaders'
// Static imports evaluate the real pages while the file is collected, so their load
// time (seconds on a busy machine) is not charged against a single test's timeout.
import * as ConnectionsPage from '@/views/ConnectionsPage.vue'
import * as OverviewPage from '@/views/OverviewPage.vue'
import * as ProxiesPage from '@/views/ProxiesPage.vue'
import { expect, it } from 'vitest'

it.each([
  [loadConnectionsPage, ConnectionsPage],
  [loadOverviewPage, OverviewPage],
  [loadProxiesPage, ProxiesPage],
])('loads real route components on demand using the module cache', async (load, page) => {
  const [first, second] = await Promise.all([load(), load()])
  expect(first).toBe(second)
  expect(first).toBe(page)
  expect(first.default).toBeDefined()
})
