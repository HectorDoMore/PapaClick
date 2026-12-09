using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PapaClick.Core;
using PapaClick.Core.Scripting;
using PapaClick.GUI.Recording;
using WinForms = System.Windows.Forms;

namespace PapaClick.GUI;

/// <summary>
/// 主窗口：三选项卡（脚本积木编辑 / 模板 / 录制）。
/// 全局热键 F7 = 运行/停止当前脚本。设置持久化于 %AppData%\PapaClick\settings.json。
/// 关闭/最小化窗口默认隐藏到托盘后台运行；托盘右键菜单可显示/运行/停止/退出。
/// </summary>
public partial class MainWindow : Window
{
    private readonly ScriptRunner _scriptRunner = new();
    private readonly MouseRecorder _recorder = new();

    private AppSettings _settings = new();
    private ScriptDocument _doc = new();
    private string? _currentScriptPath;

    // ---------- 托盘 ----------
    private WinForms.NotifyIcon? _tray;
    private WinForms.ToolStripMenuItem? _trayRunItem;
    private bool _exitRequested;
    private bool _trayHintShown;
    private int _currentRound;

    public MainWindow(string? startupScript = null, bool fromArgs = false)
    {
        InitializeComponent();
        LoadSettings();
        Editor.Load(_doc.Steps);

        if (startupScript is not null)
        {
            startupScript = Path.GetFullPath(startupScript);
            if (LoadScriptFile(startupScript))
            {
                SetLastScript(startupScript);
                var name = Path.GetFileName(startupScript);
                StatusText.Text = fromArgs
                    ? $"已打开 {name}（{_doc.Steps.Count} 个步骤），未运行 —— 按 F7 或点「运行」开始"
                    : $"已自动载入上次脚本 {name}（{_doc.Steps.Count} 个步骤），未运行 —— 按 F7 或点「运行」开始";
            }
        }

        _scriptRunner.RoundStarted += round =>
            Dispatcher.Invoke(() => _currentRound = round);
        _scriptRunner.StepExecuted += (n, desc) =>
            Dispatcher.Invoke(() => StatusText.Text = _currentRound > 1
                ? $"运行中 · 第 {_currentRound} 轮 第 {n} 步：{desc}"
                : $"运行中 · 第 {n} 步：{desc}");
        Loaded += (_, _) => RegisterHotkey();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && _settings.MinimizeToTray)
            {
                HideToTray();
            }
        };
        Closing += OnClosingRequested;

        InitTray();
        UpdateRunIndicator();

        // 测试钩子：PAPACLICK_AUTORUN=1 时启动即运行当前脚本（自动化验证用，正常用户不受影响）
        if (Environment.GetEnvironmentVariable("PAPACLICK_AUTORUN") == "1")
        {
            Loaded += (_, _) => _ = RunCurrentScriptAsync();
        }
    }

    /// <summary>载入脚本文件并记录为"上次脚本"（文件记忆）。返回是否成功。</summary>
    private bool LoadScriptFile(string path)
    {
        try
        {
            _doc = ScriptDocument.LoadFile(path);
            _currentScriptPath = path;
            Editor.Load(_doc.Steps);
            return true;
        }
        catch (ScriptException ex)
        {
            MessageBox.Show(ex.Message, "脚本加载失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>更新文件记忆（null = 清除，如新建/模板生成时）。</summary>
    private void SetLastScript(string? path)
    {
        _currentScriptPath = path;
        _settings.LastScriptPath = path;
        SettingsStore.Save(_settings);
    }

    // ---------- 托盘后台运行 ----------

    private void InitTray()
    {
        try
        {
            var icon = string.IsNullOrEmpty(Environment.ProcessPath)
                ? null
                : System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath);
            _tray = new WinForms.NotifyIcon
            {
                Icon = icon,
                Text = "PapaClick",
                Visible = true,
            };
        }
        catch
        {
            _tray = new WinForms.NotifyIcon { Text = "PapaClick", Visible = true };
        }

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("显示主窗口", null, (_, _) => ShowFromTray());
        _trayRunItem = new WinForms.ToolStripMenuItem("运行脚本（F7）", null,
            (_, _) => _ = ToggleScriptAsync());
        menu.Items.Add(_trayRunItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitFromTray());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    private void HideToTray()
    {
        Hide();
        if (_tray != null && !_trayHintShown)
        {
            _trayHintShown = true;
            _tray.ShowBalloonTip(2500, "PapaClick",
                "已最小化到托盘，脚本可继续后台运行。\n双击托盘图标回到主窗口，F7 随时开始/停止。",
                WinForms.ToolTipIcon.Info);
        }
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitFromTray()
    {
        _exitRequested = true;
        Close();
    }

    /// <summary>真正退出时的清理：停录制/停脚本/卸热键/移除托盘图标。</summary>
    private void CleanupAndExit()
    {
        _recorder.Stop();
        _scriptRunner.Stop();
        UnregisterHotkey();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
    }

    private void OnClosingRequested(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_exitRequested && _settings.MinimizeToTray)
        {
            // 点 X / 文件-退出以外的关闭：隐藏到托盘继续后台运行
            e.Cancel = true;
            HideToTray();
            return;
        }
        CleanupAndExit();
    }

    // ---------- 设置 ----------

    private void LoadSettings()
    {
        _settings = SettingsStore.Load();
        ThemeService.Apply(_settings.Theme);
        ApplyJitterToRunner();
        _loadingJitterUi = true;
        ChkJitter.IsChecked = _settings.JitterEnabled;
        JitterPxBox.Text = _settings.JitterRangePx.ToString(CultureInfo.InvariantCulture);
        _loadingMonitorUi = true;
        RoundsBox.Text = _settings.ScriptRounds.ToString(CultureInfo.InvariantCulture);
        IntervalBox.Text = _settings.ScriptIntervalSec.ToString(CultureInfo.InvariantCulture);
        _loadingMonitorUi = false;
        _loadingJitterUi = false;
    }

    private bool _loadingJitterUi;
    private bool _loadingMonitorUi;

    private void ApplyJitterToRunner()
    {
        _scriptRunner.JitterEnabled = _settings.JitterEnabled;
        _scriptRunner.JitterRangePx = _settings.JitterRangePx;
    }

    private void Jitter_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingJitterUi)
        {
            return;
        }
        _settings.JitterEnabled = ChkJitter.IsChecked == true;
        ApplyJitterToRunner();
        SettingsStore.Save(_settings);
    }

    private void JitterPx_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingJitterUi)
        {
            return;
        }
        if (int.TryParse(JitterPxBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var px)
            && px is >= 1 and <= 50)
        {
            _settings.JitterRangePx = px;
            ApplyJitterToRunner();
            SettingsStore.Save(_settings);
        }
    }

    /// <summary>整脚本重复轮数（1=单次，0=无限循环，N=重复 N 轮）。</summary>
    private void Rounds_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingMonitorUi)
        {
            return;
        }
        if (int.TryParse(RoundsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)
            && r is >= 0 and <= 100000)
        {
            _settings.ScriptRounds = r;
            SettingsStore.Save(_settings);
        }
    }

    /// <summary>每轮间隔（秒，0 = 无间隔）。</summary>
    private void Interval_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingMonitorUi)
        {
            return;
        }
        if (int.TryParse(IntervalBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)
            && s is >= 0 and <= 3600)
        {
            _settings.ScriptIntervalSec = s;
            SettingsStore.Save(_settings);
        }
    }

    private void RegisterHotkey()
    {
        HotkeyApi.OnHotkey = () =>
        {
            // 物理热键（注入按键不会进入此回调）
            _ = ToggleScriptAsync();
            return true; // 吞掉按键
        };
        if (!HotkeyApi.SetHook(_settings.HotkeyVk, _settings.HotkeyMods))
        {
            StatusText.Text = "全局热键安装失败（低级键盘钩子被占用），可在设置中更换热键";
        }
    }

    private void UnregisterHotkey() => HotkeyApi.Unhook();

    // ---------- 脚本运行 ----------

    private bool ScriptRunning => _scriptRunner.IsRunning;

    /// <summary>状态栏右侧运行指示灯 + 托盘图标提示。</summary>
    private void UpdateRunIndicator()
    {
        StatusRight.Text = ScriptRunning ? "● 运行中" : "";
        if (_tray != null)
        {
            _tray.Text = ScriptRunning ? "PapaClick —— 运行中（F7 停止）" : "PapaClick";
        }
        if (_trayRunItem != null)
        {
            _trayRunItem.Text = ScriptRunning ? "■ 停止脚本（F7）" : "▶ 运行脚本（F7）";
        }
    }

    private async Task ToggleScriptAsync()
    {
        if (ScriptRunning)
        {
            _scriptRunner.Stop();
            StatusText.Text = "脚本已停止";
            UpdateRunIndicator();
            return;
        }
        if (_recorder.IsRecording)
        {
            // F7 同样视为"停止"：停止录制并生成脚本
            RecordStopBtn_Click(this, new RoutedEventArgs());
            return;
        }
        await RunCurrentScriptAsync();
    }

    /// <summary>切换选项卡视为停止：停止运行中的脚本与录制。</summary>
    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScriptRunning)
        {
            _scriptRunner.Stop();
            StatusText.Text = "已切换选项卡，脚本已停止";
            UpdateRunIndicator();
        }
        else if (_recorder.IsRecording)
        {
            RecordStopBtn_Click(this, new RoutedEventArgs());
        }
    }

    private async Task RunCurrentScriptAsync()
    {
        if (_recorder.IsRecording)
        {
            StatusText.Text = "录制中，请先停止录制";
            return;
        }

        Editor.Commit();
        var errors = _doc.Validate();
        if (errors.Count > 0)
        {
            StatusText.Text = "脚本校验失败";
            MessageBox.Show("脚本校验失败：\n" + string.Join("\n", errors), "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_doc.Steps.Count == 0)
        {
            StatusText.Text = "脚本为空，请添加积木或从模板生成";
            return;
        }

        MenuStopScript.IsEnabled = true;
        _currentRound = 0;
        UpdateRunIndicator();
        var rounds = Math.Max(0, _settings.ScriptRounds);
        var intervalSec = Math.Clamp(_settings.ScriptIntervalSec, 0, 3600);
        // 测试钩子：环境变量可覆盖轮数/间隔（沙箱环境下设置文件写入被虚拟化，自动化验证用）
        if (int.TryParse(Environment.GetEnvironmentVariable("PAPACLICK_ROUNDS"), out var envRounds))
        {
            rounds = Math.Max(0, envRounds);
        }
        if (int.TryParse(Environment.GetEnvironmentVariable("PAPACLICK_INTERVAL"), out var envInterval))
        {
            intervalSec = Math.Clamp(envInterval, 0, 3600);
        }
        var options = new RunOptions
        {
            Rounds = rounds,
            IntervalMs = intervalSec * 1000,
        };
        try
        {
            if (!IsVisible)
            {
                _tray?.ShowBalloonTip(2000, "PapaClick",
                    $"脚本已在后台运行（{(options.Rounds == 0 ? "无限循环" : $"{options.Rounds} 轮")}），F7 可随时停止。",
                    WinForms.ToolTipIcon.Info);
            }
            await _scriptRunner.RunAsync(_doc, options);
            StatusText.Text = "脚本已结束";
        }
        catch (ScriptException ex)
        {
            StatusText.Text = $"脚本出错：{ex.Message}";
            if (!IsVisible)
            {
                ShowFromTray();
            }
            MessageBox.Show(ex.Message, "脚本错误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            MenuStopScript.IsEnabled = false;
            UpdateRunIndicator();
        }
    }

    private void RunBtn_Click(object sender, RoutedEventArgs e) => _ = RunCurrentScriptAsync();

    private void StopScript_Click(object sender, RoutedEventArgs e)
    {
        _scriptRunner.Stop();
        UpdateRunIndicator();
    }

    // ---------- 文件 ----------

    private void NewScript_Click(object sender, RoutedEventArgs e)
    {
        if (ScriptRunning)
        {
            StatusText.Text = "脚本运行中，请先停止";
            return;
        }
        _doc = new ScriptDocument();
        Editor.Load(_doc.Steps);
        SetLastScript(null);
        StatusText.Text = "已新建脚本";
    }

    private async void OpenScript_Click(object sender, RoutedEventArgs e)
    {
        if (ScriptRunning)
        {
            StatusText.Text = "脚本运行中，请先停止";
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "打开 PapaClick 脚本",
            Filter = "PapaClick 脚本 (*.pcscript;*.json)|*.pcscript;*.json|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        if (!LoadScriptFile(dialog.FileName))
        {
            return;
        }

        SetLastScript(dialog.FileName);
        StatusText.Text = $"已打开 {Path.GetFileName(dialog.FileName)}（{_doc.Steps.Count} 个步骤）";
        await Task.CompletedTask;
    }

    private void SaveScript_Click(object sender, RoutedEventArgs e)
    {
        if (ScriptRunning)
        {
            StatusText.Text = "脚本运行中，请先停止";
            return;
        }

        Editor.Commit();
        var dialog = new SaveFileDialog
        {
            Title = "保存 PapaClick 脚本",
            Filter = "PapaClick 脚本 (*.pcscript)|*.pcscript",
            FileName = string.IsNullOrWhiteSpace(_doc.Name) ? "myscript.pcscript" : _doc.Name + ".pcscript",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _doc.SaveFile(dialog.FileName);
        SetLastScript(dialog.FileName);
        StatusText.Text = $"已保存到 {dialog.FileName}";
    }

    // ---------- 模板 ----------

    private double ParseSeconds(string text)
        => double.TryParse(text.Trim(), CultureInfo.InvariantCulture, out var v) && v is >= 0.001 and <= 3600 ? v : double.NaN;

    private int ParseCount(string text)
        => int.TryParse(text.Trim(), CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : -1;

    private void LoadGenerated(string name, List<ScriptNode> steps)
    {
        _doc = new ScriptDocument { Name = name, Steps = steps };
        Editor.Load(_doc.Steps);
        MainTabs.SelectedIndex = 0;
        StatusText.Text = $"已从模板生成脚本（{steps.Count} 个顶层步骤）";
    }

    private void MakeClicker_Click(object sender, RoutedEventArgs e)
    {
        var seconds = ParseSeconds(T1Interval.Text);
        if (double.IsNaN(seconds))
        {
            StatusText.Text = "间隔无效：0.001 ~ 3600 秒";
            return;
        }
        var count = ParseCount(T1Count.Text);
        if (count < 0)
        {
            StatusText.Text = "次数无效：0 或正整数";
            return;
        }

        var loop = new LoopNode
        {
            Count = count,
            Body =
            {
                new ClickNode
                {
                    Button = T1Button.SelectedIndex == 1 ? "right" : "left",
                    Mode = T1Mode.SelectedIndex == 1 ? "double" : "single",
                },
                new WaitNode { Ms = Math.Max(1, (int)Math.Round(seconds * 1000)) },
            },
        };
        LoadGenerated("连点器", new List<ScriptNode> { loop });
    }

    private void MakeKeys_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            KeyParser.ParseCombo(T2Keys.Text);
        }
        catch (ScriptException ex)
        {
            StatusText.Text = $"组合键无效：{ex.Message}";
            return;
        }

        var seconds = ParseSeconds(T2Interval.Text);
        if (double.IsNaN(seconds))
        {
            StatusText.Text = "间隔无效：0.001 ~ 3600 秒";
            return;
        }
        var count = ParseCount(T2Count.Text);
        if (count < 0)
        {
            StatusText.Text = "次数无效：0 或正整数";
            return;
        }

        var loop = new LoopNode
        {
            Count = count,
            Body =
            {
                new KeyNode { Keys = T2Keys.Text.Trim() },
                new WaitNode { Ms = Math.Max(1, (int)Math.Round(seconds * 1000)) },
            },
        };
        LoadGenerated("定时按键", new List<ScriptNode> { loop });
    }

    private void MakeText_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(T3Text.Text))
        {
            StatusText.Text = "文本为空";
            return;
        }
        LoadGenerated("自动输入", new List<ScriptNode> { new TextNode { Content = T3Text.Text } });
    }

    // ---------- 录制 ----------

    private void RecordBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ScriptRunning)
        {
            StatusText.Text = "脚本运行中，请先停止";
            return;
        }

        try
        {
            _recorder.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            MessageBox.Show(ex.Message, "录制失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        BtnRecord.IsEnabled = false;
        BtnRecordStop.IsEnabled = true;
        RecordInfo.Text = "录制中…移动鼠标、点击目标位置，回到本窗口点「停止录制」。";
    }

    private void RecordStopBtn_Click(object sender, RoutedEventArgs e)
    {
        _recorder.Stop();
        BtnRecord.IsEnabled = true;
        BtnRecordStop.IsEnabled = false;

        var doc = _recorder.BuildScript("录制的脚本");
        LoadGenerated("录制的脚本", doc.Steps);
        RecordInfo.Text = $"录制完成：{doc.Steps.Count} 个步骤（含点击 {_recorder.ClickCount} 次）";
    }

    // ---------- 设置 / 其他 ----------

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        ThemeService.Apply(settings.Theme);
        RegisterHotkey();
        ApplyJitterToRunner();
        _loadingJitterUi = true;
        _loadingMonitorUi = true;
        ChkJitter.IsChecked = settings.JitterEnabled;
        JitterPxBox.Text = settings.JitterRangePx.ToString(CultureInfo.InvariantCulture);
        RoundsBox.Text = Math.Max(0, settings.ScriptRounds).ToString(CultureInfo.InvariantCulture);
        IntervalBox.Text = Math.Clamp(settings.ScriptIntervalSec, 0, 3600).ToString(CultureInfo.InvariantCulture);
        _loadingMonitorUi = false;
        _loadingJitterUi = false;
        StatusText.Text = "设置已应用";
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_settings) { Owner = this };
        window.ShowDialog();
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => ExitFromTray();

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "PapaClick v1.0.2\n\n一个轻量的 Windows 自动化工具。\n类 Scratch 积木脚本 · 模板 · 鼠标录制 · 全局热键 F7。\n托盘后台运行 · 整脚本循环/定时监测。\n\n发行者：PapaWay Collective\n本程序在 AI 协助下制作，基于 GPL-3.0 开源。",
            "关于 PapaClick",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void OnWindowClosing()
    {
        _recorder.Stop();
        _scriptRunner.Stop();
        UnregisterHotkey();
    }
}
