using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using Microsoft.Win32;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class SettingForm
    {
        /// <summary>创建客户端启动及相关功能设置区域。</summary>
        private Control CreateClientSegment()
        {
            var panel = CreateSegmentPanel();
            var layout = CreateSegmentLayout();
            panel.Controls.Add(layout);

            var browse = new AntdUI.Button { Text = "选择安装文件夹", AutoSize = true, Dock = DockStyle.Right };
            browse.Click += (_, _) => BrowseClientExecutable();
            var pathPanel = InputWithAction(_clientPath, browse);

            _launchClientButton.Click += async (_, _) => await StartLeagueClientFromSettingsAsync();
            EnsureSGuardControlsInitialized();
            SyncSGuardControls();
            int cpuCount = SGuardCpuMask.LogicalProcessorCount;

            AddSegmentRow(layout, 0, "安装文件夹：", pathPanel,
                "留空时，打开助手会自动检测并保存 LOL 安装目录。未找到或需要切换安装时，可手动选择文件夹。");
            AddSegmentRow(layout, 1, "自动启动：", _autoLaunchClient,
                "开启后，每次启动助手时尝试启动 LOL 客户端；国服可能需要先在 Riot/WeGame 启动器登录。只在助手启动时执行一次，保存设置不会重复拉起客户端。");
            AddSegmentRow(layout, 2, "SGuard 优先级：", _sguardPriority,
                "启动 LOL 后，持续把 ACE 反作弊组件 SGuard（SGuard64 / SGuard64Svc64 / SGuardSvc64）的优先级校正为所选值：实时、高、高于正常、正常、低于正常、低。通常建议选“低”；“实时/高”可能抢占游戏线程，请谨慎使用。");
            AddSegmentRow(layout, 3, "CPU 相关性：", _sguardAffinityMode,
                $"读取本机 {cpuCount} 个逻辑处理器后，可让 SGuard 在全部核心、部分核心或单个核心上运行；启动 LOL 后由后台守护每 2 秒巡检并自动重新应用。修改 ACE 进程设置存在被判定为篡改的风险，若出现“安全组件运行异常”请改回“正常 + 所有核心”。");
            AddSegmentRow(layout, 4, "CPU 核心：", _sguardCoresPanel,
                "勾选允许 SGuard 运行的逻辑 CPU（CPU 0 起，对应任务管理器中的 CPU 编号）。“所有核心”会勾选并锁定全部核心；“部分核心”可多选，但至少保留一个；“单个核心”只能选一个。");
            AddSegmentRow(layout, 5, "操作：", _launchClientButton,
                "按上面的安装目录立即启动客户端，并等待 LCU 连接；启动成功后按上面的 SGuard 优先级与 CPU 相关性进行调优。");
            AddSegmentRow(layout, 6, "状态：", _clientStatus,
                "上一次启动与连接的结果。");
            AddSegmentRow(layout, 7, "TCLS 账号：", CreateTclsAccountRow());
            AddSegmentRow(layout, 8, "自动登录：", _tclsAutoLogin);
            AddSectionHeader(layout, 9, "应用启动与本地数据");
            AddSegmentRow(layout, 10, "开机自启：", swi_startup);
            AddSegmentRow(layout, 11, "本地缓存：", label_cache_status);
            layout.ResumeLayout(true);
            return panel;
        }

        internal void SyncDetectedClientDirectory(string original, string directory)
        {
            // 输入框离开焦点才保存，异步探测不能覆盖正在编辑的路径。
            if (_clientPath.ContainsFocus || _clientPath.Text != original.Trim()) return;
            _config.GameClientPath = directory;
            _clientPath.Text = directory;
        }

        /// <summary>打开文件选择器，选取客户端启动程序。</summary>
        private void BrowseClientExecutable()
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "选择 LOL 安装文件夹（程序会自动查找国服 TCLS 或 LeagueClient）",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            {
                _clientPath.Text = dialog.SelectedPath;
                PersistValue(s => s.GameClientPath = _gameClientLauncher.NormalizeConfiguredDirectory(_clientPath.Text));
            }
        }

        /// <summary>根据设置中的路径启动客户端并展示启动结果。</summary>
        private async Task StartLeagueClientFromSettingsAsync()
        {
            GameClientLaunchResult result;
            _launchClientButton.Enabled = false;
            _clientStatus.ForeColor = Color.DimGray;
            _clientStatus.Text = "正在查找安装目录并启动客户端，请稍候…";
            var progress = new Progress<DiagnosticEntry>(entry =>
            {
                if (IsDisposed || _lifetime.Token.IsCancellationRequested || _launchClientButton.Enabled) return;
                _clientStatus.Text = entry.Detail;
            });
            void OnLaunchProgress(DiagnosticEntry entry)
            {
                if (entry.Component == "TCLS 自动登录")
                    ((IProgress<DiagnosticEntry>)progress).Report(entry);
            }
            RuntimeDiagnostics.Reported += OnLaunchProgress;
            try
            {
                result = await _gameClientLauncher.StartAndVerifyAsync(_clientPath.Text.Trim(), _lifetime.Token);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) _clientStatus.Text = "已取消客户端启动或 TCLS 自动登录。";
                return;
            }
            catch (Exception ex)
            {
                result = new GameClientLaunchResult(false, $"启动验证失败：{ex.Message}");
            }
            finally
            {
                RuntimeDiagnostics.Reported -= OnLaunchProgress;
                if (!IsDisposed) _launchClientButton.Enabled = true;
            }
            if (IsDisposed) return;
            SetClientStatus(result);
            if (result.Started && !string.IsNullOrWhiteSpace(result.ExecutablePath))
            {
                _clientPath.Text = _gameClientLauncher.NormalizeConfiguredDirectory(result.ExecutablePath);
                _config = _settingsStore.Update(settings => settings.GameClientPath = _clientPath.Text);
            }

            if (result.IsReady) LOL_GameAssistant.Helper.UiMessage.success(Program.GameMain, result.Message);
            else if (result.Started) LOL_GameAssistant.Helper.UiMessage.info(Program.GameMain, result.Message);
            else LOL_GameAssistant.Helper.UiMessage.error(Program.GameMain, result.Message);
        }

        /// <summary>更新客户端启动或连接的状态提示。</summary>
        private void SetClientStatus(GameClientLaunchResult result)
        {
            _clientStatus.ForeColor = result.IsReady ? Color.ForestGreen
                : result.Started ? Color.DarkGoldenrod
                : Color.Firebrick;
            _clientStatus.Text = result.Message;
        }

        /// <summary>
        /// 设置/取消开机自启（写入 HKCU Run 注册表）。
        /// </summary>
        internal static void ApplyStartupSetting(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true)
                    ?? Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (key == null) return;

                if (enabled)
                    key.SetValue("LOLGameAssistant", $"\"{System.Windows.Forms.Application.ExecutablePath}\"");
                else
                    key.DeleteValue("LOLGameAssistant", false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"设置开机自启失败: {ex.Message}");
            }
        }
    }
}
