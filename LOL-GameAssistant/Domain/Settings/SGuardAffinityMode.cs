namespace LOL_GameAssistant.Domain.Settings;

/// <summary>启动 LOL 后 SGuard 进程可运行的 CPU 核心范围。</summary>
public enum SGuardAffinityMode
{
    /// <summary>允许在全部逻辑处理器上运行。</summary>
    AllCores = 0,

    /// <summary>仅在勾选的部分逻辑处理器上运行。</summary>
    PartialCores = 1,

    /// <summary>仅在单个逻辑处理器上运行。</summary>
    SingleCore = 2
}
