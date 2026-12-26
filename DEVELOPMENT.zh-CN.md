# 开发指南

[English](DEVELOPMENT.md) | **简体中文**

HardwareDeck 是一个 Windows .NET Framework 4.8 可执行程序，运行时加载 WPF 视图。
构建使用 Windows Framework C# 编译器，无需 NuGet 还原或 .NET SDK。
项目作为独立仓库开发和发布。

## 构建与验证

在仓库根目录运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Build.ps1 -OutputPath .local/build/HardwareDeck.exe
powershell -NoProfile -ExecutionPolicy Bypass -File Test.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Packaging.Tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Startup.Tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Gpu.Tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Display.Tests.ps1
```

关闭正在运行的监控窗口后，不带 `-OutputPath` 执行 `Build.ps1` 可更新根目录的可执行文件。
构建会复制视图和运行配置，仅在传感器标签文件缺失时创建它，并嵌入应用图标。
本地传感器偏好会保留。启动脚本仅在需要时构建；修改源码后需要重新构建。

[scripts/Compiler.ps1](scripts/Compiler.ps1) 集中管理应用和测试脚本使用的编译器路径、
Framework 引用和生产源码发现逻辑。直接位于 `src` 下的所有生产 C# 文件会一同编译。
核心测试程序选择自己的入口点，因此可以访问内部类，而不必维护第二份生产文件清单。
界面测试使用实际构建的应用程序集。

| 检查 | 范围 |
| --- | --- |
| `Test.ps1` | 传感器契约、窗口状态、网络速率、预设策略、读回、worker 生命周期 |
| `tests/Packaging.Tests.ps1` | 首次构建、资源复制、启动器行为、无效 worker 请求 |
| `tests/Startup.Tests.ps1` | 使用模拟任务检查启动任务校验、启动路径选择与取消处理 |
| `tests/Gpu.Tests.ps1` | 子进程崩溃／卡住、恢复、管道校验、父进程退出清理及有界日志 |
| `tests/Display.Tests.ps1` | 实际 WPF 布局、功耗／OC 状态、过期数据与 1080p 缩放 |

自动化测试使用样例数据或模拟硬件后端，不会改变硬件模式。
界面预览写入 `.local/display-tests/renders`。
CI 执行相同命令，但没有 Alienware 硬件。实机验收见 [VERIFICATION.md](VERIFICATION.zh-CN.md)。

只读诊断和预览导出：

```powershell
.\HardwareDeck.exe --probe C:\path\snapshot.json
.\HardwareDeck.exe --preview C:\path\preview.png
```

诊断会采集快照后退出。预览捕获的是实时面板，而非测试样例数据。
这两种操作都不会修改保存的窗口位置。完整传感器访问仍需管理员权限。
诊断内容包含机器信息，默认保留在本地。

## 源码结构

| 区域 | 文件与职责 |
| --- | --- |
| 入口 | [Program.cs](src/Program.cs)：面板、诊断／预览及内部 worker 命令路由 |
| 面板 | [DeckWindow.cs](src/DeckWindow.cs)：窗口生命周期、采样、布局和读数更新 |
| 界面分区 | [DeckWindow.Presets.cs](src/DeckWindow.Presets.cs)：控制状态与请求；[DeckWindow.History.cs](src/DeckWindow.History.cs)：曲线；[DeckWindow.Tiles.cs](src/DeckWindow.Tiles.cs)：可复用传感器卡片 |
| 视图 | [View.xaml](View.xaml)：英文标签、布局和样式 |
| 采样 | [Collector.cs](src/Collector.cs)：协调各读取器；[Snapshot.cs](src/Snapshot.cs)：共享数据和显式快照序列化 |
| 传感器 | [SystemReader.cs](src/SystemReader.cs)、[CpuTelemetry.cs](src/CpuTelemetry.cs)、[XtuVoltageReader.cs](src/XtuVoltageReader.cs)、[NetworkReader.cs](src/NetworkReader.cs) |
| GPU 隔离 | [NvidiaReader.cs](src/NvidiaReader.cs)：非阻塞缓存与恢复；[GpuProcess.cs](src/GpuProcess.cs)：进程／Job 所有权；[GpuWorker.cs](src/GpuWorker.cs)：管道协议；[NvmlReader.cs](src/NvmlReader.cs)：仅在子进程使用的原生读取器 |
| 共享基础设施 | [ProcessJob.cs](src/ProcessJob.cs) 为 GPU 子进程和临时 AWCC 前端分别创建 Windows Job。[XtuConnection.cs](src/XtuConnection.cs) 为 CPU 预设和电压维护独立的只读通道。 |
| 诊断 | [DiagnosticLog.cs](src/DiagnosticLog.cs)：有大小限制的故障／恢复及托管异常日志 |
| 固件 | [AwccReader.cs](src/AwccReader.cs)：WMI 温度、风扇与受保护的散热写入；[ThermalModes.cs](src/ThermalModes.cs)：发现的预设元数据 |
| 配置 | [SensorConfiguration.cs](src/SensorConfiguration.cs)：传感器标签和 CPU 温度源选择 |
| 预设规则 | [PresetControl.cs](src/PresetControl.cs)：标准模式常量／顺序／名称、目标解析和校验事务 |
| 预设执行 | [PresetBackend.cs](src/PresetBackend.cs)：真实读取器与操作；[AwccPresetBridge.cs](src/AwccPresetBridge.cs)：AWCC 原生控件和私有桌面所有权 |
| Worker 协议 | [PresetWorker.cs](src/PresetWorker.cs)：有界 JSON 输入、进程隔离、会话互斥锁、结果处理和超时 |
| CPU 读回 | [CpuPresetReader.cs](src/CpuPresetReader.cs)：只读 XTU 契约与 OEM 配置匹配；[CpuLimits.cs](src/CpuLimits.cs)：当前上限与核心元数据；[DeckWindow.CpuLimits.cs](src/DeckWindow.CpuLimits.cs)：只读上限栏 |
| 窗口状态 | [WindowPreferences.cs](src/WindowPreferences.cs)、[WindowPlacementSession.cs](src/WindowPlacementSession.cs)：持久化、屏幕身份和 DPI 恢复 |
| 外观 | [WindowAppearance.cs](src/WindowAppearance.cs)：原生边框与内嵌图标 |

面板分区是同一个 `DeckWindow` 类的 partial 声明。
它们共享一套采样生命周期和请求状态；拆分文件不会创建额外窗口、采集器或控制路径。

## 执行路径

**监控：**`Collector.Sample` 将系统、CPU、GPU、AWCC 和网络读数汇总为快照。
散热模式变化时，会强制刷新 CPU 功耗上限读回。
窗口在自身 dispatcher 上更新，曲线历史在内存中保留 120 秒。
较新的 worker 结果优先于较旧的采样快照。采样时间无效或晚于当前时间时，面板禁用预设切换。
系统时间回拨后，面板重新记录历史。图表复用已有控件，仅在尺寸或刻度变化时重绘坐标轴。
读数缺失时曲线断开，恢复后从新数据点开始绘制。

**XTU 监控**通过 [XtuPoller](src/XtuPoller.cs) 为两个只读通道各分配一个后台线程。
成功后等待一秒，连续失败后依次等待 2、4、8 秒，最长等待 8 秒。监控用 WCF 操作超时为 1.5 秒。
单调时钟会丢弃耗时达到四秒的结果。读取失败或四秒未获得有效数据时，上次读数仅供显示，
自采样起满 15 秒清除。散热档位变化或预设请求完成会使旧结果失效。
独立的预设 worker 仍强制同步读回，单次操作超时为 650 毫秒。

[SensorTiming](src/SensorTiming.cs) 将慢读（至少 750 毫秒）、故障和恢复事件写入有大小限制的
本地运行日志。同一来源连续出现相同状况时，每 30 秒最多记录一次。正常采样仅保留在内存中。

**GPU 采样：**同一个 EXE 的内部 `--gpu-worker` 入口每秒读取 NVML，发送有长度限制的 JSON 行。
它不加载界面，也不改变硬件设置。父进程先将子进程纳入随关闭清理的 Windows Job，
再发送启动握手；采集器仅访问内存缓存。五秒响应期限与单调时钟过期判断会丢弃停滞数据。
故障时清空 GPU 读数、关闭自己拥有的子进程，按 5/10/20/40/60 秒延迟重试，上限 60 秒。
连续十帧正常读数重置延迟。关闭面板会取消重试并释放 Job。
测试使用独立样例程序，包括窗口型 EXE 管道与启动无输入时的超时检查。

**预设切换：**界面通过 `PresetPolicy` 解析请求，锁定控件并启动 `PresetWorker`。
Worker 获取最新状态，使用 `LocalPresetBackend` 调用 AWCC 或允许列表内的散热写入接口。
连续四次匹配读回后才确认完成。随后界面使读回缓存失效，并显示实际状态。
后台桥接仅拥有和清理自己启动的前端。

硬件相关规则应保留在预设／固件层。
界面代码应使用读回结果和共享模式目录，不应根据被点击的按钮推断 OC 状态，也不应重复定义固件 ID。
修改 worker 时，应保留请求边界、失败状态和所有权检查。
详细契约见 [PRESET-CONTROLS.md](PRESET-CONTROLS.zh-CN.md)。

## 约定与本地文件

C# 使用四空格缩进、展开的控制流，以及单独占行的大括号，
具体见 [.editorconfig](.editorconfig)。每个读取器或传输层应专注于单一来源。
新增生产文件应直接放在 `src` 中，应用与核心测试构建会自动发现。
界面文字保持英文，对外可见的变更记录在 [CHANGELOG.md](CHANGELOG.zh-CN.md)。

图标源文件为 [assets/HardwareDeck.svg](assets/HardwareDeck.svg)，使用
`powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Build-Icon.ps1` 重新生成。

可执行文件、本地传感器标签、检查输出和测试产物均被 Git 忽略。
开发输出放在 `.local`。
用户窗口偏好与启动错误位于 `%LOCALAPPDATA%\HardwareDeck`；
正常监控不会定期导出数据。

## 受管理的启动

日常启动使用 [STARTUP.md](STARTUP.zh-CN.md) 中说明的受保护任务安装。
`scripts/StartupTask.ps1` 定义固定任务契约、校验和启动路由；
`scripts/Manage-Startup.ps1` 负责管理员配置、修复和卸载。
`DashboardInstance.cs` 按用户与会话保护普通 GUI 单实例，
不阻止诊断、预览和预设 worker。Manifest 保持 `asInvoker`。

源码更新不会自动替换特权安装副本。
在普通终端使用 `Manage-HardwareDeck.cmd Repair` 暂存新构建并批准安装；
本地传感器标签修改也通过该步骤部署。
启动脚本从自身 PowerShell 运行时导入系统模块，
因此从 PowerShell 7 父进程继承不同模块搜索路径时，快捷方式仍能工作。

## 文档语言

英文文件（`*.md`）是默认入口。每份文档都有对应的简体中文文件（`*.zh-CN.md`），
标题下方提供语言切换。
修改文档时，应同步更新两个版本，保持章节覆盖、命令、标识符、配置示例、日期和验证边界一致。
中文文档链接应指向对应中文版；源码和外部链接保持原目标。
上游许可证声明保留原文。
