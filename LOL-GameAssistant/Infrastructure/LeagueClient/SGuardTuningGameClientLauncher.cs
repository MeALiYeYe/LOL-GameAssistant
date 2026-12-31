using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

/// <summary>
/// 在客户端启动成功后，按设置启动 SGuard 优先级与 CPU 相关性守护。
/// 放在启动器最外层，使设置页「立即启动 LOL」与助手启动时自动拉起客户端都走同一套调优逻辑。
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
        GameClientLaunchResult result = inner.Start(configuredDirectory);
        if (result.Started) StartTuning();
        return result;
    }

    /// <inheritdoc />
    public async Task<GameClientLaunchResult> StartAndVerifyAsync(string? configuredDirectory,
        CancellationToken cancellationToken = default)
    {
        GameClientLaunchResult result = await inner.StartAndVerifyAsync(configuredDirectory, cancellationToken).ConfigureAwait(false);
        if (result.Started) StartTuning();
        return result;
    }

    private void StartTuning()
    {
        try
        {
            AssistantSettings current = settings();
            tuningService.Start(current.SGuardPriority, current.SGuardAffinityMode, current.SGuardCpuAffinityMask);
        }
        catch (Exception error)
        {
            RuntimeDiagnostics.WriteException(error);
            RuntimeDiagnostics.Report("SGuard 调优", "启动失败", error.Message);
        }
    }
}
