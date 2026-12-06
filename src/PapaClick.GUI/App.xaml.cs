using System.IO;
using System.Linq;
using System.Windows;
using PapaClick.Core;

namespace PapaClick.GUI;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            DebugLog.Write($"UI 线程异常: {args.Exception}");
            MessageBox.Show($"程序遇到错误：{args.Exception.Message}\n\n详情见日志 {DebugLog.LogPath}",
                "PapaClick", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            DebugLog.Write($"致命异常: {args.ExceptionObject}");

        DebugLog.Write("App 启动");

        // 命令行传入 .pcscript/.json 时直接打开该脚本（亦为文件关联做准备）；
        // 否则自动载入上次打开/保存的脚本（文件记忆，不自动运行）
        string? scriptPath = e.Args.FirstOrDefault(a =>
            a.EndsWith(".pcscript", StringComparison.OrdinalIgnoreCase) ||
            a.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        var fromArgs = scriptPath is not null;
        if (!fromArgs)
        {
            var last = SettingsStore.Load().LastScriptPath;
            if (!string.IsNullOrEmpty(last) && File.Exists(last))
            {
                scriptPath = last;
            }
        }
        if (scriptPath is not null && !File.Exists(scriptPath))
        {
            scriptPath = null;
        }

        var window = new MainWindow(scriptPath, fromArgs);
        window.Show();
        base.OnStartup(e);
    }
}
