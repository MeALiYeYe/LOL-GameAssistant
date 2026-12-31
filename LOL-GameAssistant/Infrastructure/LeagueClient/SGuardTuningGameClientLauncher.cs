using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

/// <summary>
/// 客户端启动前与启动后都按设置刷新 SGuard 优先级与 CPU 相关性守护。
/// 放在启动器最外层，使设置页「立即启动 LOL」、首页「启动 LOL」与助手启动时自动拉起客户端
/// 都会走同一套调优逻辑；启动前即开始守护，即使启动等待被取消或超时也不影响调优。
/// </summary>
public sealed class SGuardTuningGameClientLauncher(IGameClientLauncher inner, ISGuardTuningService tuningService,
    Func<AssistantSettings> settings) : IGameClientLauncher
{
    /// <inheritdoc />
    public string? DetectInstallDirectory() => inner.DetectInstallDirectory();

    /// <inheritdoc />
    public string NormalizeConfiguredDirectory(string? configuredDirectory) => inner.NormalizeConfiguredDirectory(configuredDirectory);

    /// <inheritdoc />
    public GameClientLaunchResult Start(string? configuredDirectory)
    {
        RefreshTuning();
        GameClientLaunchResult result = inner.Start(configuredDirectory);
        if (result.Started) RefreshTuning();
        return result;
    }

    /// <inheritdoc />
    public async Task<GameClientLaunchResult> StartAndVerifyAsync(string? configuredDirectory,
        CancellationToken cancellationToken = default)
    {
        RefreshTuning();
        GameClientLaunchResult result = await inner.StartAndVerifyAsync(configuredDirectory, cancellationToken).ConfigureAwait(false);
        if (result.Started) RefreshTuning();
        return result;
    }

    private void RefreshTuning()
    {
        try
        {
            AssistantSettings current = settings();
            tuningService.Start(current.SGuardPriority, current.SGuardAffinityMode, current.SGuardCpuAffinityMask);
        }
        catch (Exception error)
        {
            SGuardTuneLog.WriteException(error);
            RuntimeDiagnostics.WriteException(error);
            RuntimeDiagnostics.Report("SGuard 调优", "启动失败", error.Message);
        }
    }
}
