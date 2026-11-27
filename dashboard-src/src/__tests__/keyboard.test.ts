// Imported statically: loading the real router pulls in whole pages, and that time
// must not count against the test's own timeout.
import { useKeyboard } from '@/composables/use-keyboard'
import router from '@/router'
import { manageHiddenGroup } from '@/store/settings'
import { describe, expect, it } from 'vitest'
import { createApp, defineComponent } from 'vue'

describe('keyboard shortcuts', () => {
  it('toggles manage hidden groups with the default H shortcut', async () => {
    manageHiddenGroup.value = false

    const app = createApp(
      defineComponent({
        setup() {
          useKeyboard()
          return () => null
        },
      }),
    )
    app.use(router)
    const el = document.createElement('div')
    document.body.appendChild(el)
    app.mount(el)

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'h' }))

    expect(manageHiddenGroup.value).toBe(true)

    app.unmount()
    el.remove()
  })
})
