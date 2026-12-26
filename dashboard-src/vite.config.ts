import vue from '@vitejs/plugin-vue'
import vueJsx from '@vitejs/plugin-vue-jsx'
import { readdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join, relative, resolve } from 'node:path'
import { fileURLToPath, URL } from 'node:url'
import { defineConfig, type Plugin } from 'vite'
import { version } from './package.json'

const ASSET_MANIFEST_NAME = 'asset-manifest.json'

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
