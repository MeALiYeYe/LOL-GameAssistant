namespace LOL_GameAssistant.Domain.Settings;

/// <summary>启动 LOL 后应用到 ACE 反作弊组件 SGuard 的进程优先级。</summary>
public enum SGuardPriorityLevel
{
    /// <summary>实时（Realtime）。</summary>
    Realtime = 0,

    /// <summary>高（High）。</summary>
    High = 1,

    /// <summary>高于正常（AboveNormal）。</summary>
    AboveNormal = 2,

    /// <summary>正常（Normal）。</summary>
    Normal = 3,

    /// <summary>低于正常（BelowNormal）。</summary>
    BelowNormal = 4,

    /// <summary>低（Idle），与 SGuard-Tune 默认一致。</summary>
    Idle = 5
}
