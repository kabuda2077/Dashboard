import type { Backend, BackendType } from '@/types'
import { clashDriver } from './clash'
import type { Driver } from './types'

export const driverFor = (backend?: Backend | null): Driver => {
  void backend
  return clashDriver
}

export const driver = (): Driver => clashDriver

export * from './types'
export type { BackendType }
