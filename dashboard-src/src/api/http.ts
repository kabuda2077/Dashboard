import { showNotification } from '@/helper/notification'
import { getUrlFromBackend } from '@/helper/utils'
import { activeBackend } from '@/store/setup'
import axios, { AxiosError } from 'axios'

axios.interceptors.request.use((config) => {
  const backend = activeBackend.value

  if (backend) {
    config.baseURL = getUrlFromBackend(backend)

    if (backend.password) {
      config.headers['Authorization'] = 'Bearer ' + backend.password
    } else {
      delete config.headers['Authorization']
    }
  }
  return config
})

axios.interceptors.response.use(
  null,
  (
    error: AxiosError<{
      message: string
    }>,
  ) => {
    if (error.status === 401 && activeBackend.value) {
      showNotification({ content: 'unauthorizedTip', type: 'alert-error' })
    }

    return Promise.reject(error)
  },
)
