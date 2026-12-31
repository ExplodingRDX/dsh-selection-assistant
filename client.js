/*
 * 划词助手（Selection Assistant）— DSH 客户端半（浏览器半）。
 *
 * 单文件、懒加载 CJS 工厂、无构建步骤。职责：
 *   1. 「划词助手」设置页（settings.section + settings.section.icon）；
 *   2. 引用桥：把原生工具栏的「引用」结果插入当前会话输入框（conversation.composer.dock）；
 *   3. 接收 Host 推送事件（shell.overlay 上的全局监听宿主，渲染 null）。
 *
 * 约束：只用 CSS 变量（token）；不 require 任何 DSH Client 包；所有监听器 / 定时器 / 样式
 * 都在 ctx.effect 或 React effect 的 cleanup 里释放；样式随设置页组件卸载而移除。
 */
window.__ModuleLoader__.load({
  id: '@local/selection-assistant',
  factory(require) {
    const React = require('react')
    const h = React.createElement
    const { useCallback, useEffect, useId, useLayoutEffect, useMemo, useReducer, useRef, useState } = React

    /* ───────────────────────── 常量 ───────────────────────── */

    const CHANNEL = '/selection-assistant'
    const NS = 'selection-assistant'
    const SECTION_ID = 'selection-assistant'
    const SECTION_ORDER = 80

    const MAX_CUSTOM_ACTIONS = 10
    const MAX_ENABLED_ACTIONS = 8
    const MAX_NAME_LENGTH = 16
    const MIN_OPACITY = 20
    const MAX_OPACITY = 100
    const POLL_INTERVAL_MS = 400
    const STREAM_RELEASE_GRACE_MS = 3000
    const PENDING_QUOTE_KEY = 'dsh.selection-assistant.pending-quote'
    const PENDING_QUOTE_TTL_MS = 120000
    /** 引用被输入框拒绝后的重试：放回 pending，500ms 后再试一次，最多 5 次。 */
    const QUOTE_RETRY_DELAY_MS = 500
    const QUOTE_RETRY_MAX = 5

    const TRIGGER_MODES = ['selected', 'ctrlkey', 'shortcut']
    const FILTER_MODES = ['default', 'whitelist', 'blacklist']
    const ACTION_KINDS = ['ai', 'search', 'copy', 'quote']
    const DEFAULT_ICON_KEYS = [
      'translate', 'explain', 'summary', 'search', 'copy', 'refine', 'quote',
      'star', 'bolt', 'globe', 'code', 'pen', 'book', 'chat',
    ]
    /** 契约里的固定预设；Host 的 defaults.searchEngines 非空时优先用它。 */
    const PRESET_ENGINES = [
      { name: 'Google', url: 'https://www.google.com/search?q={{queryString}}' },
      { name: 'Baidu', url: 'https://www.baidu.com/s?wd={{queryString}}' },
      { name: 'Bing', url: 'https://www.bing.com/search?q={{queryString}}' },
    ]
    const TEST_QUERY = 'cherry studio'
    /** 「回复语言」下拉的选项；与 Host 的 replyLanguage 字段一一对应。 */
    const REPLY_LANGUAGES = ['简体中文', 'English', '日本語', '한국어', 'Français', 'Deutsch', 'Español', 'Русский']
    /** 原生助手 ShortcutParser 支持的主键；录制器只接受这些键，避免录完静默失效。 */
    const SHORTCUT_MAIN_KEY = /^(?:[A-Z0-9]|Space|Enter|F(?:[1-9]|1[0-2]))$/
    const FOCUSABLE_SELECTOR = [
      'button:not([disabled])', 'a[href]', 'input:not([disabled])', 'select:not([disabled])',
      'textarea:not([disabled])', '[tabindex]:not([tabindex="-1"])',
    ].join(',')

    /* ───────────────────────── 本地化字典 ───────────────────────── */

    const ZH = {
      'nav.label': '划词助手',
      'page.loading': '正在加载设置…',
      'page.loadFailed': '加载设置失败',
      'page.retry': '重试',
      'page.unsaved': '有未保存的修改',
      'page.save': '保存',
      'page.revert': '还原',
      'page.saveFailed': '保存失败',
      'page.remoteChanged': '设置已在别处更新；当前未保存的修改仍会覆盖它。',
      'page.dismiss': '知道了',
      'error.noConnection': '无法连接到 Host',
      'enable.title': '启用',
      'enable.label': '启用划词助手',
      'enable.hint': '选中文字后弹出工具栏，可一键翻译、解释、总结、搜索、复制；「引用」需在下方「功能」中启用。',
      'enable.unsupported': '当前平台不支持划词助手（仅支持 Windows）。',
      'enable.previewHint': '启用后，选中文字时会显示如下工具栏：',
      'enable.privacyHint': '划词助手会全局监听鼠标和键盘来判断选中手势；读取不到选区时会模拟 Ctrl+C 并恢复剪贴板；选中的文字会发送给你配置的模型。',
      'status.title': '助手异常',
      'status.busy': '正在编译或启动助手…',
      'status.restart': '重启助手',
      'status.restarting': '正在重启…',
      'status.restartFailed': '重启失败',
      'status.version': '版本 {version}',
      'status.compiled': '已编译',
      'status.notCompiled': '未编译',
      'status.running': '运行中',
      'status.notRunning': '未运行',
      'toolbar.title': '工具栏',
      'toolbar.test': '测试',
      'toolbar.test.sample': '划词助手测试文本',
      'toolbar.test.disabled': '请先打开「启用」开关',
      'toolbar.test.ok': '已在窗口附近弹出工具栏。',
      'toolbar.test.failed': '测试失败',
      'toolbar.trigger': '取词方式',
      'toolbar.trigger.selected': '划词',
      'toolbar.trigger.ctrlkey': 'Ctrl 键',
      'toolbar.trigger.shortcut': '快捷键',
      'toolbar.trigger.ctrlkeyHint': '选中文字后长按 Ctrl 约 0.35 秒',
      'toolbar.trigger.shortcutHint': '选中文字后 5 秒内按下下方设置的快捷键呼出工具栏',
      'toolbar.shortcut.unset': '尚未设置快捷键，请点击下方按钮录制。',
      'toolbar.shortcut.record': '录制快捷键',
      'toolbar.shortcut.recording': '请按下组合键，Esc 取消',
      'toolbar.shortcut.placeholder': '点击后按下组合键',
      'toolbar.shortcut.clear': '清空',
      'toolbar.shortcut.needModifier': '需要包含 Ctrl / Alt / Shift 之一',
      'toolbar.shortcut.unsupported': '暂不支持该按键',
      'toolbar.compact': '紧凑模式',
      'toolbar.compactHint': '只显示图标，不显示文字',
      'toolbar.preview': '工具栏预览',
      'toolbar.preview.label': '工具栏静态预览',
      'toolbar.preview.empty': '没有已启用的动作',
      'window.title': '功能窗口',
      'window.follow': '跟随工具栏',
      'window.followHint': '功能窗口贴着工具栏出现',
      'window.rememberSize': '记住大小',
      'window.rememberSizeHint': '下次沿用上次拖动后的尺寸',
      'window.autoClose': '自动关闭',
      'window.autoCloseHint': '窗口未置顶且失去焦点时自动关闭',
      'window.autoPin': '自动置顶',
      'window.autoPinHint': '功能窗口始终保持在最前',
      'window.opacity': '透明度',
      'actions.title': '功能',
      'actions.reset': '重置',
      'actions.reset.title': '重置功能列表',
      'actions.reset.body': '将恢复默认动作列表（顺序、启停和提示词），并删除所有自定义动作。其它设置保持不变。此操作无法撤销。',
      'actions.add': '添加自定义',
      'actions.limit.custom': '自定义动作已达上限（{max} 个）',
      'actions.limit.enabled': '已启用动作已达上限（{max} 个）',
      'actions.model': '模型',
      'actions.model.follow': '跟随默认',
      'actions.model.hint': '所有会调用模型的动作（翻译、解释、总结、优化和自定义动作）统一使用这个模型。',
      'actions.model.followValue': '跟随默认（{model}）',
      'actions.effort': '思考强度',
      'actions.effort.hint': '「模型默认」使用所选模型的默认思考强度。',
      'actions.effort.followHint': '模型选「跟随默认」时，思考强度也跟随全局默认对话模型。',
      'actions.effort.follow': '跟随全局默认',
      'actions.effort.followValue': '跟随全局默认（{effort}）',
      'actions.effort.loading': '正在读取…',
      'actions.effort.default': '模型默认',
      'actions.enabled': '已启用',
      'actions.disabled': '暂存区（停用）',
      'actions.moveUp': '上移',
      'actions.moveDown': '下移',
      'actions.enable': '启用',
      'actions.disable': '停用',
      'actions.edit': '编辑',
      'actions.delete': '删除',
      'actions.delete.title': '删除动作',
      'actions.delete.body': '确定删除「{name}」？此操作无法撤销。',
      'actions.engine': '搜索引擎',
      'actions.engine.unset': '未设置',
      'actions.lastEnabled': '至少保留 1 个已启用动作',
      'actions.dragHint': '拖拽排序，或使用右侧按钮',
      'actions.empty.enabled': '暂无已启用动作',
      'actions.empty.disabled': '暂无停用动作',
      'actions.custom': '自定义',
      'dialog.add.title': '添加自定义动作',
      'dialog.edit.title': '编辑动作',
      'dialog.name': '名称',
      'dialog.name.hint': '最多 {max} 个字符',
      'dialog.name.required': '请输入名称',
      'dialog.name.tooLong': '名称不能超过 {max} 个字符',
      'dialog.icon': '图标',
      'dialog.prompt': '提示词',
      'dialog.prompt.hint': '可用 {{text}} 表示选中的文字；留空则直接把选中的文字发给模型。',
      'dialog.prompt.builtinHint': '内置动作留空即使用默认提示词。',
      'dialog.cancel': '取消',
      'dialog.confirm': '保存',
      'dialog.close': '关闭',
      'engine.title': '搜索引擎',
      'engine.preset': '预设',
      'engine.name': '名称',
      'engine.url': 'URL 模板',
      'engine.url.hint': '必须以 http:// 或 https:// 开头，并包含 {{queryString}}',
      'engine.url.invalid': 'URL 需以 http:// 或 https:// 开头',
      'engine.url.missingQuery': 'URL 需包含 {{queryString}}',
      'engine.test': '测试',
      'engine.save': '保存',
      'advanced.title': '高级',
      'advanced.filterMode': '应用筛选模式',
      'advanced.filterModeHint': '终端类应用始终不取词；「划词」模式下资源管理器、Excel、PowerPoint、截图工具等默认不取词，改用 Ctrl 键或快捷键模式可解除。',
      'advanced.filter.default': '默认',
      'advanced.filter.whitelist': '白名单',
      'advanced.filter.blacklist': '黑名单',
      'advanced.filterList': '应用筛选列表',
      'advanced.filterList.count': '已设置 {count} 个应用',
      'advanced.filterList.empty': '未设置',
      'advanced.edit': '编辑',
      'advanced.dialog.title': '应用筛选列表',
      'advanced.dialog.hint': '每行一个应用；Windows 填写可执行文件名，例如 chrome.exe。',
      'advanced.replyLanguage': '回复语言',
      'advanced.replyLanguageHint': '翻译、解释、总结等 AI 动作的回复语言',
    }

    const EN = {
      'nav.label': 'Selection Assistant',
      'page.loading': 'Loading settings…',
      'page.loadFailed': 'Failed to load settings',
      'page.retry': 'Retry',
      'page.unsaved': 'Unsaved changes',
      'page.save': 'Save',
      'page.revert': 'Revert',
      'page.saveFailed': 'Save failed',
      'page.remoteChanged': 'Settings were updated elsewhere; your unsaved changes will still overwrite them.',
      'page.dismiss': 'Got it',
      'error.noConnection': 'Cannot reach the Host',
      'enable.title': 'Enable',
      'enable.label': 'Enable Selection Assistant',
      'enable.hint': 'A toolbar pops up on selection to translate, explain, summarize, search, or copy; enable Quote under Actions below to quote the selection into the current conversation.',
      'enable.unsupported': 'This platform is not supported (Windows only).',
      'enable.previewHint': 'When enabled, this toolbar appears on selection:',
      'enable.privacyHint': 'The helper watches mouse and keyboard input system-wide to detect selection gestures, simulates Ctrl+C and then restores the clipboard when it cannot read the selection, and sends the selected text to the model you configured.',
      'status.title': 'Helper error',
      'status.busy': 'Compiling or starting the helper…',
      'status.restart': 'Restart helper',
      'status.restarting': 'Restarting…',
      'status.restartFailed': 'Restart failed',
      'status.version': 'Version {version}',
      'status.compiled': 'Compiled',
      'status.notCompiled': 'Not compiled',
      'status.running': 'Running',
      'status.notRunning': 'Not running',
      'toolbar.title': 'Toolbar',
      'toolbar.test': 'Test',
      'toolbar.test.sample': 'Selection Assistant test text',
      'toolbar.test.disabled': 'Turn on the Enable switch first',
      'toolbar.test.ok': 'Toolbar shown near the window.',
      'toolbar.test.failed': 'Test failed',
      'toolbar.trigger': 'Trigger',
      'toolbar.trigger.selected': 'Select',
      'toolbar.trigger.ctrlkey': 'Ctrl key',
      'toolbar.trigger.shortcut': 'Shortcut',
      'toolbar.trigger.ctrlkeyHint': 'Hold Ctrl for about 0.35 seconds after selecting text',
      'toolbar.trigger.shortcutHint': 'Press the shortcut below within 5 seconds of selecting text',
      'toolbar.shortcut.unset': 'No shortcut set yet. Click the button below to record one.',
      'toolbar.shortcut.record': 'Record shortcut',
      'toolbar.shortcut.recording': 'Press a key combination, Esc to cancel',
      'toolbar.shortcut.placeholder': 'Click, then press a combination',
      'toolbar.shortcut.clear': 'Clear',
      'toolbar.shortcut.needModifier': 'Include at least one of Ctrl / Alt / Shift',
      'toolbar.shortcut.unsupported': 'This key is not supported yet',
      'toolbar.compact': 'Compact mode',
      'toolbar.compactHint': 'Show icons only, without labels',
      'toolbar.preview': 'Toolbar preview',
      'toolbar.preview.label': 'Static toolbar preview',
      'toolbar.preview.empty': 'No enabled actions',
      'window.title': 'Action window',
      'window.follow': 'Follow toolbar',
      'window.followHint': 'Open the action window next to the toolbar',
      'window.rememberSize': 'Remember size',
      'window.rememberSizeHint': 'Reuse the size from the last drag',
      'window.autoClose': 'Auto close',
      'window.autoCloseHint': 'Close the action window when it loses focus while unpinned',
      'window.autoPin': 'Auto pin',
      'window.autoPinHint': 'Keep the action window on top',
      'window.opacity': 'Opacity',
      'actions.title': 'Actions',
      'actions.reset': 'Reset',
      'actions.reset.title': 'Reset actions',
      'actions.reset.body': 'The default action list (order, enabled state, and prompts) will be restored and all custom actions will be deleted. Other settings are kept. This cannot be undone.',
      'actions.add': 'Add custom',
      'actions.limit.custom': 'Custom action limit reached ({max})',
      'actions.limit.enabled': 'Enabled action limit reached ({max})',
      'actions.model': 'Model',
      'actions.model.follow': 'Follow default',
      'actions.model.hint': 'Every action that calls a model (Translate, Explain, Summarize, Refine and custom actions) uses this model.',
      'actions.model.followValue': 'Follow default ({model})',
      'actions.effort': 'Reasoning effort',
      'actions.effort.hint': '"Model default" uses the selected model\'s default reasoning effort.',
      'actions.effort.followHint': 'When the model follows the global default, its reasoning effort follows too.',
      'actions.effort.follow': 'Follows the global default',
      'actions.effort.followValue': 'Follows the global default ({effort})',
      'actions.effort.loading': 'Loading…',
      'actions.effort.default': 'Model default',
      'actions.enabled': 'Enabled',
      'actions.disabled': 'Staging (disabled)',
      'actions.moveUp': 'Move up',
      'actions.moveDown': 'Move down',
      'actions.enable': 'Enable',
      'actions.disable': 'Disable',
      'actions.edit': 'Edit',
      'actions.delete': 'Delete',
      'actions.delete.title': 'Delete action',
      'actions.delete.body': 'Delete “{name}”? This cannot be undone.',
      'actions.engine': 'Search engine',
      'actions.engine.unset': 'Not set',
      'actions.lastEnabled': 'Keep at least one enabled action',
      'actions.dragHint': 'Drag to reorder, or use the buttons on the right',
      'actions.empty.enabled': 'No enabled actions',
      'actions.empty.disabled': 'No disabled actions',
      'actions.custom': 'Custom',
      'dialog.add.title': 'Add custom action',
      'dialog.edit.title': 'Edit action',
      'dialog.name': 'Name',
      'dialog.name.hint': 'Up to {max} characters',
      'dialog.name.required': 'Name is required',
      'dialog.name.tooLong': 'Name must be {max} characters or fewer',
      'dialog.icon': 'Icon',
      'dialog.prompt': 'Prompt',
      'dialog.prompt.hint': 'Use {{text}} to place the selected text; leave empty to send the selected text to the model as is.',
      'dialog.prompt.builtinHint': 'Leave empty to use the built-in default prompt.',
      'dialog.cancel': 'Cancel',
      'dialog.confirm': 'Save',
      'dialog.close': 'Close',
      'engine.title': 'Search engine',
      'engine.preset': 'Presets',
      'engine.name': 'Name',
      'engine.url': 'URL template',
      'engine.url.hint': 'Must start with http:// or https:// and contain {{queryString}}',
      'engine.url.invalid': 'URL must start with http:// or https://',
      'engine.url.missingQuery': 'URL must contain {{queryString}}',
      'engine.test': 'Test',
      'engine.save': 'Save',
      'advanced.title': 'Advanced',
      'advanced.filterMode': 'App filter mode',
      'advanced.filterModeHint': 'Terminals never trigger the toolbar. In Select mode, File Explorer, Excel, PowerPoint, screenshot tools and similar apps are skipped by default; switch to the Ctrl key or Shortcut trigger to include them.',
      'advanced.filter.default': 'Default',
      'advanced.filter.whitelist': 'Whitelist',
      'advanced.filter.blacklist': 'Blacklist',
      'advanced.filterList': 'App filter list',
      'advanced.filterList.count': '{count} apps configured',
      'advanced.filterList.empty': 'Not set',
      'advanced.edit': 'Edit',
      'advanced.dialog.title': 'App filter list',
      'advanced.dialog.hint': 'One app per line; on Windows use the executable file name, e.g. chrome.exe.',
      'advanced.replyLanguage': 'Reply language',
      'advanced.replyLanguageHint': 'Language used by AI actions such as Translate, Explain and Summarize',
    }

    /* ───────────────────────── 内联图标（16px 线性） ───────────────────────── */

    const ICON_PATHS = {
      translate: [
        'M2.5 4h6.5', 'M5.75 2.2v1.8', 'M3.4 4c.3 2.5 1.9 4.6 4.2 5.9', 'M8.1 4c-.4 2.3-1.9 4.4-4.3 5.8',
        'M9.6 13.8l2.3-5.6 2.3 5.6', 'M10.5 11.6h3.1',
      ],
      explain: [
        'M8 2.2a4 4 0 0 0-2.4 7.2c.5.4.8 1 .8 1.6v.4h3.2V11c0-.6.3-1.2.8-1.6A4 4 0 0 0 8 2.2z',
        'M6.4 13.2h3.2', 'M7.1 14.6h1.8',
      ],
      summary: ['M2.5 4h11', 'M2.5 8h11', 'M2.5 12h6.5'],
      search: ['M7.2 2.4a4.8 4.8 0 1 0 0 9.6a4.8 4.8 0 0 0 0-9.6z', 'M10.7 10.7l3 3'],
      copy: [
        'M5.5 5.5h7a1 1 0 0 1 1 1v7a1 1 0 0 1-1 1h-7a1 1 0 0 1-1-1v-7a1 1 0 0 1 1-1z',
        'M3.5 10.5h-.5a1 1 0 0 1-1-1v-7a1 1 0 0 1 1-1h7a1 1 0 0 1 1 1v.5',
      ],
      refine: ['M11.6 2.6l1.8 1.8-8 8-2.4.6.6-2.4 8-8z', 'M10.2 4l1.8 1.8', 'M2.5 14h11'],
      quote: [
        'M6.4 5.6C4.9 5.6 3.8 6.7 3.8 8c0 1.2.9 2.1 2 2.1.3 0 .5 0 .8-.1-.2 1.2-1 2.2-2.1 2.7',
        'M12.4 5.6c-1.5 0-2.6 1.1-2.6 2.4 0 1.2.9 2.1 2 2.1.3 0 .5 0 .8-.1-.2 1.2-1 2.2-2.1 2.7',
      ],
      star: ['M8 2.2l1.8 3.7 4 .6-2.9 2.8.7 4L8 11.4 4.4 13.3l.7-4L2.2 6.5l4-.6z'],
      bolt: ['M9.2 1.8L3.8 9h3.6l-.6 5.2L12.2 7H8.6z'],
      globe: [
        'M8 2a6 6 0 1 0 0 12A6 6 0 0 0 8 2z', 'M2 8h12',
        'M8 2c1.8 1.7 2.7 3.8 2.7 6S9.8 12.3 8 14c-1.8-1.7-2.7-3.8-2.7-6S6.2 3.7 8 2z',
      ],
      code: ['M5.6 4.6L2.2 8l3.4 3.4', 'M10.4 4.6L13.8 8l-3.4 3.4', 'M9.2 2.6L6.8 13.4'],
      pen: ['M8 2l3.4 6.4-1.7 4.6H6.3L4.6 8.4 8 2z', 'M8 6.4V13', 'M6.3 13h3.4'],
      book: [
        'M2.5 3.5h3.6c.9 0 1.6.7 1.6 1.6v8c-.3-.5-.9-.8-1.6-.8H2.5z',
        'M13.5 3.5H9.9c-.9 0-1.6.7-1.6 1.6v8c.3-.5.9-.8 1.6-.8h3.6z',
      ],
      chat: ['M3 3.5h10a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1H7.6L4.2 14v-2.5H3a1 1 0 0 1-1-1v-6a1 1 0 0 1 1-1z'],
      fallback: ['M8 3.5a4.5 4.5 0 1 0 0 9a4.5 4.5 0 0 0 0-9z'],
      /* 界面自身用到的图标（不属于动作图标集） */
      gear: [
        'M8 5.6a2.4 2.4 0 1 0 0 4.8a2.4 2.4 0 0 0 0-4.8z',
        'M8 1.8v1.6M8 12.6v1.6M1.8 8h1.6M12.6 8h1.6',
        'M3.6 3.6l1.1 1.1M11.3 11.3l1.1 1.1M3.6 12.4l1.1-1.1M11.3 4.7l1.1-1.1',
      ],
      up: ['M8 12.5v-9', 'M4 7.5l4-4 4 4'],
      down: ['M8 3.5v9', 'M4 8.5l4 4 4-4'],
      edit: ['M11.6 2.6l1.8 1.8-8 8-2.4.6.6-2.4 8-8z'],
      trash: ['M3 4.5h10', 'M6.5 4.5V3h3v1.5', 'M4.5 4.5l.6 8.5h5.8l.6-8.5'],
      close: ['M4 4l8 8', 'M12 4l-8 8'],
      plus: ['M8 3v10', 'M3 8h10'],
      refresh: ['M13 8a5 5 0 1 1-1.5-3.6', 'M13 3v2.4h-2.4'],
      warning: ['M8 2.2l6 10.6H2z', 'M8 6.4v3.2', 'M8 11.2v.4'],
      handle: ['M6 3.8v.4', 'M6 7.8v.4', 'M6 11.8v.4', 'M10 3.8v.4', 'M10 7.8v.4', 'M10 11.8v.4'],
    }

    function Icon({ name, size = 16, className }) {
      const paths = ICON_PATHS[name] || ICON_PATHS.fallback
      return h('svg', {
        className,
        width: size,
        height: size,
        viewBox: '0 0 16 16',
        fill: 'none',
        stroke: 'currentColor',
        strokeWidth: 1.5,
        strokeLinecap: 'round',
        strokeLinejoin: 'round',
        'aria-hidden': 'true',
        focusable: 'false',
      }, paths.map((d, index) => h('path', { key: index, d })))
    }

    /** 设置页导航图标：虚线选区 + 指针。 */
    function SectionIcon({ size }) {
      const edge = typeof size === 'number' && size > 0 ? size : 16
      return h('svg', {
        width: edge,
        height: edge,
        viewBox: '0 0 16 16',
        fill: 'none',
        stroke: 'currentColor',
        strokeWidth: 1.5,
        strokeLinecap: 'round',
        strokeLinejoin: 'round',
        'aria-hidden': 'true',
        focusable: 'false',
      },
      h('rect', { x: 2.5, y: 3, width: 11, height: 8.5, rx: 1.5, strokeDasharray: '2 1.6' }),
      h('path', { d: 'M5 6.2h6M5 8.6h3.4' }),
      h('path', { d: 'M10.6 9.6l3.2 1.2-1.3.9-.5 1.5z', fill: 'currentColor', stroke: 'none' }))
    }

    /* ───────────────────────── 模块级运行时状态 ───────────────────────── */

    /** apply() 里捕获的 ctx；组件只拿 props，所以把需要的能力放在模块级。 */
    let ctxRef = null
    /** locale.bind(NS) 的结果；apply() 里赋值。 */
    let translate = (key) => key
    const t = (key, params) => translate(key, params)

    /** 全局事件总线：引用 / 状态 / 远端设置推送 / 连接代数。字段引用稳定，可直接给 uSES 用。 */
    const bus = {
      quote: null,
      /** 每收到一条引用事件加 1；设置页据此判断「设置打开期间来了新引用」。 */
      quoteSeq: 0,
      status: null,
      pushed: null,
      epoch: 0,
      listeners: new Set(),
      /** 已挂载的 session 作用域消费组件数量；0 表示当前没有打开的会话。 */
      consumers: 0,
    }

    function subscribeBus(listener) {
      bus.listeners.add(listener)
      return () => { bus.listeners.delete(listener) }
    }

    function notifyBus() {
      for (const listener of [...bus.listeners]) {
        try {
          listener()
        } catch (error) {
          console.error('[selection-assistant] listener crashed:', error)
        }
      }
    }

    const selectQuote = () => bus.quote
    const selectQuoteSeq = () => bus.quoteSeq
    const selectStatus = () => bus.status
    const selectPushed = () => bus.pushed
    const selectEpoch = () => bus.epoch

    const useBusSnapshot = typeof React.useSyncExternalStore === 'function'
      ? (selector) => React.useSyncExternalStore(subscribeBus, selector, selector)
      : (selector) => {
        const [value, setValue] = useState(selector)
        useEffect(() => {
          setValue(selector())
          return subscribeBus(() => { setValue(selector()) })
        }, [selector])
        return value
      }

    /* ───────────────────────── 工具函数 ───────────────────────── */

    function currentLocale() {
      try {
        const locale = ctxRef && (ctxRef.locale || ctxRef.get('locale'))
        const snapshot = locale && typeof locale.getSnapshot === 'function'
          ? locale.getSnapshot()
          : (locale && typeof locale.getLocale === 'function' ? locale.getLocale() : null)
        const id = snapshot && typeof snapshot.active === 'string' ? snapshot.active : ''
        return id || 'zh'
      } catch {
        return 'zh'
      }
    }

    function clamp(value, min, max) {
      if (!Number.isFinite(value)) return min
      return Math.min(max, Math.max(min, value))
    }

    function isVisible(element) {
      try {
        return element.getClientRects().length > 0
      } catch {
        return false
      }
    }

    /** 文本按码点计数，避免 emoji 之类被算成两个字符。 */
    function charLength(text) {
      return Array.from(String(text)).length
    }

    function sameSettings(a, b) {
      if (a === b) return true
      if (a === null || b === null || a === undefined || b === undefined) return false
      try {
        return JSON.stringify(a) === JSON.stringify(b)
      } catch {
        return false
      }
    }

    function normalizeAction(raw) {
      if (!raw || typeof raw !== 'object' || typeof raw.id !== 'string' || raw.id === '') return null
      const next = {
        ...raw,
        id: raw.id,
        name: typeof raw.name === 'string' ? raw.name : raw.id,
        icon: typeof raw.icon === 'string' ? raw.icon : 'star',
        kind: ACTION_KINDS.includes(raw.kind) ? raw.kind : 'ai',
        enabled: raw.enabled === true,
        builtIn: raw.builtIn === true,
      }
      if (typeof raw.prompt === 'string' && raw.prompt.trim() !== '') next.prompt = raw.prompt
      else delete next.prompt
      // 模型和思考强度是全局设置，动作上不再保留旧版本里的 model 字段。
      delete next.model
      return next
    }

    /** 补齐/纠正已知字段，保留 Host 可能新增的未知字段（整体覆盖写回时不丢键）。 */
    function normalizeSettings(raw) {
      const base = raw && typeof raw === 'object' ? { ...raw } : {}
      const bool = (value, fallback) => (typeof value === 'boolean' ? value : fallback)
      const str = (value, fallback) => (typeof value === 'string' ? value : fallback)
      const num = (value, fallback) => (typeof value === 'number' && Number.isFinite(value) ? value : fallback)
      return {
        ...base,
        version: num(base.version, 1),
        enabled: bool(base.enabled, false),
        triggerMode: TRIGGER_MODES.includes(base.triggerMode) ? base.triggerMode : 'selected',
        shortcut: str(base.shortcut, ''),
        compact: bool(base.compact, false),
        followToolbar: bool(base.followToolbar, false),
        rememberSize: bool(base.rememberSize, false),
        autoClose: bool(base.autoClose, false),
        autoPin: bool(base.autoPin, false),
        opacity: clamp(num(base.opacity, MAX_OPACITY), MIN_OPACITY, MAX_OPACITY),
        windowWidth: num(base.windowWidth, 0),
        windowHeight: num(base.windowHeight, 0),
        filterMode: FILTER_MODES.includes(base.filterMode) ? base.filterMode : 'default',
        filterList: Array.isArray(base.filterList) ? base.filterList.filter((item) => typeof item === 'string') : [],
        searchEngine: str(base.searchEngine, ''),
        replyLanguage: str(base.replyLanguage, ''),
        // 所有动作统一使用的模型；null 表示跟随全局默认对话模型。
        model: base.model && typeof base.model === 'object'
          && typeof base.model.provider === 'string' && typeof base.model.model === 'string'
          ? {
            provider: base.model.provider,
            model: base.model.model,
            ...(typeof base.model.reasoningEffort === 'string' && base.model.reasoningEffort !== '' ? { reasoningEffort: base.model.reasoningEffort } : {}),
          }
          : null,
        actions: Array.isArray(base.actions) ? base.actions.map(normalizeAction).filter(Boolean) : [],
      }
    }

    function parseEngine(value) {
      const text = typeof value === 'string' ? value : ''
      const cut = text.indexOf('|')
      if (cut < 0) return { name: text.trim(), url: '' }
      return { name: text.slice(0, cut).trim(), url: text.slice(cut + 1).trim() }
    }

    function validateEngine(name, url) {
      if (name.trim() === '') return t('dialog.name.required')
      if (charLength(name.trim()) > MAX_NAME_LENGTH) return t('dialog.name.tooLong', { max: MAX_NAME_LENGTH })
      if (!/^https?:\/\/.+/.test(url.trim())) return t('engine.url.invalid')
      if (!url.includes('{{queryString}}')) return t('engine.url.missingQuery')
      return ''
    }

    /* ───────────────────────── Host RPC ───────────────────────── */

    /** 统一调用：HTTP 层失败也收敛成 {ok:false,error}，页面永远拿得到可展示的 message。 */
    async function rpc(endpoint, payload) {
      try {
        const connection = ctxRef && ctxRef.get('connection')
        if (!connection || !connection.rpc || typeof connection.rpc.call !== 'function') {
          return { ok: false, error: { code: 'no-connection', message: t('error.noConnection'), details: {} } }
        }
        return await connection.rpc.call(CHANNEL, endpoint, payload)
      } catch (error) {
        const message = error && typeof error.message === 'string' ? error.message : String(error)
        return { ok: false, error: { code: 'transport', message, details: {} } }
      }
    }

    /* ───────────────────────── 事件轮询（短请求，不占用长连接） ───────────────────────── */

    const poll = { holders: 0, stopped: true, timer: 0, generation: 0, cursor: -1, epoch: null }

    function stopPolling() {
      poll.stopped = true
      // 让仍在运行的旧循环在下一次检查时退出，避免出现并发轮询。
      poll.generation += 1
      if (poll.timer !== 0) {
        clearTimeout(poll.timer)
        poll.timer = 0
      }
    }

    function acquirePolling() {
      poll.holders += 1
      if (poll.timer !== 0) {
        clearTimeout(poll.timer)
        poll.timer = 0
      }
      if (poll.stopped) {
        poll.stopped = false
        poll.generation += 1
        poll.cursor = -1
        poll.epoch = null
        void runPolling(poll.generation)
      }
    }

    function releasePolling() {
      poll.holders = Math.max(0, poll.holders - 1)
      if (poll.holders > 0 || poll.timer !== 0) return
      // 留一点宽限期：组件重挂载时不必重新对齐游标。
      poll.timer = setTimeout(() => {
        poll.timer = 0
        if (poll.holders > 0) return
        stopPolling()
      }, STREAM_RELEASE_GRACE_MS)
    }

    function waitPoll() {
      return new Promise((resolve) => {
        setTimeout(resolve, POLL_INTERVAL_MS)
      })
    }

    async function runPolling(generation) {
      let failures = 0
      while (!poll.stopped && poll.generation === generation) {
        try {
          const result = await rpc('events/poll', { cursor: poll.cursor })
          if (poll.stopped || poll.generation !== generation) return
          if (result.ok && result.value && typeof result.value === 'object') {
            failures = 0
            const value = result.value
            const cursor = typeof value.cursor === 'number' ? value.cursor : poll.cursor
            const epoch = typeof value.epoch === 'string' ? value.epoch : null
            if (poll.epoch === null || epoch === null || poll.epoch !== epoch) {
              // 首次轮询或 Host 已重启：只对齐游标，不回放旧事件。
              poll.epoch = epoch
              poll.cursor = cursor
            } else {
              poll.cursor = cursor
              for (const event of Array.isArray(value.events) ? value.events : []) handleEvent(event)
            }
          } else if (!result.ok) {
            failures += 1
            console.warn('[selection-assistant] event poll failed:', result.error)
            reportPollFailure(failures, result.error)
          }
        } catch (error) {
          failures += 1
          console.warn('[selection-assistant] event poll threw:', error)
          reportPollFailure(failures, error)
        }
        if (poll.stopped || poll.generation !== generation) return
        await waitPoll()
      }
    }

    /** 连续失败时向 Host 上报一次，避免每秒刷日志。 */
    function reportPollFailure(count, error) {
      if (count !== 3) return
      const message = error && typeof error.message === 'string' ? error.message : String(error)
      void rpc('client/log', { message: `event poll failed 3 times: ${message}` })
    }

    function handleEvent(event) {
      if (!event || typeof event !== 'object') return
      if (event.type === 'quote') {
        if (typeof event.text !== 'string' || event.text.trim() === '') return
        // 新引用到来：重置上一条引用的重试计数，让这一条有自己的 5 次机会。
        quoteRetry.count = 0
        publishQuote(event.text)
        ensureSessionForQuote()
        return
      }
      if (event.type === 'status' && event.status && typeof event.status === 'object') {
        bus.status = event.status
        notifyBus()
        return
      }
      if (event.type === 'settings' && event.settings && typeof event.settings === 'object') {
        bus.pushed = {
          settings: normalizeSettings(event.settings),
          revision: typeof event.revision === 'number' ? event.revision : -1,
        }
        notifyBus()
      }
    }

    /* ───────────────────────── 引用桥 ───────────────────────── */

    function restorePendingQuote() {
      try {
        const raw = sessionStorage.getItem(PENDING_QUOTE_KEY)
        if (raw === null) return
        const parsed = JSON.parse(raw)
        const fresh = parsed && typeof parsed.text === 'string' && typeof parsed.at === 'number'
          && Date.now() - parsed.at < PENDING_QUOTE_TTL_MS
        if (fresh) bus.quote = parsed.text
        else sessionStorage.removeItem(PENDING_QUOTE_KEY)
      } catch { /* sessionStorage 不可用时忽略 */ }
    }

    function persistPendingQuote() {
      try {
        if (bus.quote === null) sessionStorage.removeItem(PENDING_QUOTE_KEY)
        else sessionStorage.setItem(PENDING_QUOTE_KEY, JSON.stringify({ text: bus.quote, at: Date.now() }))
      } catch { /* 忽略 */ }
    }

    function publishQuote(text) {
      bus.quote = text
      bus.quoteSeq += 1
      persistPendingQuote()
      notifyBus()
    }

    function takePendingQuote() {
      const text = bus.quote
      if (text === null) return null
      bus.quote = null
      persistPendingQuote()
      return text
    }

    /** 插入被拒绝时把引用放回 pending（内存 + sessionStorage），绝不改动用户草稿。 */
    function requeuePendingQuote(text) {
      bus.quote = text
      persistPendingQuote()
    }

    const quoteRetry = { count: 0, timer: 0 }

    function clearQuoteRetry() {
      if (quoteRetry.timer !== 0) {
        clearTimeout(quoteRetry.timer)
        quoteRetry.timer = 0
      }
      quoteRetry.count = 0
    }

    /** 500ms 后重新通知总线，让消费组件再试一次；最多 QUOTE_RETRY_MAX 次。 */
    function scheduleQuoteRetry() {
      if (quoteRetry.count >= QUOTE_RETRY_MAX) return
      quoteRetry.count += 1
      if (quoteRetry.timer !== 0) clearTimeout(quoteRetry.timer)
      quoteRetry.timer = setTimeout(() => {
        quoteRetry.timer = 0
        notifyBus()
      }, QUOTE_RETRY_DELAY_MS)
    }

    /** 没有打开的会话时新建一个，随后挂载的 dock 组件会消费挂起的引用。 */
    function ensureSessionForQuote() {
      if (bus.consumers > 0) return
      try {
        const workspace = ctxRef && ctxRef.get('uiWorkspace')
        if (workspace && typeof workspace.startSession === 'function') workspace.startSession()
      } catch (error) {
        console.warn('[selection-assistant] startSession failed:', error)
      }
    }

    function focusComposer() {
      try {
        let target = null
        for (const node of document.querySelectorAll('[data-composer-input]')) {
          if (isVisible(node)) target = node
        }
        if (target && typeof target.focus === 'function') target.focus()
      } catch { /* 找不到可聚焦元素就放弃 */ }
    }

    /** 把引用插入输入框；被拒绝或抛错时返回 false，且绝不改动用户草稿。 */
    function insertQuoteInto(actions, text) {
      let accepted = false
      try {
        accepted = actions.insertQuote(text) === true
      } catch {
        accepted = false
      }
      if (!accepted) return false
      try {
        actions.persistDraft()
      } catch { /* 忽略 */ }
      focusComposer()
      return true
    }

    /** shell.overlay：全局事件监听宿主，渲染 null。 */
    function EventBridge() {
      useEffect(() => {
        acquirePolling()
        return () => { releasePolling() }
      }, [])
      return null
    }

    /** conversation.composer.dock：消费挂起的引用，渲染 null。 */
    function QuoteBridge(props) {
      const actions = props && props.inputActions
      useEffect(() => {
        // 即使拿不到 inputActions 也算一个消费者：否则每条引用都会去新建会话。
        bus.consumers += 1
        const usable = Boolean(actions) && typeof actions.insertQuote === 'function'
        if (!usable) {
          console.warn('[selection-assistant] inputActions.insertQuote unavailable; quote kept pending')
        }
        const consume = () => {
          if (!usable) return
          const text = takePendingQuote()
          if (text === null) return
          if (insertQuoteInto(actions, text)) {
            quoteRetry.count = 0
            return
          }
          // 输入框暂时拒绝（提交中、被阻塞等）：放回 pending 稍后重试，不覆盖草稿。
          requeuePendingQuote(text)
          scheduleQuoteRetry()
        }
        const off = subscribeBus(consume)
        consume()
        return () => {
          off()
          bus.consumers = Math.max(0, bus.consumers - 1)
        }
      }, [actions])
      return null
    }

    /* ───────────────────────── 样式（随设置页卸载而移除） ───────────────────────── */

    const CSS = `
.sa-page{display:flex;flex-direction:column;gap:16px;min-width:0;padding:4px 0 32px;color:var(--dsw-alias-label-primary);font-family:var(--dsw-font-family);font-size:14px;line-height:20px}
.sa-page *,.sa-page *::before,.sa-page *::after{box-sizing:border-box}
.sa-card{display:flex;flex-direction:column;min-width:0;padding:4px 16px 8px;border:.5px solid var(--dsw-alias-settings-card-stroke);border-radius:var(--dsw-radius-xl);background:var(--dsw-alias-settings-card-fill)}
.sa-card-head{display:flex;flex-wrap:wrap;align-items:center;gap:8px;padding:14px 0 6px}
.sa-card-title{margin:0;font-size:14px;font-weight:500;line-height:20px}
.sa-card-tools{display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin-left:auto}
.sa-row{display:flex;flex-wrap:wrap;align-items:center;gap:8px 12px;min-width:0;padding:12px 0;border-top:.5px solid var(--dsw-alias-border-l2)}
.sa-row-main{flex:1 1 180px;min-width:0}
.sa-row-label{font-size:13px;font-weight:500;line-height:18px;overflow-wrap:anywhere}
.sa-row-hint{margin-top:2px;font-size:12px;line-height:18px;color:var(--dsw-alias-label-tertiary);overflow-wrap:anywhere}
.sa-row-control{display:flex;flex-wrap:wrap;align-items:center;gap:8px;min-width:0}
.sa-hint{margin:0;font-size:12px;line-height:18px;color:var(--dsw-alias-label-tertiary);overflow-wrap:anywhere}
.sa-note{display:flex;flex-wrap:wrap;align-items:center;gap:8px;padding:10px 12px;border-radius:var(--dsw-radius-md);background:var(--dsw-alias-bg-module-platform);font-size:12px;line-height:18px}
.sa-note[data-tone="error"]{color:var(--dsw-alias-state-error-primary)}
.sa-note[data-tone="ok"]{color:var(--dsw-alias-state-success-primary)}
.sa-note[data-tone="info"]{color:var(--dsw-alias-label-secondary)}
.sa-note-text{flex:1 1 160px;min-width:0;overflow-wrap:anywhere}
.sa-error-card{display:flex;flex-wrap:wrap;align-items:center;gap:8px 12px;padding:12px 16px;border:.5px solid var(--dsw-alias-state-error-primary);border-radius:var(--dsw-radius-xl);background:var(--dsw-alias-settings-card-fill)}
.sa-error-body{flex:1 1 200px;min-width:0}
.sa-error-title{font-size:13px;font-weight:500;line-height:18px;color:var(--dsw-alias-state-error-primary)}
.sa-error-text{margin-top:2px;font-size:12px;line-height:18px;color:var(--dsw-alias-label-secondary);overflow-wrap:anywhere;white-space:pre-wrap}
.sa-btn{display:inline-flex;align-items:center;justify-content:center;gap:6px;height:30px;padding:0 12px;border:.5px solid var(--dsw-alias-border-l4);border-radius:var(--dsw-radius-sm);background:var(--dsw-alias-button-floating-fill);color:var(--dsw-alias-label-primary);font:inherit;font-size:13px;line-height:18px;white-space:nowrap;cursor:pointer}
.sa-btn:disabled{color:var(--dsw-alias-label-tertiary);cursor:default}
.sa-btn-primary{border-color:transparent;background:var(--dsw-alias-button-primary-fill);color:var(--dsw-alias-label-primary-foreground)}
.sa-btn-danger{color:var(--dsw-alias-state-error-primary)}
.sa-btn-icon{width:28px;height:28px;padding:0}
@media (hover:hover){.sa-btn:hover:not(:disabled){background:var(--dsw-alias-interactive-bg-hover)}.sa-btn-primary:hover:not(:disabled){background:var(--dsw-alias-button-primary-hover)}}
.sa-switch{position:relative;flex:none;width:36px;height:20px;padding:0;border:0;border-radius:999px;background:var(--dsw-alias-state-idle-primary);cursor:pointer;transition:background var(--ds-transition-duration) var(--ds-ease-in-out)}
.sa-switch[aria-checked="true"]{background:var(--dsw-alias-state-business-primary)}
.sa-switch:disabled{opacity:.5;cursor:default}
.sa-switch-thumb{position:absolute;top:2px;left:2px;width:16px;height:16px;border-radius:50%;background:var(--dsw-alias-switch-thumb);transition:transform var(--ds-transition-duration) var(--ds-ease-in-out)}
.sa-switch[aria-checked="true"] .sa-switch-thumb{transform:translateX(16px)}
.sa-radios{display:flex;flex-wrap:wrap;gap:8px 16px;min-width:0}
.sa-radio{display:inline-flex;align-items:center;gap:6px;font-size:13px;line-height:18px;cursor:pointer}
.sa-radio input{margin:0;accent-color:var(--dsw-alias-state-business-primary)}
.sa-radio[data-disabled="true"]{color:var(--dsw-alias-label-tertiary);cursor:default}
.sa-field{display:flex;flex-direction:column;gap:6px;min-width:0}
.sa-field-label{font-size:13px;font-weight:500;line-height:18px}
.sa-input,.sa-textarea,.sa-select{width:100%;min-width:0;padding:6px 10px;border:.5px solid var(--dsw-alias-border-l4);border-radius:var(--dsw-radius-sm);background:var(--dsw-alias-bg-layer-1);color:var(--dsw-alias-label-primary);font:inherit;font-size:13px;line-height:18px}
.sa-textarea{min-height:96px;resize:vertical}
.sa-select-inline{width:auto;min-width:168px}
.sa-input:disabled,.sa-textarea:disabled,.sa-select:disabled{color:var(--dsw-alias-label-tertiary)}
.sa-input:focus-visible,.sa-textarea:focus-visible,.sa-select:focus-visible{border-color:var(--dsw-alias-state-business-primary)}
.sa-range{display:flex;align-items:center;gap:8px;min-width:0}
.sa-range input{flex:1 1 120px;min-width:0;accent-color:var(--dsw-alias-state-business-primary)}
.sa-range-value{flex:none;min-width:40px;font-size:13px;line-height:18px;text-align:right;color:var(--dsw-alias-label-secondary)}
.sa-recorder{display:inline-flex;align-items:center;gap:6px;min-width:0;max-width:100%;height:30px;padding:0 10px;border:.5px dashed var(--dsw-alias-border-l4);border-radius:var(--dsw-radius-sm);background:var(--dsw-alias-bg-layer-1);color:var(--dsw-alias-label-primary);font:inherit;font-size:13px;cursor:pointer}
.sa-recorder[data-recording="true"]{border-style:solid;border-color:var(--dsw-alias-state-business-primary)}
.sa-recorder:disabled{color:var(--dsw-alias-label-tertiary);cursor:default}
.sa-recorder-text{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.sa-tag{display:inline-flex;align-items:center;max-width:100%;padding:1px 6px;border-radius:var(--dsw-radius-xs);background:var(--dsw-alias-bg-module-platform);color:var(--dsw-alias-label-tertiary);font-size:11px;line-height:16px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.sa-list{display:flex;flex-direction:column;margin:0;padding:0;list-style:none}
.sa-list-block{display:flex;flex-direction:column;gap:4px;min-width:0;padding:8px 0}
.sa-list[data-empty="true"]{padding:8px 0}
.sa-item{display:flex;flex-wrap:wrap;align-items:center;gap:8px;min-width:0;padding:8px 0;border-top:.5px solid var(--dsw-alias-border-l1)}
.sa-item[data-dragging="true"]{opacity:.45}
.sa-item[data-drop="before"]{box-shadow:inset 0 2px 0 0 var(--dsw-alias-state-business-primary)}
.sa-item[data-drop="after"]{box-shadow:inset 0 -2px 0 0 var(--dsw-alias-state-business-primary)}
.sa-item[data-off="true"]{opacity:.6}
.sa-item[data-off="true"] .sa-item-name{color:var(--dsw-alias-label-tertiary)}
.sa-item-handle{display:inline-flex;flex:none;align-items:center;color:var(--dsw-alias-label-caption);cursor:grab}
.sa-item-icon{display:inline-flex;flex:none;align-items:center;color:var(--dsw-alias-label-secondary)}
.sa-item-main{display:flex;flex:1 1 140px;flex-wrap:wrap;align-items:center;gap:6px;min-width:0}
.sa-item-name{min-width:0;font-size:13px;line-height:18px;overflow-wrap:anywhere}
.sa-item-tools{display:flex;flex-wrap:wrap;align-items:center;gap:4px;margin-left:auto}
.sa-divider{display:flex;align-items:center;gap:8px;margin:8px 0 4px;font-size:12px;line-height:18px;color:var(--dsw-alias-label-tertiary)}
.sa-divider::before,.sa-divider::after{flex:1;height:.5px;background:var(--dsw-alias-border-l2);content:""}
.sa-preview{display:inline-flex;flex-wrap:wrap;align-items:center;gap:4px;max-width:100%;padding:6px 8px;border:.5px solid var(--dsw-alias-border-l4);border-radius:var(--dsw-radius-md);background:var(--dsw-alias-bg-overlay);pointer-events:none;user-select:none}
.sa-preview-handle{flex:none;width:4px;height:20px;border-radius:2px;background:var(--dsw-alias-border-l4)}
.sa-preview-item{display:inline-flex;align-items:center;gap:4px;padding:4px 8px;border-radius:var(--dsw-radius-sm);color:var(--dsw-alias-label-primary);font-size:12px;line-height:16px}
.sa-preview-empty{padding:4px 8px;font-size:12px;line-height:16px;color:var(--dsw-alias-label-tertiary)}
.sa-savebar{position:sticky;bottom:0;z-index:2;display:flex;flex-wrap:wrap;align-items:center;gap:8px;padding:10px 16px;border:.5px solid var(--dsw-alias-settings-card-stroke);border-radius:var(--dsw-radius-xl);background:var(--dsw-alias-bg-layer-2)}
.sa-savebar-text{flex:1 1 140px;min-width:0;font-size:13px;line-height:18px}
.sa-modal-mask{position:fixed;inset:0;z-index:1200;display:flex;align-items:center;justify-content:center;padding:16px;background:var(--dsw-alias-bg-mask-1)}
.sa-modal{display:flex;flex-direction:column;width:min(460px,100%);max-height:calc(100vh - 32px);border:.5px solid var(--dsw-alias-border-l4);border-radius:var(--dsw-radius-lg);background:var(--dsw-alias-bg-layer-2)}
.sa-modal-head{display:flex;align-items:center;gap:8px;padding:14px 12px 10px 16px}
.sa-modal-title{flex:1;min-width:0;margin:0;font-size:14px;font-weight:500;line-height:20px;overflow-wrap:anywhere}
.sa-modal-body{display:flex;flex-direction:column;gap:14px;min-height:0;padding:0 16px 16px;overflow-y:auto}
.sa-modal-foot{display:flex;flex-wrap:wrap;justify-content:flex-end;gap:8px;padding:12px 16px;border-top:.5px solid var(--dsw-alias-border-l2)}
.sa-icon-grid{display:flex;flex-wrap:wrap;gap:6px}
.sa-icon-choice{display:inline-flex;align-items:center;justify-content:center;width:32px;height:32px;padding:0;border:.5px solid var(--dsw-alias-border-l4);border-radius:var(--dsw-radius-sm);background:var(--dsw-alias-button-floating-fill);color:var(--dsw-alias-label-secondary);cursor:pointer}
.sa-icon-choice[aria-pressed="true"]{border-color:var(--dsw-alias-state-business-primary);color:var(--dsw-alias-state-business-primary)}
.sa-icon-choice:disabled{cursor:default;opacity:.5}
.sa-presets{display:flex;flex-wrap:wrap;gap:8px}
.sa-field-error{font-size:12px;line-height:18px;color:var(--dsw-alias-state-error-primary)}
`

    function StyleTag() {
      return h('style', { 'data-selection-assistant': '' }, CSS)
    }

    /* ───────────────────────── 基础控件 ───────────────────────── */

    function Switch({ checked, disabled, label, onChange }) {
      return h('button', {
        type: 'button',
        role: 'switch',
        className: 'sa-switch',
        'aria-checked': checked ? 'true' : 'false',
        'aria-label': label,
        disabled: disabled === true,
        onClick: () => { if (disabled !== true) onChange(!checked) },
      }, h('span', { className: 'sa-switch-thumb', 'aria-hidden': 'true' }))
    }

    function Row({ label, hint, children }) {
      return h('div', { className: 'sa-row' },
        h('div', { className: 'sa-row-main' },
          h('div', { className: 'sa-row-label' }, label),
          hint ? h('div', { className: 'sa-row-hint' }, hint) : null),
        h('div', { className: 'sa-row-control' }, children))
    }

    function RadioGroup({ name, value, options, disabled, onChange }) {
      return h('div', { className: 'sa-radios', role: 'radiogroup' },
        options.map((option) => h('label', {
          key: option.value,
          className: 'sa-radio',
          'data-disabled': disabled ? 'true' : 'false',
        },
        h('input', {
          type: 'radio',
          name,
          value: option.value,
          checked: value === option.value,
          disabled: disabled === true,
          onChange: () => { onChange(option.value) },
        }),
        h('span', null, option.label))))
    }

    function IconButton({ label, disabled, danger, onClick, children }) {
      return h('button', {
        type: 'button',
        className: danger ? 'sa-btn sa-btn-icon sa-btn-danger' : 'sa-btn sa-btn-icon',
        'aria-label': label,
        title: label,
        disabled: disabled === true,
        onClick,
      }, children)
    }

    /** 透明度滑块：拖动只改本地值，提交（松手 / 键盘 / 失焦）才写回。 */
    function OpacitySlider({ value, token, disabled, onCommit }) {
      const [local, setLocal] = useState(value)
      const inputRef = useRef(null)
      const commitRef = useRef(onCommit)
      commitRef.current = onCommit
      useEffect(() => { setLocal(value) }, [value, token])
      useEffect(() => {
        const element = inputRef.current
        if (element === null) return undefined
        const handler = () => { commitRef.current(Number(element.value)) }
        element.addEventListener('change', handler)
        return () => { element.removeEventListener('change', handler) }
      }, [])
      return h('div', { className: 'sa-range' },
        h('input', {
          ref: inputRef,
          type: 'range',
          min: MIN_OPACITY,
          max: MAX_OPACITY,
          step: 1,
          value: local,
          disabled: disabled === true,
          'aria-label': t('window.opacity'),
          onChange: (event) => { setLocal(Number(event.target.value)) },
        }),
        h('span', { className: 'sa-range-value' }, `${local}%`))
    }

    /* ───────────────────────── 弹窗（自绘 Modal） ───────────────────────── */

    /** 焦点管理 + Esc 关闭 + Tab 循环；Esc 在 window 捕获阶段拦下，避免连带关掉设置面板。 */
    function useModalBehaviour(ref, onClose) {
      const closeRef = useRef(onClose)
      closeRef.current = onClose
      useLayoutEffect(() => {
        const root = ref.current
        if (root === null) return undefined
        const previous = document.activeElement
        const focusables = () => Array.from(root.querySelectorAll(FOCUSABLE_SELECTOR)).filter(isVisible)
        const first = focusables()[0]
        if (first) first.focus()
        else root.focus()
        const onKeyDown = (event) => {
          if (event.key === 'Escape') {
            event.preventDefault()
            event.stopPropagation()
            if (typeof event.stopImmediatePropagation === 'function') event.stopImmediatePropagation()
            closeRef.current()
            return
          }
          if (event.key !== 'Tab') return
          const items = focusables()
          if (items.length === 0) {
            event.preventDefault()
            return
          }
          const head = items[0]
          const tail = items[items.length - 1]
          const active = document.activeElement
          const outside = !root.contains(active)
          if (event.shiftKey && (active === head || outside)) {
            event.preventDefault()
            tail.focus()
          } else if (!event.shiftKey && (active === tail || outside)) {
            event.preventDefault()
            head.focus()
          }
        }
        window.addEventListener('keydown', onKeyDown, true)
        return () => {
          window.removeEventListener('keydown', onKeyDown, true)
          try {
            if (previous && typeof previous.focus === 'function' && previous.isConnected) previous.focus()
          } catch { /* 忽略 */ }
        }
      }, [ref])
    }

    function Modal({ title, onClose, children, footer }) {
      const ref = useRef(null)
      const titleId = useId()
      useModalBehaviour(ref, onClose)
      return h('div', {
        className: 'sa-modal-mask',
        onMouseDown: (event) => { if (event.target === event.currentTarget) onClose() },
      },
      h('div', {
        ref,
        className: 'sa-modal',
        role: 'dialog',
        'aria-modal': 'true',
        'aria-labelledby': titleId,
        tabIndex: -1,
      },
      h('div', { className: 'sa-modal-head' },
        h('h3', { className: 'sa-modal-title', id: titleId }, title),
        h(IconButton, { label: t('dialog.close'), onClick: onClose }, h(Icon, { name: 'close', size: 14 }))),
      h('div', { className: 'sa-modal-body' }, children),
      h('div', { className: 'sa-modal-foot' }, footer)))
    }

    function ConfirmDialog({ title, body, confirmLabel, danger, onConfirm, onClose }) {
      return h(Modal, {
        title,
        onClose,
        footer: [
          h('button', { key: 'cancel', type: 'button', className: 'sa-btn', onClick: onClose }, t('dialog.cancel')),
          h('button', {
            key: 'confirm',
            type: 'button',
            className: danger ? 'sa-btn sa-btn-danger' : 'sa-btn sa-btn-primary',
            onClick: onConfirm,
          }, confirmLabel),
        ],
      }, h('p', { className: 'sa-hint' }, body))
    }

    /* ───────────────────────── 动作编辑弹窗 ───────────────────────── */

    function buildModelOptions(models) {
      const options = [{ label: t('actions.model.follow'), value: null }]
      const groups = models && Array.isArray(models.groups) ? models.groups : []
      for (const group of groups) {
        if (!group || typeof group.provider !== 'string' || !Array.isArray(group.models)) continue
        const groupName = typeof group.name === 'string' && group.name !== '' ? group.name : group.provider
        for (const model of group.models) {
          if (!model || typeof model.id !== 'string') continue
          const name = typeof model.name === 'string' && model.name !== '' ? model.name : model.id
          options.push({ label: `${groupName} / ${name}`, value: { provider: group.provider, model: model.id } })
        }
      }
      return options
    }

    function ActionDialog({ mode, item, icons, defaultEnabled, onSubmit, onClose }) {
      const builtIn = mode === 'edit' && item.builtIn === true
      const [name, setName] = useState(mode === 'edit' ? item.name : '')
      const [icon, setIcon] = useState(mode === 'edit' ? item.icon : (icons[0] || 'star'))
      const [prompt, setPrompt] = useState(mode === 'edit' && typeof item.prompt === 'string' ? item.prompt : '')
      const [error, setError] = useState('')

      const submit = () => {
        const trimmed = name.trim()
        if (!builtIn) {
          if (trimmed === '') {
            setError(t('dialog.name.required'))
            return
          }
          if (charLength(trimmed) > MAX_NAME_LENGTH) {
            setError(t('dialog.name.tooLong', { max: MAX_NAME_LENGTH }))
            return
          }
        }
        const promptValue = prompt.trim() === '' ? undefined : prompt
        if (mode === 'add') {
          onSubmit({
            id: `user-${Date.now()}`,
            name: trimmed,
            icon,
            kind: 'ai',
            // 未达已启用上限时新建动作直接进入「已启用」，否则停在暂存区。
            enabled: defaultEnabled === true,
            builtIn: false,
            ...(promptValue === undefined ? {} : { prompt: promptValue }),
          })
          return
        }
        const next = { ...item, prompt: promptValue }
        if (!builtIn) {
          next.name = trimmed
          next.icon = icon
        }
        onSubmit(next)
      }

      return h(Modal, {
        title: mode === 'add' ? t('dialog.add.title') : t('dialog.edit.title'),
        onClose,
        footer: [
          h('button', { key: 'cancel', type: 'button', className: 'sa-btn', onClick: onClose }, t('dialog.cancel')),
          h('button', { key: 'save', type: 'button', className: 'sa-btn sa-btn-primary', onClick: submit }, t('dialog.confirm')),
        ],
      },
      builtIn ? null : h('label', { className: 'sa-field' },
        h('span', { className: 'sa-field-label' }, t('dialog.name')),
        h('input', {
          className: 'sa-input',
          type: 'text',
          value: name,
          maxLength: MAX_NAME_LENGTH * 2,
          onChange: (event) => { setName(event.target.value); setError('') },
        }),
        h('span', { className: 'sa-hint' }, t('dialog.name.hint', { max: MAX_NAME_LENGTH }))),
      builtIn ? null : h('div', { className: 'sa-field' },
        h('span', { className: 'sa-field-label' }, t('dialog.icon')),
        h('div', { className: 'sa-icon-grid', role: 'group', 'aria-label': t('dialog.icon') },
          icons.map((key) => h('button', {
            key,
            type: 'button',
            className: 'sa-icon-choice',
            'aria-pressed': icon === key ? 'true' : 'false',
            'aria-label': key,
            title: key,
            onClick: () => { setIcon(key) },
          }, h(Icon, { name: key }))))),
      h('label', { className: 'sa-field' },
        h('span', { className: 'sa-field-label' }, t('dialog.prompt')),
        h('textarea', {
          className: 'sa-textarea',
          value: prompt,
          spellCheck: false,
          onChange: (event) => { setPrompt(event.target.value) },
        }),
        h('span', { className: 'sa-hint' }, builtIn ? t('dialog.prompt.builtinHint') : t('dialog.prompt.hint'))),
      error === '' ? null : h('p', { className: 'sa-field-error', role: 'alert' }, error))
    }

    /* ───────────────────────── 搜索引擎弹窗 ───────────────────────── */

    function EngineDialog({ value, presets, onSubmit, onClose }) {
      const parsed = parseEngine(value)
      const [name, setName] = useState(parsed.name)
      const [url, setUrl] = useState(parsed.url)
      const [error, setError] = useState('')

      const check = () => {
        const message = validateEngine(name, url)
        setError(message)
        return message === ''
      }

      return h(Modal, {
        title: t('engine.title'),
        onClose,
        footer: [
          h('button', {
            key: 'test',
            type: 'button',
            className: 'sa-btn',
            onClick: () => {
              if (!check()) return
              try {
                window.open(url.trim().split('{{queryString}}').join(TEST_QUERY), '_blank', 'noopener,noreferrer')
              } catch { /* 弹窗被拦截时忽略 */ }
            },
          }, t('engine.test')),
          h('button', { key: 'cancel', type: 'button', className: 'sa-btn', onClick: onClose }, t('dialog.cancel')),
          h('button', {
            key: 'save',
            type: 'button',
            className: 'sa-btn sa-btn-primary',
            onClick: () => { if (check()) onSubmit(`${name.trim()}|${url.trim()}`) },
          }, t('engine.save')),
        ],
      },
      h('div', { className: 'sa-field' },
        h('span', { className: 'sa-field-label' }, t('engine.preset')),
        h('div', { className: 'sa-presets' },
          presets.map((preset, index) => h('button', {
            key: `${preset.name}-${index}`,
            type: 'button',
            className: 'sa-btn',
            onClick: () => { setName(preset.name); setUrl(preset.url); setError('') },
          }, preset.name)))),
      h('label', { className: 'sa-field' },
        h('span', { className: 'sa-field-label' }, t('engine.name')),
        h('input', {
          className: 'sa-input',
          type: 'text',
          value: name,
          maxLength: MAX_NAME_LENGTH * 2,
          onChange: (event) => { setName(event.target.value); setError('') },
        }),
        h('span', { className: 'sa-hint' }, t('dialog.name.hint', { max: MAX_NAME_LENGTH }))),
      h('label', { className: 'sa-field' },
        h('span', { className: 'sa-field-label' }, t('engine.url')),
        h('input', {
          className: 'sa-input',
          type: 'text',
          value: url,
          spellCheck: false,
          onChange: (event) => { setUrl(event.target.value); setError('') },
        }),
        h('span', { className: 'sa-hint' }, t('engine.url.hint'))),
      error === '' ? null : h('p', { className: 'sa-field-error', role: 'alert' }, error))
    }

    /* ───────────────────────── 应用筛选列表弹窗 ───────────────────────── */

    function FilterDialog({ value, onSubmit, onClose }) {
      const [text, setText] = useState(value.join('\n'))
      return h(Modal, {
        title: t('advanced.dialog.title'),
        onClose,
        footer: [
          h('button', { key: 'cancel', type: 'button', className: 'sa-btn', onClick: onClose }, t('dialog.cancel')),
          h('button', {
            key: 'save',
            type: 'button',
            className: 'sa-btn sa-btn-primary',
            onClick: () => {
              const seen = new Set()
              const next = []
              for (const line of text.split(/\r?\n/)) {
                const entry = line.trim().toLowerCase()
                if (entry === '' || seen.has(entry)) continue
                seen.add(entry)
                next.push(entry)
              }
              onSubmit(next)
            },
          }, t('dialog.confirm')),
        ],
      },
      h('label', { className: 'sa-field' },
        h('span', { className: 'sa-field-label' }, t('advanced.filterList')),
        h('textarea', {
          className: 'sa-textarea',
          value: text,
          spellCheck: false,
          onChange: (event) => { setText(event.target.value) },
        }),
        h('span', { className: 'sa-hint' }, t('advanced.dialog.hint'))))
    }

    /* ───────────────────────── 工具栏静态预览 ───────────────────────── */

    function ToolbarPreview({ actions, compact }) {
      const items = actions.filter((action) => action.enabled)
      return h('div', { className: 'sa-preview', role: 'img', 'aria-label': t('toolbar.preview.label') },
        h('span', { className: 'sa-preview-handle', 'aria-hidden': 'true' }),
        items.length === 0
          ? h('span', { className: 'sa-preview-empty' }, t('toolbar.preview.empty'))
          : items.map((action) => h('span', { key: action.id, className: 'sa-preview-item' },
            h(Icon, { name: action.icon }),
            compact ? null : h('span', null, action.name))))
    }

    /* ───────────────────────── 快捷键录制 ───────────────────────── */

    function normalizeShortcutKey(event) {
      const code = typeof event.code === 'string' ? event.code : ''
      if (/^Key[A-Z]$/.test(code)) return code.slice(3)
      if (/^Digit\d$/.test(code)) return code.slice(5)
      if (/^Numpad\d$/.test(code)) return code.slice(6)
      const key = typeof event.key === 'string' ? event.key : ''
      if (key === '' || key === 'Control' || key === 'Shift' || key === 'Alt' || key === 'Meta') return null
      if (key === ' ' || key === 'Spacebar') return 'Space'
      return key.length === 1 ? key.toUpperCase() : key
    }

    function ShortcutRecorder({ value, disabled, onChange }) {
      const [recording, setRecording] = useState(false)
      const [hint, setHint] = useState('')
      return h('div', { className: 'sa-row-control' },
        h('button', {
          type: 'button',
          className: 'sa-recorder',
          'data-recording': recording ? 'true' : 'false',
          'aria-label': t('toolbar.shortcut.record'),
          disabled: disabled === true,
          onClick: () => { setRecording(true); setHint('') },
          onBlur: () => { setRecording(false) },
          onKeyDown: (event) => {
            if (!recording) return
            event.preventDefault()
            event.stopPropagation()
            if (event.key === 'Escape') {
              setRecording(false)
              setHint('')
              return
            }
            const key = normalizeShortcutKey(event)
            if (key === null) return
            const parts = []
            if (event.ctrlKey) parts.push('Ctrl')
            if (event.altKey) parts.push('Alt')
            if (event.shiftKey) parts.push('Shift')
            if (event.metaKey) parts.push('Meta')
            if (parts.length === 0) {
              setHint(t('toolbar.shortcut.needModifier'))
              return
            }
            if (!SHORTCUT_MAIN_KEY.test(key)) {
              setHint(t('toolbar.shortcut.unsupported'))
              return
            }
            parts.push(key)
            setRecording(false)
            setHint('')
            onChange(parts.join('+'))
          },
        },
        h('span', { className: 'sa-recorder-text' },
          recording
            ? t('toolbar.shortcut.recording')
            : (value === '' ? t('toolbar.shortcut.placeholder') : value))),
        value === '' || disabled === true
          ? null
          : h('button', {
            type: 'button',
            className: 'sa-btn',
            'aria-label': t('toolbar.shortcut.clear'),
            onClick: () => { onChange('') },
          }, t('toolbar.shortcut.clear')),
        hint === '' ? null : h('span', { className: 'sa-field-error' }, hint))
    }

    /* ───────────────────────── 动作列表：排序与跨区移动 ───────────────────────── */

    /** 把动作移动到某个分区（可指定落点）；返回 {ok, actions, reason}。 */
    function moveAction(actions, id, zone, targetId, position) {
      const item = actions.find((action) => action.id === id)
      if (!item) return { ok: false, reason: 'missing' }
      const rest = actions.filter((action) => action.id !== id)
      const enabled = rest.filter((action) => action.enabled)
      const disabled = rest.filter((action) => !action.enabled)
      const nextEnabled = zone === 'enabled' ? enabled.length + 1 : enabled.length
      if (zone === 'enabled' && nextEnabled > MAX_ENABLED_ACTIONS) return { ok: false, reason: 'limit' }
      if (zone === 'disabled' && nextEnabled < 1) return { ok: false, reason: 'last' }
      const list = zone === 'enabled' ? enabled : disabled
      let at = list.length
      if (targetId !== null) {
        const index = list.findIndex((action) => action.id === targetId)
        if (index >= 0) at = position === 'after' ? index + 1 : index
      }
      const moved = { ...item, enabled: zone === 'enabled' }
      const next = [...list.slice(0, at), moved, ...list.slice(at)]
      return { ok: true, actions: zone === 'enabled' ? [...next, ...disabled] : [...enabled, ...next] }
    }

    /** 在自己所在分区内上移 / 下移一格；到边界时返回 null。 */
    function shiftWithinZone(actions, id, step) {
      const item = actions.find((action) => action.id === id)
      if (!item) return null
      const list = actions.filter((action) => action.enabled === item.enabled)
      const index = list.findIndex((action) => action.id === id)
      const target = index + step
      if (index < 0 || target < 0 || target >= list.length) return null
      const next = [...list]
      const [moved] = next.splice(index, 1)
      next.splice(target, 0, moved)
      const other = actions.filter((action) => action.enabled !== item.enabled)
      return item.enabled ? [...next, ...other] : [...other, ...next]
    }

    function ActionRow({
      item, index, count, drag, setDrag, engineName, canEnable, canDisable,
      onShift, onToggle, onDropOnRow, onEdit, onEngine, onDelete,
    }) {
      const dragging = drag !== null && drag.id === item.id
      const drop = drag !== null && drag.overId === item.id ? drag.position : null
      return h('li', {
        className: 'sa-item',
        'data-off': item.enabled ? 'false' : 'true',
        'data-dragging': dragging ? 'true' : 'false',
        'data-drop': drop === null ? undefined : drop,
        draggable: true,
        onDragStart: (event) => {
          setDrag({ id: item.id, overId: null, position: null })
          try {
            event.dataTransfer.effectAllowed = 'move'
            event.dataTransfer.setData('text/plain', item.id)
          } catch { /* 忽略 */ }
        },
        onDragOver: (event) => {
          if (drag === null || drag.id === item.id) return
          event.preventDefault()
          const rect = event.currentTarget.getBoundingClientRect()
          const position = event.clientY < rect.top + rect.height / 2 ? 'before' : 'after'
          if (drag.overId !== item.id || drag.position !== position) setDrag({ ...drag, overId: item.id, position })
        },
        onDrop: (event) => {
          event.preventDefault()
          event.stopPropagation()
          let sourceId = drag === null ? null : drag.id
          if (sourceId === null) {
            try {
              sourceId = event.dataTransfer.getData('text/plain')
            } catch { sourceId = null }
          }
          const position = drag !== null && drag.overId === item.id ? drag.position : 'after'
          setDrag(null)
          if (sourceId) onDropOnRow(sourceId, item.id, position, item.enabled ? 'enabled' : 'disabled')
        },
        onDragEnd: () => { setDrag(null) },
      },
      h('span', { className: 'sa-item-handle', 'aria-hidden': 'true' }, h(Icon, { name: 'handle', size: 14 })),
      h('span', { className: 'sa-item-icon' }, h(Icon, { name: item.icon })),
      h('div', { className: 'sa-item-main' },
        h('span', { className: 'sa-item-name' }, item.name),
        item.builtIn ? null : h('span', { className: 'sa-tag' }, t('actions.custom')),
        item.kind === 'search'
          ? h('span', { className: 'sa-tag' }, `${t('actions.engine')}: ${engineName || t('actions.engine.unset')}`)
          : null),
      h('div', { className: 'sa-item-tools' },
        h(IconButton, {
          label: t('actions.moveUp'),
          disabled: index === 0,
          onClick: () => { onShift(item.id, -1) },
        }, h(Icon, { name: 'up', size: 14 })),
        h(IconButton, {
          label: t('actions.moveDown'),
          disabled: index === count - 1,
          onClick: () => { onShift(item.id, 1) },
        }, h(Icon, { name: 'down', size: 14 })),
        h('button', {
          type: 'button',
          className: 'sa-btn',
          disabled: item.enabled ? !canDisable : !canEnable,
          title: item.enabled
            ? (canDisable ? t('actions.disable') : t('actions.lastEnabled'))
            : (canEnable ? t('actions.enable') : t('actions.limit.enabled', { max: MAX_ENABLED_ACTIONS })),
          onClick: () => { onToggle(item.id, item.enabled ? 'disabled' : 'enabled') },
        }, item.enabled ? t('actions.disable') : t('actions.enable')),
        item.kind === 'search'
          ? h(IconButton, { label: t('actions.engine'), onClick: () => { onEngine() } }, h(Icon, { name: 'gear', size: 14 }))
          : h(IconButton, { label: t('actions.edit'), onClick: () => { onEdit(item) } }, h(Icon, { name: 'edit', size: 14 })),
        item.builtIn
          ? null
          : h(IconButton, { label: t('actions.delete'), danger: true, onClick: () => { onDelete(item) } }, h(Icon, { name: 'trash', size: 14 }))))
    }

    /* ───────────────────────── 设置页各分区 ───────────────────────── */

    function EnableCard({ page }) {
      const { state, draft } = page
      const status = state.status
      const supported = status ? status.supported !== false : true
      return h('section', { className: 'sa-card' },
        h('div', { className: 'sa-card-head' }, h('h2', { className: 'sa-card-title' }, t('enable.title'))),
        h(Row, {
          label: t('enable.label'),
          hint: supported ? t('enable.hint') : t('enable.unsupported'),
        },
        h(Switch, {
          checked: draft.enabled,
          disabled: !supported || state.writing,
          label: t('enable.label'),
          onChange: (value) => { page.commit((current) => ({ ...current, enabled: value })) },
        })),
        supported
          ? h('div', { className: 'sa-row' },
            h('div', { className: 'sa-row-main' },
              h('p', { className: 'sa-hint' }, t('enable.privacyHint'))))
          : null,
        draft.enabled || !supported
          ? null
          : h('div', { className: 'sa-row' },
            h('div', { className: 'sa-row-main' },
              h('p', { className: 'sa-hint' }, t('enable.previewHint')),
              h('div', { style: { marginTop: '8px' } }, h(ToolbarPreview, { actions: draft.actions, compact: draft.compact })))))
    }

    function ToolbarCard({ page }) {
      const { state, draft } = page
      const status = state.status
      const supported = status ? status.supported !== false : true
      const isWindows = !status || status.platform === 'win32'
      const triggerOptions = [
        { value: 'selected', label: t('toolbar.trigger.selected') },
        ...(isWindows ? [{ value: 'ctrlkey', label: t('toolbar.trigger.ctrlkey') }] : []),
        { value: 'shortcut', label: t('toolbar.trigger.shortcut') },
      ]
      const triggerHint = draft.triggerMode === 'ctrlkey'
        ? t('toolbar.trigger.ctrlkeyHint')
        : (draft.triggerMode === 'shortcut' ? t('toolbar.trigger.shortcutHint') : null)
      const canTest = supported && draft.enabled && !(status && status.busy) && !state.writing
      return h('section', { className: 'sa-card' },
        h('div', { className: 'sa-card-head' },
          h('h2', { className: 'sa-card-title' }, t('toolbar.title')),
          h('div', { className: 'sa-card-tools' },
            status && status.busy ? h('span', { className: 'sa-hint' }, t('status.busy')) : null,
            h('button', {
              type: 'button',
              className: 'sa-btn',
              disabled: !canTest,
              title: draft.enabled ? t('toolbar.test') : t('toolbar.test.disabled'),
              onClick: () => { page.testHelper() },
            }, t('toolbar.test')))),
        state.test === null ? null : h('div', { className: 'sa-row' },
          h('div', { className: 'sa-note', 'data-tone': state.test.tone, role: 'status' },
            h('span', { className: 'sa-note-text' }, state.test.message))),
        h(Row, { label: t('toolbar.trigger'), hint: triggerHint },
          h(RadioGroup, {
            name: 'sa-trigger-mode',
            value: draft.triggerMode,
            options: triggerOptions,
            disabled: state.writing,
            onChange: (value) => { page.commit((current) => ({ ...current, triggerMode: value })) },
          })),
        draft.triggerMode === 'shortcut'
          ? h(Row, {
            label: t('toolbar.trigger.shortcut'),
            hint: draft.shortcut === '' ? t('toolbar.shortcut.unset') : null,
          },
          h(ShortcutRecorder, {
            value: draft.shortcut,
            disabled: state.writing,
            onChange: (value) => { page.commit((current) => ({ ...current, shortcut: value })) },
          }))
          : null,
        h(Row, { label: t('toolbar.compact'), hint: t('toolbar.compactHint') },
          h(Switch, {
            checked: draft.compact,
            disabled: state.writing,
            label: t('toolbar.compact'),
            onChange: (value) => { page.commit((current) => ({ ...current, compact: value })) },
          })),
        h(Row, { label: t('toolbar.preview') },
          h(ToolbarPreview, { actions: draft.actions, compact: draft.compact })))
    }

    function WindowCard({ page }) {
      const { state, draft } = page
      const toggles = [
        ['followToolbar', t('window.follow'), t('window.followHint')],
        ['rememberSize', t('window.rememberSize'), t('window.rememberSizeHint')],
        ['autoClose', t('window.autoClose'), t('window.autoCloseHint')],
        ['autoPin', t('window.autoPin'), t('window.autoPinHint')],
      ]
      return h('section', { className: 'sa-card' },
        h('div', { className: 'sa-card-head' }, h('h2', { className: 'sa-card-title' }, t('window.title'))),
        toggles.map(([key, label, hint]) => h(Row, { key, label, hint },
          h(Switch, {
            checked: draft[key] === true,
            disabled: state.writing,
            label,
            onChange: (value) => { page.commit((current) => ({ ...current, [key]: value })) },
          }))),
        h(Row, { label: t('window.opacity') },
          h(OpacitySlider, {
            value: draft.opacity,
            token: state.token,
            disabled: state.writing,
            onCommit: (value) => {
              page.commit((current) => (current.opacity === value ? current : { ...current, opacity: value }))
            },
          })))
    }

    /** 所有动作统一使用的模型和思考强度（立即写回，不进动作列表的草稿）。 */
    function ModelRows({ page }) {
      const { state, draft } = page
      const models = state.models
      const defaultModel = models && models.default && typeof models.default.model === 'string'
        ? `${models.default.provider || ''} / ${models.default.model}`.replace(/^ \/ /, '')
        : null
      const defaultEffort = models && models.default && typeof models.default.reasoningEffort === 'string' ? models.default.reasoningEffort : ''
      const saved = draft.model && typeof draft.model === 'object'
        && typeof draft.model.provider === 'string' && typeof draft.model.model === 'string'
        ? draft.model
        : null
      const savedKey = saved === null ? '' : `${saved.provider}/${saved.model}`
      const options = useMemo(() => {
        const list = buildModelOptions(models).map((option) => ({
          ...option,
          label: option.value === null && defaultModel !== null ? t('actions.model.followValue', { model: defaultModel }) : option.label,
        }))
        // 存档里的模型已经不在列表里（提供方被移除）时也照样显示出来。
        if (saved !== null && !list.some((option) => option.value !== null && option.value.provider === saved.provider && option.value.model === saved.model)) {
          list.push({ label: `${saved.provider} / ${saved.model}`, value: { provider: saved.provider, model: saved.model } })
        }
        return list
      }, [models, defaultModel, savedKey])
      const modelIndex = saved === null ? 0 : options.findIndex((option) => option.value !== null && option.value.provider === saved.provider && option.value.model === saved.model)
      const [efforts, setEfforts] = useState([])
      const [loading, setLoading] = useState(false)

      useEffect(() => {
        if (saved === null) {
          setEfforts([])
          setLoading(false)
          return undefined
        }
        let alive = true
        setLoading(true)
        void rpc('models/efforts', { provider: saved.provider, model: saved.model }).then((result) => {
          if (!alive) return
          setEfforts(result.ok && result.value && Array.isArray(result.value.efforts) ? result.value.efforts : [])
          setLoading(false)
        })
        return () => { alive = false }
      }, [savedKey])

      const savedEffort = saved !== null && typeof saved.reasoningEffort === 'string' ? saved.reasoningEffort : ''
      const effortValue = efforts.some((entry) => entry.id === savedEffort) ? savedEffort : ''
      const selectStyle = { maxWidth: '100%' }

      return h(React.Fragment, null,
        h(Row, { label: t('actions.model'), hint: t('actions.model.hint') },
          h('select', {
            className: 'sa-select sa-select-inline',
            style: selectStyle,
            value: String(modelIndex),
            disabled: state.writing,
            'aria-label': t('actions.model'),
            onChange: (event) => {
              const chosen = options[Number(event.target.value)].value
              page.commit((current) => ({ ...current, model: chosen === null ? null : { provider: chosen.provider, model: chosen.model } }))
            },
          }, options.map((option, at) => h('option', { key: at, value: String(at) }, option.label)))),
        h(Row, { label: t('actions.effort'), hint: saved === null ? t('actions.effort.followHint') : t('actions.effort.hint') },
          saved === null
            ? h('select', {
              className: 'sa-select sa-select-inline',
              style: selectStyle,
              value: 'follow',
              disabled: true,
              'aria-label': t('actions.effort'),
            }, h('option', { value: 'follow' }, defaultEffort === '' ? t('actions.effort.follow') : t('actions.effort.followValue', { effort: defaultEffort })))
            : h('select', {
              className: 'sa-select sa-select-inline',
              style: selectStyle,
              value: effortValue,
              disabled: state.writing || loading,
              'aria-label': t('actions.effort'),
              onChange: (event) => {
                const value = event.target.value
                page.commit((current) => {
                  if (current.model === null) return current
                  return {
                    ...current,
                    model: {
                      provider: current.model.provider,
                      model: current.model.model,
                      ...(value === '' ? {} : { reasoningEffort: value }),
                    },
                  }
                })
              },
            }, [
              h('option', { key: 'default', value: '' }, loading ? t('actions.effort.loading') : t('actions.effort.default')),
              ...efforts.map((entry) => h('option', { key: entry.id, value: entry.id, title: entry.description || undefined }, entry.name)),
            ])))
    }

    function ActionsCard({ page, openDialog }) {
      const { state, draft } = page
      const [drag, setDrag] = useState(null)
      const [hint, setHint] = useState('')
      const actions = draft.actions
      const enabled = actions.filter((action) => action.enabled)
      const disabled = actions.filter((action) => !action.enabled)
      const customCount = actions.filter((action) => !action.builtIn).length
      const customFull = customCount >= MAX_CUSTOM_ACTIONS
      const enabledFull = enabled.length >= MAX_ENABLED_ACTIONS
      const engineName = parseEngine(draft.searchEngine).name

      const applyActions = (next) => {
        setHint('')
        page.setDraft((current) => ({ ...current, actions: next }))
      }
      const reject = (reason) => {
        if (reason === 'limit') setHint(t('actions.limit.enabled', { max: MAX_ENABLED_ACTIONS }))
        else if (reason === 'last') setHint(t('actions.lastEnabled'))
      }
      const dropOnRow = (sourceId, targetId, position, zone) => {
        const result = moveAction(actions, sourceId, zone, targetId, position)
        if (result.ok) applyActions(result.actions)
        else reject(result.reason)
      }
      const dropOnZone = (sourceId, zone) => {
        const result = moveAction(actions, sourceId, zone, null, 'after')
        if (result.ok) applyActions(result.actions)
        else reject(result.reason)
      }
      const shift = (id, step) => {
        const next = shiftWithinZone(actions, id, step)
        if (next !== null) applyActions(next)
      }
      const toggle = (id, zone) => {
        const result = moveAction(actions, id, zone, null, 'after')
        if (result.ok) applyActions(result.actions)
        else reject(result.reason)
      }
      const toggleGuard = { canEnable: !enabledFull, canDisable: enabled.length > 1 }

      const rowProps = (item, index, count) => ({
        item,
        index,
        count,
        drag,
        setDrag,
        engineName,
        canEnable: toggleGuard.canEnable,
        canDisable: toggleGuard.canDisable,
        onShift: shift,
        onToggle: toggle,
        onDropOnRow: dropOnRow,
        onEdit: (target) => { openDialog({ kind: 'action', mode: 'edit', item: target }) },
        onEngine: () => { openDialog({ kind: 'engine' }) },
        onDelete: (target) => { openDialog({ kind: 'confirm-delete', item: target }) },
      })

      const zoneProps = (zone) => ({
        onDragOver: (event) => { if (drag !== null) event.preventDefault() },
        onDrop: (event) => {
          // 行自己的 onDrop 会 stopPropagation；走到这里说明落在了分区空白处。
          if (drag === null) return
          event.preventDefault()
          const sourceId = drag.id
          setDrag(null)
          dropOnZone(sourceId, zone)
        },
      })

      return h('section', { className: 'sa-card' },
        h('div', { className: 'sa-card-head' },
          h('h2', { className: 'sa-card-title' }, t('actions.title')),
          h('div', { className: 'sa-card-tools' },
            h('button', {
              type: 'button',
              className: 'sa-btn',
              disabled: state.writing,
              onClick: () => { openDialog({ kind: 'confirm-reset' }) },
            }, t('actions.reset')),
            h('button', {
              type: 'button',
              className: 'sa-btn',
              disabled: customFull || state.writing,
              title: customFull ? t('actions.limit.custom', { max: MAX_CUSTOM_ACTIONS }) : t('actions.add'),
              onClick: () => { openDialog({ kind: 'action', mode: 'add', item: null, defaultEnabled: !enabledFull }) },
            }, t('actions.add')))),
        h(ModelRows, { page }),
        h('div', { className: 'sa-row' },
          h('div', { className: 'sa-row-main' },
            h('p', { className: 'sa-hint' }, t('actions.dragHint')),
            customFull ? h('p', { className: 'sa-hint' }, t('actions.limit.custom', { max: MAX_CUSTOM_ACTIONS })) : null,
            enabledFull ? h('p', { className: 'sa-hint' }, t('actions.limit.enabled', { max: MAX_ENABLED_ACTIONS })) : null,
            enabled.length <= 1 ? h('p', { className: 'sa-hint' }, t('actions.lastEnabled')) : null,
            hint === '' ? null : h('p', { className: 'sa-field-error', role: 'status' }, hint))),
        h('div', { className: 'sa-list-block' },
          h('p', { className: 'sa-field-label' }, t('actions.enabled')),
          h('ul', {
            className: 'sa-list',
            'data-empty': enabled.length === 0 ? 'true' : 'false',
            ...zoneProps('enabled'),
          }, enabled.length === 0
            ? h('li', { className: 'sa-hint' }, t('actions.empty.enabled'))
            : enabled.map((item, index) => h(ActionRow, { key: item.id, ...rowProps(item, index, enabled.length) })))),
        h('div', { className: 'sa-divider' }, t('actions.disabled')),
        h('div', { className: 'sa-list-block' },
          h('ul', {
            className: 'sa-list',
            'data-empty': disabled.length === 0 ? 'true' : 'false',
            ...zoneProps('disabled'),
          }, disabled.length === 0
            ? h('li', { className: 'sa-hint' }, t('actions.empty.disabled'))
            : disabled.map((item, index) => h(ActionRow, { key: item.id, ...rowProps(item, index, disabled.length) })))))
    }

    function AdvancedCard({ page, openDialog }) {
      const { state, draft } = page
      // 存档里若是下拉之外的值（例如手工改过 settings.json），也照样显示出来。
      const languageOptions = draft.replyLanguage !== '' && !REPLY_LANGUAGES.includes(draft.replyLanguage)
        ? [...REPLY_LANGUAGES, draft.replyLanguage]
        : REPLY_LANGUAGES
      const replyLanguage = draft.replyLanguage === '' ? REPLY_LANGUAGES[0] : draft.replyLanguage
      return h('section', { className: 'sa-card' },
        h('div', { className: 'sa-card-head' }, h('h2', { className: 'sa-card-title' }, t('advanced.title'))),
        h(Row, { label: t('advanced.filterMode'), hint: t('advanced.filterModeHint') },
          h(RadioGroup, {
            name: 'sa-filter-mode',
            value: draft.filterMode,
            options: [
              { value: 'default', label: t('advanced.filter.default') },
              { value: 'whitelist', label: t('advanced.filter.whitelist') },
              { value: 'blacklist', label: t('advanced.filter.blacklist') },
            ],
            disabled: state.writing,
            onChange: (value) => { page.commit((current) => ({ ...current, filterMode: value })) },
          })),
        draft.filterMode === 'default'
          ? null
          : h(Row, {
            label: t('advanced.filterList'),
            hint: draft.filterList.length === 0
              ? t('advanced.filterList.empty')
              : t('advanced.filterList.count', { count: draft.filterList.length }),
          },
          h('button', {
            type: 'button',
            className: 'sa-btn',
            onClick: () => { openDialog({ kind: 'filter' }) },
          }, t('advanced.edit'))),
        h(Row, { label: t('advanced.replyLanguage'), hint: t('advanced.replyLanguageHint') },
          h('select', {
            className: 'sa-select sa-select-inline',
            value: replyLanguage,
            disabled: state.writing,
            'aria-label': t('advanced.replyLanguage'),
            onChange: (event) => {
              const value = event.target.value
              page.commit((current) => (current.replyLanguage === value ? current : { ...current, replyLanguage: value }))
            },
          }, languageOptions.map((language) => h('option', { key: language, value: language }, language)))))
    }

    function StatusCard({ page }) {
      const { state } = page
      const status = state.status
      if (!status || typeof status.lastError !== 'string' || status.lastError === '') return null
      const busy = status.busy === true || state.restarting
      const facts = [
        status.compiled ? t('status.compiled') : t('status.notCompiled'),
        status.helperRunning ? t('status.running') : t('status.notRunning'),
        typeof status.helperVersion === 'string' && status.helperVersion !== ''
          ? t('status.version', { version: status.helperVersion })
          : null,
      ].filter(Boolean).join(' · ')
      return h('div', { className: 'sa-error-card', role: 'alert' },
        h(Icon, { name: 'warning', size: 16 }),
        h('div', { className: 'sa-error-body' },
          h('div', { className: 'sa-error-title' }, t('status.title')),
          h('div', { className: 'sa-error-text' }, status.lastError),
          facts === '' ? null : h('div', { className: 'sa-row-hint' }, facts)),
        h('button', {
          type: 'button',
          className: 'sa-btn',
          disabled: busy,
          onClick: () => { page.restartHelper() },
        }, state.restarting ? t('status.restarting') : t('status.restart')),
        busy ? h('span', { className: 'sa-hint' }, t('status.busy')) : null)
    }

    /* ───────────────────────── 设置页控制器 ───────────────────────── */

    function createInitialState() {
      return {
        phase: 'loading',
        loadError: '',
        saved: null,
        draft: null,
        revision: 0,
        status: null,
        defaults: { actions: [], searchEngines: [], icons: DEFAULT_ICON_KEYS },
        models: null,
        writing: false,
        dirty: false,
        writeError: '',
        actionError: '',
        notice: '',
        token: 0,
        test: null,
        restarting: false,
      }
    }

    /**
     * 设置页状态机。权威状态放在 ref 里（异步写回时不会读到过期闭包），
     * 用一个 reducer 计数器触发重渲染。
     */
    function useSelectionSettings() {
      const store = useRef(null)
      if (store.current === null) store.current = createInitialState()
      const [, bump] = useReducer((count) => count + 1, 0)
      const state = store.current

      const update = useCallback((next) => {
        const previous = store.current
        const value = typeof next === 'function' ? next(previous) : { ...previous, ...next }
        store.current = value
        bump()
        return value
      }, [])

      const load = useCallback(async (options) => {
        const silent = options !== undefined && options.silent === true
        if (!silent) update({ phase: 'loading', loadError: '' })
        const result = await rpc('settings/read', { locale: currentLocale() })
        if (!result.ok) {
          if (!silent) update({ phase: 'error', loadError: result.error.message })
          return false
        }
        const value = result.value && typeof result.value === 'object' ? result.value : {}
        const settings = normalizeSettings(value.settings)
        const defaults = value.defaults && typeof value.defaults === 'object' ? value.defaults : {}
        const icons = Array.isArray(defaults.icons)
          ? defaults.icons.filter((key) => typeof key === 'string' && key !== '')
          : []
        const engines = Array.isArray(defaults.searchEngines)
          ? defaults.searchEngines
            .filter((item) => item && typeof item.name === 'string' && typeof item.url === 'string')
            .map((item) => ({ name: item.name, url: item.url }))
          : []
        const models = await rpc('models/list', {})
        update((previous) => {
          const keep = silent && previous.phase === 'ready' && previous.dirty === true
          return {
            ...previous,
            phase: 'ready',
            loadError: '',
            saved: settings,
            draft: keep ? previous.draft : settings,
            dirty: keep,
            revision: typeof value.revision === 'number' ? value.revision : previous.revision,
            status: value.status && typeof value.status === 'object' ? value.status : previous.status,
            defaults: {
              actions: Array.isArray(defaults.actions) ? defaults.actions : [],
              searchEngines: engines.length > 0 ? engines : PRESET_ENGINES,
              icons: icons.length > 0 ? icons : DEFAULT_ICON_KEYS,
            },
            models: models.ok ? models.value : previous.models,
            token: previous.token + 1,
          }
        })
        return true
      }, [update])

      /** 立即写回：开关 / 单选 / 滑块松手 / 「保存」。失败回滚到服务器值。 */
      const commit = useCallback(async (updater, force) => {
        const previous = store.current
        if (previous.writing || previous.draft === null) return false
        const next = typeof updater === 'function' ? updater(previous.draft) : updater
        if (force !== true && sameSettings(next, previous.draft)) return true
        update({ draft: next, writing: true, writeError: '', notice: '' })
        const result = await rpc('settings/write', {
          settings: next,
          revision: store.current.revision,
          locale: currentLocale(),
        })
        if (result.ok) {
          const value = result.value && typeof result.value === 'object' ? result.value : {}
          const settings = normalizeSettings(value.settings !== undefined ? value.settings : next)
          update((current) => ({
            ...current,
            saved: settings,
            draft: settings,
            dirty: false,
            revision: typeof value.revision === 'number' ? value.revision : current.revision,
            writing: false,
            writeError: '',
            token: current.token + 1,
          }))
          return true
        }
        update((current) => ({
          ...current,
          draft: current.saved,
          dirty: false,
          writing: false,
          writeError: result.error.message,
          token: current.token + 1,
        }))
        return false
      }, [update])

      /** 延迟保存：只改本地草稿，等用户点「保存」。 */
      const setDraft = useCallback((updater) => {
        update((previous) => {
          if (previous.draft === null) return previous
          const next = typeof updater === 'function' ? updater(previous.draft) : updater
          return { ...previous, draft: next, dirty: !sameSettings(next, previous.saved), notice: '' }
        })
      }, [update])

      const revert = useCallback(() => {
        update((previous) => ({ ...previous, draft: previous.saved, dirty: false, writeError: '', notice: '' }))
      }, [update])

      const reset = useCallback(async () => {
        const previous = store.current
        if (previous.writing) return false
        update({ writing: true, writeError: '', notice: '' })
        const result = await rpc('settings/reset', { locale: currentLocale() })
        if (result.ok) {
          const value = result.value && typeof result.value === 'object' ? result.value : {}
          const settings = normalizeSettings(value.settings)
          update((current) => ({
            ...current,
            saved: settings,
            draft: settings,
            dirty: false,
            revision: typeof value.revision === 'number' ? value.revision : current.revision,
            writing: false,
            token: current.token + 1,
          }))
          return true
        }
        update((current) => ({ ...current, writing: false, writeError: result.error.message }))
        return false
      }, [update])

      const restartHelper = useCallback(async () => {
        update({ restarting: true, actionError: '' })
        const result = await rpc('helper/restart', {})
        update((current) => ({
          ...current,
          restarting: false,
          status: result.ok && result.value && result.value.status
            ? result.value.status
            : current.status,
          actionError: result.ok ? '' : `${t('status.restartFailed')}: ${result.error.message}`,
        }))
      }, [update])

      const testHelper = useCallback(async () => {
        update({ test: null })
        const result = await rpc('helper/test', { text: t('toolbar.test.sample') })
        if (result.ok && result.value && result.value.ok === true) {
          update({ test: { tone: 'ok', message: t('toolbar.test.ok') } })
          return
        }
        const message = result.ok
          ? (result.value && typeof result.value.message === 'string' && result.value.message !== ''
            ? result.value.message
            : t('toolbar.test.failed'))
          : `${t('toolbar.test.failed')}: ${result.error.message}`
        update({ test: { tone: 'error', message } })
      }, [update])

      const adoptStatus = useCallback((status) => {
        update((previous) => (previous.status === status ? previous : { ...previous, status }))
      }, [update])

      const adoptPushed = useCallback((pushed) => {
        update((previous) => {
          if (previous.phase !== 'ready') return previous
          const keep = previous.dirty === true || previous.writing
          return {
            ...previous,
            saved: pushed.settings,
            draft: keep ? previous.draft : pushed.settings,
            dirty: keep,
            revision: pushed.revision >= 0 ? pushed.revision : previous.revision,
            notice: keep ? t('page.remoteChanged') : previous.notice,
            token: previous.token + 1,
          }
        })
      }, [update])

      return {
        state,
        update,
        load,
        commit,
        setDraft,
        revert,
        reset,
        restartHelper,
        testHelper,
        adoptStatus,
        adoptPushed,
      }
    }

    /* ───────────────────────── 设置页根组件 ───────────────────────── */

    function SettingsPage(props) {
      const ctrl = useSelectionSettings()
      const { state, load, commit, adoptStatus, adoptPushed } = ctrl
      const [dialog, setDialog] = useState(null)
      const pushed = useBusSnapshot(selectPushed)
      const status = useBusSnapshot(selectStatus)
      const epoch = useBusSnapshot(selectEpoch)
      const quoteSeq = useBusSnapshot(selectQuoteSeq)
      const [, setLocaleTick] = useState(0)
      // settings.section 的宿主 props：关闭设置面板（壳层拥有开合状态）。
      const closePanel = props !== null && typeof props === 'object' && typeof props.close === 'function'
        ? props.close
        : null

      // 文案跟随界面语言：locale 变化时强制重渲染。
      useEffect(() => {
        const locale = ctxRef && ctxRef.locale
        if (!locale || typeof locale.subscribe !== 'function') return undefined
        return locale.subscribe(() => { setLocaleTick((value) => value + 1) })
      }, [])

      useEffect(() => { void load({ silent: epoch > 0 }) }, [load, epoch])
      useEffect(() => { if (status !== null) adoptStatus(status) }, [status, adoptStatus])
      useEffect(() => { if (pushed !== null) adoptPushed(pushed) }, [pushed, adoptPushed])

      // 设置页开着时来了新引用：关掉面板，让用户看到输入框里的引用。
      // 挂载时已存在的 pending 引用不算（seenQuoteSeq 初值），避免一打开面板就被关掉。
      const closeRef = useRef(closePanel)
      closeRef.current = closePanel
      const seenQuoteSeq = useRef(quoteSeq)
      useEffect(() => {
        if (quoteSeq === seenQuoteSeq.current) return
        seenQuoteSeq.current = quoteSeq
        if (closeRef.current !== null) closeRef.current()
      }, [quoteSeq])

      // 卸载（关闭设置面板）时若还有未保存的修改，自动提交一次，避免静默丢失。
      const commitRef = useRef(commit)
      commitRef.current = commit
      const dirtyRef = useRef(false)
      dirtyRef.current = state.dirty
      useEffect(() => () => {
        if (dirtyRef.current) void commitRef.current((current) => current, true)
      }, [])

      const draft = state.draft
      const openDialog = useCallback((next) => { setDialog(next) }, [])
      const closeDialog = useCallback(() => { setDialog(null) }, [])
      const page = {
        state,
        draft,
        ctrl,
        commit,
        setDraft: ctrl.setDraft,
        update: ctrl.update,
        testHelper: ctrl.testHelper,
        restartHelper: ctrl.restartHelper,
        openDialog,
        closeDialog,
      }
      const icons = state.defaults.icons

      const body = []
      if (state.phase === 'loading') {
        body.push(h('p', { key: 'loading', className: 'sa-hint' }, t('page.loading')))
      } else if (state.phase === 'error') {
        body.push(h('div', { key: 'error', className: 'sa-error-card', role: 'alert' },
          h(Icon, { name: 'warning', size: 16 }),
          h('div', { className: 'sa-error-body' },
            h('div', { className: 'sa-error-title' }, t('page.loadFailed')),
            h('div', { className: 'sa-error-text' }, state.loadError)),
          h('button', { type: 'button', className: 'sa-btn', onClick: () => { void load() } }, t('page.retry'))))
      } else if (draft !== null) {
        body.push(h(StatusCard, { key: 'status', page }))
        if (state.writeError !== '') {
          body.push(h('div', { key: 'write-error', className: 'sa-note', 'data-tone': 'error', role: 'alert' },
            h('span', { className: 'sa-note-text' }, `${t('page.saveFailed')}: ${state.writeError}`),
            h('button', {
              type: 'button',
              className: 'sa-btn',
              onClick: () => { ctrl.update({ writeError: '' }) },
            }, t('page.dismiss'))))
        }
        if (state.actionError !== '') {
          body.push(h('div', { key: 'action-error', className: 'sa-note', 'data-tone': 'error', role: 'alert' },
            h('span', { className: 'sa-note-text' }, state.actionError),
            h('button', {
              type: 'button',
              className: 'sa-btn',
              onClick: () => { ctrl.update({ actionError: '' }) },
            }, t('page.dismiss'))))
        }
        if (state.notice !== '') {
          body.push(h('div', { key: 'notice', className: 'sa-note', 'data-tone': 'info', role: 'status' },
            h('span', { className: 'sa-note-text' }, state.notice),
            h('button', {
              type: 'button',
              className: 'sa-btn',
              onClick: () => { ctrl.update({ notice: '' }) },
            }, t('page.dismiss'))))
        }
        body.push(h(EnableCard, { key: 'enable', page }))
        body.push(h(ToolbarCard, { key: 'toolbar', page }))
        body.push(h(WindowCard, { key: 'window', page }))
        body.push(h(ActionsCard, { key: 'actions', page, openDialog }))
        body.push(h(AdvancedCard, { key: 'advanced', page, openDialog }))
        if (state.dirty) {
          body.push(h('div', { key: 'savebar', className: 'sa-savebar' },
            h('span', { className: 'sa-savebar-text' }, t('page.unsaved')),
            h('button', {
              type: 'button',
              className: 'sa-btn',
              disabled: state.writing,
              onClick: () => { ctrl.revert() },
            }, t('page.revert')),
            h('button', {
              type: 'button',
              className: 'sa-btn sa-btn-primary',
              disabled: state.writing,
              onClick: () => { void commit((current) => current, true) },
            }, t('page.save'))))
        }
      }

      let overlay = null
      if (dialog !== null && draft !== null) {
        if (dialog.kind === 'action') {
          overlay = h(ActionDialog, {
            mode: dialog.mode,
            item: dialog.item,
            icons,
            defaultEnabled: dialog.defaultEnabled === true,
            onClose: closeDialog,
            onSubmit: (action) => {
              closeDialog()
              ctrl.setDraft((current) => ({
                ...current,
                actions: dialog.mode === 'add'
                  ? [...current.actions, action]
                  : current.actions.map((item) => (item.id === action.id ? action : item)),
              }))
            },
          })
        } else if (dialog.kind === 'engine') {
          overlay = h(EngineDialog, {
            value: draft.searchEngine,
            presets: state.defaults.searchEngines,
            onClose: closeDialog,
            onSubmit: (value) => {
              closeDialog()
              ctrl.setDraft((current) => ({ ...current, searchEngine: value }))
            },
          })
        } else if (dialog.kind === 'filter') {
          overlay = h(FilterDialog, {
            value: draft.filterList,
            onClose: closeDialog,
            onSubmit: (value) => {
              closeDialog()
              ctrl.setDraft((current) => ({ ...current, filterList: value }))
            },
          })
        } else if (dialog.kind === 'confirm-reset') {
          overlay = h(ConfirmDialog, {
            title: t('actions.reset.title'),
            body: t('actions.reset.body'),
            confirmLabel: t('actions.reset'),
            danger: true,
            onClose: closeDialog,
            onConfirm: () => { closeDialog(); void ctrl.reset() },
          })
        } else if (dialog.kind === 'confirm-delete') {
          overlay = h(ConfirmDialog, {
            title: t('actions.delete.title'),
            body: t('actions.delete.body', { name: dialog.item.name }),
            confirmLabel: t('actions.delete'),
            danger: true,
            onClose: closeDialog,
            onConfirm: () => {
              closeDialog()
              ctrl.setDraft((current) => ({
                ...current,
                actions: current.actions.filter((item) => item.id !== dialog.item.id),
              }))
            },
          })
        }
      }

      return h(React.Fragment, null,
        h(StyleTag),
        h('div', { className: 'sa-page' }, body, overlay))
    }

    /* ───────────────────────── 插件入口 ───────────────────────── */

    return {
      inject: ['slots', 'locale'],
      apply(ctx) {
        ctxRef = ctx
        translate = ctx.locale.bind(NS)
        ctx.effect(() => ctx.locale.register(NS, 'zh', ZH), 'selection-assistant: zh dictionary')
        ctx.effect(() => ctx.locale.register(NS, 'en', EN), 'selection-assistant: en dictionary')
        restorePendingQuote()

        // Host 连接代次变化时让设置页重新拉取，并重新对齐事件游标。
        ctx.effect(() => {
          const off = ctx.on('connection/reset', () => {
            bus.epoch += 1
            poll.cursor = -1
            poll.epoch = null
            notifyBus()
          })
          return () => { off() }
        }, 'selection-assistant: connection reset')

        // 插件卸载时无条件停掉轮询、宽限定时器与引用重试定时器。
        ctx.effect(() => () => { stopPolling(); clearQuoteRetry() }, 'selection-assistant: polling teardown')

        ctx.slots.inject('shell.overlay', () => ctx.slots.register({
          name: 'shell.overlay',
          id: 'selection-assistant-events',
        }, EventBridge))

        ctx.slots.inject('conversation.composer.dock', () => ctx.slots.register({
          name: 'conversation.composer.dock',
          id: 'selection-assistant-quote',
        }, QuoteBridge))

        ctx.slots.inject('settings.section', () => ctx.slots.register({
          name: 'settings.section',
          id: SECTION_ID,
          order: SECTION_ORDER,
          label: () => t('nav.label'),
        }, SettingsPage))

        ctx.slots.inject('settings.section.icon', () => ctx.slots.register({
          name: 'settings.section.icon',
          id: SECTION_ID,
        }, SectionIcon))
      },
    }
  },
})
