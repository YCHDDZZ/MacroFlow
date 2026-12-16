<div align="center">
  <img src="src/MacroFlow.App/Assets/MacroFlow_40.png" alt="MacroFlow 标志" width="64" />
  <h1>MacroFlow</h1>
  <p><strong>更自由的夜间宏队列调度</strong></p>
  <p>
    <img src="https://img.shields.io/badge/version-1.0.0-2563EB?style=flat-square" alt="version 1.0.0" />
    <img src="https://img.shields.io/badge/platform-Windows%20x64-0F172A?style=flat-square" alt="Windows x64" />
    <img src="https://img.shields.io/badge/framework-.NET%208%20%7C%20WPF-512BD4?style=flat-square" alt=".NET 8 WPF" />
    <img src="https://img.shields.io/badge/license-MIT-A16207?style=flat-square" alt="MIT license" />
  </p>
  <p>
    <a href="#功能一览">功能一览</a> ·
    <a href="#快速开始">快速开始</a> ·
    <a href="#使用方式">使用方式</a> ·
    <a href="#工程结构">工程结构</a> ·
    <a href="#构建与验证">构建与验证</a> ·
    <a href="#实现要点">实现要点</a> ·
    <a href="#已知边界">已知边界</a>
  </p>
</div>

**MacroFlow** 是基于 **C# / .NET 8 + WPF** 从零重构的 Windows 桌面键鼠宏与多批次定时调度工具。它把单段宏录制扩展为“多宏库 + 多批次 + 时间链调度”，可以在夜间按预定顺序自动回放多段宏。

交付形态是**免安装单文件 EXE**：目标机无需安装 .NET 运行时。运行期间不自动生成任何磁盘文件，状态只记忆在 `HKCU\Software\MacroFlow`，需要落盘时由用户显式导出。

> [!NOTE]
>
> 本仓库只发布可构建源码与说明文档。测试工程、构建产物、发布 EXE、注册表样例和本地开发配置均不入库。

## 功能一览

| 能力 | 说明 |
| --- | --- |
| 键鼠录制 | 全局低级钩子录制，跳过注入事件，带移动降噪与点击落点保留；停止录制时自动剔除结尾 300 ms，避免回放误点程序自身 |
| 高精度回放 | 独立线程 + `SendInput` + `Stopwatch`；虚拟桌面归一化坐标；暂停、停止、异常都会释放按键 |
| 多批次调度 | 每日定时、单次定时、顺延上一批次；支持轮次策略、轮间冷却、超时补跑 / 跳过过期、全局到点停止 |
| 内存宏库 | 录制后立即进入内存宏库；支持 Ctrl / Shift 与勾选多选，显示已选段数 |
| 批量处理 | 选择目标批次后，可把多段宏按顺序批量加入；也支持批量试播和批量删除 |
| 队列编辑 | 每项可设置重复次数、宏后冷却、独立倍速、启用状态；支持置顶、上移、下移、复制、移动、移除 |
| 运行控制 | 启动定时待命、立即运行全部、暂停 / 继续、跳过当前项 / 冷却、紧急停止 |
| 托盘与记忆 | 关闭窗口默认最小化到托盘，任务继续；方案变更约 1.5 秒自动记忆到注册表 |
| 零自动产文件 | 日志只在内存环形缓冲；只有用户手动导出宏、方案或日志时才写文件 |
| 单实例保护 | 互斥量阻止第二个实例，避免同一段宏被重复执行 |

### 两种运行模式

| 模式 | 用途 |
| --- | --- |
| **启动定时待命** | 按批次时间链执行，适合夜间无人值守；跨零点自动顺延，到点停止由看门狗取消运行 |
| **立即运行全部** | 忽略预定时刻，按队列顺序连续执行，适合调试和临时补跑 |

## 快速开始

### 下载运行

1. 从 [Releases](https://github.com/YCHDDZZ/MacroFlow/releases/tag/v1.0.0) 下载 `MacroFlow.exe`，或直接下载[单文件 EXE](https://github.com/YCHDDZZ/MacroFlow/releases/download/v1.0.0/MacroFlow.exe)。
2. 双击运行，无需安装、无需 .NET 运行时。
3. 点击 **● 录制**，完成操作后点击 **■ 停止录制**，宏会进入内存宏库。
4. 新增批次并把宏加入队列，选择 **启动定时待命** 或 **立即运行全部**。

> [!IMPORTANT]
>
> 请只在自己拥有操作权限的设备和场景中使用。调度会真实控制键鼠，紧急停止快捷键为 `Ctrl+Shift+Alt+P` 或 `Pause`，仅在调度 / 回放活动时生效。

### 从源码构建

需要 **.NET 8 SDK**。

```powershell
# 编译（Release）
dotnet build MacroFlow.sln -c Release

# 纯净单文件发布
dotnet publish src/MacroFlow.App/MacroFlow.App.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o "publish/MacroFlow"
```

发布目录中只应有一个 `MacroFlow.exe`。

## 使用方式

### 录制宏

1. 点击顶部 **● 录制**。
2. 操作键鼠，MacroFlow 在后台记录事件。
3. 点击 **■ 停止录制**。
4. 宏进入内存宏库，不产生文件；停止按钮那一下点击会被自动剔除。

### 组建批次

1. 左侧点击 **+ 新增** 创建批次。
2. 设置触发方式：每日定时 / 单次定时 / 顺延上一批次。
3. 设置轮次策略、轮间冷却与超时策略。
4. 从宏库把宏加入队列，设置重复次数、宏后冷却、倍速与启用状态。

### 批量处理宏

1. 在内存宏库勾选多段宏，或按住 `Ctrl` / `Shift` 多选。
2. 在“目标批次”下拉框中选择批次。
3. 点击 **批量加入**，选中的宏会按宏库顺序加入该批次。
4. 也可使用 **批量试播** 或 **批量删除**；运行中批量编辑会被锁定。

> [!NOTE]
>
> 批量加入会按宏库原始顺序处理，不随点击顺序漂移；加入后会自动切换到目标批次并选中最后一项。

### 运行与停止

- **启动定时待命**：按时间链运行。
- **立即运行全部**：忽略预定时刻，立即顺序执行。
- 运行中可暂停 / 继续、跳过当前项、跳过冷却、紧急停止。
- 窗口关闭默认进入托盘，任务继续；托盘菜单退出才真正结束。
- 系统关机 / 注销会放行关闭，不会被托盘模式阻止。

## 工程结构

```text
MacroFlow/
├─ MacroFlow.sln
├─ src/
│  ├─ MacroFlow.Core/          # 领域层：模型、编解码、时间链、状态机、环形日志、电源策略
│  ├─ MacroFlow.Win32/         # P/Invoke：低级钩子录制、SendInput 回放、热键、DPI、注册表
│  └─ MacroFlow.App/           # WPF： Theme、MVVM、MainWindow、托盘、显式导入导出
```

## 构建与验证

| 检查项 | 结果 |
| --- | --- |
| `dotnet build MacroFlow.sln -c Release` | 可构建 |
| 发布目录 | 仅 `MacroFlow.exe` 一个文件 |
| 启动后自动写盘 | 无 |
| 注册表状态 | 仅 `HKCU\Software\MacroFlow`，可一键清除 |

发布版已完成多批次跨零点、状态复位、全局到点停止、录制隔离、旧 `.rec` 解析、防休眠、零磁盘 I/O 与注册表读写等场景验证；测试工程不在公开仓库中。

## 实现要点

- **界面**：1280×980 工作台布局，状态区与日志区独立分行，批次列表选中时保留滚动位置，ClearType 字体渲染。
- **录制**：独立消息泵线程安装 `WH_MOUSE_LL` + `WH_KEYBOARD_LL`，回调只做轻量入队；默认 8 ms / 2 px 移动降噪。
- **运行期保护**：调度 / 试播时禁用录制、批次编辑、队列编辑；命令层再做一次校验，回放产生的合成点击不会改动方案。
- **回放**：虚拟桌面绝对坐标，独立高优先级线程；异常路径强制释放输入状态。
- **时间链**：按批次顺序计算绝对时间，跨零点顺延；超时按 `CatchUpImmediately` / `SkipExpired` 处理。
- **持久化**：`System.Text.Json` + `GZipStream` + 注册表；超过 2 MB 时降级为结构元数据并给出日志提示。
- **日志**：线程安全环形缓冲 5000 条，只推送 UI，不自动写盘。

## 版本基线

| 组成 | 版本 / 取值 |
| --- | --- |
| MacroFlow | `1.0.0` |
| 目标框架 | .NET 8，Windows x64 |
| 交付形态 | 自包含单文件 EXE |
| 发布 EXE | `66,629,436` 字节 |
| SHA-256 | `e478bc17344789a9592f8f78a05c115d3b4773f44b036f2b0512b35d3b52e24a` |

## 已知边界

- 内存日志退出后不保留；需要留存请手动导出。
- 外部 `.rec` 按当前虚拟屏幕边界换算归一化坐标，跨分辨率回放仍按录制时比例映射。
- 循环批次且未设置“到点自动停止”时会持续运行，日志会给出警告。
- 状态只写当前用户的注册表键，不做跨用户同步。
- 单文件 EXE 首次启动可能触发安全软件误报；请以源码构建和哈希校验为准。

> [!WARNING]
>
> MacroFlow 会真实模拟键盘和鼠标输入。请勿在无人确认的环境中运行未经验证的宏或方案。

## 许可

本项目以 **MIT License** 发布，详见 [LICENSE](LICENSE)。
