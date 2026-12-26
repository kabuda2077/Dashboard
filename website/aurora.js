function sky() {
  const stream = (right) => {
    const paths = Array.from({ length: 15 }, (_, i) => {
      const k = (i - 7) / 7
      const d = right
        ? `M -10 ${258 + k * 72} C 148 ${258 + k * 96}, 219 ${528 - k * 39}, 694 ${511 + k * 16}`
        : `M -10 ${420 + k * 45} C 248 ${362 + k * 69}, 364 ${538 - k * 23}, 694 ${519 + k * 16}`
      const line = `<path d="${d}" stroke-width=".9" opacity="${0.48 - 0.25 * Math.abs(k)}"/>`
      if (i % 4 !== 1) return line
      const delay = ((i - 1) / 4) * 1.5 + (right ? 0.75 : 0)
      return `${line}<path class="packet" d="${d}" pathLength="1000" style="animation-delay:-${delay}s"/>`
    })
    return `<g ${right ? 'transform="translate(1500 0) scale(-1 1)"' : ''} stroke="url(#${right ? 'violet' : 'blue'})">${paths.join('')}</g>`
  }
  return `<svg viewBox="0 0 1500 650" preserveAspectRatio="none" width="100%" height="100%" fill="none">
    <defs>
      ${['blue', 'violet'].map((name, i) => `<linearGradient id="${name}"><stop stop-color="${i ? '#b27afa' : '#589dff'}"/><stop offset=".55" stop-color="${i ? '#a483ff' : '#778bff'}"/><stop offset="1" stop-color="#9385ff" stop-opacity="0"/></linearGradient>`).join('')}
    </defs>
    ${stream(false)}${stream(true)}
  </svg>`
}
function configExample(engine) {
  const mihomo = engine === 'core'
  const snippet = mihomo
    ? `external-controller: <b>127.0.0.1:9090</b>
secret: <b>"••••••••"</b>
tun:
  enable: <b>true</b>`
    : `"clash_api": {
  "external_controller": <b>"127.0.0.1:9090"</b>,
  "secret": <b>"••••••••"</b>
}`
  return `<div class="config-file">
    <div>${icon('file')}config.${mihomo ? 'yaml' : 'json'}<span>${t('只读', 'Read only')}</span></div>
    <pre>${snippet}</pre>
    </div>
    <div class="config-flow" aria-hidden="true">${icon('right')}</div>
    <div class="config-core">${icon('core')}${engines[engine]}</div>`
}
function corePaths() {
  return Object.entries(engines)
    .map(
      ([key, name]) => `<div>
    <div class="core-name">${name}${state.engine === key ? `<span>${t('运行中', 'Running')}</span>` : ''}</div>
    <div class="paths"><code>D:\\Cores\\${name}\\${name}.exe</code><code>config.${key === 'core' ? 'yaml' : 'json'}</code></div>
  </div>`,
    )
    .join('')
}
function illustration(key) {
  if (key === 'core')
    return `<div class="feature-panel core-paths" role="group" aria-label="${t('核心路径示例', 'Sample core paths')}">${corePaths()}</div>`
  if (key === 'monitor')
    return `<div class="feature-panel preferences" role="group" aria-label="${t('桌面设置示例', 'Sample desktop settings')}">
      <div>${t('开机自启', 'Launch at sign-in')}</div>
      <div>${t('启动时自动运行核心', 'Start core on launch')}</div>
      <div>${t('关闭窗口最小化到托盘', 'Close to system tray')}</div>
    </div>`
  if (key === 'folder')
    return `<div class="feature-panel directory">
      <div><img src="assets/logo.png" alt=""><code>Dashboard.exe</code>${t('主程序', 'Application')}</div>
      <div>${icon('folder')}<code>resources/</code>${t('运行资源', 'App resources')}</div>
      <div>${icon('file')}<code>settings.json</code>${t('运行后生成', 'Created on first run')}</div>
    </div>`
  return `<div class="feature-panel diagnostics" role="group" aria-label="${t('网络诊断示例', 'Sample network diagnostics')}">
      <div><span>${t('HTTP 延迟', 'HTTP latency')}</span><small>${t('中位数', 'Median')}</small><strong>29 ms</strong></div>
      <div><span>${t('采样次数', 'Samples')}</span><small>${t('请求测量', 'Requests')}</small><strong>${t('5 次', '5')}</strong></div>
      <div><span>${t('分流结果', 'Route')}</span><small>${t('示例数据', 'Example')}</small><strong>DIRECT</strong></div>
      <div><span>${t('出口 IP', 'Exit IP')}</span>${icon('hidden')}<strong>192.0.•••.••</strong></div>
    </div>`
}
let reveals
function animatePage() {
  $('#sky').innerHTML = sky()
  reveals?.disconnect()
  if (matchMedia('(prefers-reduced-motion: reduce)').matches) return
  reveals = new IntersectionObserver((entries) => {
    for (const entry of entries)
      if (entry.isIntersecting) {
        entry.target.classList.add('arrive')
        reveals.unobserve(entry.target)
      }
  })
  document.querySelectorAll('article, .start, .faq, .closing').forEach((el) => reveals.observe(el))
}
