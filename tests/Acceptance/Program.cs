using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using ProcessAnalyzer.Models;
using ProcessAnalyzer.Services;
using ProcessAnalyzer.ViewModels;

namespace Acceptance;

/// <summary>
/// 课程设计验收测试：不依赖界面，直接验证 Service 层与 ViewModel 的核心逻辑。
/// 注意：本程序在某些受限容器中运行时只能看到容器内的进程（进程数会明显少于桌面会话），
/// 因此断言全部基于"实际可见的进程"而不是硬编码数量。
/// </summary>
internal static class Program
{
    private static int _failures;
    private static int _checks;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        TestSnapshotService();
        TestDetailService();
        TestCollectionSync();
        await TestMainViewModelAsync();
        TestKillAndKillTree();
        TestExport();
        TestProcessIcons();
        TestSettingsPersistence();
        TestHardwareMonitor();
        await TestMemoryChartsAsync();
        await TestSelectionStabilityAsync();

        Console.WriteLine();
        Console.WriteLine($"共 {_checks} 项检查，失败 {_failures} 项。");
        Console.WriteLine(_failures == 0 ? "ALL TESTS PASSED" : $"{_failures} TEST(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private static void Check(string name, bool condition, string? detail = null)
    {
        _checks++;
        if (condition)
        {
            Console.WriteLine($"  [PASS] {name}{(detail is null ? "" : "  (" + detail + ")")}");
        }
        else
        {
            _failures++;
            Console.WriteLine($"  [FAIL] {name}{(detail is null ? "" : "  (" + detail + ")")}");
        }
    }

    private static void Section(string title)
    {
        Console.WriteLine();
        Console.WriteLine($"== {title} ==");
    }

    // ---------------------------------------------------------------- 1 采样
    private static void TestSnapshotService()
    {
        Section("1. 进程采样服务（Toolhelp32 + CPU 增量 + P/Invoke 补全）");
        var service = new ProcessSnapshotService();

        ProcessCaptureResult first = service.Capture();
        Check("首次采样取得进程列表", first.Processes.Count >= 10, $"{first.Processes.Count} 个进程（受容器可见性限制）");
        Check("首次采样取得系统 CPU", first.Metrics.CpuPercent is >= 0 and <= 100, $"{first.Metrics.CpuPercent:F1}%");
        Check("首次采样取得物理内存", first.Metrics.MemoryTotalBytes > 0, $"{first.Metrics.MemoryTotalBytes / 1024 / 1024 / 1024.0:F1} GB");
        Check("线程总数不少于进程数", first.Metrics.TotalThreads >= first.Processes.Count, $"{first.Metrics.TotalThreads} 线程");
        Check("采样耗时被记录", first.ElapsedMs > 0, $"{first.ElapsedMs:F1} ms");

        // 制造 CPU 负载，验证前后两次采样的增量计算确实非零
        using Process burner = Process.Start(new ProcessStartInfo(
            "cmd.exe", "/c \"for /l %i in (1,1,6000000) do @echo off >nul\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;

        Thread.Sleep(1100);
        ProcessCaptureResult second = service.Capture();

        ProcessSample? busiest = second.Processes
            .Where(p => p.CpuPercent > 0)
            .OrderByDescending(p => p.CpuPercent)
            .FirstOrDefault();

        Check("两次采样后可计算出非零 CPU 占用", busiest is not null,
            busiest is null ? "全部为 0" : $"{busiest.Name} {busiest.CpuPercent:F1}%");
        Check("CPU 百分比在合法区间 0~100", second.Processes.All(p => p.CpuPercent is >= 0 and <= 100));

        ProcessSample self = second.Processes.Single(p => p.Pid == Environment.ProcessId);
        Check("本进程可取得映像路径", self.ImagePath?.EndsWith("Acceptance.exe", StringComparison.OrdinalIgnoreCase) == true);
        Check("本进程架构识别正确（IsWow64Process2）", self.Architecture is "x64" or "ARM64", self.Architecture);
        Check("本进程有父进程 ID（Toolhelp32）", self.ParentPid > 0, $"PPID={self.ParentPid}");
        Check("CPU 时间与启动时间可读", self.StartTime is not null && self.ThreadCount > 0);

        int closedRelations = second.Processes.Count(p =>
            p.ParentPid != 0 && second.Processes.Any(c => c.Pid == p.ParentPid));
        Check("父子关系可闭合（PPID 能对应到真实进程）", closedRelations > 0, $"{closedRelations} 条关系");

        ProcessSample? protectedProcess = second.Processes.FirstOrDefault(p => p.IsProtected);
        Check("存在被标记为系统保护/受限的进程", protectedProcess is not null, protectedProcess?.Name);

        Console.WriteLine($"       样例: {self.Name} PID={self.Pid} PPID={self.ParentPid} 内存={self.WorkingSetMB:F1}MB " +
                          $"专用={self.PrivateMemoryMB:F1}MB 线程={self.ThreadCount} 句柄={self.HandleCount} 优先级={self.PriorityClass} " +
                          $"状态={(self.IsResponding ? "运行中" : "无响应")}");

        try
        {
            if (!burner.HasExited)
            {
                burner.Kill(true);
            }
        }
        catch (Exception)
        {
            // 忽略清理失败。
        }
    }

    // ---------------------------------------------------------------- 2 详情
    private static void TestDetailService()
    {
        Section("2. 进程深度透视（模块 DLL / 线程状态 / 命令行 / 所属用户）");
        var service = new ProcessDetailService();
        ProcessDetailResult? detail = service.Load(Environment.ProcessId, "Acceptance.exe", "x64");

        Check("能加载本进程详情", detail is not null);
        if (detail is null)
        {
            return;
        }

        Check("模块列表非空（.NET 运行时模块）", detail.Modules.Count > 5, $"{detail.Modules.Count} 个模块");
        Check("模块基地址为有效非零地址", detail.Modules.All(m => m.BaseAddress != 0));
        Check("模块按大小降序排列", detail.Modules.Zip(detail.Modules.Skip(1)).All(p => p.First.SizeBytes >= p.Second.SizeBytes));
        Check("存在 .dll 模块", detail.Modules.Any(m => m.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)));
        Check("模块包含磁盘路径", detail.Modules.Any(m => !string.IsNullOrEmpty(m.Path)));
        Check("线程列表非空", detail.Threads.Count > 0, $"{detail.Threads.Count} 个线程");
        Check("线程具备状态与优先级", detail.Threads.All(t => t.StateText.Length > 0 && t.CurrentPriority > 0));
        Check("线程等待原因在 Wait 状态下已解析",
            detail.Threads.Where(t => t.StateText == "Wait").All(t => t.WaitReasonText != "—"));
        Check("可读取命令行（NtQueryInformationProcess / PEB）", !string.IsNullOrWhiteSpace(detail.CommandLine), detail.CommandLine);
        Check("可读取所属用户（令牌查询）", !string.IsNullOrWhiteSpace(detail.Owner), detail.Owner);
        Check("可读取文件版本信息", !string.IsNullOrWhiteSpace(detail.FileVersion), detail.FileVersion);

        Console.WriteLine($"       命令行: {detail.CommandLine}");
        Console.WriteLine($"       所属用户: {detail.Owner}   文件描述: {detail.Description}");
        Console.WriteLine($"       模块样例: {detail.Modules[0].Name} @ {detail.Modules[0].BaseAddressText} ({detail.Modules[0].SizeKbText} KB)");

        // 受保护进程（PID 4 System）应当优雅降级而不是抛异常
        ProcessDetailResult? system = service.Load(4, "System", "x64");
        Check("System 进程详情不抛异常（返回 null 或降级数据）", system is null || !system.ModulesAccessible);

        ProcessDetailResult? missing = service.Load(999_999, "ghost.exe", "x64");
        Check("不存在的进程返回 null", missing is null);
    }

    // ---------------------------------------------------------------- 3 增量合并
    private static void TestCollectionSync()
    {
        Section("3. 增量合并 CollectionSync（保持对象实例，避免界面重建）");
        var target = new System.Collections.ObjectModel.ObservableCollection<ModuleInfo>
        {
            new() { Name = "a.dll", BaseAddress = 1 },
            new() { Name = "b.dll", BaseAddress = 2 },
            new() { Name = "c.dll", BaseAddress = 3 },
        };

        ModuleInfo firstInstance = target[0];
        int changes = 0;
        target.CollectionChanged += (_, _) => changes++;

        var desired = new List<ModuleInfo>
        {
            new() { Name = "c.dll", BaseAddress = 3, SizeBytes = 300 },
            new() { Name = "a.dll", BaseAddress = 1, SizeBytes = 100 },
            new() { Name = "d.dll", BaseAddress = 4, SizeBytes = 400 },
        };

        CollectionSync.Sync(target, desired, m => m.BaseAddress, (existing, fresh) => existing.SizeBytes = fresh.SizeBytes);

        Check("已移除消失的元素", target.All(m => m.BaseAddress != 2));
        Check("保持原有对象实例（a.dll 仍是同一对象）", ReferenceEquals(target[1], firstInstance));
        Check("顺序与新集合一致", target.Select(m => m.BaseAddress).SequenceEqual(new ulong[] { 3, 1, 4 }));
        Check("就地更新了属性", target[1].SizeBytes == 100);
        Check("新增元素已插入", target.Any(m => m.Name == "d.dll"));

        int before = changes;
        CollectionSync.Sync(target, desired, m => m.BaseAddress, (existing, fresh) => existing.SizeBytes = fresh.SizeBytes);
        Check("二次同步无额外变更（幂等，界面不闪烁）", changes == before, $"{changes - before} 次额外通知");

        // 回归：desired 里出现重复键（真实场景：两个模块上报相同基地址或基地址为 0）
        // 旧实现按下标 Move 会抛 ArgumentOutOfRangeException
        try
        {
            var duplicated = new List<ModuleInfo>
            {
                new() { Name = "dup1", BaseAddress = 0 },
                new() { Name = "dup2", BaseAddress = 0 },
                new() { Name = "normal", BaseAddress = 7 },
            };

            CollectionSync.Sync(target, duplicated, m => m.BaseAddress, (existing, fresh) => existing.SizeBytes = fresh.SizeBytes);
            Check("重复键同步不抛异常", true, $"结果 {target.Count} 项");
            Check("重复键只保留一项", target.Count(m => m.BaseAddress == 0) == 1);
        }
        catch (Exception ex)
        {
            Check("重复键同步不抛异常", false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    // ---------------------------------------------------------------- 4 ViewModel
    private static async Task TestMainViewModelAsync()
    {
        Section("4. 主 ViewModel（增量刷新 / 树构建 / 搜索 / 排序 / 详情联动）");

        // 先构造一棵稳定的两级进程树：cmd.exe -> ping.exe
        Process treeRoot = Process.Start(new ProcessStartInfo(
            "cmd.exe", "/c \"ping -n 60 127.0.0.1 >nul\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        Thread.Sleep(800);

        var dialogs = new FakeDialogService();
        var viewModel = new MainViewModel(
            new ProcessSnapshotService(),
            new ProcessDetailService(),
            new ProcessActionService(),
            dialogs);

        await viewModel.RefreshAsync();
        int totalProcesses = viewModel.Rows.Count;
        Check("首次刷新后有行数据", totalProcesses >= 10, $"{totalProcesses} 行");
        Check("系统指标与列表行数一致", viewModel.Metrics.TotalProcesses == totalProcesses);
        Check("全局 CPU 曲线累积数据点", viewModel.CpuHistory.Count == 1, $"{viewModel.CpuHistory.Count} 个点");

        ProcessInfo rowInstance = viewModel.Rows[0];

        await viewModel.RefreshAsync();
        Check("刷新后行对象实例保持不变（增量更新）",
            viewModel.Rows.Contains(rowInstance),
            "选中项与滚动位置因此不会丢失");
        Check("两次采样后系统 CPU 曲线有两个点", viewModel.CpuHistory.Count == 2);

        // ---- 搜索 ----
        string keyword = totalProcesses > 0
            ? viewModel.Rows.GroupBy(p => p.Name).OrderByDescending(g => g.Count()).First().Key
            : "svchost";
        viewModel.SearchText = keyword;
        Check($"按进程名模糊搜索 \"{keyword}\"",
            viewModel.Rows.Count > 0 && viewModel.Rows.All(p => p.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)),
            $"{viewModel.Rows.Count} 行");

        int somePid = viewModel.Rows[0].Pid;
        viewModel.SearchText = somePid.ToString(CultureInfo.InvariantCulture);
        Check("按 PID 精确搜索可用", viewModel.Rows.Count == 1 && viewModel.Rows[0].Pid == somePid);

        viewModel.SearchText = "不存在的进程名xyz";
        Check("无匹配时列表为空并给出提示", viewModel.Rows.Count == 0 && viewModel.IsEmpty);

        viewModel.SearchText = string.Empty;
        Check("清空搜索后恢复全部进程", viewModel.Rows.Count == totalProcesses);

        // ---- 过滤 ----
        viewModel.OnlyHighMemory = true;
        Check("高内存筛选只保留 >200MB 的进程",
            viewModel.Rows.All(p => p.WorkingSetMB >= 200), $"{viewModel.Rows.Count} 行");
        viewModel.OnlyHighMemory = false;
        Check("取消高内存筛选后恢复", viewModel.Rows.Count == totalProcesses);

        // ---- 排序 ----
        viewModel.SortBy(nameof(ProcessInfo.CpuPercent));
        var cpus = viewModel.Rows.Select(p => p.CpuPercent).ToList();
        Check("按 CPU 升序排序正确", cpus.SequenceEqual(cpus.OrderBy(v => v)));
        viewModel.SortBy(nameof(ProcessInfo.CpuPercent));
        cpus = viewModel.Rows.Select(p => p.CpuPercent).ToList();
        Check("再次点击切换为降序", cpus.SequenceEqual(cpus.OrderByDescending(v => v)));
        Check("排序方向已记录（供表头箭头显示）", viewModel.SortDirection == System.ComponentModel.ListSortDirection.Descending);

        // ---- 进程树 ----
        viewModel.SortBy(nameof(ProcessInfo.Name));

        // 先记录"可见的父子对"，作为后续树结构校验的基准
        var allRows = viewModel.Rows.ToList();
        var visiblePids = new HashSet<int>(allRows.Select(p => p.Pid));
        var expectedRoots = allRows.Count(p => p.ParentPid == 0 || p.ParentPid == p.Pid || !visiblePids.Contains(p.ParentPid));
        var parentChildPairs = allRows
            .Where(c => c.ParentPid != 0 && c.ParentPid != c.Pid && visiblePids.Contains(c.ParentPid))
            .Select(c => (parent: allRows.First(p => p.Pid == c.ParentPid), child: c))
            .ToList();

        viewModel.ViewMode = ViewMode.Tree;
        Check("树视图默认只显示根节点（父进程已退出的进程挂到根）",
            viewModel.Rows.Count == expectedRoots, $"{viewModel.Rows.Count} / 期望 {expectedRoots}");

        viewModel.ExpandAllCommand.Execute(null);
        Check("全部展开后可见全部进程", viewModel.Rows.Count == totalProcesses, $"{viewModel.Rows.Count} / {totalProcesses}");

        if (parentChildPairs.Count == 0)
        {
            Console.WriteLine("       （当前环境没有可见的父子进程对，跳过缩进校验）");
        }
        else
        {
            bool structureOk = true;
            string sample = string.Empty;
            foreach ((ProcessInfo parent, ProcessInfo child) in parentChildPairs.Take(8))
            {
                int parentIndex = viewModel.Rows.IndexOf(parent);
                int childIndex = viewModel.Rows.IndexOf(child);
                bool ok = parentIndex >= 0 && childIndex > parentIndex && child.Depth == parent.Depth + 1 && parent.HasChildren;
                if (!ok)
                {
                    structureOk = false;
                    sample = $"{parent.Name}({parentIndex},d{parent.Depth}) → {child.Name}({childIndex},d{child.Depth})";
                    break;
                }

                sample = $"{parent.Name} → {child.Name} (Depth {parent.Depth}→{child.Depth})";
            }

            Check($"子进程紧跟父进程且缩进层级 +1（校验 {Math.Min(8, parentChildPairs.Count)} 组）", structureOk, sample);
        }

        // 逐个节点展开 / 折叠
        ProcessInfo? parentNode = viewModel.Rows.FirstOrDefault(p => p.HasChildren);
        if (parentNode is not null)
        {
            int beforeExpand = viewModel.Rows.Count;
            parentNode.IsExpanded = false;
            int collapsed = viewModel.Rows.Count;
            parentNode.IsExpanded = true;
            Check("单个节点展开后行数增加", viewModel.Rows.Count > collapsed, $"{collapsed} → {viewModel.Rows.Count}");
            parentNode.IsExpanded = false;
            Check("折叠后行数还原", viewModel.Rows.Count == collapsed);
        }

        viewModel.CollapseAllCommand.Execute(null);
        Check("全部折叠后只保留根节点", viewModel.Rows.Count == expectedRoots, $"{viewModel.Rows.Count} / {expectedRoots}");

        viewModel.ViewMode = ViewMode.List;
        Check("切回列表视图恢复全部进程", viewModel.Rows.Count == totalProcesses);

        // ---- 详情联动 ----
        Process treeOwner = Process.GetProcessById(treeRoot.Id);
        ProcessInfo target = viewModel.Rows.First(p => p.Pid == treeOwner.Id);
        viewModel.SelectedProcess = target;
        await Task.Delay(400);
        await viewModel.RefreshAsync();
        await viewModel.RefreshAsync();

        Check("选中进程后详情面板标题正确",
            viewModel.Detail.Title.Contains(target.Pid.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            viewModel.Detail.Title);
        Check("详情面板已加载模块列表", viewModel.Detail.Modules.Count > 0, $"{viewModel.Detail.Modules.Count} 个模块");
        Check("详情面板已加载线程列表", viewModel.Detail.Threads.Count > 0, $"{viewModel.Detail.Threads.Count} 个线程");
        Check("详情面板累积 CPU 曲线", viewModel.Detail.CpuHistory.Count >= 2, $"{viewModel.Detail.CpuHistory.Count} 个点");
        Check("详情面板可切换空状态提示", viewModel.Detail.ModulesEmptyHint.Length > 0);

        viewModel.SelectedProcess = null;
        Check("取消选中后详情面板清空", viewModel.Detail.Pid == -1 && viewModel.Detail.Modules.Count == 0);

        Check("状态栏给出采样结果", viewModel.StatusText.Contains("已采样", StringComparison.Ordinal), viewModel.StatusText);
        Check("采样耗时已记录", viewModel.LastSampleMs > 0, $"{viewModel.LastSampleMs:F0} ms");

        viewModel.Dispose();
        try
        {
            if (!treeOwner.HasExited)
            {
                treeOwner.Kill(true);
            }
        }
        catch (Exception)
        {
            // 忽略清理失败。
        }
    }

    // ---------------------------------------------------------------- 5 结束进程
    private static void TestKillAndKillTree()
    {
        Section("5. 进程干预（结束进程 / 结束进程树 / 关键进程保护）");
        var actions = new ProcessActionService();

        using Process cancelTarget = Process.Start(new ProcessStartInfo("cmd.exe", "/c timeout 30")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        Thread.Sleep(400);

        var cancelInfo = new ProcessInfo(cancelTarget.Id) { Name = "cmd.exe" };
        var dialogs = new FakeDialogService { ConfirmResult = false };
        var viewModel = new MainViewModel(new ProcessSnapshotService(), new ProcessDetailService(), actions, dialogs);
        viewModel.SelectedProcess = cancelInfo;
        viewModel.KillCommand.Execute(null);
        Check("取消确认后进程仍存活", !cancelTarget.HasExited);
        Check("结束前弹出二次确认对话框", dialogs.ConfirmCalls == 1, $"{dialogs.ConfirmCalls} 次");

        dialogs.ConfirmResult = true;
        viewModel.KillCommand.Execute(null);
        Thread.Sleep(700);
        Check("确认后进程被真正结束", cancelTarget.HasExited);
        Check("状态栏给出结束结果", viewModel.StatusText.Contains("已结束", StringComparison.Ordinal), viewModel.StatusText);

        var critical = new ProcessInfo(1234) { Name = "lsass.exe" };
        viewModel.SelectedProcess = critical;
        int errorBefore = dialogs.ErrorCalls;
        viewModel.KillCommand.Execute(null);
        Check("拒绝结束 lsass.exe 并弹出警告", dialogs.ErrorCalls == errorBefore + 1);
        Check("拦截时状态栏给出说明", viewModel.StatusText.Length > 0);

        viewModel.Dispose();

        // ---- 进程树：cmd.exe → ping.exe ----
        using Process root = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"ping -n 60 127.0.0.1 >nul\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        Thread.Sleep(900);

        List<int> order = ProcessActionService.BuildKillOrder(root.Id);
        Check("进程树至少包含根与子进程", order.Count >= 2, string.Join(" → ", order));
        Check("终止顺序为子进程优先（根在最后）", order[^1] == root.Id);

        var treeRootInfo = new ProcessInfo(root.Id) { Name = "cmd.exe" };
        ProcessActionResult treeResult = actions.KillTree(treeRootInfo);
        Thread.Sleep(800);
        Check("结束进程树成功", treeResult.Success && treeResult.AffectedCount >= 2, treeResult.Message);
        Check("根进程已被结束", root.HasExited);
        Check("结束时报告终止数量", treeResult.Message.Contains("共终止", StringComparison.Ordinal), treeResult.Message);

        var reserved = new ProcessInfo(4) { Name = "System" };
        Check("PID 4 被识别为受保护进程", ProcessActionService.IsCritical(reserved.Name, reserved.Pid));
        ProcessActionResult reservedResult = actions.Kill(reserved);
        Check("终止 PID 4 被拒绝", !reservedResult.Success, reservedResult.Message);

        var self = new ProcessInfo(Environment.ProcessId) { Name = "Acceptance.exe" };
        ProcessActionResult selfResult = actions.Kill(self);
        Check("拒绝结束自身进程", !selfResult.Success, selfResult.Message);
    }

    // ---------------------------------------------------------------- 6 导出
    private static void TestExport()
    {
        Section("6. 快照导出（CSV / JSON）");
        string directory = Path.Combine(AppContext.BaseDirectory, "export");
        Directory.CreateDirectory(directory);

        var metrics = new SystemMetrics();
        ProcessCaptureResult snapshot = new ProcessSnapshotService().Capture();
        metrics.Apply(snapshot.Metrics);

        var rows = snapshot.Processes
            .OrderBy(p => p.Pid)
            .Select(p =>
            {
                var info = new ProcessInfo(p.Pid);
                info.Apply(p);
                return info;
            })
            .ToList();

        string csvPath = Path.Combine(directory, "snapshot.csv");
        string jsonPath = Path.Combine(directory, "snapshot.json");

        ExportService.ExportCsv(csvPath, rows, metrics);
        ExportService.ExportJson(jsonPath, rows, metrics);

        Check("CSV 文件已生成", File.Exists(csvPath), $"{new FileInfo(csvPath).Length} 字节");
        Check("JSON 文件已生成", File.Exists(jsonPath), $"{new FileInfo(jsonPath).Length} 字节");

        var bom = new byte[3];
        using (FileStream stream = File.OpenRead(csvPath))
        {
            _ = stream.Read(bom, 0, 3);
        }

        Check("CSV 带 UTF-8 BOM（Excel 打开中文不乱码）", bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF);

        string[] lines = File.ReadAllLines(csvPath);
        string header = lines.First(l => l.StartsWith("进程名", StringComparison.Ordinal));
        Check("CSV 表头包含全部核心字段",
            header.Contains("PID") && header.Contains("PPID") && header.Contains("CPU(%)") &&
            header.Contains("工作集(MB)") && header.Contains("映像路径"), header);

        string[] summary = lines.Where(l => l.StartsWith("# ", StringComparison.Ordinal)).ToArray();
        Check("CSV 摘要区包含系统资源", summary.Any(l => l.StartsWith("# 系统CPU(%)", StringComparison.Ordinal)), $"{summary.Length} 行摘要");
        Check("CSV 数据行数与进程数一致",
            lines.Count(l => !l.StartsWith('#') && l.Contains(',')) - 1 == rows.Count,
            $"{lines.Count(l => !l.StartsWith('#') && l.Contains(',')) - 1} / {rows.Count}");

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(jsonPath));
        JsonElement root = document.RootElement;
        Check("JSON 可被正常解析", root.TryGetProperty("processes", out JsonElement processes));
        Check("JSON 进程数量正确", processes.GetArrayLength() == rows.Count, $"{processes.GetArrayLength()} / {rows.Count}");
        Check("JSON 包含系统资源摘要",
            root.GetProperty("system").GetProperty("totalProcesses").GetInt32() == metrics.TotalProcesses);
        Check("JSON 中文未被转义", File.ReadAllText(jsonPath).Contains(rows[0].Name));
        Check("JSON 记录父进程 ID", processes[0].TryGetProperty("parentPid", out _));

        File.Delete(csvPath);
        File.Delete(jsonPath);
    }

    // ---------------------------------------------------------------- 7 进程图标
    private static void TestProcessIcons()
    {
        Section("7. 进程图标提取（SHGetFileInfo + 缓存）");
        var service = new ProcessIconService();
        string iconsDir = Path.Combine(AppContext.BaseDirectory, "icons");
        Directory.CreateDirectory(iconsDir);

        (string Label, string Path)[] targets =
        {
            ("explorer", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")),
            ("notepad", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe")),
            ("cmd", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "cmd.exe")),
            ("self", Path.Combine(AppContext.BaseDirectory, "Acceptance.exe")),
        };

        var extracted = new Dictionary<string, System.Windows.Media.ImageSource?>();
        foreach ((string label, string path) in targets)
        {
            System.Windows.Media.ImageSource? icon = service.GetIcon(path);
            extracted[label] = icon;
            Check($"提取 {label}.exe 图标", icon is not null, path);

            if (icon is not null)
            {
                SavePng(icon, Path.Combine(iconsDir, label + ".png"));
            }
        }

        // 不同程序的图标应当不同 —— 若全部相同说明拿到的是"通用 exe 图标"
        var distinctHashes = extracted.Values
            .Where(static i => i is not null)
            .Select(static i => HashPixels(i!))
            .Distinct()
            .Count();
        Check("不同程序的图标内容不同（确实取到了各自的可执行文件图标）",
            distinctHashes == extracted.Values.Count(static i => i is not null),
            $"{distinctHashes} 种不同图标 / {extracted.Values.Count(static i => i is not null)} 个样本");

        Check("图标已冻结（可跨线程绑定）", extracted.Values.All(static i => i is null || i.IsFrozen));
        Check("取不到路径时返回 null", service.GetIcon(null) is null && service.GetIcon(string.Empty) is null);
        Check("不存在的文件返回 null", service.GetIcon(@"C:\不存在的目录\none.exe") is null);

        System.Windows.Media.ImageSource? first = extracted["explorer"];
        Check("同一路径命中缓存（返回同一实例）", ReferenceEquals(first, service.GetIcon(targets[0].Path)));

        Console.WriteLine($"       图标已导出到: {iconsDir}");
    }

    private static void SavePng(System.Windows.Media.ImageSource source, string path)
    {
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create((System.Windows.Media.Imaging.BitmapSource)source));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }

    private static int HashPixels(System.Windows.Media.ImageSource source)
    {
        var bitmap = (System.Windows.Media.Imaging.BitmapSource)source;
        int stride = bitmap.PixelWidth * 4;
        var buffer = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(buffer, stride, 0);
        return buffer.Aggregate(17, static (hash, b) => unchecked(hash * 31 + b));
    }

    // ---------------------------------------------------------------- 8 设置持久化
    private static void TestSettingsPersistence()
    {
        Section("8. 设置持久化（settings.json 读写 + 非法值收敛）");
        string path = Path.Combine(AppContext.BaseDirectory, "settings-test.json");
        var service = new SettingsService(path);

        var saved = new AppSettings
        {
            IsDarkTheme = true,
            RefreshIntervalSeconds = 2.0,
            ViewMode = "Tree",
            SortKey = "CpuPercent",
            SortDescending = true,
            OnlyWindowed = true,
            OnlyHighMemory = true,
            WindowWidth = 1440,
            WindowHeight = 900,
            WindowLeft = 120,
            WindowTop = 80,
            WindowMaximized = true,
            DetailsHeight = 320,
        };

        Check("保存设置文件成功", service.Save(saved) && File.Exists(path), path);

        AppSettings loaded = service.Load();
        Check("暗色主题已持久化", loaded.IsDarkTheme);
        Check("刷新间隔已持久化", Math.Abs(loaded.RefreshIntervalSeconds - 2.0) < 0.001, loaded.RefreshIntervalSeconds.ToString("F1"));
        Check("视图模式已持久化", loaded.ViewMode == "Tree", loaded.ViewMode);
        Check("排序设置已持久化", loaded.SortKey == "CpuPercent" && loaded.SortDescending);
        Check("筛选开关已持久化", loaded.OnlyWindowed && loaded.OnlyHighMemory);
        Check("窗口尺寸/位置已持久化",
            loaded.WindowWidth == 1440 && loaded.WindowHeight == 900 && loaded.WindowLeft == 120 && loaded.WindowTop == 80);
        Check("最大化与详情面板高度已持久化", loaded.WindowMaximized && Math.Abs(loaded.DetailsHeight - 320) < 0.001);

        // 非法值收敛
        File.WriteAllText(path, """
            {
              "IsDarkTheme": false,
              "RefreshIntervalSeconds": 999,
              "ViewMode": "UnknownMode",
              "SortKey": "",
              "WindowWidth": 10,
              "WindowHeight": 10,
              "DetailsHeight": -5
            }
            """);
        AppSettings sanitized = service.Load();
        Check("非法刷新间隔被收敛到上限", Math.Abs(sanitized.RefreshIntervalSeconds - 10) < 0.001, sanitized.RefreshIntervalSeconds.ToString("F1"));
        Check("非法视图模式回落为列表", sanitized.ViewMode == "List", sanitized.ViewMode);
        Check("空排序列回落为 Name", sanitized.SortKey == "Name");
        Check("非法窗口尺寸被收敛", sanitized.WindowWidth >= 960 && sanitized.WindowHeight >= 600, $"{sanitized.WindowWidth}x{sanitized.WindowHeight}");
        Check("非法详情面板高度被收敛", sanitized.DetailsHeight >= 120, sanitized.DetailsHeight.ToString("F0"));

        // 文件损坏时不影响启动
        File.WriteAllText(path, "{ this is not json");
        AppSettings fallback = service.Load();
        Check("配置文件损坏时回退默认值", fallback.RefreshIntervalSeconds == 1.5 && fallback.ViewMode == "List");

        File.Delete(path);
    }

    // ---------------------------------------------------------------- 9 CPU 温度
    private static void TestHardwareMonitor()
    {
        Section("9. CPU 温度（多源探测 + 诚实降级）");
        var service = new HardwareMonitorService();

        HardwareReadings? readings = null;
        try
        {
            readings = service.Read(force: true);
        }
        catch (Exception)
        {
            // 探测过程不允许抛异常，落到下面的断言
        }

        Check("探测过程不抛异常", readings is not null);
        if (readings is null)
        {
            return;
        }

        Check("给出数据来源", !string.IsNullOrWhiteSpace(readings.Source), readings.Source);
        Check("给出探测记录（说明试过哪些来源）", !string.IsNullOrWhiteSpace(readings.Diagnostic), readings.Diagnostic);
        Check("拿到温度或明确标记不可用",
            readings.HasTemperature || readings.Source == "不可用",
            readings.HasTemperature ? $"{readings.CpuTemperatureC:F1} °C（{readings.CpuTemperatureName}）" : "不可用");

        if (readings.HasTemperature)
        {
            Check("CPU 温度在合理区间", readings.CpuTemperatureC is > -20 and < 150, readings.CpuTemperatureC!.Value.ToString("F1"));
        }

        var info = new HardwareInfo();
        info.Apply(readings);
        Check("界面文案与探测结果一致", info.SourceText.Contains(readings.Source, StringComparison.Ordinal), info.SourceText);
        Check("工具提示包含解释说明", info.ToolTipText.Contains("CPU 温度", StringComparison.Ordinal) && info.ToolTipText.Length > 100);
        Check("缓存生效（8 秒内复用同一结果）", ReferenceEquals(service.Read(), service.Read()));
        Check("风扇与 GPU 已从模型移除（只保留 CPU 温度）",
            typeof(HardwareInfo).GetProperty("FanRpm") is null &&
            typeof(HardwareInfo).GetProperty("GpuTemperatureC") is null);

        if (readings.HasTemperature)
        {
            Check("温度值文案形如 xx.x °C", info.TemperatureText.EndsWith("°C", StringComparison.Ordinal), info.TemperatureText);
            Check("副行给出数据来源", info.SourceShortText.Contains("来源", StringComparison.Ordinal), info.SourceShortText);
            Check("可用时不置灰", info.IsAvailable);
        }
        else
        {
            Check("不可用时显示「不可用」并提示来源缺失",
                info.TemperatureText == "不可用" && info.SourceShortText.Contains("未提供", StringComparison.Ordinal),
                $"{info.TemperatureText} / {info.SourceShortText}");
            Check("不可用时置灰", !info.IsAvailable);
        }
    }

    // ---------------------------------------------------------------- 10 内存饼图 + CPU 走势刻度
    private static async Task TestMemoryChartsAsync()
    {
        Section("10. 内存环形图 / 构成饼图 / 进程 CPU 走势刻度");
        var viewModel = new MainViewModel(
            new ProcessSnapshotService(),
            new ProcessDetailService(),
            new ProcessActionService(),
            new FakeDialogService());

        await viewModel.RefreshAsync();

        Check("环形图有两段（已用 / 可用）", viewModel.MemoryRing.Count == 2);
        double ringSum = viewModel.MemoryRing.Sum(static s => s.Value);
        Check("环形图两段之和为 100%", Math.Abs(ringSum - 100) < 0.001, ringSum.ToString("F2"));
        Check("环形图已用比例与系统指标一致",
            Math.Abs(viewModel.MemoryRing[0].Value - viewModel.Metrics.MemoryPercent) < 0.001,
            $"{viewModel.MemoryRing[0].Value:F1}% vs {viewModel.Metrics.MemoryPercent:F1}%");

        Check("构成饼图至少包含可用内存一项", viewModel.MemoryComposition.Count >= 2, $"{viewModel.MemoryComposition.Count} 段");
        Check("构成饼图包含可用内存项", viewModel.MemoryComposition.Any(static s => s.Label == "可用内存"));
        Check("构成饼图各段颜色均有效", viewModel.MemoryComposition.All(static s => s.Brush is not null));

        double compositionSum = viewModel.MemoryComposition.Sum(static s => s.Value);
        double totalMb = viewModel.Metrics.MemoryTotalBytes / 1024d / 1024d;
        Check("构成饼图总容量等于物理内存",
            Math.Abs(compositionSum - totalMb) < totalMb * 0.02,
            $"{compositionSum:F0} MB vs {totalMb:F0} MB");

        double shareSum = viewModel.MemoryComposition.Sum(static s => s.Share);
        Check("构成饼图占比之和约为 100%", Math.Abs(shareSum - 100) < 1.0, shareSum.ToString("F2"));

        // 第二次刷新应复用段对象（避免图例闪烁）
        PieSegment firstSegment = viewModel.MemoryComposition[0];
        await viewModel.RefreshAsync();
        Check("刷新后复用饼图分段对象（图例不闪烁）", viewModel.MemoryComposition.Contains(firstSegment));

        Check("系统资源页可用：内存百分比文本已通知更新",
            viewModel.Metrics.MemoryPercentText.EndsWith('%'), viewModel.Metrics.MemoryPercentText);

        // ---- 进程 CPU 走势：纵轴自适应刻度 ----
        ProcessInfo target = viewModel.Rows.First();
        viewModel.SelectedProcess = target;
        await Task.Delay(400);
        await viewModel.RefreshAsync();
        await viewModel.RefreshAsync();

        Check("选中进程后 CPU 曲线在累积", viewModel.Detail.CpuHistory.Count >= 2, $"{viewModel.Detail.CpuHistory.Count} 个点");
        Check("纵轴上限取自适应刻度（非固定 100）",
            new[] { 1d, 2, 5, 10, 20, 25, 50, 100 }.Contains(viewModel.Detail.CpuChartMaximum),
            viewModel.Detail.CpuChartMaximum.ToString("F0"));
        Check("图例文字包含当前值与峰值",
            viewModel.Detail.CpuChartLabel.Contains("当前", StringComparison.Ordinal) &&
            viewModel.Detail.CpuChartLabel.Contains("峰值", StringComparison.Ordinal),
            viewModel.Detail.CpuChartLabel);
        Check("低占用进程的纵轴被放大（曲线不再贴底为直线）",
            viewModel.Detail.CpuChartMaximum <= 20,
            $"上限 {viewModel.Detail.CpuChartMaximum:F0}% / 峰值 {viewModel.Detail.CpuHistory.Max():F1}%");

        viewModel.Dispose();
    }

    // ---------------------------------------------------------------- 11 选中项稳定性
    private static async Task TestSelectionStabilityAsync()
    {
        Section("11. 选中项稳定性（刷新/动态筛选/树模式都不丢失选中）");
        var viewModel = new MainViewModel(
            new ProcessSnapshotService(),
            new ProcessDetailService(),
            new ProcessActionService(),
            new FakeDialogService());

        await viewModel.RefreshAsync();

        ProcessInfo picked = viewModel.Rows[0];
        viewModel.SelectedProcess = picked;
        Check("选中后 SelectionSummary 正确",
            viewModel.SelectionSummary.Contains(picked.Pid.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            viewModel.SelectionSummary);

        // 1) 普通刷新：选中项必须是同一个实例
        await viewModel.RefreshAsync();
        Check("刷新后选中项仍是同一对象", ReferenceEquals(viewModel.SelectedProcess, picked));

        // 2) 动态筛选会不断把进程移出/移入列表，选中项必须始终保留
        viewModel.OnlyActiveCpu = true;
        await viewModel.RefreshAsync();
        Check("开启「CPU 活跃」筛选后，选中进程仍保留在列表中", viewModel.Rows.Contains(picked), $"{viewModel.Rows.Count} 行");
        Check("筛选后选中项未被清空", ReferenceEquals(viewModel.SelectedProcess, picked));
        Check("筛选后详情面板仍显示该进程",
            viewModel.Detail.Pid == picked.Pid || viewModel.Detail.Title.Contains(picked.Pid.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            viewModel.Detail.Title);

        viewModel.OnlyActiveCpu = false;
        viewModel.OnlyHighMemory = true;
        await viewModel.RefreshAsync();
        Check("切换到「高内存」筛选后选中项依然保留", viewModel.Rows.Contains(picked));
        viewModel.OnlyHighMemory = false;

        // 3) 树模式：选中子进程后把树全部折叠，选中行仍需可见
        //    先构造一棵稳定的两级进程树，保证存在子进程可选
        Process treeRoot = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"ping -n 40 127.0.0.1 >nul\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        Thread.Sleep(900);
        await viewModel.RefreshAsync();

        viewModel.ViewMode = ViewMode.Tree;
        viewModel.ExpandAllCommand.Execute(null);
        ProcessInfo? child = viewModel.Rows.FirstOrDefault(static p => p.Depth > 0);
        Check("树中存在子进程可选", child is not null, $"{viewModel.Rows.Count(a => a.Depth > 0)} 个子进程行");

        if (child is not null)
        {
            viewModel.SelectedProcess = child;
            viewModel.CollapseAllCommand.Execute(null);
            await viewModel.RefreshAsync();

            Check("全部折叠后选中的子进程仍在列表中", viewModel.Rows.Contains(child), $"{viewModel.Rows.Count} 行");
            Check("选中的子进程深度大于 0（父链被强制展开）", child.Depth > 0, $"Depth={child.Depth}");
            Check("树模式刷新后选中项保持", ReferenceEquals(viewModel.SelectedProcess, child));
        }

        try
        {
            if (!treeRoot.HasExited)
            {
                treeRoot.Kill(true);
            }
        }
        catch (Exception)
        {
            // 忽略清理失败。
        }

        // 4) 进程退出时才允许清空选中
        int ghostPid = 999_999;
        var ghost = new ProcessInfo(ghostPid) { Name = "ghost.exe" };
        viewModel.SelectedProcess = ghost;
        await viewModel.RefreshAsync();
        Check("选中不存在的进程后自动清空选中", viewModel.SelectedProcess is null);
        Check("清空后详情面板回到未选择状态", viewModel.Detail.Pid == -1);

        viewModel.Dispose();
    }

    /// <summary>测试用对话框服务：记录调用并返回预设结果。</summary>
    private sealed class FakeDialogService : IDialogService
    {
        public bool ConfirmResult { get; set; } = true;

        public int ConfirmCalls { get; private set; }

        public int ErrorCalls { get; private set; }

        public bool Confirm(string title, string message, bool danger = false)
        {
            ConfirmCalls++;
            return ConfirmResult;
        }

        public void Info(string message, string title = "提示")
        {
        }

        public void Error(string message, string title = "错误") => ErrorCalls++;

        public string? PickSaveFile(string defaultFileName, string filter) => null;
    }
}
