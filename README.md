# Windows 进程分析器（ProcessAnalyzer）

> 《操作系统课程设计》—— 操作系统设计篇 课题 A：Windows 进程分析器
>
> C# / .NET 8.0-windows / WPF / Win32 P/Invoke（kernel32 · ntdll · user32 · advapi32 · dwmapi）

一个模拟并超越 Windows 原生“任务管理器”的桌面级系统分析工具：**进程全生命周期监控、父子拓扑树分析、
模块（DLL）与线程状态透视、资源占用统计、快照导出**。

---

## 目录

- [界面预览](#界面预览)
- [功能清单](#功能清单)
- [技术架构](#技术架构)
- [关键技术实现](#关键技术实现)
- [构建与运行](#构建与运行)
- [验收测试](#验收测试)
- [目录结构](#目录结构)
- [已知限制](#已知限制)

---

## 界面预览

**主界面（列表视图 + 选中进程详情）**

![主界面](docs/screenshots/01-overview.png)

**进程父子拓扑树（全部展开）** —— `explorer.exe → chrome.exe → chrome.exe` 逐层缩进展示

![进程树](docs/screenshots/02-process-tree.png)

**已加载模块（DLL 依赖分析）** —— 基地址十六进制对齐、按大小降序

![模块列表](docs/screenshots/03-modules.png)

**活动线程透视** —— 线程状态、等待原因、累计 CPU 时间

![线程列表](docs/screenshots/04-threads.png)

**系统资源页** —— 内存构成饼图（前 8 名进程 + 其他 + 可用）与硬件监控

![系统资源](docs/screenshots/06-system-resources.png)

**深色主题**（标题栏同步跟随主题）

![深色主题](docs/screenshots/05-dark-theme.png)

---

## 功能清单

### 3.1 进程全景枚举与实时监控

| 需求 | 实现 |
| --- | --- |
| 进程名称 / PID | `System.Diagnostics.Process` + Toolhelp32 快照 |
| **父进程 ID（PPID）** | `CreateToolhelp32Snapshot` + `Process32FirstW/NextW`（托管 API 不提供父进程） |
| 会话 ID / 架构（x64 / x86 / ARM64） | `Process.SessionId`；`IsWow64Process2`（回退 `IsWow64Process`） |
| **CPU 使用率（%）** | `TotalProcessorTime` 增量 ÷ 采样间隔 ÷ 逻辑核心数，按 PID 保存基线并处理 PID 复用 |
| 工作集 / 专用工作集（MB） | `WorkingSet64` / `PrivateMemorySize64` |
| 线程数 / 句柄数 / 优先级 | `Process.Threads`（或 Toolhelp 计数）/ `HandleCount` / `PriorityClass`（界面显示中文） |
| 运行状态（运行中 / 无响应） | 自实现 `SendMessageTimeout(WM_NULL, 120ms)`，避免 `Process.Responding` 的 5 秒超时 |
| 启动时间 / 映像路径 | `Process.StartTime`；`QueryFullProcessImageNameW`（权限要求最低，受保护进程也能取到路径） |

### 3.2 进程父子拓扑树

- 依据 `PID / PPID` 构建多叉树，再**先序遍历压平成带缩进的行**（仍使用 `DataGrid`，保留虚拟化与滚动性能）。
- 父进程已退出（孤儿进程）自动挂到根节点；父子关系成环时通过可达性分析兜底，不会死循环。
- 展开状态按 PID 保存，刷新后依然保持；支持“全部展开 / 全部折叠”、双击行或 `空格` 切换子树。
- 排序时保持“父节点先于子节点”的约束：父节点内部再按当前排序列排序。

### 3.3 进程深度透视（三个 Tab）

| Tab | 内容 |
| --- | --- |
| 常规概览 | 映像路径、**完整命令行**、所属用户、文件描述 / 厂商 / 版本、启动时间、运行时长、累计 CPU 时间、优先级、会话、架构、线程/句柄、内存；右侧为该进程 CPU 走势折线图（**纵轴按窗口内峰值自适应**，并标注「当前 x% · 峰值 y%」，避免几个百分点的波动被 0~100 刻度压成直线） |
| 加载模块 | 全部 `.exe` / `.dll`：模块名、基地址（`0x00007FF...`）、大小（KB）、磁盘路径，按大小降序 |
| 线程列表 | TID、当前/基础优先级、线程状态（`Running/Wait/Ready/...`）、等待原因（`UserRequest/Executive/...`）、累计 CPU 时间、起始时间 |

命令行获取采用 `NtQueryInformationProcess(ProcessCommandLineInformation)`，
失败时回退到直接读取目标进程 PEB 的 `RTL_USER_PROCESS_PARAMETERS`（`ReadProcessMemory`）。

### 3.4 进程控制与快照导出

- **结束进程 / 结束进程树**：均需二次确认；进程树按“子进程优先、根最后”的顺序终止，避免产生孤儿。
- **保护机制**：`System / Registry / lsass.exe / csrss.exe ...` 等关键进程、PID 0/4、程序自身一律拒绝并说明原因。
- **打开文件所在位置**：`explorer.exe /select,<path>`。
- **导出快照**：CSV（UTF-8 BOM，Excel 中文不乱码，含 `#` 摘要区）与 JSON（含系统摘要 + 全字段，关闭中文转义）。

### 3.5 全局搜索与多维筛选

- 按进程名模糊匹配、按 PID 精确匹配，支持一键清空（`Ctrl+F` 聚焦、`Esc` 不触发误操作）。
- 快捷筛选：**仅显示有窗口的用户进程**、**高内存 > 200MB**、**CPU 活跃**。
- **选中项稳定**：选中的进程会一直保留在列表里（即使它当前不满足动态筛选条件），
  详情面板也不会因为列表重排而闪断；树视图下会自动展开其父链。只有进程真正退出才会取消选中。
  这样即使列表每 1.5 秒随 CPU/内存波动重排，也能持续观察同一个进程。

### 3.6 系统概览增强

| 功能 | 说明 |
| --- | --- |
| **内存环形图** | 顶部状态栏用 52px 环形图实时显示「已用 / 可用」，圆心百分比与右侧数值同步；多段环形扇区用几何路径绘制，圆心真正镂空 |
| **内存构成饼图** | 「系统资源」页按进程名聚合内存占用，展示 **前 8 名 + 其他进程 + 可用内存**，配两列图例（名称 / 容量 / 占比）；分段对象增量复用，刷新时图例不闪烁 |
| **进程图标列** | 通过 Shell 的 `SHGetFileInfo` 提取每个可执行文件图标（32×32，界面缩放为 16 DIP 以适配高 DPI），按路径缓存、在后台线程提取并 `Freeze()`，不阻塞 UI |
| **设置持久化** | 主题、刷新间隔、视图模式、排序列与方向、三个筛选开关、窗口尺寸/位置/最大化状态、详情面板高度都会写入 `%LOCALAPPDATA%\ProcessAnalyzer\settings.json`，下次启动自动恢复（含非法值收敛与损坏文件回退） |
| **CPU 温度** | 多源探测：LibreHardwareMonitor / OpenHardwareMonitor 的传感器（最接近核心温度，需安装并运行）→ 性能计数器 `Win32_PerfFormattedData_Counters_ThermalZoneInformation`（**普通权限即可读 ACPI 热区温度**）→ `MSAcpi_ThermalZoneTemperature`（需管理员）。顶部状态栏与「系统资源」页都显示温度与数据来源，取不到时明确显示「不可用」并列出探测记录 |

### 非功能需求

| 需求 | 实现 |
| --- | --- |
| 权限容错 | 所有原生调用封装为“永不抛出”的查询（`NativeQuery`），失败降级为 `—` / “权限受限”标识；全局 `DispatcherUnhandledException` 兜底并写日志 |
| UI 流畅与增量刷新 | 以 PID 为键长期持有 `ProcessInfo` 实例，刷新时**就地更新**属性；行集合通过 `CollectionSync` 做最小差异合并（增/删/移动/就地更新），**从不 `Clear()`**，因此选中项、滚动位置、树展开状态都不会丢失。选中状态另以 PID 为准并在每次重排后恢复，避免动态筛选把选中行过滤掉 |
| 管理员权限支持 | 清单声明 `asInvoker`；界面提供“管理员”按钮，通过 `runas` 以管理员身份重启 |
| 视觉规范 | 浅色/深色双主题（动态换肤）、`Consolas` 等宽数字列、CPU>20% 或内存>500MB 预警底色、无响应进程整行标红、系统保护进程显示锁形标识、原生 `Polyline` 风格自绘 CPU/内存折线图 |
| 应用标识与图标 | 自带多尺寸应用图标（16~256 px，进程树造型，与主色一致），exe / 标题栏 / 任务栏统一；界面小图标（锁、清除）均为几何矢量绘制，**不依赖 Segoe MDL2/Fluent 图标字体**，不会因系统字体缺失显示成方块 |

---

## 技术架构

严格遵循 **MVVM** 分层，除微软官方的 `System.Management`（WMI 查询风扇/温度）外不引入任何第三方库——
不使用 Prism / CommunityToolkit，图表（折线图、环形图、饼图）全部为纯 WPF 自绘。

```
ProcessAnalyzer/
├─ Models/          数据模型（INotifyPropertyChanged，可增量更新）
│   ├─ ObservableObject.cs      手写 INotifyPropertyChanged 基类
│   ├─ ProcessInfo.cs           进程行模型（含树视图缩进/展开等视图状态）
│   ├─ ProcessSample.cs         一次采样的不可变 DTO + 系统指标快照
│   ├─ ModuleInfo.cs / ThreadInfo.cs   模块 / 线程实体
│   ├─ ProcessDetailResult.cs   详情透视结果 DTO
│   ├─ SystemMetrics.cs         全局资源摘要（供概览栏绑定）
│   ├─ PieSegment.cs            饼图/环形图的一段（含颜色与占比）
│   ├─ HardwareInfo.cs          CPU 温度状态与说明文案
│   ├─ AppSettings.cs           需要跨会话保存的界面状态
│   └─ PriorityNames.cs         优先级中文显示名
├─ Services/        核心采集与分析引擎
│   ├─ NativeMethods.cs         全部 P/Invoke 声明（Unicode 入口）
│   ├─ NativeQuery.cs           原生查询封装：进程表、模块表、路径、架构、命令行、令牌/用户、窗口响应
│   ├─ ProcessSnapshotService.cs 采样引擎（Toolhelp + 托管 API + CPU 增量算法）
│   ├─ ProcessDetailService.cs  模块 / 线程 / 命令行 / 版本信息
│   ├─ ProcessIconService.cs    SHGetFileInfo 提取进程图标 + 路径缓存
│   ├─ ProcessActionService.cs  结束进程、结束进程树、定位文件
│   ├─ HardwareMonitorService.cs WMI 探测 CPU 温度（多源 + 降级）
│   ├─ SettingsService.cs       界面设置的读写与非法值收敛
│   ├─ ExportService.cs         CSV / JSON 报告导出
│   ├─ CollectionSync.cs        可观察集合的最小差异合并
│   ├─ DialogService.cs         IDialogService（确认框 / 另存为 / 提示）
│   ├─ ElevationService.cs      管理员检测与提权重启
│   ├─ ThemeService.cs          浅色/深色主题切换
│   └─ WindowChrome.cs          沉浸式深色标题栏
├─ ViewModels/
│   ├─ RelayCommand.cs          RelayCommand / AsyncRelayCommand（异步命令防重入）
│   ├─ MainViewModel.cs         定时调度、增量刷新、过滤/排序、进程树、内存图表、命令、状态
│   └─ ProcessDetailViewModel.cs 详情面板（模块/线程增量合并 + CPU 曲线）
├─ Controls/
│   ├─ Sparkline.cs             纯 WPF 自绘实时折线图
│   └─ PieChart.cs              纯 WPF 自绘环形图 / 饼图（环形扇区几何）
├─ Converters/Converters.cs     枚举↔布尔、可见性、百分比宽度等
├─ Themes/                      Light.xaml / Dark.xaml（同键名调色板）+ Controls.xaml（控件样式）
├─ MainWindow.xaml(.cs)         四区域布局；仅保留排序转发、快捷键、焦点等视图职责
├─ App.xaml(.cs)                依赖组装、全局异常处理
└─ app.manifest                 asInvoker、PerMonitorV2 DPI、longPathAware
```

**线程模型**：每次刷新在后台线程执行 `Capture()` / `Load()`（返回不可变 DTO），
`await` 回到 UI 线程后再把结果合并进可观察对象，因此界面永不因采集而卡顿，也不存在跨线程访问控件的问题。

---

## 关键技术实现

### 1. 精确 CPU 使用率

```csharp
// 每个 PID 保存 (累计 CPU 时间, 采样时刻, 进程启动时间)
double elapsed = (nowMs - baseline.TimestampMs) / 1000.0;
double delta   = (cpuTicks - baseline.CpuTicks) / (double)TimeSpan.TicksPerSecond;
cpuPercent = Math.Clamp(delta / elapsed / Environment.ProcessorCount * 100.0, 0, 100);
```

- 采用单调时钟（`Stopwatch`）作采样时间戳，不受系统时间调整影响。
- 启动时间不同即视为 PID 被复用，丢弃旧基线，避免出现荒谬数字。
- 首次采样必然为 0%，从第二次开始才有意义（与任务管理器一致）。

### 2. 权限受限进程的降级策略

| 场景 | 表现 |
| --- | --- |
| 无法打开进程句柄 | 路径为空、架构 `—`、`IsProtected=true`，行首显示锁形图标 |
| 无法读取模块 | 模块 Tab 显示“权限受限：无法枚举该进程加载的模块（受保护进程或需要管理员权限）”，并提供横幅提示 |
| `System`（PID 4）等伪进程 | 直接构造最小样本，跳过所有用户态查询 |
| 进程在采样过程中退出 | 单元级 `try/catch` 跳过，不中断整轮采样 |

### 3. 无闪烁增量刷新

```csharp
// 1) 以 PID 为键复用 ProcessInfo 实例，就地 Apply(sample)
// 2) 仅对"应当显示的行"做最小差异合并（Remove / Insert / Move / 就地更新）
CollectionSync.Sync(Rows, desired, static p => p.Pid);
```

界面因此做到：选中行不跳、滚动条不抖、树展开状态不丢、CPU 曲线连续。

### 4. 轻量实时折线图

`Controls/Sparkline` 继承 `FrameworkElement`，在 `OnRender` 中用 `StreamGeometry` 绘制
折线 + 渐变面积 + 网格 + 末端高亮圆点，并订阅 `INotifyCollectionChanged` 自动重绘；
无任何图表库依赖，单文件约 200 行。

---

## 构建与运行

**环境**：Windows 10/11，.NET SDK 8.0（`global.json` 已锁定 8.0 系列）。

```powershell
# 还原 + 编译
dotnet build ProcessAnalyzer.sln -c Release

# 运行
dotnet run --project ProcessAnalyzer\ProcessAnalyzer.csproj
# 或直接运行产物
.\ProcessAnalyzer\bin\Release\net8.0-windows\ProcessAnalyzer.exe
```

JetBrains Rider：直接打开 `ProcessAnalyzer.sln`，运行 `ProcessAnalyzer` 项目。
若想查看 `System`、杀毒软件等受保护进程的模块与命令行，请点击界面右上角 **管理员** 按钮以管理员身份重启。

**快捷键**：`F5` 立即刷新 · `Ctrl+F` 聚焦搜索 · `Ctrl+E` 导出 CSV · `Delete` 结束选中进程 · `空格` 展开/折叠子树。

---

## 验收测试

`tests/Acceptance` 是一个不启动界面的控制台验收程序，直接引用主工程，
覆盖 Service 层与 ViewModel 的核心逻辑（148 项检查全部通过）：

```powershell
dotnet run --project tests\Acceptance\Acceptance.csproj
```

覆盖范围：

1. **采样服务**：进程列表、PPID 闭合性、CPU 增量计算、架构识别、系统指标、受保护进程降级。
2. **深度透视**：模块（基地址/大小/路径/排序）、线程（状态/等待原因/优先级）、命令行、所属用户、版本信息、非法 PID。
3. **增量合并**：对象实例复用、顺序同步、就地更新、幂等（二次同步零额外通知）。
4. **主 ViewModel**：增量刷新、搜索（名称/PID/无匹配）、筛选、排序（升降序）、树构建（根节点/展开/缩进/折叠）、详情联动。
5. **进程干预**：取消确认不误杀、确认后真正终止、关键进程拦截、进程树“子进程优先”顺序与统计。
6. **导出**：CSV（BOM、表头、摘要、行数）、JSON（可解析、字段、中文不转义）。
7. **进程图标**：四个不同 exe 的图标确实互不相同（排除“通用 exe 图标”）、已冻结可跨线程、缓存命中、空路径/不存在文件返回 null。
8. **设置持久化**：字段往返、非法值收敛（刷新间隔/窗口尺寸/详情高度/视图模式）、配置文件损坏时回退默认值。
9. **CPU 温度**：探测不抛异常、给出数据来源与逐项探测记录、温度区间校验、无数据时明确标记不可用、8 秒缓存生效，并断言风扇/GPU 相关成员已从模型中移除。
10. **内存图表**：环形图两段之和为 100% 且与系统指标一致；构成饼图总容量等于物理内存、占比合计 100%、刷新时复用分段对象；进程 CPU 走势的纵轴按峰值自适应。
11. **选中项稳定性**：刷新后选中项仍是同一实例；开启「CPU 活跃」/「高内存」等动态筛选后选中进程仍保留在列表中且详情不丢；树视图全部折叠后选中的子进程仍可见（父链被强制展开）；只有进程退出才取消选中。

> 说明：在受限容器中运行时，进程可见性会被裁剪（只能看到容器内进程），
> 因此测试断言全部基于“实际可见的进程”而非硬编码数量。

---

## 目录结构

```
ProcessAnalyzer/                 ← 仓库根（解决方案）
├─ README.md                     ← 本文档
├─ ProcessAnalyzer.sln
├─ global.json                   ← 锁定 .NET 8 SDK
├─ docs/screenshots/             ← 界面截图（README 引用）
├─ tests/Acceptance/             ← 无界面验收测试
├─ tools/make_icon.py            ← 应用图标生成脚本（Pillow）
└─ ProcessAnalyzer/              ← WPF 主工程
    ├─ ProcessAnalyzer.csproj
    ├─ app.manifest
    ├─ Assets/app.ico            ← 应用图标（exe + 窗口标题栏）
    ├─ App.xaml / App.xaml.cs
    ├─ MainWindow.xaml / MainWindow.xaml.cs
    ├─ AssemblyInfo.cs
    ├─ Models/      数据模型（含 PieSegment / HardwareInfo / AppSettings）
    ├─ Services/    采样、详情、图标、设置、硬件监控、导出……
    ├─ ViewModels/  MainViewModel / ProcessDetailViewModel / 命令
    ├─ Controls/    Sparkline（折线图）、PieChart（环形/饼图）
    ├─ Converters/  IValueConverter 集合
    └─ Themes/      Light.xaml / Dark.xaml / Controls.xaml
```

运行时数据：`%LOCALAPPDATA%\ProcessAnalyzer\settings.json`（界面设置）、
`%LOCALAPPDATA%\ProcessAnalyzer\logs\error.log`（未处理异常日志）。

---

## 已知限制

1. **命令行**依赖 `NtQueryInformationProcess` / PEB 读取，跨架构（32 位目标 + 64 位分析器）在极少数
   系统版本上可能取不到，界面会显示 `—`，不影响其他字段。
2. **模块/线程枚举**对受保护进程（PPL、部分杀软、`System`）必然失败，这是 Windows 的安全设计，
   程序以“权限受限”提示降级，不视为缺陷。
3. **CPU 占用率**按逻辑核心数归一化到 0~100%（多核全占为 100%），与任务管理器“单核 100%”的
   展示口径不同；导出报告与界面保持一致。
4. 快照导出的是“当前视图”的行（受搜索与筛选影响），便于按条件做实验分析。
5. **CPU 温度**取自 ACPI 热区（性能计数器 `Win32_PerfFormattedData_Counters_ThermalZoneInformation`，
   普通权限即可），该值通常接近 CPU 温度但**不等于核心温度**；`MSAcpi_ThermalZoneTemperature` 作为兜底需要管理员权限。
   安装并运行 **LibreHardwareMonitor** 后，程序会改用其更接近核心的传感器读数。
   风扇转速与 GPU 温度因 Windows 没有任何系统级接口（`Win32_Fan` 多数机器无实例、GPU 只有利用率/显存计数器），
   按需求已从界面移除。
