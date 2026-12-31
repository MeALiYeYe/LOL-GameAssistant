using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>
/// 设置页 - 助手端与数据：SGuard（ACE）优先级与 CPU 相关性选择。
/// 选项含义与 SGuard-Tune 一致：启动 LOL 后由后台守护持续校正 SGuard 进程。
/// </summary>
public partial class SettingForm
{
    private static readonly (SGuardPriorityLevel Priority, string Caption)[] SGuardPriorityChoices =
    [
        (SGuardPriorityLevel.Realtime, "实时"),
        (SGuardPriorityLevel.High, "高"),
        (SGuardPriorityLevel.AboveNormal, "高于正常"),
        (SGuardPriorityLevel.Normal, "正常"),
        (SGuardPriorityLevel.BelowNormal, "低于正常"),
        (SGuardPriorityLevel.Idle, "低")
    ];

    private static readonly (SGuardAffinityMode Mode, string Caption)[] SGuardAffinityChoices =
    [
        (SGuardAffinityMode.AllCores, "所有核心"),
        (SGuardAffinityMode.PartialCores, "部分核心"),
        (SGuardAffinityMode.SingleCore, "单个核心")
    ];

    private const int SGuardCoreColumns = 8;

    private readonly AntdUI.Select _sguardPriority = new()
    {
        Name = "sguardPriority", AccessibleName = "SGuard 优先级",
        List = true, DropDownArrow = true, Width = 180, Height = UiMetrics.ControlHeight
    };

    private readonly AntdUI.Select _sguardAffinityMode = new()
    {
        Name = "sguardAffinityMode", AccessibleName = "CPU 相关性",
        List = true, DropDownArrow = true, Width = 180, Height = UiMetrics.ControlHeight
    };

    private readonly TableLayoutPanel _sguardCoresPanel = new()
    {
        Name = "sguardCpuCores", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = SGuardCoreColumns, Margin = Padding.Empty
    };

    private readonly List<AntdUI.Checkbox> _sguardCoreChecks = new();
    private bool _sguardControlsInitialized;
    private bool _sguardSyncing;

    /// <summary>构建优先级选项和本机逻辑处理器复选框；只执行一次。</summary>
    private void EnsureSGuardControlsInitialized()
    {
        if (_sguardControlsInitialized) return;
        _sguardControlsInitialized = true;

        _sguardPriority.Items.AddRange(SGuardPriorityChoices.Select(choice => (object)choice.Caption).ToArray());
        _sguardAffinityMode.Items.AddRange(SGuardAffinityChoices.Select(choice => (object)choice.Caption).ToArray());
        _sguardPriority.SelectedIndexChanged += (_, _) => OnSGuardPriorityChanged();
        _sguardAffinityMode.SelectedIndexChanged += (_, _) => OnSGuardAffinityModeChanged();

        int cpuCount = SGuardCpuMask.LogicalProcessorCount;
        int rows = (cpuCount + SGuardCoreColumns - 1) / SGuardCoreColumns;
        _sguardCoresPanel.RowCount = rows;
        for (int column = 0; column < SGuardCoreColumns; column++)
            _sguardCoresPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / SGuardCoreColumns));
        for (int row = 0; row < rows; row++)
            _sguardCoresPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        for (int core = 0; core < cpuCount; core++)
        {
            var check = new AntdUI.Checkbox
            {
                Name = $"sguardCpu{core}", Text = $"CPU {core}", AutoSize = true,
                Margin = new Padding(0, 4, 10, 4), Anchor = AnchorStyles.Left
            };
            int capturedCore = core;
            check.CheckedChanged += (_, _) => OnSGuardCoreCheckedChanged(check, capturedCore);
            _sguardCoreChecks.Add(check);
            _sguardCoresPanel.Controls.Add(check, core % SGuardCoreColumns, core / SGuardCoreColumns);
        }
    }

    /// <summary>把当前设置同步到优先级下拉框、相关性模式与本机 CPU 核心复选框。</summary>
    private void SyncSGuardControls()
    {
        EnsureSGuardControlsInitialized();
        _sguardSyncing = true;
        try
        {
            int priorityIndex = Array.FindIndex(SGuardPriorityChoices, choice => choice.Priority == _config.SGuardPriority);
            _sguardPriority.SelectedIndex = priorityIndex >= 0 ? priorityIndex : SGuardPriorityChoices.Length - 1;

            SGuardAffinityMode mode = _config.SGuardAffinityMode;
            int modeIndex = Array.FindIndex(SGuardAffinityChoices, choice => choice.Mode == mode);
            _sguardAffinityMode.SelectedIndex = modeIndex >= 0 ? modeIndex : SGuardAffinityChoices.Length - 1;

            int cpuCount = SGuardCpuMask.LogicalProcessorCount;
            ulong availableMask = SGuardCpuMask.AllCoresMask(cpuCount);
            ulong selectedMask = mode == SGuardAffinityMode.AllCores
                ? availableMask
                : SGuardCpuMask.NormalizeMask(mode, _config.SGuardCpuAffinityMask, cpuCount);
            for (int core = 0; core < _sguardCoreChecks.Count; core++)
            {
                AntdUI.Checkbox check = _sguardCoreChecks[core];
                check.Checked = (selectedMask & SGuardCpuMask.MaskForCore(core)) != 0;
                check.Enabled = mode != SGuardAffinityMode.AllCores;
            }
        }
        finally { _sguardSyncing = false; }
    }

    private SGuardAffinityMode SelectedSGuardAffinityMode
    {
        get
        {
            int index = _sguardAffinityMode.SelectedIndex;
            return index >= 0 && index < SGuardAffinityChoices.Length
                ? SGuardAffinityChoices[index].Mode
                : _config.SGuardAffinityMode;
        }
    }

    private ulong SelectedSGuardCoreMask()
    {
        ulong mask = 0;
        for (int core = 0; core < _sguardCoreChecks.Count; core++)
            if (_sguardCoreChecks[core].Checked) mask |= SGuardCpuMask.MaskForCore(core);
        return mask;
    }

    private void OnSGuardPriorityChanged()
    {
        if (_sguardSyncing || _isLoading) return;
        int index = _sguardPriority.SelectedIndex;
        if (index < 0 || index >= SGuardPriorityChoices.Length) return;
        SGuardPriorityLevel priority = SGuardPriorityChoices[index].Priority;
        if (_config.SGuardPriority == priority) return;
        if (!PersistValue(settings => settings.SGuardPriority = priority))
            SyncSGuardControls();
        else
            AppCompositionRoot.RefreshSGuardTuning();
    }

    private void OnSGuardAffinityModeChanged()
    {
        if (_sguardSyncing || _isLoading) return;
        int index = _sguardAffinityMode.SelectedIndex;
        if (index < 0 || index >= SGuardAffinityChoices.Length) return;

        SGuardAffinityMode mode = SGuardAffinityChoices[index].Mode;
        SGuardAffinityMode previous = _config.SGuardAffinityMode;
        int cpuCount = SGuardCpuMask.LogicalProcessorCount;
        ulong availableMask = SGuardCpuMask.AllCoresMask(cpuCount);
        ulong mask = SelectedSGuardCoreMask() & availableMask;

        if (mode == SGuardAffinityMode.AllCores)
            mask = 0;
        else if (previous == SGuardAffinityMode.AllCores || mask == 0)
            // 从“所有核心”切到部分/单个核心时，先给出默认单核（优先 CPU 3），再让用户勾选。
            mask = SGuardCpuMask.PreferredSingleCoreMask(availableMask);
        else if (mode == SGuardAffinityMode.SingleCore)
            mask = SGuardCpuMask.LowestBit(mask);

        PersistSGuardAffinity(mode, mask);
    }

    private void OnSGuardCoreCheckedChanged(AntdUI.Checkbox check, int core)
    {
        if (_sguardSyncing || _isLoading || !check.Enabled) return;
        SGuardAffinityMode mode = SelectedSGuardAffinityMode;
        if (mode == SGuardAffinityMode.AllCores) return;

        ulong bit = SGuardCpuMask.MaskForCore(core);
        if (mode == SGuardAffinityMode.SingleCore)
        {
            if (check.Checked)
            {
                _sguardSyncing = true;
                try
                {
                    foreach (AntdUI.Checkbox other in _sguardCoreChecks)
                        if (!ReferenceEquals(other, check)) other.Checked = false;
                }
                finally { _sguardSyncing = false; }
                PersistSGuardAffinity(mode, bit);
            }
            else
            {
                ulong remaining = SelectedSGuardCoreMask();
                if (remaining == 0) RestoreSGuardCoreCheck(check);
                else PersistSGuardAffinity(mode, SGuardCpuMask.LowestBit(remaining));
            }
            return;
        }

        // 部分核心至少保留一个核心，避免把 SGuard 限制到 0 个核心。
        ulong mask = SelectedSGuardCoreMask();
        if (mask == 0) RestoreSGuardCoreCheck(check);
        else PersistSGuardAffinity(mode, mask);
    }

    private void RestoreSGuardCoreCheck(AntdUI.Checkbox check)
    {
        _sguardSyncing = true;
        try { check.Checked = true; }
        finally { _sguardSyncing = false; }
    }

    private void PersistSGuardAffinity(SGuardAffinityMode mode, ulong mask)
    {
        mask = SGuardCpuMask.NormalizeMask(mode, mask, SGuardCpuMask.LogicalProcessorCount);
        if (_config.SGuardAffinityMode != mode || _config.SGuardCpuAffinityMask != mask)
        {
            if (PersistValue(settings =>
            {
                settings.SGuardAffinityMode = mode;
                settings.SGuardCpuAffinityMask = mask;
            }))
                AppCompositionRoot.RefreshSGuardTuning();
        }
        SyncSGuardControls();
    }
}
