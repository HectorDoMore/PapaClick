using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using PapaClick.Core;
using PapaClick.Core.Scripting;

namespace PapaClick.GUI;

/// <summary>
/// 主窗口：连点参数设置、开始/暂停、全局热键启停、防检测抖动、当次/总计计数。
/// 间隔（秒）与每秒次数双向换算。偏好从 %AppData%\PapaClick\settings.json 加载，
/// 退出与暂停时持久化。
/// </summary>
public partial class MainWindow : Window
{
    private const int HotkeyIdToggle = 1;

    private readonly ClickEngine _engine = new();
    private readonly System.Windows.Threading.DispatcherTimer _statusTimer = new();
    private HwndSource? _hwndSource;
    private ScriptRunner? _scriptRunner;

    private AppSettings _settings = new();
    private long _baseTotalClicks;
    private bool _syncingRate;

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
        ApplyWindowFromSettings();

        _statusTimer.Interval = TimeSpan.FromMilliseconds(200);
        _statusTimer.Tick += (_, _) => RefreshStatus();
        Loaded += (_, _) => RegisterHotkey();
        Closing += (_, _) => OnWindowClosing();
    }

    private void LoadSettings()
    {
        _settings = SettingsStore.Load();
        _baseTotalClicks = _settings.TotalClicks;
        ThemeService.Apply(_settings.Theme);
    }

    private void ApplyWindowFromSettings()
    {
        _syncingRate = true;
        IntervalBox.Text = _settings.IntervalSeconds.ToString(CultureInfo.InvariantCulture);
        RateBox.Text = SecondsToRateText(_settings.IntervalSeconds);
        _syncingRate = false;

        ButtonBox.SelectedIndex = _settings.MouseButton == "right" ? 1 : 0;
        ModeBox.SelectedIndex = _settings.ClickMode == "double" ? 1 : 0;
        JitterCheck.IsChecked = _settings.JitterEnabled;
        UpdateStatusText();
    }

    // ---------- 间隔 ↔ 每秒次数 双向换算 ----------

    private static string SecondsToRateText(double seconds)
        => seconds > 0 ? (1d / seconds).ToString("0.###", CultureInfo.InvariantCulture) : "";

    private static string RateToSecondsText(double rate)
        => rate > 0 ? (1d / rate).ToString("0.######", CultureInfo.InvariantCulture) : "";

    private void IntervalBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingRate || RateBox is null || IntervalBox is null || !IsLoaded)
        {
            return;
        }
        _syncingRate = true;
        if (double.TryParse(IntervalBox.Text.Trim(), CultureInfo.InvariantCulture, out var s) && s > 0)
        {
            RateBox.Text = SecondsToRateText(s);
        }
        _syncingRate = false;
    }

    private void RateBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingRate || RateBox is null || IntervalBox is null || !IsLoaded)
        {
            return;
        }
        _syncingRate = true;
        if (double.TryParse(RateBox.Text.Trim(), CultureInfo.InvariantCulture, out var r) && r > 0)
        {
            IntervalBox.Text = RateToSecondsText(r);
        }
        _syncingRate = false;
    }

    // ---------- 热键 ----------

    private void RegisterHotkey()
    {
        var handle = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);
        ReRegisterHotkey(handle);
    }

    private void ReRegisterHotkey(IntPtr handle)
    {
        HotkeyApi.UnregisterHotKey(handle, HotkeyIdToggle);
        if (!HotkeyApi.RegisterHotKey(handle, HotkeyIdToggle, (uint)_settings.HotkeyMods, (uint)_settings.HotkeyVk))
        {
            StatusText.Text = "全局热键注册失败（可能被其他程序占用），可在设置中更换热键";
        }
    }

    private void UnregisterHotkey()
    {
        var handle = new WindowInteropHelper(this).Handle;
        HotkeyApi.UnregisterHotKey(handle, HotkeyIdToggle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == HotkeyApi.WM_HOTKEY && wParam.ToInt32() == HotkeyIdToggle)
        {
            Toggle();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void Toggle()
    {
        if (_engine.IsRunning)
        {
            StopClicking();
        }
        else
        {
            StartClicking();
        }
    }

    private void BtnStart_Click(object sender, RoutedEventArgs e) => StartClicking();

    private void BtnStop_Click(object sender, RoutedEventArgs e) => StopClicking();

    private void StartClicking()
    {
        if (_engine.IsRunning)
        {
            return;
        }

        if (!double.TryParse(IntervalBox.Text.Trim(), CultureInfo.InvariantCulture, out var seconds)
            || seconds is < 0.001 or > 60)
        {
            StatusText.Text = "点击间隔无效：请输入 0.001 ~ 60 之间的数字（秒）";
            Core.DebugLog.Write($"GUI StartClicking 参数无效: \"{IntervalBox.Text}\"");
            return;
        }

        _engine.IntervalMs = Math.Max(1, (int)Math.Round(seconds * 1000));
        _engine.Button = ButtonBox.SelectedIndex == 1 ? MouseButton.Right : MouseButton.Left;
        _engine.Mode = ModeBox.SelectedIndex == 1 ? PapaClick.Core.ClickMode.Double : PapaClick.Core.ClickMode.Single;
        _engine.JitterEnabled = JitterCheck.IsChecked == true;
        _engine.JitterRangePx = Math.Clamp(_settings.JitterRangePx, 1, 50);

        Core.DebugLog.Write($"GUI StartClicking: seconds={seconds}");

        IntervalBox.IsEnabled = false;
        RateBox.IsEnabled = false;
        ButtonBox.IsEnabled = false;
        ModeBox.IsEnabled = false;
        JitterCheck.IsEnabled = false;
        BtnStart.IsEnabled = false;
        BtnStop.IsEnabled = true;

        _engine.Start();
        _statusTimer.Start();
        UpdateStatusText();
    }

    private void StopClicking()
    {
        if (!_engine.IsRunning)
        {
            return;
        }

        _engine.Stop();
        _statusTimer.Stop();
        PersistTotalClicks();

        IntervalBox.IsEnabled = true;
        RateBox.IsEnabled = true;
        ButtonBox.IsEnabled = true;
        ModeBox.IsEnabled = true;
        JitterCheck.IsEnabled = true;
        BtnStart.IsEnabled = true;
        BtnStop.IsEnabled = false;

        UpdateStatusText();
    }

    private void RefreshStatus()
    {
        if (_engine.IsRunning)
        {
            UpdateStatusText();
        }
    }

    private void UpdateStatusText()
    {
        var state = _engine.IsRunning
            ? (_engine.SessionClicks > 0 ? "连点中" : "已启动")
            : "就绪";
        StatusText.Text = $"{state} · 当次 {_engine.SessionClicks} 次 · 总计 {_baseTotalClicks + _engine.TotalClicks} 次";
    }

    // ---------- 持久化 ----------

    /// <summary>把本进程的点击量并入历史总计并落盘。</summary>
    private void PersistTotalClicks()
    {
        _settings.TotalClicks = _baseTotalClicks + _engine.TotalClicks;
        _settings.IntervalSeconds = ParseIntervalOrDefault();
        _settings.MouseButton = ButtonBox.SelectedIndex == 1 ? "right" : "left";
        _settings.ClickMode = ModeBox.SelectedIndex == 1 ? "double" : "single";
        _settings.JitterEnabled = JitterCheck.IsChecked == true;
        SettingsStore.Save(_settings);
    }

    private double ParseIntervalOrDefault()
        => double.TryParse(IntervalBox.Text.Trim(), CultureInfo.InvariantCulture, out var v) && v is >= 0.001 and <= 60
            ? v
            : _settings.IntervalSeconds;

    private void OnWindowClosing()
    {
        _statusTimer.Stop();
        _engine.Stop();
        _scriptRunner?.Stop();
        PersistTotalClicks();
        UnregisterHotkey();
    }

    /// <summary>设置窗口保存/导入后回调：应用主题、热键、并持久化。</summary>
    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        _baseTotalClicks = settings.TotalClicks;
        ThemeService.Apply(settings.Theme);
        ApplyWindowFromSettings();

        var handle = new WindowInteropHelper(this).Handle;
        ReRegisterHotkey(handle);

        StatusText.Text = "设置已应用";
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_settings) { Owner = this };
        window.ShowDialog();
    }

    // ---------- 脚本 ----------

    private async void OpenScript_Click(object sender, RoutedEventArgs e)
    {
        if (_scriptRunner?.IsRunning == true)
        {
            StatusText.Text = "已有脚本在运行，请先停止";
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

        ScriptDocument doc;
        try
        {
            doc = ScriptDocument.LoadFile(dialog.FileName);
        }
        catch (ScriptException ex)
        {
            StatusText.Text = ex.Message;
            MessageBox.Show(ex.Message, "脚本加载失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 连点与脚本互斥：先停连点
        if (_engine.IsRunning)
        {
            StopClicking();
        }

        var runner = new ScriptRunner();
        runner.StepExecuted += (n, desc) => Dispatcher.Invoke(() =>
            StatusText.Text = $"脚本运行中 · 已执行 {n} 步：{desc}");

        _scriptRunner = runner;
        MenuStopScript.IsEnabled = true;
        try
        {
            await runner.RunAsync(doc);
            StatusText.Text = "脚本已结束";
        }
        catch (ScriptException ex)
        {
            StatusText.Text = $"脚本出错：{ex.Message}";
            MessageBox.Show(ex.Message, "脚本错误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _scriptRunner = null;
            MenuStopScript.IsEnabled = false;
        }
    }

    private void StopScript_Click(object sender, RoutedEventArgs e)
        => _scriptRunner?.Stop();

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "PapaClick v0.2\n\n一个轻量的 Windows 自动化工具。\n全局热键默认 F7 开始/暂停，可在设置中自定义。\n本程序在 AI 协助下制作，基于 GPL-3.0 开源。",
            "关于 PapaClick",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }
}
