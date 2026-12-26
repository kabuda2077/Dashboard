const root = document.documentElement
const project = 'https://github.com/kabuda2077/Dashboard'
const upstream = 'https://github.com/Zephyruso/zashboard'
const { version, zipBytes } = root.dataset
const release = version ? `${project}/releases/tag/${version}` : `${project}/releases/latest`
const zip = version ? `${project}/releases/download/${version}/Dashboard-${version}-win-x64.zip` : release
const zipLabel = zipBytes ? `ZIP ${(Number(zipBytes) / 1048576).toFixed(1)} MiB` : 'ZIP'
const downloadLabel = version ? `Dashboard ${version}` : 'Dashboard'
const engines = { core: 'mihomo', sing: 'sing-box' }
const screens = {
  proxies: ['代理', 'Proxies'],
  overview: ['概览', 'Overview'],
  connections: ['连接', 'Connections'],
  settings: ['设置', 'Settings'],
}
const state = {
  en: false,
  theme: root.dataset.theme,
  screen: 'overview',
  engine: 'core',
}
const t = (zh, en) => (state.en ? en : zh)
const symbols = {
  windows:
    '<path fill="currentColor" stroke="none" d="M2 2h9v9H2zm11 0h9v9h-9zM2 13h9v9H2zm11 0h9v9h-9z"/>',
  github:
    '<path fill="currentColor" stroke="none" d="M12 .8a11.5 11.5 0 0 0-3.64 22.4c.58.11.78-.25.78-.55v-2.14c-3.2.7-3.88-1.36-3.88-1.36-.52-1.33-1.28-1.68-1.28-1.68-1.05-.72.08-.7.08-.7 1.16.08 1.77 1.19 1.77 1.19 1.03 1.76 2.7 1.25 3.36.95.1-.75.4-1.26.73-1.56-2.56-.29-5.25-1.28-5.25-5.69 0-1.26.45-2.29 1.19-3.1-.12-.29-.52-1.46.11-3.05 0 0 .97-.31 3.16 1.18a10.9 10.9 0 0 1 5.76 0c2.2-1.49 3.16-1.18 3.16-1.18.63 1.59.23 2.76.11 3.05.74.81 1.19 1.84 1.19 3.1 0 4.42-2.7 5.4-5.27 5.68.42.36.78 1.06.78 2.14v3.17c0 .3.2.66.79.55A11.5 11.5 0 0 0 12 .8Z"/>',
  sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5"/>',
  moon: '<path d="M21 13A9 9 0 0 1 11 3a9 9 0 1 0 10 10Z"/>',
  external: '<path d="M6 18 18 6M6 6h12v12"/>',
  right: '<path d="m9 6 6 6-6 6"/>',
  close: '<path d="m6 6 12 12M6 18 18 6"/>',
  menu: '<path d="M3 8h18M3 16h18"/>',
  expand: '<path d="M4 9V4h5m6 0h5v5m0 6v5h-5m-6 0H4v-5"/>',
  core: '<rect x="5" y="5" width="14" height="14" rx="3"/><path d="M9 2v3m6-3v3M9 19v3m6-3v3M2 9h3m-3 6h3m14-6h3m-3 6h3M9 9h6v6H9z"/>',
  file: '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8zM14 2v6h6M8 12h8M8 16h5"/>',
  folder: '<path d="M3 19a1 1 0 0 0 1 1h16a1 1 0 0 0 1-1V8a1 1 0 0 0-1-1h-8L9 4H4a1 1 0 0 0-1 1z"/>',
  hidden:
    '<path d="m3 3 18 18M10 5c5-1 9 2 12 7a16 16 0 0 1-3 4M6 6c-2 1-3 3-4 6 4 7 10 9 16 6M10 10a3 3 0 0 0 4 4"/>',
  monitor: '<rect x="2" y="4" width="20" height="14" rx="2"/><path d="M12 18v3m-4 0h8"/>',
  pulse: '<path d="M2 12h5l3-9 4 18 3-9h5"/>',
}
function icon(name) {
  return `<svg class="icon ${name}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${symbols[name]}</svg>`
}
const $ = (selector) => document.querySelector(selector)
const brand = `<a class="brand" href="#top"><img alt="" src="assets/logo.png" width="34" height="34">Dashboard</a>`
const ext = (url, label) => `<a class="text-link" href="${url}">${label}${icon('external')}</a>`
const control = (action, title, html) =>
  `<button class="tool" data-action="${action}" title="${title}" aria-label="${title}">${html}</button>`
const shot = (key, theme = state.theme) => `assets/${key}-${theme}.webp`
const download = () =>
  `<a class="btn primary" href="${zip}">${icon('windows')}${t('下载 Windows 版', 'Download for Windows')}</a>`

function header() {
  return `<header><div class="bar wrap">${brand}
    <nav id="nav"><a href="#features">${t('桌面功能', 'Features')}</a><a href="#panel">${t('代理面板', 'Panel')}</a><a href="#start">${t('快速开始', 'Get started')}</a><a href="#faq">${t('常见问题', 'FAQ')}</a></nav>
    <div class="tools">
      ${control('lang', t('Switch to English', '切换到中文'), t('EN', '中'))}
      ${control('theme', t('切换明暗主题', 'Switch color scheme'), icon(state.theme === 'dark' ? 'sun' : 'moon'))}
      <a class="repo" href="${project}" aria-label="GitHub">${icon('github')}<span>GitHub</span>${icon('external')}</a>
      <button class="tool hamburger" aria-controls="nav" aria-expanded="false" data-action="menu" aria-label="${t('导航', 'Navigation')}">${icon('menu')}</button>
    </div></div></header>`
}
function introduction() {
  return `<div class="intro wrap">
    <h1>Dashboard</h1>
    <p class="lead">${t('Windows 上的 mihomo 与 sing-box 桌面管理面板', 'A Windows desktop panel for mihomo and sing-box')}</p>
    <p class="summary">${t(`基于 <a href="${upstream}">zashboard</a>，沿用已有的核心程序和配置文件。`, `Built on <a href="${upstream}">zashboard</a>. Use your own core executable and configuration file.`)}</p>
    <div class="actions">${download()}<a class="btn secondary" href="${project}">${icon('github')}GitHub</a></div>
    <div class="metadata"><span>Windows x64</span><span>${zipLabel}</span><a href="${project}/blob/main/LICENSE">MIT</a>
      <a href="${release}" class="version"><span>${version || ''} ${t('更新记录', 'Release notes')}${icon('external')}</span></a>
    </div>
  </div>`
}
function preview() {
  return `<figure id="preview" class="wrap">
    <div class="screen-bar engines" role="group" aria-label="${t('核心页预览', 'Core preview')}">
      ${Object.entries(engines)
        .map(
          ([key, name]) =>
            `<button data-engine="${key}" aria-pressed="${key === state.engine}">${name}</button>`,
        )
        .join('')}
    </div>
    <button class="window" data-action="expand" aria-label="${t('放大截图', 'Enlarge screenshot')}">
      <img id="shot" src="${shot(state.engine)}" alt="${engines[state.engine]} · ${t('核心页', 'Core')}" width="1920" height="1371" fetchpriority="high">
      <span class="magnify">${icon('expand')}</span>
    </button>
    <figcaption><span>${t('开发版界面 · 示例数据', 'Dev build (Chinese) · Sample data')}</span><button data-action="expand">${icon('expand')}${t('查看大图', 'Full size')}</button></figcaption>
  </figure>`
}
function features() {
  const description = (first, second) => `<p><span>${first}</span> <span>${second}</span></p>`
  const items = [
    [
      'core',
      t('双核心管理', 'Manage both cores'),
      description(
        t(
          '分别保存程序和配置路径，随时切换核心。',
          'Set separate paths for each core and its config file.',
        ),
        t('官方版 mihomo 支持在线升级。', 'Switch cores and update official mihomo builds in the app.'),
      ),
    ],
    [
      'monitor',
      t('托盘与开机自启', 'System tray and startup'),
      description(
        t(
          '通过计划任务自启，免去重复的&nbsp;UAC&nbsp;确认。',
          'A scheduled task starts the app without repeated UAC prompts.',
        ),
        t(
          '托盘空闲&nbsp;60&nbsp;秒后释放&nbsp;WebView2，核心继续运行。',
          'After 60 idle seconds, WebView2 closes. The core keeps running.',
        ),
      ),
    ],
    [
      'folder',
      t('免安装', 'No installation required'),
      description(
        t('解压即可运行，升级时直接覆盖原目录。', 'Extract and run. Overwrite the same folder to update.'),
        t(
          '自动清理旧版界面资源，保留设置和历史记录。',
          'Dashboard clears old UI files and keeps settings and history.',
        ),
      ),
    ],
    [
      'pulse',
      t('网络诊断', 'Network diagnostics'),
      description(
        t(
          '多次测量 HTTP 请求耗时，取中位数。',
          'Measure median HTTP response times over five samples.',
        ),
        t(
          '查看分流结果与出口&nbsp;IP，支持隐私遮挡。',
          'Check routing decisions and mask IP details in the interface.',
        ),
      ),
    ],
  ]
  return `<section class="wrap features" id="features"><h2>${t('桌面功能', 'Desktop features')}</h2>
    <div class="grid">
      <article class="config-feature">
        <div><h3>${t('核心启动，以你的配置为准', 'Start with your own config')}</h3>
          ${description(
            t(
              '核心加载所选配置，界面默认值不会覆写原文件。',
              'The core uses your file without applying UI defaults.',
            ),
            t(
              '自动读取 API 地址和密钥，无需重复填写。',
              'Dashboard reads the API address and secret from it.',
            ),
          )}
        </div>
        <div class="config-example" role="group" aria-label="${t('配置片段示例', 'Sample configuration excerpt')}">${configExample(state.engine)}</div>
      </article>
      ${items.map(([key, title, detail]) => `<article><h3>${icon(key)}${title}</h3>${detail}${illustration(key)}</article>`).join('')}
    </div></section>`
}
function panel() {
  const content = t(
    '沿用 zashboard 的界面，可切换代理节点、查看实时流量，按域名或进程筛选连接。',
    'Use the zashboard interface to switch proxies, monitor live traffic, and filter connections by domain or process.',
  )
  const stack = `<div class="stack" role="group" aria-label="${t('面板截图 · 示例数据', 'Panel screenshots · Sample data')}">
      ${panelKeys.map((key) => `<button data-card="${key}"><img draggable="false" src="${shot(key)}" width="1920" height="1371" alt="${t(...screens[key])}"></button>`).join('')}
    </div>`
  return `<section id="panel" class="wrap panel">
    <div class="panel-copy"><h2>${t('代理面板', 'Proxy panel')}</h2>
      <p>${content}</p>
    </div>
    <div class="deck">
      <button class="deck-arrow" data-step="-1" aria-label="${t('上一页', 'Previous view')}">${icon('right')}</button>
      ${stack}
      <button class="deck-arrow" data-step="1" aria-label="${t('下一页', 'Next view')}">${icon('right')}</button>
    </div>
    <span class="stack-caption" role="status"></span>
  </section>`
}
function start() {
  const steps = [
    [
      t('下载并解压', 'Extract the ZIP'),
      t(
        `解压 ${ext(zip, downloadLabel)}，将 Dashboard.exe 和 resources 目录放在一起。`,
        `Extract ${ext(zip, downloadLabel)}. Keep Dashboard.exe and the resources folder together.`,
      ),
    ],
    [
      t('指定核心和配置', 'Select your files'),
      t(
        '运行 Dashboard.exe，选择本地核心程序和配置文件。',
        'Run Dashboard.exe and select your core executable and config file.',
      ),
    ],
    [
      t('保存并启动', 'Save and start'),
      t(
        '在核心页查看运行状态和实时日志，按需启用开机自启。',
        'Check the status and live logs on the Core page. Optionally enable startup at sign-in.',
      ),
    ],
  ]
  return `<section class="wrap start" id="start"><h2>${t('快速开始', 'Get started')}</h2>
    <p>${t('运行环境', 'Requirements')} &nbsp; Windows x64 · ${ext('https://dotnet.microsoft.com/download/dotnet/10.0', '.NET 10 Desktop Runtime')} · ${ext('https://developer.microsoft.com/microsoft-edge/webview2/', 'WebView2 Runtime')}</p>
    <ol>${steps.map(([title, desc], i) => `<li><span>0${i + 1}</span><h3>${title}</h3><p>${desc}</p></li>`).join('')}</ol>
    <p class="note">${t('发行包不包含代理核心与配置文件，需自行准备。使用 sing-box 时需启用 Clash API。', 'The release does not include a proxy core or config file. Provide your own files. Enable the Clash API when using sing-box.')}</p>
  </section>`
}
function faq() {
  const questions = [
    [
      t('只有订阅链接，能直接用吗？', 'Can I start with just a subscription URL?'),
      t(
        '不能。Dashboard 直接使用本地配置文件，不支持订阅导入与转换。',
        'No. Dashboard uses a local config file and does not import or convert subscriptions.',
      ),
    ],
    [
      t('在面板里切换节点，会改写配置文件吗？', 'Does switching proxies edit my config file?'),
      t(
        '不会。核心启动时读取配置文件，面板通过 API 切换节点或代理模式，只改变运行状态。',
        'No. The core reads your file at startup. The panel uses the core API to change the active proxy or mode without editing the file.',
      ),
    ],
    [
      t('改了配置文件，怎么让它生效？', 'How do I apply changes to my config file?'),
      t(
        '保存文件后，回到「核心」页。使用 mihomo 时点「重载」，使用 sing-box 时点「重启」。',
        'Save the file, then go to the Core page. Choose Reload for mihomo or Restart for sing-box.',
      ),
    ],
    [
      t('升级 Dashboard 时，哪些文件要保留？', 'What should I keep when updating Dashboard?'),
      t(
        '保留 settings.json 和 resources/webview/。从托盘退出 Dashboard，再解压新版覆盖原目录。',
        'Keep settings.json and resources/webview/ to preserve your settings and history. Exit Dashboard from the system tray, then extract the new ZIP into the existing folder.',
      ),
    ],
  ]
  return `<section id="faq" class="wrap faq"><h2>${t('常见问题', 'FAQ')}</h2><div>${questions.map(([q, a]) => `<details><summary>${q}</summary><p>${a}</p></details>`).join('')}</div></section>
    <div class="closing wrap">${brand}${download()}</div>`
}
function footer() {
  return `<footer class="wrap"><p class="scope">${t('Dashboard 不提供代理服务器、节点、订阅或网络接入服务。请遵守所在国家或地区的法律法规。', 'Dashboard does not provide proxy servers, nodes, subscriptions, or network access. Follow the laws that apply where you use it.')}</p>
    <div>Dashboard · ${ext(project + '/blob/main/LICENSE', 'MIT')}</div>
    ${ext(project + '/blob/main/' + t('README.md', 'README.en.md'), t('使用说明', 'README'))}${ext(project + '/issues', 'Issues')}
  </footer>`
}
function render() {
  root.lang = t('zh-CN', 'en')
  root.dataset.theme = state.theme
  document.title =
    'Dashboard · ' + t('mihomo 与 sing-box 的 Windows 桌面面板', 'mihomo and sing-box for Windows')
  document.body.innerHTML = `<div id="top"></div>${header()}<main>
    <div class="hero"><div class="hero-head"><div id="sky" aria-hidden="true"></div>${introduction()}</div>${preview()}</div>
    ${features()}${panel()}${start()}${faq()}</main>${footer()}
    <dialog aria-label="${t('界面大图', 'Full-size preview')}">${control('close', t('关闭', 'Close'), icon('close'))}<img alt=""></dialog>`
  selectScreen(state.screen)
  bindStack()
  animatePage()
}
function selectEngine(key) {
  if (state.engine === key) return
  state.engine = key
  for (const button of document.querySelectorAll('[data-engine]'))
    button.setAttribute('aria-pressed', button.dataset.engine === key)
  const image = $('#shot')
  $('.config-example').innerHTML = configExample(key)
  $('.core-paths').innerHTML = corePaths()
  image.src = shot(key)
  image.alt = `${engines[key]} · ${t('核心页', 'Core')}`
}
const panelKeys = Object.keys(screens)
function advance(step) {
  selectScreen(panelKeys[(panelKeys.indexOf(state.screen) + step + panelKeys.length) % panelKeys.length])
}
function selectScreen(key) {
  const focusCard = document.activeElement.matches('[data-card]')
  state.screen = key
  const active = panelKeys.indexOf(key)
  $('.stack-caption').textContent = t(...screens[key])
  for (const [i, item] of panelKeys.entries()) {
    const depth = (i - active + panelKeys.length) % panelKeys.length
    const card = $(`[data-card="${item}"]`)
    if (card.dataset.depth) card.dataset.from = card.dataset.depth
    card.dataset.depth = depth
    card.tabIndex = depth === 0 ? 0 : -1
    const name = t(...screens[item])
    const label =
      depth === 0
        ? t(`${name}，点击或左右滑动翻页`, `${name}, click or swipe to turn the page`)
        : `${t('显示', 'Show')} ${name}`
    card.setAttribute('aria-label', label)
  }
  if (focusCard) $('.stack [data-depth="0"]').focus({ preventScroll: true })
}
function bindStack() {
  const stack = $('.stack')
  let origin = null
  let swiped = false
  stack.onpointerdown = (event) => {
    const card = event.target.closest('button')
    if (!event.isPrimary || event.button !== 0 || !card) return
    swiped = false
    origin = event
    card.setPointerCapture(event.pointerId)
  }
  stack.onpointercancel = () => {
    origin = null
  }
  // Keep a horizontal flick from initiating browser momentum scrolling and consuming the next tap.
  stack.addEventListener(
    'touchmove',
    (event) => {
      if (!origin || !event.cancelable || event.touches.length !== 1) return
      const { clientX, clientY } = event.touches[0]
      if (Math.abs(clientX - origin.clientX) > Math.abs(clientY - origin.clientY)) event.preventDefault()
    },
    { passive: false },
  )
  stack.onpointerup = (event) => {
    if (origin?.pointerId !== event.pointerId) return
    const distance = event.clientX - origin.clientX
    origin = null
    if (Math.abs(distance) < 36) return
    swiped = true
    advance(distance < 0 ? 1 : -1)
  }
  stack.onclick = (event) => {
    // Some browsers synthesize a click after a swipe. Keep keyboard activation available.
    if (swiped && event.detail) event.stopPropagation()
  }
  $('#panel').onkeydown = (event) => {
    if (!['ArrowRight', 'ArrowLeft'].includes(event.key) || !event.target.matches('button')) return
    event.preventDefault()
    advance(event.key === 'ArrowRight' ? 1 : -1)
  }
}
function toggleNav(open) {
  $('#nav').classList.toggle('open', open)
  $('.hamburger').setAttribute('aria-expanded', open)
}
document.addEventListener('click', (event) => {
  const button = event.target.closest('button')
  const dialog = $('dialog')
  if (event.target === dialog) dialog.close()
  if (!event.target.closest('.hamburger')) toggleNav(false)
  if (!button) return
  const { action, engine, card, step } = button.dataset
  if (step) return advance(Number(step))
  if (engine) selectEngine(engine)
  if (card && card !== state.screen) return selectScreen(card)
  if (card) {
    const rect = button.getBoundingClientRect()
    advance(event.detail && event.clientX < rect.left + rect.width / 3 ? -1 : 1)
    return
  }
  if (action === 'menu') toggleNav(!$('#nav').classList.contains('open'))
  if (action === 'expand') {
    const img = $('dialog img')
    const source = $('#shot')
    img.src = source.src
    img.alt = source.alt
    dialog.showModal()
    dialog.scrollTo(0, 0)
  }
  if (action === 'close') dialog.close()
  if (action === 'lang' || action === 'theme') {
    const openItems = [...document.querySelectorAll('details')].map((el) => el.open)
    if (action === 'lang') state.en = !state.en
    else state.theme = state.theme === 'dark' ? 'light' : 'dark'
    render()
    document.querySelectorAll('details').forEach((el, i) => (el.open = openItems[i]))
    $(`[data-action="${action}"]`).focus({ preventScroll: true })
  }
})
document.addEventListener('keydown', (event) => {
  if (event.key === 'Escape') toggleNav(false)
})
document.addEventListener('DOMContentLoaded', render)
