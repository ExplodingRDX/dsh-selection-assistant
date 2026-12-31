// 划词助手插件的 Host 半：设置存储、原生助手进程的编译与生命周期、LLM 流式转发、
// 面向 Client 的 RPC 通道与事件流。原生助手进程（Windows）负责全局取词和悬浮窗，
// 这里只做「无界面」的服务端逻辑。
import { createHash, randomUUID } from 'node:crypto'
import { appendFileSync, existsSync, mkdirSync, readFileSync, readdirSync, renameSync, rmSync, statSync, writeFileSync } from 'node:fs'
import { homedir } from 'node:os'
import { basename, dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { format as formatMessage } from 'node:util'

const PACKAGE_DIR = dirname(fileURLToPath(import.meta.url))
const NATIVE_DIR = join(PACKAGE_DIR, 'native')
const CHANNEL = '/selection-assistant'
const MAX_BODY_BYTES = 4 * 1024 * 1024
const MAX_CUSTOM_ACTIONS = 10
const MAX_ENABLED_ACTIONS = 8
const DEFAULT_WINDOW_WIDTH = 500
const DEFAULT_WINDOW_HEIGHT = 400

// 0.3 起 cordis 严格检查服务注入：`ctx.connection.admit()` 内部要访问
// `connection.authentication` 子服务，未声明会抛 "cannot get property ... without inject"。
// 这里显式声明它，鉴权改由本插件直接调用该子服务完成。
export const inject = ['connection', 'connection.authentication', 'webServer', 'llm', 'subprocess']

// ───────────────────────── 默认值与规范化 ─────────────────────────

const ACTION_ICONS = ['translate', 'explain', 'summary', 'search', 'copy', 'refine', 'quote', 'star', 'bolt', 'globe', 'code', 'pen', 'book', 'chat']

const BUILTIN_ACTIONS = [
  { id: 'translate', icon: 'translate', kind: 'ai', enabled: true },
  { id: 'explain', icon: 'explain', kind: 'ai', enabled: true },
  { id: 'summary', icon: 'summary', kind: 'ai', enabled: true },
  { id: 'search', icon: 'search', kind: 'search', enabled: true },
  { id: 'copy', icon: 'copy', kind: 'copy', enabled: true },
  { id: 'refine', icon: 'refine', kind: 'ai', enabled: false },
  { id: 'quote', icon: 'quote', kind: 'quote', enabled: false },
]
const BUILTIN_BY_ID = new Map(BUILTIN_ACTIONS.map((action) => [action.id, action]))

const BUILTIN_NAMES = {
  zh: { translate: '翻译', explain: '解释', summary: '总结', search: '搜索', copy: '复制', refine: '优化', quote: '引用' },
  en: { translate: 'Translate', explain: 'Explain', summary: 'Summarize', search: 'Search', copy: 'Copy', refine: 'Refine', quote: 'Quote' },
}

const SEARCH_ENGINES = [
  { name: 'Google', url: 'https://www.google.com/search?q={{queryString}}' },
  { name: 'Baidu', url: 'https://www.baidu.com/s?wd={{queryString}}' },
  { name: 'Bing', url: 'https://www.bing.com/search?q={{queryString}}' },
]
const DEFAULT_SEARCH_ENGINE = `${SEARCH_ENGINES[0].name}|${SEARCH_ENGINES[0].url}`

const DEFAULT_SETTINGS = {
  version: 1,
  enabled: false,
  triggerMode: 'selected',
  shortcut: '',
  compact: false,
  followToolbar: true,
  rememberSize: false,
  autoClose: false,
  autoPin: false,
  opacity: 100,
  windowWidth: DEFAULT_WINDOW_WIDTH,
  windowHeight: DEFAULT_WINDOW_HEIGHT,
  filterMode: 'default',
  filterList: [],
  searchEngine: DEFAULT_SEARCH_ENGINE,
  replyLanguage: '简体中文',
  // 所有动作统一使用的模型；null 表示跟随 DSH 的全局默认对话模型。
  model: null,
  actions: BUILTIN_ACTIONS,
}

function localeKey(locale) {
  return typeof locale === 'string' && locale.toLowerCase().startsWith('en') ? 'en' : 'zh'
}

function clamp(value, min, max, fallback) {
  const number = Number(value)
  if (!Number.isFinite(number)) return fallback
  return Math.min(max, Math.max(min, Math.round(number)))
}

function normalizeModel(value) {
  if (value === null || typeof value !== 'object') return null
  const provider = typeof value.provider === 'string' ? value.provider.trim() : ''
  const model = typeof value.model === 'string' ? value.model.trim() : ''
  if (provider === '' || model === '') return null
  const effort = typeof value.reasoningEffort === 'string' ? value.reasoningEffort.trim() : ''
  const reasoningEffort = /^[A-Za-z0-9_.-]{1,32}$/.test(effort) ? effort : undefined
  return { provider, model, ...(reasoningEffort === undefined ? {} : { reasoningEffort }) }
}

function normalizeActions(raw, locale) {
  const names = BUILTIN_NAMES[localeKey(locale)]
  const seen = new Set()
  const result = []
  let customCount = 0
  for (const entry of Array.isArray(raw) ? raw : []) {
    if (entry === null || typeof entry !== 'object') continue
    const id = typeof entry.id === 'string' ? entry.id : ''
    if (seen.has(id)) continue
    const builtin = BUILTIN_BY_ID.get(id)
    if (builtin !== undefined) {
      seen.add(id)
      result.push({
        id,
        name: names[id],
        icon: builtin.icon,
        kind: builtin.kind,
        enabled: Boolean(entry.enabled),
        builtIn: true,
        ...(builtin.kind === 'ai' ? { prompt: typeof entry.prompt === 'string' ? entry.prompt.slice(0, 4000) : '' } : {}),
      })
      continue
    }
    if (!/^user-[A-Za-z0-9-]{1,40}$/.test(id) || customCount >= MAX_CUSTOM_ACTIONS) continue
    seen.add(id)
    customCount += 1
    const name = (typeof entry.name === 'string' ? entry.name.trim() : '').slice(0, 16)
    result.push({
      id,
      name: name === '' ? (localeKey(locale) === 'en' ? 'Custom' : '自定义') : name,
      icon: ACTION_ICONS.includes(entry.icon) ? entry.icon : 'star',
      kind: 'ai',
      enabled: Boolean(entry.enabled),
      builtIn: false,
      prompt: typeof entry.prompt === 'string' ? entry.prompt.slice(0, 4000) : '',
    })
  }
  for (const builtin of BUILTIN_ACTIONS) {
    if (seen.has(builtin.id)) continue
    result.push({
      id: builtin.id,
      name: names[builtin.id],
      icon: builtin.icon,
      kind: builtin.kind,
      enabled: builtin.enabled,
      builtIn: true,
      ...(builtin.kind === 'ai' ? { prompt: '' } : {}),
    })
  }
  // 工具栏顺序 = 数组顺序；已启用的排在前面，最多 8 个，且至少保留 1 个。
  const enabledGroup = result.filter((action) => action.enabled).slice(0, MAX_ENABLED_ACTIONS)
  const enabledIds = new Set(enabledGroup.map((action) => action.id))
  const normalized = [
    ...enabledGroup,
    ...result.filter((action) => !enabledIds.has(action.id)),
  ]
  if (!normalized.some((action) => action.enabled) && normalized.length > 0) {
    const first = normalized.find((action) => action.kind === 'ai') ?? normalized[0]
    first.enabled = true
  }
  return normalized
}

function normalizeSettings(raw, locale) {
  const input = raw !== null && typeof raw === 'object' ? raw : {}
  const shortcut = typeof input.shortcut === 'string' ? input.shortcut.trim().slice(0, 64) : ''
  return {
    version: 1,
    enabled: Boolean(input.enabled ?? DEFAULT_SETTINGS.enabled),
    triggerMode: ['selected', 'ctrlkey', 'shortcut'].includes(input.triggerMode) ? input.triggerMode : 'selected',
    shortcut,
    compact: Boolean(input.compact ?? DEFAULT_SETTINGS.compact),
    followToolbar: Boolean(input.followToolbar ?? DEFAULT_SETTINGS.followToolbar),
    rememberSize: Boolean(input.rememberSize ?? DEFAULT_SETTINGS.rememberSize),
    autoClose: Boolean(input.autoClose ?? DEFAULT_SETTINGS.autoClose),
    autoPin: Boolean(input.autoPin ?? DEFAULT_SETTINGS.autoPin),
    opacity: clamp(input.opacity, 20, 100, 100),
    windowWidth: clamp(input.windowWidth, 300, 2400, DEFAULT_WINDOW_WIDTH),
    windowHeight: clamp(input.windowHeight, 200, 2400, DEFAULT_WINDOW_HEIGHT),
    filterMode: ['default', 'whitelist', 'blacklist'].includes(input.filterMode) ? input.filterMode : 'default',
    filterList: Array.isArray(input.filterList)
      ? [...new Set(input.filterList.map((item) => String(item).trim().toLowerCase()).filter((item) => item !== ''))].slice(0, 200)
      : [],
    searchEngine:
      typeof input.searchEngine === 'string' && /^[^|]+\|https?:\/\/.+\{\{queryString\}\}/.test(input.searchEngine)
        ? input.searchEngine.slice(0, 500)
        : DEFAULT_SEARCH_ENGINE,
    replyLanguage:
      typeof input.replyLanguage === 'string' && input.replyLanguage.trim() !== ''
        ? input.replyLanguage.trim().slice(0, 32)
        : DEFAULT_SETTINGS.replyLanguage,
    // 调试开关（设置页不展示）：为 true 时助手进程接受注入的鼠标/键盘事件，便于自动化测试。
    debug: Boolean(input.debug),
    // 所有动作统一使用的模型和思考强度；null 表示跟随全局默认对话模型（连同它的思考强度）。
    model: normalizeModel(input.model),
    actions: normalizeActions(input.actions, locale),
  }
}

function defaultSettings(locale) {
  return normalizeSettings(DEFAULT_SETTINGS, locale)
}

function helperSnapshot(settings, hostProcessName) {
  return {
    enabled: settings.enabled,
    triggerMode: settings.triggerMode,
    shortcut: settings.shortcut,
    compact: settings.compact,
    followToolbar: settings.followToolbar,
    rememberSize: settings.rememberSize,
    autoClose: settings.autoClose,
    autoPin: settings.autoPin,
    opacity: settings.opacity / 100,
    windowWidth: settings.rememberSize ? settings.windowWidth : DEFAULT_WINDOW_WIDTH,
    windowHeight: settings.rememberSize ? settings.windowHeight : DEFAULT_WINDOW_HEIGHT,
    theme: 'system',
    filterMode: settings.filterMode,
    filterList: settings.filterList,
    actions: settings.actions
      .filter((action) => action.enabled)
      .map((action) => ({ id: action.id, name: action.name, icon: action.icon, kind: action.kind })),
    searchEngine: settings.searchEngine,
    hostProcessName,
    debug: settings.debug === true,
  }
}

// ───────────────────────── 提示词 ─────────────────────────

function expandPrompt(prompt, text) {
  return prompt.includes('{{text}}') ? prompt.replaceAll('{{text}}', () => text) : `${prompt}\n\n${text}`
}

function buildPrompt(action, text, settings) {
  const custom = typeof action.prompt === 'string' ? action.prompt.trim() : ''
  if (custom !== '') return expandPrompt(custom, text)
  const language = settings.replyLanguage
  switch (action.id) {
    case 'translate': {
      const target = language
      const alter = /[㐀-鿿]/.test(target) ? '英文' : '简体中文'
      return `把下面这段文字译成${target}；若它本来就是${target}，请改译为${alter}。只输出译文，保持原文的语气和段落，不要加说明：\n\n${text}`
    }
    case 'explain':
      return `请讲解下面这段文字的意思和要点，并使用${language}回复。只输出讲解内容，不要复述或评论这条要求：\n\n${text}`
    case 'summary':
      return `请为下面这段文字写一段简短摘要，突出主要信息，并使用${language}回复。只输出摘要，不要添加其他内容：\n\n${text}`
    case 'refine':
      return `请润色下面这段文字，让它更通顺、准确，同时保持原意和全部信息不变。请用与原文相同的语言输出，只给出润色后的文字，不要解释或加标记：\n\n${text}`
    default:
      return text
  }
}

// ───────────────────────── 数据目录与设置存储 ─────────────────────────

function resolveDataDir() {
  const fromEnv = process.env.DSH_HOME
  if (typeof fromEnv === 'string' && fromEnv !== '') return join(fromEnv, 'selection-assistant')
  const cwd = process.cwd()
  if (basename(dirname(cwd)) === 'profiles') return join(dirname(dirname(cwd)), 'selection-assistant')
  return join(homedir(), '.dsh', 'selection-assistant')
}

function writeAtomic(file, content) {
  const temp = `${file}.${process.pid}.tmp`
  writeFileSync(temp, content, 'utf8')
  renameSync(temp, file)
}

/** 同时写 DSH 日志和本地日志文件（便于排查助手进程问题）。 */
function createLogger(ctx, dataDir) {
  const base = ctx.logger('selection-assistant')
  const file = join(dataDir, 'host.log')
  const write = (level, message) => {
    base[level]('%s', message)
    if (level === 'debug') return
    try {
      mkdirSync(dataDir, { recursive: true })
      if (existsSync(file) && statSync(file).size > 256 * 1024) writeFileSync(file, '', 'utf8')
      appendFileSync(file, `${new Date().toISOString()} [${level}] ${message}\n`)
    } catch {}
  }
  return {
    info: (format, ...args) => write('info', formatMessage(format, ...args)),
    warn: (format, ...args) => write('warn', formatMessage(format, ...args)),
    error: (format, ...args) => write('error', formatMessage(format, ...args)),
    debug: (format, ...args) => write('debug', formatMessage(format, ...args)),
  }
}

class SettingsStore {
  constructor(dataDir, logger) {
    this.file = join(dataDir, 'settings.json')
    this.logger = logger
    this.revision = 1
    this.raw = DEFAULT_SETTINGS
    try {
      const parsed = JSON.parse(readFileSync(this.file, 'utf8'))
      if (parsed !== null && typeof parsed === 'object' && parsed.settings !== null && typeof parsed.settings === 'object') {
        this.raw = parsed.settings
        if (Number.isInteger(parsed.revision) && parsed.revision > 0) this.revision = parsed.revision
      }
    } catch (error) {
      if (error?.code !== 'ENOENT') logger.warn('读取设置失败，使用默认值：%s', String(error))
    }
  }

  save(settings) {
    this.raw = settings
    this.revision += 1
    mkdirSync(dirname(this.file), { recursive: true })
    writeAtomic(this.file, `${JSON.stringify({ version: 1, revision: this.revision, settings }, null, 2)}\n`)
    return this.revision
  }
}

// ───────────────────────── 原生助手进程 ─────────────────────────

function findCsc() {
  const root = process.env.WINDIR ?? 'C:\\Windows'
  for (const flavor of ['Framework64', 'Framework']) {
    const candidate = join(root, 'Microsoft.NET', flavor, 'v4.0.30319', 'csc.exe')
    if (existsSync(candidate)) return { csc: candidate, frameworkDir: dirname(candidate) }
  }
  return undefined
}

function readBuildSpec() {
  const spec = JSON.parse(readFileSync(join(NATIVE_DIR, 'build.json'), 'utf8'))
  return {
    options: Array.isArray(spec.options) ? spec.options.filter((item) => typeof item === 'string') : ['/nologo', '/target:winexe', '/optimize+', '/platform:x64'],
    references: Array.isArray(spec.references) ? spec.references.filter((item) => typeof item === 'string') : [],
  }
}

function nativeSources() {
  return readdirSync(NATIVE_DIR)
    .filter((name) => name.toLowerCase().endsWith('.cs'))
    .sort()
    .map((name) => join(NATIVE_DIR, name))
}

class HelperManager {
  constructor(ctx, logger, dataDir, hooks) {
    this.ctx = ctx
    this.logger = logger
    this.dataDir = dataDir
    this.hooks = hooks
    this.supported = process.platform === 'win32'
    this.compiled = false
    this.running = false
    this.version = ''
    this.lastError = ''
    this.busy = false
    this.handle = undefined
    this.buffer = ''
    this.requests = new Map()
    this.restarts = 0
    this.starting = undefined
    this.stopped = false
    this.snapshot = undefined
    this.exePath = undefined
  }

  status() {
    return {
      platform: process.platform,
      supported: this.supported,
      compiled: this.compiled,
      helperRunning: this.running,
      helperVersion: this.version,
      lastError: this.lastError,
      busy: this.busy,
    }
  }

  /** 按设置决定启动或停止助手进程，并把最新设置推给它。 */
  async sync(snapshot) {
    this.snapshot = snapshot
    if (!this.supported || !snapshot.enabled) {
      this.stop()
      return
    }
    await this.ensure()
    // 等待期间设置可能又被改了（例如编译时用户关掉了开关）。
    if (this.stopped || this.snapshot?.enabled !== true) {
      this.stop()
      return
    }
    if (this.running) this.send({ type: 'settings', settings: this.snapshot })
  }

  async ensure() {
    if (this.running) return
    this.starting ??= this.start().finally(() => {
      this.starting = undefined
    })
    await this.starting
  }

  async restart() {
    this.stop()
    this.compiled = false
    this.lastError = ''
    await this.ensure()
    if (this.running && this.snapshot !== undefined) this.send({ type: 'settings', settings: this.snapshot })
  }

  async start() {
    this.busy = true
    this.hooks.onStatus()
    try {
      if (this.stopped || this.snapshot?.enabled !== true) return
      const exe = await this.compile()
      if (this.stopped || this.snapshot?.enabled !== true) return
      await this.spawn(exe)
      this.lastError = ''
      this.restarts = 0
      this.logger.info('原生助手已启动：%s', exe)
    } catch (error) {
      this.lastError = error instanceof Error ? error.message : String(error)
      this.logger.error('原生助手启动失败：%s', this.lastError)
    } finally {
      this.busy = false
      this.hooks.onStatus()
    }
  }

  async compile() {
    const sources = nativeSources()
    if (sources.length === 0) throw new Error('缺少原生助手源码')
    const hash = createHash('sha256')
    for (const source of sources) hash.update(readFileSync(source))
    hash.update(readFileSync(join(NATIVE_DIR, 'build.json')))
    const binDir = join(this.dataDir, 'bin')
    const exe = join(binDir, `selection-helper-${hash.digest('hex').slice(0, 12)}.exe`)
    if (existsSync(exe)) {
      this.compiled = true
      this.exePath = exe
      return exe
    }
    const toolchain = findCsc()
    if (toolchain === undefined) throw new Error('找不到 .NET Framework 编译器（csc.exe），无法编译原生助手')
    const spec = readBuildSpec()
    const references = spec.references.map((reference) => `/r:${join(toolchain.frameworkDir, reference)}`)
    const argv = [toolchain.csc, ...spec.options, `/out:${exe}`, ...references, ...sources]
    mkdirSync(binDir, { recursive: true })
    const started = Date.now()
    const handle = this.ctx.subprocess.spawn({
      argv,
      cwd: NATIVE_DIR,
      stdio: { stdin: 'ignore', stdout: 'pipe', stderr: 'pipe' },
      graceMs: 30000,
    })
    let output = ''
    handle.stdout?.on('data', (chunk) => {
      output += chunk.toString('utf8')
    })
    handle.stderr?.on('data', (chunk) => {
      output += chunk.toString('utf8')
    })
    const result = await handle.done
    if (result.exitCode !== 0 || !existsSync(exe)) {
      throw new Error(`编译原生助手失败（退出码 ${String(result.exitCode)}）：\n${output.trim().slice(-2000)}`)
    }
    this.logger.info('原生助手编译完成，用时 %dms', Date.now() - started)
    // 清掉旧版本的可执行文件。
    try {
      for (const name of readdirSync(binDir)) {
        if (name.startsWith('selection-helper-') && name !== basename(exe)) rmSync(join(binDir, name), { force: true })
      }
    } catch {}
    this.compiled = true
    this.exePath = exe
    return exe
  }

  spawn(exe) {
    return new Promise((resolve, reject) => {
      let handle
      try {
        handle = this.ctx.subprocess.spawn({
          argv: [exe],
          cwd: dirname(exe),
          stdio: { stdin: 'pipe', stdout: 'pipe', stderr: 'pipe' },
          graceMs: 5000,
          env: {
            ...process.env,
            ...(this.snapshot?.debug === true ? { DSH_SELECTION_HELPER_ALLOW_INJECTED: '1' } : {}),
          },
        })
      } catch (error) {
        reject(error)
        return
      }
      this.handle = handle
      this.buffer = ''
      let settled = false
      const timer = setTimeout(() => {
        if (settled) return
        settled = true
        reject(new Error('原生助手启动超时'))
      }, 20000)
      const settle = (error) => {
        if (settled) return
        settled = true
        clearTimeout(timer)
        if (error === undefined) resolve()
        else reject(error)
      }
      handle.stdout?.on('data', (chunk) => {
        this.buffer += chunk.toString('utf8')
        let index
        while ((index = this.buffer.indexOf('\n')) >= 0) {
          const line = this.buffer.slice(0, index).trim()
          this.buffer = this.buffer.slice(index + 1)
          if (line === '') continue
          let message
          try {
            message = JSON.parse(line)
          } catch {
            this.logger.warn('原生助手输出无法解析：%s', line.slice(0, 200))
            continue
          }
          if (message !== null && typeof message === 'object' && message.type === 'ready' && !this.running) {
            this.running = true
            this.version = typeof message.version === 'string' ? message.version : ''
            settle()
            this.hooks.onStatus()
            if (this.snapshot !== undefined) this.send({ type: 'settings', settings: this.snapshot })
            continue
          }
          this.onMessage(message)
        }
      })
      handle.stderr?.on('data', (chunk) => {
        const text = chunk.toString('utf8').trim()
        if (text !== '') this.logger.warn('原生助手 stderr：%s', text.slice(0, 500))
      })
      handle.done.then((result) => {
        const wasRunning = this.running
        this.running = false
        this.handle = undefined
        for (const controller of this.requests.values()) controller.abort()
        this.requests.clear()
        settle(new Error(`原生助手已退出（退出码 ${String(result.exitCode)}）`))
        this.hooks.onStatus()
        if (wasRunning) this.logger.warn('原生助手已退出：%s', JSON.stringify(result))
        const wanted = !this.stopped && this.snapshot?.enabled === true
        if (wanted && this.restarts < 3) {
          this.restarts += 1
          setTimeout(() => {
            if (!this.stopped && !this.running) void this.start()
          }, 1000 * this.restarts)
        } else if (wanted) {
          this.lastError = '原生助手多次退出，已停止自动重启'
          this.hooks.onStatus()
        }
      })
    })
  }

  send(message) {
    const stdin = this.handle?.stdin
    if (stdin === undefined || stdin.destroyed) return false
    try {
      stdin.write(`${JSON.stringify(message)}\n`)
      return true
    } catch (error) {
      this.logger.warn('写入原生助手失败：%s', String(error))
      return false
    }
  }

  stop() {
    for (const controller of this.requests.values()) controller.abort()
    this.requests.clear()
    const handle = this.handle
    this.handle = undefined
    this.running = false
    if (handle !== undefined) {
      try {
        handle.stdin?.end()
      } catch {}
      try {
        handle.terminate()
      } catch {}
    }
    this.hooks.onStatus()
  }

  dispose() {
    this.stopped = true
    this.stop()
  }

  onMessage(message) {
    if (message === null || typeof message !== 'object') return
    switch (message.type) {
      case 'log':
        this.logger.info('[helper] %s', String(message.message ?? ''))
        break
      case 'action':
        void this.runAction(message)
        break
      case 'quote':
        this.logger.info('引用到当前对话（%d 字符）', String(message.text ?? '').length)
        this.hooks.onQuote(typeof message.text === 'string' ? message.text : '')
        break
      case 'cancel': {
        const controller = this.requests.get(String(message.requestId ?? ''))
        controller?.abort()
        break
      }
      case 'window-size':
        this.hooks.onWindowSize(Number(message.width), Number(message.height))
        break
      case 'selection':
        this.logger.debug('捕获选区（%s，%d 字符）', String(message.method ?? ''), String(message.text ?? '').length)
        break
      case 'hotkey': {
        // 助手在每次注册 / 注销全局快捷键后上报结果；失败写进 lastError，由 StatusCard 展示。
        const prefix = '快捷键注册失败：'
        const detail = typeof message.message === 'string' ? message.message : ''
        const shortcut = typeof message.shortcut === 'string' ? message.shortcut : ''
        if (message.ok === true) {
          if (this.lastError.startsWith(prefix)) this.lastError = ''
          this.logger.info('快捷键状态已更新（%s）', shortcut === '' ? '未注册' : shortcut)
        } else {
          this.lastError = `${prefix}${detail === '' ? '未知错误' : detail}`
          this.logger.warn('快捷键注册失败（%s）：%s', shortcut, detail)
        }
        this.hooks.onStatus()
        break
      }
      default:
        break
    }
  }

  async runAction(message) {
    const requestId = String(message.requestId ?? '')
    const text = typeof message.text === 'string' ? message.text : ''
    const action = this.hooks.findAction(String(message.actionId ?? ''))
    const send = (payload) => this.send({ type: 'result', requestId, ...payload })
    if (action === undefined || text === '') {
      send({ event: 'error', message: '动作不可用' })
      return
    }
    const controller = new AbortController()
    this.requests.set(requestId, controller)
    try {
      const model = this.hooks.resolveModel()
      if (model === undefined) throw new Error('未找到默认对话模型，请先在 DSH 的模型设置里配置模型')
      const prompt = buildPrompt(action, text, this.hooks.settings())
      let effort = model.reasoningEffort
      if (effort !== undefined) {
        // 设置里存的思考强度可能已经不被模型支持（例如模型配置变了），此时退回模型默认而不是报错。
        try {
          const info = await this.ctx.llm.resolveModelInfo(model.provider, model.model, controller.signal)
          const supported = Array.isArray(info.reasoning?.efforts) ? info.reasoning.efforts.map((entry) => entry.id) : []
          if (supported.length > 0 && !supported.includes(effort)) {
            this.logger.warn('模型 %s/%s 不支持思考强度 %s，改用模型默认', model.provider, model.model, effort)
            effort = undefined
          }
        } catch (error) {
          this.logger.debug('读取模型思考强度失败，保留原值：%s', String(error))
        }
      }
      this.logger.info('执行动作 %s（%d 字符，模型 %s/%s，思考强度 %s）', action.id, text.length, model.provider, model.model, effort ?? '模型默认')
      const call = await this.ctx.llm.prepareCall(
        { provider: model.provider, model: model.model, ...(effort === undefined ? {} : { reasoningEffort: effort }) },
        controller.signal,
      )
      send({ event: 'start' })
      let full = ''
      for await (const chunk of call.stream({
        ...call.config,
        messages: [{ role: 'user', content: [{ type: 'text', text: prompt }] }],
        signal: controller.signal,
      })) {
        if (chunk.type === 'text-delta') {
          full += chunk.text
          send({ event: 'delta', text: chunk.text })
          continue
        }
        if (chunk.type !== 'finish') continue
        const reason = chunk.reason
        if (reason?.kind === 'error') throw new Error(reason.failure?.message ?? '模型请求失败')
        if (reason?.kind === 'aborted') {
          send({ event: 'abort' })
          return
        }
        break
      }
      send({ event: 'done', text: full })
    } catch (error) {
      if (controller.signal.aborted) send({ event: 'abort' })
      else send({ event: 'error', message: error instanceof Error ? error.message : String(error) })
    } finally {
      this.requests.delete(requestId)
    }
  }
}

// ───────────────────────── HTTP 通道 ─────────────────────────

function endpointFromUrl(url) {
  const pathname = new URL(url ?? '/', 'http://dsh.internal').pathname
  if (!pathname.startsWith(`${CHANNEL}/`)) return undefined
  const endpoint = pathname.slice(CHANNEL.length + 1)
  if (endpoint === '' || endpoint.split('/').some((segment) => !/^[A-Za-z0-9_$.-]+$/.test(segment))) return undefined
  return endpoint
}

function failure(code, message) {
  return { ok: false, error: { code, message, details: {} } }
}

export function apply(ctx) {
  const dataDir = resolveDataDir()
  const logger = createLogger(ctx, dataDir)
  const hostProcessName = basename(process.execPath, '.exe')
  const store = new SettingsStore(dataDir, logger)
  // 事件日志：Client 用游标轮询（短请求），不占用浏览器的长连接。
  const epoch = randomUUID()
  const eventLog = []
  let eventSeq = 0
  let locale = 'zh'

  const current = () => normalizeSettings(store.raw, locale)
  const emit = (event) => {
    eventSeq += 1
    eventLog.push({ id: eventSeq, event })
    if (eventLog.length > 256) eventLog.splice(0, eventLog.length - 256)
  }

  const manager = new HelperManager(ctx, logger, dataDir, {
    onStatus: () => emit({ type: 'status', status: manager.status() }),
    onQuote: (text) => {
      if (text === '') return
      logger.info('推送引用事件（序号 %d）', eventSeq + 1)
      emit({ type: 'quote', text })
    },
    onWindowSize: (width, height) => {
      const settings = current()
      if (!settings.rememberSize) return
      const next = { ...settings, windowWidth: clamp(width, 300, 2400, settings.windowWidth), windowHeight: clamp(height, 200, 2400, settings.windowHeight) }
      if (next.windowWidth === settings.windowWidth && next.windowHeight === settings.windowHeight) return
      const revision = store.save(next)
      emit({ type: 'settings', settings: normalizeSettings(store.raw, locale), revision })
    },
    findAction: (id) => current().actions.find((action) => action.id === id && action.enabled),
    resolveModel: () => {
      const settings = current()
      if (settings.model !== null) return settings.model
      const selection = ctx.get('agentDefaultModel')?.currentSelection()
      if (selection === undefined || typeof selection.provider !== 'string' || typeof selection.model !== 'string') return undefined
      return {
        provider: selection.provider,
        model: selection.model,
        ...(selection.reasoningEffort === undefined ? {} : { reasoningEffort: selection.reasoningEffort }),
      }
    },
    settings: () => current(),
  })

  const persist = (settings) => {
    const revision = store.save(settings)
    void manager.sync(helperSnapshot(settings, hostProcessName))
    return revision
  }

  const readPayload = () => ({ settings: current(), revision: store.revision, status: manager.status(), defaults: { actions: defaultSettings(locale).actions, searchEngines: SEARCH_ENGINES, icons: ACTION_ICONS } })

  const listModels = async () => {
    const groups = []
    for (const provider of ctx.llm.listProviders()) {
      try {
        const models = await ctx.llm.listModels(provider.id)
        groups.push({ provider: provider.id, name: provider.name ?? provider.id, models: models.map((model) => ({ id: model.id, name: model.name ?? model.id })) })
      } catch (error) {
        logger.warn('读取模型列表失败（%s）：%s', provider.id, String(error))
      }
    }
    const selection = ctx.get('agentDefaultModel')?.currentSelection()
    return {
      default: selection === undefined ? null : { provider: selection.provider, model: selection.model, ...(selection.reasoningEffort === undefined ? {} : { reasoningEffort: selection.reasoningEffort }) },
      groups,
    }
  }

  const handle = async (endpoint, payload) => {
    const body = payload !== null && typeof payload === 'object' ? payload : {}
    if (typeof body.locale === 'string' && body.locale !== '') locale = body.locale
    switch (endpoint) {
      case 'settings/read':
        return { ok: true, value: readPayload() }
      case 'settings/write': {
        if (body.revision !== store.revision) return failure('selection-assistant/conflict', '设置已在别处更新，请重试')
        const settings = normalizeSettings(body.settings, locale)
        logger.info('保存设置：enabled=%s trigger=%s actions=%d', String(settings.enabled), settings.triggerMode, settings.actions.length)
        return { ok: true, value: { settings, revision: persist(settings) } }
      }
      case 'settings/reset': {
        // 只重置动作列表（内置动作的顺序 / 启停 / 提示词回到默认，自定义动作被删除）；
        // 启用状态、取词方式、快捷键、窗口选项、搜索引擎、应用筛选、回复语言等其它设置保持不变。
        const settings = normalizeSettings({ ...current(), actions: defaultSettings(locale).actions }, locale)
        return { ok: true, value: { settings, revision: persist(settings) } }
      }
      case 'models/list':
        return { ok: true, value: await listModels() }
      case 'models/efforts': {
        // 某个模型支持的思考强度（供动作编辑弹窗的选择器使用）。
        const provider = typeof body.provider === 'string' ? body.provider : ''
        const model = typeof body.model === 'string' ? body.model : ''
        if (provider === '' || model === '') return { ok: true, value: { efforts: [], defaultEffort: null } }
        try {
          const info = await ctx.llm.resolveModelInfo(provider, model)
          const efforts = Array.isArray(info.reasoning?.efforts)
            ? info.reasoning.efforts.map((entry) => ({
                id: String(entry.id),
                name: typeof entry.name === 'string' && entry.name !== '' ? entry.name : String(entry.id),
                ...(typeof entry.description === 'string' ? { description: entry.description } : {}),
              }))
            : []
          return { ok: true, value: { efforts, defaultEffort: typeof info.reasoning?.defaultEffort === 'string' ? info.reasoning.defaultEffort : null } }
        } catch (error) {
          logger.warn('读取模型思考强度失败（%s/%s）：%s', provider, model, String(error))
          return { ok: true, value: { efforts: [], defaultEffort: null } }
        }
      }
      case 'client/log':
        logger.info('[client] %s', String(body.message ?? '').slice(0, 500))
        return { ok: true, value: {} }
      case 'events/poll': {
        const cursor = Number(body.cursor)
        if (!Number.isFinite(cursor) || cursor < 0) return { ok: true, value: { epoch, cursor: eventSeq, events: [] } }
        return { ok: true, value: { epoch, cursor: eventSeq, events: eventLog.filter((entry) => entry.id > cursor).map((entry) => entry.event) } }
      }
      case 'helper/test': {
        if (!manager.supported) return { ok: true, value: { ok: false, message: '系统级划词仅支持 Windows' } }
        if (!current().enabled) return { ok: true, value: { ok: false, message: '请先打开「启用」开关' } }
        await manager.sync(helperSnapshot(current(), hostProcessName))
        if (!manager.running) return { ok: true, value: { ok: false, message: manager.lastError || '原生助手未启动' } }
        const text = typeof body.text === 'string' && body.text !== '' ? body.text : '划词助手测试文本'
        manager.send({ type: 'show', text })
        return { ok: true, value: { ok: true } }
      }
      case 'helper/restart': {
        if (!manager.supported) return { ok: true, value: { status: manager.status() } }
        await manager.restart()
        return { ok: true, value: { status: manager.status() } }
      }
      default:
        return failure('selection-assistant/unknown-endpoint', `未知接口 ${endpoint}`)
    }
  }

  const route = {
    kind: 'prefix',
    path: CHANNEL,
    // DSH 0.3 起 WebServer 会先按路由的 auth 策略触发 webserver/authorize 鉴权：未声明时
    // 默认 'required'，请求在到达本处理函数之前就被 401 挡掉。这里声明 'anonymous'，
    // 来源（Host / Origin）检查仍然生效，真正的凭据校验由下面的 connection.authentication
    // 完成，所以未持凭据的调用方依旧拿不到数据。
    auth: 'anonymous',
    handler: async (req, res) => {
      let admission
      try {
        admission = ctx.connection.authentication.authenticate(req)
      } catch (error) {
        logger.error('RPC 鉴权失败：%s', String(error))
        res.writeHead(500)
        res.end('admission failed')
        return
      }
      if ('rejection' in admission) {
        res.writeHead(admission.rejection)
        res.end(admission.rejection === 401 ? 'unauthorized' : 'forbidden')
        return
      }
      if (admission.peer.principal.kind !== 'owner' || req.method !== 'POST') {
        res.writeHead(403)
        res.end('forbidden')
        return
      }
      const abort = new AbortController()
      res.on('close', () => {
        if (!res.writableEnded) abort.abort()
      })
      const chunks = []
      let received = 0
      for await (const chunk of req) {
        received += chunk.byteLength
        if (received > MAX_BODY_BYTES) {
          res.writeHead(413, { connection: 'close' })
          res.end()
          req.destroy()
          return
        }
        chunks.push(chunk)
      }
      let envelope
      try {
        envelope = JSON.parse(Buffer.concat(chunks).toString('utf8'))
      } catch {
        res.writeHead(400)
        res.end('body is not JSON')
        return
      }
      const endpoint = endpointFromUrl(req.url)
      if (envelope?.type !== 'client-request' || typeof envelope.rpcId !== 'string' || endpoint === undefined || envelope.method !== endpoint) {
        res.writeHead(400)
        res.end('invalid client-request message')
        return
      }
      let result
      try {
        result = await handle(endpoint, envelope.payload)
      } catch (error) {
        logger.error('处理 %s 失败：%s', endpoint, String(error))
        result = failure('selection-assistant/failed', error instanceof Error ? error.message : String(error))
      }
      res.writeHead(200, { 'content-type': 'application/json' })
      res.end(JSON.stringify({ type: 'server-response', rpcId: envelope.rpcId, result }))
    },
  }
  ctx.effect(() => ctx.webServer.register(route), 'selection-assistant: rpc route')

  // 启动/停止助手进程；插件卸载时回收。
  ctx.effect(() => {
    void manager.sync(helperSnapshot(current(), hostProcessName))
    return () => manager.dispose()
  }, 'selection-assistant: helper lifecycle')

  logger.info('划词助手已加载（数据目录 %s）', dataDir)
}

// 供自测脚本使用（不影响插件加载）。
export const __test = { normalizeSettings, defaultSettings, buildPrompt, helperSnapshot }
