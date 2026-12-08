import { ROUTE_NAME } from '@/constant'
import CorePage from '@/desktop/CorePage.vue'
import { resolvePageTransition } from '@/helper/page-transition'
import { i18n } from '@/i18n'
import { language } from '@/store/settings'
import HomePage from '@/views/HomePage.vue'
import { useTitle } from '@vueuse/core'
import { watch } from 'vue'
import { createRouter, createWebHashHistory } from 'vue-router'

const childrenRouter = [
  {
    path: 'core',
    name: ROUTE_NAME.core,
    component: CorePage,
  },
  {
    path: 'proxies',
    name: ROUTE_NAME.proxies,
    component: () => import('@/views/ProxiesPage.vue'),
  },
  {
    path: 'overview',
    name: ROUTE_NAME.overview,
    component: () => import('@/views/OverviewPage.vue'),
  },
  {
    path: 'connections',
    name: ROUTE_NAME.connections,
    component: () => import('@/views/ConnectionsPage.vue'),
  },
  {
    path: 'logs',
    name: ROUTE_NAME.logs,
    component: () => import('@/views/LogsPage.vue'),
  },
  {
    path: 'rules',
    name: ROUTE_NAME.rules,
    component: () => import('@/views/RulesPage.vue'),
  },
  {
    path: 'settings',
    name: ROUTE_NAME.settings,
    component: () => import('@/views/SettingsPage.vue'),
  },
]

const router = createRouter({
  history: createWebHashHistory(import.meta.env.BASE_URL),
  routes: [
    {
      path: '/',
      redirect: ROUTE_NAME.core,
      component: HomePage,
      children: childrenRouter,
    },
    {
      path: '/:catchAll(.*)',
      redirect: ROUTE_NAME.core,
    },
  ],
})

const title = useTitle('Dashboard')
const setTitleByName = (name: string | symbol | undefined) => {
  if (typeof name === 'string') {
    title.value = `Dashboard | ${i18n.global.t(name)}`
  } else {
    title.value = 'Dashboard'
  }
}

router.beforeEach((to, from) => {
  resolvePageTransition(to, from)
})

router.afterEach((to) => {
  setTitleByName(to.name)
})

watch(language, () => {
  setTimeout(() => {
    setTitleByName(router.currentRoute.value.name)
  })
})

export default router
