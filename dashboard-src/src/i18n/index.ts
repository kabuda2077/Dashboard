import { LANG } from '@/constant'
import { desktopEn, desktopZh } from '@/desktop/i18n'
import { language } from '@/store/settings'
import { createI18n } from 'vue-i18n'
import en from './en'
import zh from './zh'

export const i18n = createI18n({
  legacy: false,
  locale: language.value,
  fallbackLocale: LANG.EN_US,
  messages: {
    [LANG.EN_US]: { ...en, ...desktopEn },
    [LANG.ZH_CN]: { ...zh, ...desktopZh },
  },
})
