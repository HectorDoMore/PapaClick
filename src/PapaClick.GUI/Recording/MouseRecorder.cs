using System.Runtime.InteropServices;
using PapaClick.Core;
using PapaClick.Core.Scripting;

namespace PapaClick.GUI.Recording;

/// <summary>
/// 鼠标录制器：WH_MOUSE_LL 低级钩子记录点击，50ms 轮询记录光标轨迹。
/// 停止后把时间线整理成脚本：点击前自动补"移动到目标位置"+"等待间隔"。
/// 钩子必须安装在带消息泵的线程上（UI 线程）。
/// </summary>
public sealed class MouseRecorder : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;

    private readonly struct Entry
    {
        public Entry(long t, char kind, int x, int y) { T = t; Kind = kind; X = x; Y = y; }
        public long T { get; }   // 相对开始的毫秒
        public char Kind { get; } // M = 移动, L = 左键, R = 右键
        public int X { get; }
        public int Y { get; }
    }

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    private HookProc? _hookProc;   // 持有引用防 GC
    private IntPtr _hook;
    private System.Threading.Timer? _pollTimer;
    private readonly List<Entry> _entries = new();
    private readonly object _gate = new();
    private long _startTime;
    private int _lastX = int.MinValue;
    private int _lastY = int.MinValue;

    public bool IsRecording => _hook != IntPtr.Zero;

    /// <summary>已记录的点击次数。</summary>
    public int ClickCount { get; private set; }

    public void Start()
    {
        if (IsRecording)
        {
            return;
        }

        _entries.Clear();
        ClickCount = 0;
        _lastX = int.MinValue;
        _lastY = int.MinValue;
        _startTime = Environment.TickCount64;

        _hookProc = HookCallback;
        _hook = SetWindowsHookExW(WH_MOUSE_LL, _hookProc, GetModuleHandleW(null), 0);
        if (_hook == IntPtr.Zero)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "安装鼠标钩子失败");
        }

        _pollTimer = new System.Threading.Timer(PollPosition, null, 0, 50);
        DebugLog.Write("MouseRecorder start");
    }

    public void Stop()
    {
        if (!IsRecording)
        {
            return;
        }

        _pollTimer?.Dispose();
        _pollTimer = null;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        DebugLog.Write($"MouseRecorder stop: {_entries.Count} entries, {ClickCount} clicks");
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                Record(msg == WM_LBUTTONDOWN ? 'L' : 'R', info.X, info.Y);
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void PollPosition(object? state)
    {
        if (NativeMethods.TryGetCursorPos() is { } p)
        {
            Record('M', p.X, p.Y);
        }
    }

    private void Record(char kind, int x, int y)
    {
        lock (_gate)
        {
            // 移动去重：位置没变不记
            if (kind == 'M' && x == _lastX && y == _lastY && _entries.Count > 0)
            {
                return;
            }
            _entries.Add(new Entry(Environment.TickCount64 - _startTime, kind, x, y));
            if (kind != 'M')
            {
                ClickCount++;
            }
            _lastX = x;
            _lastY = y;
        }
    }

    /// <summary>
    /// 把时间线整理为脚本：两次事件间隔 ≥80ms 记为等待（上限 3 秒），
    /// 点击前自动补移动，纯移动每 5px 以上记录一次。
    /// </summary>
    public ScriptDocument BuildScript(string name)
    {
        List<Entry> snapshot;
        lock (_gate)
        {
            snapshot = new List<Entry>(_entries);
        }

        var steps = new List<ScriptNode>();
        long prevT = -1;
        var lastX = int.MinValue;
        var lastY = int.MinValue;

        foreach (var e in snapshot)
        {
            var gap = prevT < 0 ? 0 : e.T - prevT;

            if (e.Kind == 'M')
            {
                var dist = Math.Abs(e.X - lastX) + Math.Abs(e.Y - lastY);
                if (lastX != int.MinValue && dist < 5)
                {
                    prevT = e.T;
                    continue;
                }
                if (prevT >= 0 && gap >= 80)
                {
                    steps.Add(new WaitNode { Ms = (int)Math.Min(gap, 3000) });
                }
                steps.Add(new MoveNode { X = e.X, Y = e.Y });
            }
            else
            {
                if (prevT >= 0 && gap >= 80)
                {
                    steps.Add(new WaitNode { Ms = (int)Math.Min(gap, 3000) });
                }
                steps.Add(new ClickNode
                {
                    Button = e.Kind == 'L' ? "left" : "right",
                    X = e.X,
                    Y = e.Y,
                });
            }

            lastX = e.X;
            lastY = e.Y;
            prevT = e.T;
        }

        return new ScriptDocument { Name = name, Steps = steps };
    }

    public void Dispose() => Stop();
}
