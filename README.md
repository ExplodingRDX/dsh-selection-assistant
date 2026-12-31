# 划词助手（Selection Assistant）

在任意 Windows 应用中选中文字，弹出悬浮工具栏，用 DSH 的模型做 **翻译 / 解释 / 总结 / 优化**，或 **搜索 / 复制 / 引用到当前对话**。交互设计参考了 Cherry Studio 的「划词助手」。

GitHub：[ExplodingRDX/dsh-selection-assistant](https://github.com/ExplodingRDX/dsh-selection-assistant) · [Releases](https://github.com/ExplodingRDX/dsh-selection-assistant/releases) · [问题反馈](https://github.com/ExplodingRDX/dsh-selection-assistant/issues) · [许可证：MITNC-1.1](LICENSE)

## 使用

1. 在 DSH 的 **设置 → 划词助手** 打开「启用」。
2. 在任意应用里用鼠标拖选、双击或 Shift+点击选中文字，工具栏会出现在选区下方。
3. 点击工具栏里的动作：
   - **翻译 / 解释 / 总结 / 优化**：结果在悬浮的结果窗口里流式显示，可复制、重新生成、朗读、调整透明度。标题栏的图钉可以把结果窗口钉住（置顶保留）；钉住后再翻译另一段会新开一个结果窗口，之前钉住的内容不会被覆盖。
   - **搜索**：用所选文字打开搜索引擎（Google / 百度 / Bing 或自定义）。
   - **复制**：复制所选文字。
   - **引用**：把所选文字以引用形式放进 DSH 当前对话的输入框，并唤起 DSH 窗口。

工具栏左侧的图标是拖拽手柄，按住可以移动整条工具栏。

## 设置项

| 分区 | 内容 |
| --- | --- |
| 启用 | 总开关；助手进程的编译/运行状态和错误信息 |
| 工具栏 | 取词方式（划词 / 长按 Ctrl / 快捷键）、紧凑模式、工具栏预览 |
| 功能窗口 | 跟随工具栏、记住大小、自动关闭、自动置顶、透明度 20%–100% |
| 功能 | 所有动作统一的模型与思考强度、动作列表（拖拽排序、启用/停用、编辑提示词、添加自定义动作）、搜索引擎；「重置」只恢复动作列表，其它设置保持不变 |
| 高级 | 应用筛选（默认 / 白名单 / 黑名单）、回复语言 |

所有会调用模型的动作（翻译、解释、总结、优化和自定义动作）**统一使用同一个模型**：在「功能」区的「模型」和「思考强度」里选择，默认跟随 DSH 的全局默认对话模型（连同它的思考强度）。

## 工作方式与注意事项

- 插件会运行一个 **Windows 原生助手进程**（C# / WPF，首次启用时用系统自带的 .NET Framework 编译器编译到 `~/.dsh/selection-assistant/bin/`）。它负责全局监听和悬浮窗；DSH 的 Host 进程只负责设置、模型调用和把结果流式送回助手进程。
- 助手进程会**全局监听鼠标和键盘事件**（只用于判断「选中文字」手势、Ctrl 长按和快捷键）。
- 读取选区优先使用 UI Automation：先读焦点控件，再读鼠标下方的元素及其上层节点（Chromium / Electron 应用，例如反重力、VS Code、浏览器，会把选区放在这些节点上而不是焦点控件上）。读不到时才**模拟 Ctrl+C** 并在读取后恢复剪贴板；这一步只在手势过程中出现过文本光标时进行，等待剪贴板的时间有上限，拿不到就放弃，不会让工具栏迟到。Acrobat / Acrobat Reader 的 PDF 页面不暴露 UI Automation，且它们自绘文本选择光标（不是系统 I 形光标），所以这两个进程按「拖选即取词」处理，直接走 Ctrl+C 取词。终端类应用（Windows Terminal、PowerShell、cmd 等）始终不取词，编辑器内嵌的终端面板也不会收到 Ctrl+C，以免 Ctrl+C 中断命令。「划词」模式下资源管理器、Excel、PowerPoint、截图工具等默认也不取词，改用 Ctrl 键或快捷键模式可解除。
- 选中的文字会**发送给你在 DSH 里配置的模型**。请不要在包含敏感信息的场景里使用。
- 关闭「启用」开关或卸载插件会结束助手进程。

## 已知限制

- **仅支持 Windows**（macOS / Linux 上插件可以安装和查看设置，但不会启动助手进程）。
- 以管理员权限运行的窗口无法取词（Windows UIPI 限制）。
- 不支持 Ctrl+A、Shift+方向键等键盘选区。
- 部分不支持 UI Automation 且不响应 Ctrl+C 的应用无法取词。

## 安装

前提：Windows 10/11 + DSH 桌面版（当前在 0.4.0-rc.2 上运行；0.3.0-rc.x 上亦可用）；系统自带的 .NET Framework 4.x 编译器（Windows 10/11 都有）。

### 从 GitHub 克隆后安装（推荐，方便更新）

1. 克隆仓库到本机任意位置（文件夹里直接就是 `package.json`）：

   ```sh
   git clone https://github.com/ExplodingRDX/dsh-selection-assistant.git D:\selection-assistant
   ```

2. 打开 DSH → 左侧 **插件** → 右上 **添加插件** → 填入这个文件夹的完整路径（例如 `D:\selection-assistant`）→ 确认安装。

   也可以在 `dsh` CLI 已加入 PATH 时用命令行：

   ```sh
   dsh plugin --profile desktop add D:\selection-assistant
   ```

3. 打开 **设置 → 划词助手**，打开「启用」。首次启用会用系统编译器编译原生助手（约半秒）。

### 直接让 DSH 从 GitHub 安装

```sh
dsh plugin --profile desktop add github:ExplodingRDX/dsh-selection-assistant
```

这种方式安装的是默认分支的最新提交。它不属于 npm 发布版，DSH 的版本更新不会自动替换它；需要更新时请按下面的「更新」操作，或改用前面的克隆方式安装。

### 离线安装

从 [Releases](https://github.com/ExplodingRDX/dsh-selection-assistant/releases) 下载对应版本的源码 ZIP 解压后，把包含 `package.json` 的文件夹加入插件（**添加插件** → 该文件夹完整路径），方法和克隆方式第 2 步相同。

### 手动拷贝文件夹

1. 把整个 `selection-assistant` 文件夹拷到那台电脑的一个固定位置，例如 `C:\Users\<用户名>\dsh-plugins\selection-assistant`。整个文件夹约 350 KB，没有第三方依赖，不需要联网装依赖。
2. 在那台电脑的 DSH 里打开 **插件** 页面，点右上角 **添加插件**，输入这个本地目录的完整路径并确认。
3. 打开 **设置 → 划词助手**，打开「启用」。首次启用会用系统编译器编译原生助手（约半秒）。

## 更新

- **克隆方式安装**：执行 `git -C D:\selection-assistant pull` 拉取新代码，然后在 DSH 插件页把「划词助手」关掉再打开（或重启 DSH），让 DSH 重新加载本地插件。
- **`github:` 方式安装**：先在插件页移除旧版，再重新添加 `github:ExplodingRDX/dsh-selection-assistant` 获取最新提交。

## 注意

- 本地目录安装是**链接**这个目录而不是复制它：目录不要删除或移动，否则插件失效（重新添加即可）。卸载插件只会断开链接，不会删文件夹。
- 设置不随插件走：`~/.dsh/selection-assistant/settings.json` 每台电脑独立，新电脑上默认关闭，需要重新配置。
- 路径尽量只用英文、不含空格。
- 插件没有声明 DSH 版本要求：版本不同的 DSH 不会拦截安装，但内部接口变化可能导致激活失败，插件页会显示原因。
- DSH 0.3 起 cordis 会严格检查服务注入：插件必须在 `inject` 里声明用到的子服务（例如 `connection.authentication`），否则访问时会抛 `cannot get property ... without inject`；同时 WebServer 路由未声明 `auth` 时默认按 `required` 鉴权。本插件的 RPC 路由因此显式声明 `auth: 'anonymous'`，凭据校验由插件自己调用 `connection.authentication.authenticate()` 完成，未持凭据的请求仍会被 401 拒绝。

## 数据与排查

- 设置保存在 `~/.dsh/selection-assistant/settings.json`；原生助手可执行文件编译到 `~/.dsh/selection-assistant/bin/`。
- 日志：`~/.dsh/selection-assistant/host.log`（Host 半）和 `%LOCALAPPDATA%\DSH\selection-assistant\helper.log`（原生助手）。
- 调试：`settings.json` 里的 `debug: true` 会让原生助手接受「注入的」鼠标/键盘事件（仅用于自动化测试），改完后重新开关一次「启用」生效；平时请保持 `false`。

## 许可证

本项目采用 **MIT + No Capture License（MITNC-1.1）**，SPDX 标识 `LicenseRef-MITNC-1.1`，完整条款见 [LICENSE](LICENSE)。

这是 source-available（源码可用）许可，不是 OSI 开源许可：在 MIT 式的使用、修改、分发授权之上，明确保留文本与数据挖掘权利，不向实施「不对称研究限制」或「不对称 VIP 门控」的 AI 实验室（Excluded Party）授予任何权利；其他个人和公司可正常使用、修改、分发与商用。`NC` 指 **No Capture**，不是 NonCommercial。

交互设计参考了 Cherry Studio 的「划词助手」；本项目的默认提示词已重写，预置应用黑名单为独立整理。本项目为非官方插件，与 Cherry Studio 官方无关。
