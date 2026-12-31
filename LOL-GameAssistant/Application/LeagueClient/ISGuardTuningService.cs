using LOL_GameAssistant.Domain.Settings;

namespace LOL_GameAssistant.Application.LeagueClient;

/// <summary>
/// 启动 LOL 后在后台持续把 ACE 反作弊组件 SGuard 的优先级与 CPU 相关性校正为设置值。
/// 对应 SGuard-Tune 的守护逻辑：ACE 重新拉起进程或重置设置后会自动重新应用。
/// </summary>
public interface ISGuardTuningService : IDisposable
{
    /// <summary>后台守护是否正在运行。</summary>
    bool IsWatching { get; }

    /// <summary>按指定设置启动（或重启）SGuard 守护；立即返回，不阻塞启动流程。</summary>
    void Start(SGuardPriorityLevel priority, SGuardAffinityMode affinityMode, ulong affinityMask);

    /// <summary>停止后台守护。</summary>
    void Stop();
}
