import vue from '@vitejs/plugin-vue'
import vueJsx from '@vitejs/plugin-vue-jsx'
import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join, relative, resolve } from 'node:path'
import { fileURLToPath, URL } from 'node:url'
import { defineConfig, type Plugin } from 'vite'
import { version } from './package.json'

const ASSET_MANIFEST_NAME = 'asset-manifest.json'

const readAppIconDataUri = (): string => {
  const icoPath = fileURLToPath(new URL('../resources/app.ico', import.meta.url))
  if (!existsSync(icoPath)) return ''

  const bytes = readFileSync(icoPath)
  if (bytes.length < 6) return ''

  const count = bytes.readUInt16LE(4)
  let best = { width: -1, offset: -1, size: -1 }
  let preferred = { width: -1, offset: -1, size: -1 }

  for (let i = 0; i < count; i++) {
    const entry = 6 + i * 16
    if (entry + 16 > bytes.length) break

    const width = bytes[entry] === 0 ? 256 : bytes[entry]
    const size = bytes.readUInt32LE(entry + 8)
    const offset = bytes.readUInt32LE(entry + 12)
    if (size <= 8 || offset + size > bytes.length) continue

    const isPng =
      bytes[offset] === 0x89 &&
      bytes[offset + 1] === 0x50 &&
      bytes[offset + 2] === 0x4e &&
      bytes[offset + 3] === 0x47
    if (!isPng) continue

    if (width === 128) {
      preferred = { width, offset, size }
    }
    if (width > best.width) {
      best = { width, offset, size }
    }
  }

  const chosen = preferred.offset >= 0 ? preferred : best
  if (chosen.offset < 0) return ''

  const png = bytes.subarray(chosen.offset, chosen.offset + chosen.size)
  return `data:image/png;base64,${png.toString('base64')}`
}

const collectRelativeFiles = (rootDir: string, currentDir = rootDir): string[] => {
  const results: string[] = []
  for (const entry of readdirSync(currentDir, { withFileTypes: true })) {
    const fullPath = join(currentDir, entry.name)
    if (entry.isDirectory()) {
      results.push(...collectRelativeFiles(rootDir, fullPath))
    } else if (entry.isFile() && entry.name !== ASSET_MANIFEST_NAME) {
      results.push(relative(rootDir, fullPath).replace(/\\/g, '/'))
    }
  }
  return results
}

const writeAssetManifest = (): Plugin => {
  let outDir = ''
  return {
    name: 'dashboard-asset-manifest',
    apply: 'build',
    configResolved(config) {
      outDir = resolve(config.root, config.build.outDir)
    },
    closeBundle() {
      if (!outDir) return
      const notices = readFileSync(
        new URL('./public/THIRD_PARTY_NOTICES.md', import.meta.url),
        'utf8',
      )
      const license = readFileSync(new URL('./LICENSE', import.meta.url), 'utf8')
      writeFileSync(
        join(outDir, 'THIRD_PARTY_NOTICES.md'),
        `${notices.trimEnd()}\n\n## [zashboard](https://github.com/Zephyruso/zashboard) — MIT License\n\n${license}`,
      )
      const files = [...collectRelativeFiles(outDir), ASSET_MANIFEST_NAME].sort()
      writeFileSync(join(outDir, ASSET_MANIFEST_NAME), `${JSON.stringify({ files }, null, 2)}\n`)
    },
  }
}

export default defineConfig({
  define: {
    __APP_VERSION__: JSON.stringify(version),
    __APP_ICON_DATA_URI__: JSON.stringify(readAppIconDataUri()),
    __COMMIT_ID__: JSON.stringify(''),
    __FONT__: JSON.stringify('misans'),
  },
  base: './',
  build: {
    outDir: '../resources/dashboard',
    emptyOutDir: true,
  },
  plugins: [vue(), vueJsx(), writeAssetManifest()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
})
