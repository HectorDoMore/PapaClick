using System.Runtime.InteropServices;

namespace PapaClick.GUI;

/// <summary>
/// 全局热键（WH_KEYBOARD_LL 低级键盘钩子实现）。
/// 相比 RegisterHotKey 的关键差异：可识别"注入按键"（SendInput/keybd_event），
/// 脚本内容里包含热键键（如 F7）时不会被误当作"停止/启动"指令，
/// 物理按键依旧全局生效并吞掉（不传给其他程序）。
/// </summary>
internal static class HotkeyApi
{
    public const int MOD_NONE = 0x0000;
    public const int MOD_ALT = 0x0001;
    public const int MOD_CONTROL = 0x0002;
    public const int MOD_SHIFT = 0x0004;
    public const int MOD_WIN = 0x0008;

    private const int WH_KEYBOARD_LL = 13;
    private const int LLKHF_INJECTED = 0x10;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    private static LowLevelKeyboardProc? _proc;   // 防委托被 GC
    private static IntPtr _hook;

    public static int HotkeyVk { get; private set; }
    public static int HotkeyMods { get; private set; }

    /// <summary>热键命中时回调（UI 线程）；返回 true 表示吞掉该按键。</summary>
    public static Func<bool>? OnHotkey { get; set; }

    /// <summary>安装钩子并登记热键。重复调用会先卸载旧钩子。</summary>
    public static bool SetHook(int vk, int mods)
    {
        Unhook();
        HotkeyVk = vk;
        HotkeyMods = mods;
        _proc = HookProc;
        _hook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, GetModuleHandleW(null), 0);
        return _hook != IntPtr.Zero;
    }

    public static void Unhook()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            _proc = null;
        }
    }

    private static IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam.ToInt32() is WM_KEYDOWN or WM_SYSKEYDOWN)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            var injected = (info.flags & LLKHF_INJECTED) != 0;
            // 注入按键（脚本内容）不触发热键 —— 这是用 LL 钩子的核心原因
            if (!injected && MatchesKey(info.vkCode))
            {
                var handled = false;
                try
                {
                    handled = OnHotkey?.Invoke() ?? false;
                }
                catch
                {
                    // 回调异常不阻断键盘处理
                }
                if (handled)
                {
                    return new IntPtr(1);
                }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private static bool MatchesKey(uint vk)
    {
        if ((int)vk != HotkeyVk)
        {
            return false;
        }
        var ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
        var alt = (GetAsyncKeyState(0x12) & 0x8000) != 0;
        var shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
        var win = ((GetAsyncKeyState(0x5B) | GetAsyncKeyState(0x5C)) & 0x8000) != 0;
        return ctrl == ((HotkeyMods & MOD_CONTROL) != 0)
            && alt == ((HotkeyMods & MOD_ALT) != 0)
            && shift == ((HotkeyMods & MOD_SHIFT) != 0)
            && win == ((HotkeyMods & MOD_WIN) != 0);
    }
}
