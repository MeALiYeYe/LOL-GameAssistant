namespace LOL_GameAssistant.Domain.Settings;

/// <summary>
/// SGuard CPU 相关性掩码的纯计算辅助：第 n 位代表任务管理器中的 CPU n。
/// Windows 的进程相关性掩码最多覆盖 64 个逻辑处理器。
/// </summary>
public static class SGuardCpuMask
{
    public const int MaximumLogicalProcessors = 64;
    /// <summary>SGuard-Tune 默认绑定的 CPU 编号（任务管理器中的 CPU 3）。</summary>
    public const int DefaultCoreIndex = 3;
    public const ulong DefaultCoreMask = 1UL << DefaultCoreIndex;

    /// <summary>本机可供选择的逻辑处理器数量，最多 64 个。</summary>
    public static int LogicalProcessorCount => Math.Clamp(Environment.ProcessorCount, 1, MaximumLogicalProcessors);

    /// <summary>返回指定数量逻辑处理器对应的全核掩码。</summary>
    public static ulong AllCoresMask(int processorCount)
    {
        int count = Math.Clamp(processorCount, 1, MaximumLogicalProcessors);
        return count >= MaximumLogicalProcessors ? ulong.MaxValue : (1UL << count) - 1UL;
    }

    /// <summary>返回单个逻辑处理器对应的掩码位。</summary>
    public static ulong MaskForCore(int coreIndex) =>
        coreIndex is >= 0 and < MaximumLogicalProcessors ? 1UL << coreIndex : 0UL;

    /// <summary>取出掩码中编号最小的核心位。</summary>
    public static ulong LowestBit(ulong mask) => mask & (~mask + 1UL);

    /// <summary>默认单核选择：优先 CPU 3（与 SGuard-Tune 一致），不存在时退回编号最小的可用核心。</summary>
    public static ulong PreferredSingleCoreMask(ulong availableMask)
    {
        ulong preferred = DefaultCoreMask;
        if ((availableMask & preferred) != 0) return preferred;
        ulong lowest = LowestBit(availableMask);
        return lowest != 0 ? lowest : 1UL;
    }

    /// <summary>
    /// 按模式整理掩码：全部核心固定为 0；单个核心只保留最低位；部分核心至少保留一个可用核心。
    /// </summary>
    public static ulong NormalizeMask(SGuardAffinityMode mode, ulong mask, int? processorCount = null)
    {
        if (mode == SGuardAffinityMode.AllCores) return 0UL;
        int count = Math.Clamp(processorCount ?? LogicalProcessorCount, 1, MaximumLogicalProcessors);
        ulong available = AllCoresMask(count);
        mask &= available;
        if (mask == 0) mask = PreferredSingleCoreMask(available);
        return mode == SGuardAffinityMode.SingleCore ? LowestBit(mask) : mask;
    }

    /// <summary>统计掩码中选中的逻辑处理器数量。</summary>
    public static int CoreCount(ulong mask)
    {
        int count = 0;
        while (mask != 0)
        {
            mask &= mask - 1UL;
            count++;
        }
        return count;
    }
}
