namespace PapaClick.Core.Scripting;

/// <summary>
/// 组合键解析："ctrl+shift+s" → VK 码序列。修饰键排在前面。
/// </summary>
public static class KeyParser
{
    private static readonly Dictionary<string, byte> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11,
        ["alt"] = 0x12, ["menu"] = 0x12,
        ["shift"] = 0x10,
        ["win"] = 0x5B, ["lwin"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D,
        ["esc"] = 0x1B, ["escape"] = 0x1B,
        ["tab"] = 0x09,
        ["space"] = 0x20,
        ["backspace"] = 0x08, ["bs"] = 0x08,
        ["delete"] = 0x2E, ["del"] = 0x2E,
        ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pgup"] = 0x21,
        ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
    };

    private static readonly byte[] ModifierOrder = { 0x11, 0x12, 0x10, 0x5B }; // Ctrl, Alt, Shift, Win

    private static bool IsModifier(byte vk)
        => vk is 0x11 or 0x12 or 0x10 or 0x5B or 0x5C;

    public static byte[] ParseCombo(string combo)
    {
        if (string.IsNullOrWhiteSpace(combo))
        {
            throw new ScriptException("组合键为空");
        }

        var keys = new List<byte>();
        foreach (var raw in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            keys.Add(ParseSingle(raw));
        }
        if (keys.Count == 0)
        {
            throw new ScriptException("组合键为空");
        }

        // 修饰键在前，其余保持输入顺序
        var mods = keys.Where(IsModifier).OrderBy(k => Array.IndexOf(ModifierOrder, k));
        var rest = keys.Where(k => !IsModifier(k));
        var ordered = mods.Concat(rest).ToArray();
        if (ordered.All(IsModifier))
        {
            throw new ScriptException("组合键只有修饰键，没有主键");
        }
        return ordered;
    }

    private static byte ParseSingle(string token)
    {
        var name = token.ToLowerInvariant();

        if (NamedKeys.TryGetValue(name, out var vk))
        {
            return vk;
        }
        if (name.Length == 2 && name[0] == 'f' && char.IsAsciiDigit(name[1]))
        {
            return (byte)(0x70 + name[1] - '1'); // F1..F9
        }
        if (name.Length == 3 && name[0] == 'f' && char.IsAsciiDigit(name[1]) && char.IsAsciiDigit(name[2]))
        {
            var num = (name[1] - '0') * 10 + (name[2] - '0');
            if (num is >= 1 and <= 24)
            {
                return (byte)(0x70 + num - 1); // F10..F24
            }
        }
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]))
        {
            return char.IsDigit(name[0]) ? (byte)name[0] : (byte)char.ToUpperInvariant(name[0]);
        }

        throw new ScriptException($"无法识别的按键名 \"{token}\"");
    }

    /// <summary>按下组合键再抬起（修饰键最后抬起）。holdMs &gt; 0 时按住指定毫秒再抬起。</summary>
    public static void PressCombo(byte[] keys, int holdMs = 0)
    {
        foreach (var vk in keys)
        {
            NativeMethods.SendKeyDown(vk);
        }
        if (holdMs > 0)
        {
            Thread.Sleep(Math.Clamp(holdMs, 1, 60_000));
        }
        foreach (var vk in keys.Reverse())
        {
            NativeMethods.SendKeyUp(vk);
        }
    }

    /// <summary>Unicode 注入输入文本（支持中文）。</summary>
    public static void TypeText(string text)
    {
        foreach (var c in text)
        {
            if (c == '\n')
            {
                NativeMethods.SendKeyDown(0x0D);
                NativeMethods.SendKeyUp(0x0D);
                continue;
            }
            if (c == '\r')
            {
                continue;
            }
            NativeMethods.SendUnicodeChar(c, up: false);
            NativeMethods.SendUnicodeChar(c, up: true);
        }
    }
}
