using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace PapaClick.Core.Scripting;

/// <summary>
/// 脚本节点基类。JSON AST 是脚本唯一真实格式：
/// 积木编辑器与 .pcscript 文本语言都只是它之上的两种视图（阶段 2/3 实现）。
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(ClickNode), "click")]
[JsonDerivedType(typeof(MoveNode), "move")]
[JsonDerivedType(typeof(WaitNode), "wait")]
[JsonDerivedType(typeof(KeyNode), "key")]
[JsonDerivedType(typeof(TextNode), "text")]
[JsonDerivedType(typeof(LoopNode), "loop")]
public abstract class ScriptNode
{
    /// <summary>人类可读描述（状态栏/积木文案），空则由解释器生成。</summary>
    public string? Label { get; set; }
}

/// <summary>鼠标点击。X/Y 均为 -1 时点击当前光标位置。</summary>
public sealed class ClickNode : ScriptNode
{
    /// <summary>"left" 或 "right"。</summary>
    public string Button { get; set; } = "left";

    /// <summary>"single" 或 "double"。</summary>
    public string Mode { get; set; } = "single";

    public int X { get; set; } = -1;
    public int Y { get; set; } = -1;
}

/// <summary>移动鼠标到绝对屏幕坐标。</summary>
public sealed class MoveNode : ScriptNode
{
    public int X { get; set; }
    public int Y { get; set; }
}

/// <summary>等待指定毫秒（1 ~ 3,600,000）。</summary>
public sealed class WaitNode : ScriptNode
{
    public int Ms { get; set; } = 500;
}

/// <summary>按下组合键，如 "ctrl+c"、"win+d"。</summary>
public sealed class KeyNode : ScriptNode
{
    public string Keys { get; set; } = "";

    /// <summary>按住时长（毫秒）。0 = 按下立即抬起；最大 60,000。</summary>
    public int PressMs { get; set; }
}

/// <summary>输入一段文本（Unicode 注入，支持中文）。</summary>
public sealed class TextNode : ScriptNode
{
    public string Content { get; set; } = "";
}

/// <summary>循环执行 Body。Count = 0 表示无限循环。</summary>
public sealed class LoopNode : ScriptNode
{
    /// <summary>次数，0 = 无限（须靠取消停止）。</summary>
    public int Count { get; set; } = 1;

    /// <summary>循环体。用 ObservableCollection 以便积木编辑器嵌套展示时实时刷新。</summary>
    public ObservableCollection<ScriptNode> Body { get; set; } = new();
}
