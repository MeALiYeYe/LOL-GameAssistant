using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

/// <summary>
/// SGuard-Tune 的进程内实现：助手本身以管理员权限运行，可直接启用 SeDebugPrivilege，
/// 在启动 LOL 后每 2 秒巡检 ACE 的 SGuard 进程（SGuard64 / SGuard64Svc64 / SGuardSvc64），
/// 把优先级与 CPU 相关性持续校正为设置值。
/// </summary>
public sealed class SGuardTuningService : ISGuardTuningService
{
    private const int PollIntervalMilliseconds = 2000;

    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessSetInformation = 0x0200;

    private const uint PriorityNormal = 0x00000020;
    private const uint PriorityIdle = 0x00000040;
    private const uint PriorityHigh = 0x00000080;
    private const uint PriorityRealtime = 0x00000100;
    private const uint PriorityBelowNormal = 0x00004000;
    private const uint PriorityAboveNormal = 0x00008000;

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;
    private const int ErrorNotAllAssigned = 1300;

    private static readonly string[] TargetProcessNames = ["SGuard64", "SGuard64Svc64", "SGuardSvc64"];
    private static readonly string[] ClientProcessNames =
        ["LeagueClient", "LeagueClientUx", "League of Legends", "RiotClientServices", "startup_runner"];

    private readonly object _sync = new();
    private CancellationTokenSource? _cancellation;
    private Task? _worker;

    /// <inheritdoc />
    public bool IsWatching
    {
        get
        {
            lock (_sync)
                return _cancellation is { IsCancellationRequested: false } && _worker is { IsCompleted: false };
        }
    }

    /// <inheritdoc />
    public void Start(SGuardPriorityLevel priority, SGuardAffinityMode affinityMode, ulong affinityMask)
    {
        lock (_sync)
        {
            CancelLocked();
            var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            _worker = Task.Run(() => WatchAsync(priority, affinityMode, affinityMask, cancellation.Token), CancellationToken.None);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_sync) CancelLocked();
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private void CancelLocked()
    {
        if (_cancellation is null) return;
        try { _cancellation.Cancel(); }
        catch (ObjectDisposedException) { }
        _cancellation = null;
        _worker = null;
    }

    private static async Task WatchAsync(SGuardPriorityLevel priority, SGuardAffinityMode mode, ulong configuredMask,
        CancellationToken token)
    {
        try
        {
            EnablePrivilege("SeDebugPrivilege");
            EnablePrivilege("SeIncreaseBasePriorityPrivilege");

            uint priorityClass = ToPriorityClass(priority);
            ulong targetMask = ResolveAffinityMask(mode, configuredMask, ReadSystemAffinityMask());
            RuntimeDiagnostics.Report("SGuard 调优", "守护中",
                $"启动 LOL 后持续校正 SGuard：优先级 {DescribePriority(priority)}，相关性 {DescribeMask(targetMask)}");

            var confirmed = new HashSet<int>();
            var failures = new Dictionary<int, int>();
            DateTime? noTargetSince = null;
            bool sawTarget = false;

            while (!token.IsCancellationRequested)
            {
                Process[] targets = GetTargetProcesses();
                try
                {
                    if (targets.Length > 0)
                    {
                        sawTarget = true;
                        noTargetSince = null;
                        var alive = new HashSet<int>();
                        foreach (Process process in targets)
                        {
                            int pid;
                            try { pid = process.Id; }
                            catch (InvalidOperationException) { continue; }
                            alive.Add(pid);
                            TuneProcess(process, pid, priority, priorityClass, targetMask, confirmed, failures);
                        }
                        RemoveExited(confirmed, alive);
                        RemoveExited(failures, alive);
                    }
                    else
                    {
                        noTargetSince ??= DateTime.UtcNow;
                        double goneSeconds = (DateTime.UtcNow - noTargetSince.Value).TotalSeconds;
                        if (!IsAnyProcessRunning(ClientProcessNames))
                        {
                            if (!sawTarget && goneSeconds > 60)
                            {
                                RuntimeDiagnostics.Report("SGuard 调优", "已结束", "未检测到 SGuard 进程，且 LOL 客户端已退出。");
                                break;
                            }
                            if (sawTarget && goneSeconds > 120)
                            {
                                RuntimeDiagnostics.Report("SGuard 调优", "已结束", "SGuard 进程与 LOL 客户端均已退出。");
                                break;
                            }
                        }
                    }
                }
                finally
                {
                    foreach (Process process in targets) process.Dispose();
                }

                try { await Task.Delay(PollIntervalMilliseconds, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            RuntimeDiagnostics.WriteException(error);
            RuntimeDiagnostics.Report("SGuard 调优", "已停止", error.Message);
        }
    }

    private static void TuneProcess(Process process, int pid, SGuardPriorityLevel priority, uint priorityClass,
        ulong targetMask, HashSet<int> confirmed, Dictionary<int, int> failures)
    {
        string processName = SafeProcessName(process);
        if (TryReadState(pid, out uint currentPriority, out ulong currentMask) &&
            currentPriority == priorityClass && currentMask == targetMask)
        {
            failures.Remove(pid);
            if (confirmed.Add(pid))
            {
                RuntimeDiagnostics.Report("SGuard 调优", "已确认",
                    $"{processName}(PID {pid}) 已是 优先级 {DescribePriority(priority)}，相关性 {DescribeMask(currentMask)}");
            }
            return;
        }

        ApplyOutcome outcome = Apply(pid, priorityClass, targetMask);
        if (outcome.Success)
        {
            failures.Remove(pid);
            string state = confirmed.Add(pid) ? "已设置" : "已重新校正";
            string detail = state == "已设置"
                ? $"{processName}(PID {pid})：优先级 {DescribePriority(priority)}，相关性 {DescribeMask(targetMask)}"
                : $"{processName}(PID {pid}) 的设置被重置，已恢复为 优先级 {DescribePriority(priority)}，相关性 {DescribeMask(targetMask)}";
            RuntimeDiagnostics.Report("SGuard 调优", state, detail);
            return;
        }

        confirmed.Remove(pid);
        failures.TryGetValue(pid, out int attempts);
        attempts++;
        failures[pid] = attempts;
        if (attempts <= 3 || attempts % 30 == 0)
        {
            string hint = outcome.ErrorCode == 5 ? "（拒绝访问：ACE 可能启用了自我保护，无法改写该进程）" : "";
            RuntimeDiagnostics.Report("SGuard 调优", "设置失败",
                $"{processName}(PID {pid}) 设置失败，错误码 {outcome.ErrorCode}（优先级成功={outcome.PriorityApplied}，相关性成功={outcome.AffinityApplied}）{hint}");
        }
    }

    private static void RemoveExited(HashSet<int> confirmed, HashSet<int> alive) =>
        confirmed.RemoveWhere(pid => !alive.Contains(pid));

    private static void RemoveExited(Dictionary<int, int> failures, HashSet<int> alive)
    {
        foreach (int pid in failures.Keys.Where(pid => !alive.Contains(pid)).ToArray())
            failures.Remove(pid);
    }

    private static Process[] GetTargetProcesses()
    {
        var result = new List<Process>();
        foreach (string name in TargetProcessNames)
        {
            try { result.AddRange(Process.GetProcessesByName(name)); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
        }
        return [.. result];
    }

    private static bool IsAnyProcessRunning(string[] names)
    {
        foreach (string name in names)
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(name); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { continue; }
            try
            {
                if (processes.Length > 0) return true;
            }
            finally
            {
                foreach (Process process in processes) process.Dispose();
            }
        }
        return false;
    }

    private static string SafeProcessName(Process process)
    {
        try { return process.ProcessName; }
        catch (InvalidOperationException) { return "SGuard"; }
    }

    private static bool TryReadState(int pid, out uint priorityClass, out ulong affinityMask)
    {
        priorityClass = 0;
        affinityMask = 0;
        IntPtr handle = OpenProcess(ProcessQueryInformation, false, pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            priorityClass = GetPriorityClass(handle);
            if (priorityClass == 0) return false;
            if (!GetProcessAffinityMask(handle, out UIntPtr processMask, out _)) return false;
            affinityMask = processMask.ToUInt64();
            return affinityMask != 0;
        }
        finally { CloseHandle(handle); }
    }

    private static ApplyOutcome Apply(int pid, uint priorityClass, ulong targetMask)
    {
        IntPtr handle = OpenProcess(ProcessQueryInformation | ProcessSetInformation, false, pid);
        if (handle == IntPtr.Zero)
            return new ApplyOutcome(false, false, false, Marshal.GetLastWin32Error());
        try
        {
            bool priorityApplied = SetPriorityClass(handle, priorityClass);
            int priorityError = priorityApplied ? 0 : Marshal.GetLastWin32Error();
            bool affinityApplied = SetProcessAffinityMask(handle, new UIntPtr(targetMask));
            int affinityError = affinityApplied ? 0 : Marshal.GetLastWin32Error();
            return new ApplyOutcome(priorityApplied && affinityApplied, priorityApplied, affinityApplied,
                !priorityApplied ? priorityError : affinityError);
        }
        finally { CloseHandle(handle); }
    }

    private static ulong ReadSystemAffinityMask()
    {
        if (GetProcessAffinityMask(GetCurrentProcess(), out _, out UIntPtr systemMask) && systemMask.ToUInt64() != 0)
            return systemMask.ToUInt64();
        return SGuardCpuMask.AllCoresMask(SGuardCpuMask.LogicalProcessorCount);
    }

    private static ulong ResolveAffinityMask(SGuardAffinityMode mode, ulong configuredMask, ulong systemMask)
    {
        ulong available = systemMask != 0 ? systemMask : SGuardCpuMask.AllCoresMask(SGuardCpuMask.LogicalProcessorCount);
        if (mode == SGuardAffinityMode.AllCores) return available;
        ulong valid = configuredMask & available;
        if (mode == SGuardAffinityMode.SingleCore)
            return valid != 0 ? SGuardCpuMask.LowestBit(valid) : SGuardCpuMask.PreferredSingleCoreMask(available);
        return valid != 0 ? valid : available;
    }

    private static uint ToPriorityClass(SGuardPriorityLevel priority) => priority switch
    {
        SGuardPriorityLevel.Realtime => PriorityRealtime,
        SGuardPriorityLevel.High => PriorityHigh,
        SGuardPriorityLevel.AboveNormal => PriorityAboveNormal,
        SGuardPriorityLevel.Normal => PriorityNormal,
        SGuardPriorityLevel.BelowNormal => PriorityBelowNormal,
        _ => PriorityIdle
    };

    private static string DescribePriority(SGuardPriorityLevel priority) => priority switch
    {
        SGuardPriorityLevel.Realtime => "实时",
        SGuardPriorityLevel.High => "高",
        SGuardPriorityLevel.AboveNormal => "高于正常",
        SGuardPriorityLevel.Normal => "正常",
        SGuardPriorityLevel.BelowNormal => "低于正常",
        _ => "低"
    };

    private static string DescribeMask(ulong mask)
    {
        int cpuCount = SGuardCpuMask.LogicalProcessorCount;
        if (mask == SGuardCpuMask.AllCoresMask(cpuCount))
            return $"全部核心（CPU 0-{cpuCount - 1}）";
        var cores = new List<string>();
        for (int core = 0; core < SGuardCpuMask.MaximumLogicalProcessors; core++)
            if ((mask & (1UL << core)) != 0) cores.Add($"CPU {core}");
        return cores.Count switch
        {
            0 => "无",
            1 => $"仅 {cores[0]}",
            _ => string.Join(", ", cores)
        };
    }

    private static void EnablePrivilege(string name)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out token))
            {
                RuntimeDiagnostics.Report("SGuard 调优", "权限提示",
                    $"无法打开当前进程令牌（错误码 {Marshal.GetLastWin32Error()}），{name} 未启用。");
                return;
            }
            if (!LookupPrivilegeValue(null, name, out Luid luid))
            {
                RuntimeDiagnostics.Report("SGuard 调优", "权限提示",
                    $"未找到特权 {name}（错误码 {Marshal.GetLastWin32Error()}）。");
                return;
            }
            var privileges = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Privilege = new LuidAndAttributes { Luid = luid, Attributes = SePrivilegeEnabled }
            };
            if (!AdjustTokenPrivileges(token, false, ref privileges, (uint)Marshal.SizeOf<TokenPrivileges>(), IntPtr.Zero, IntPtr.Zero))
            {
                RuntimeDiagnostics.Report("SGuard 调优", "权限提示",
                    $"启用 {name} 失败（错误码 {Marshal.GetLastWin32Error()}）。");
            }
            else if (Marshal.GetLastWin32Error() == ErrorNotAllAssigned)
            {
                RuntimeDiagnostics.Report("SGuard 调优", "权限提示", $"当前令牌不包含 {name}。");
            }
        }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    private readonly record struct ApplyOutcome(bool Success, bool PriorityApplied, bool AffinityApplied, int ErrorCode);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LuidAndAttributes
    {
        public Luid Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public LuidAndAttributes Privilege;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetPriorityClass(IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessAffinityMask(IntPtr process, UIntPtr processAffinityMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessAffinityMask(IntPtr process, out UIntPtr processAffinityMask, out UIntPtr systemAffinityMask);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? systemName, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);
}
