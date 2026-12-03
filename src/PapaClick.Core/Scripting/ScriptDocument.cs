using System.Text.Json;

namespace PapaClick.Core.Scripting;

/// <summary>
/// 脚本文档：AST + JSON 序列化 + 校验。文件扩展名 .pcscript（内容为 JSON），
/// 文本语法视图于阶段 2 提供。
/// </summary>
public sealed class ScriptDocument
{
    public string Name { get; set; } = "";

    public List<ScriptNode> Steps { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public static ScriptDocument FromJson(string json)
        => JsonSerializer.Deserialize<ScriptDocument>(json, JsonOptions)
           ?? throw new ScriptException("脚本文档为空或格式不正确");

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ScriptDocument LoadFile(string path)
    {
        if (!File.Exists(path))
        {
            throw new ScriptException($"脚本文件不存在：{path}");
        }
        try
        {
            return FromJson(File.ReadAllText(path));
        }
        catch (ScriptException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ScriptException($"脚本解析失败：{ex.Message}", ex);
        }
    }

    public void SaveFile(string path)
        => File.WriteAllText(path, ToJson());

    /// <summary>校验整个文档，返回错误列表（空列表 = 通过）。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        ValidateSteps(Steps, errors, depth: 0);
        return errors;
    }

    private static void ValidateSteps(IList<ScriptNode> steps, List<string> errors, int depth)
    {
        if (depth > 16)
        {
            errors.Add("循环嵌套超过 16 层，已拒绝");
            return;
        }
        foreach (var node in steps)
        {
            switch (node)
            {
                case WaitNode w when w.Ms is < 1 or > 3_600_000:
                    errors.Add($"等待时长超出范围（1ms ~ 1 小时）：{w.Ms}");
                    break;
                case LoopNode l:
                    if (l.Count < 0) errors.Add($"循环次数不能为负：{l.Count}");
                    ValidateSteps(l.Body, errors, depth + 1);
                    break;
                case KeyNode k:
                    try { KeyParser.ParseCombo(k.Keys); }
                    catch (ScriptException ex) { errors.Add($"组合键无效 \"{k.Keys}\"：{ex.Message}"); }
                    if (k.PressMs is < 0 or > 60_000)
                    {
                        errors.Add($"按住时长超出范围（0ms ~ 60 秒）：{k.PressMs}");
                    }
                    break;
            }
        }
    }
}

/// <summary>脚本相关错误。</summary>
public sealed class ScriptException : Exception
{
    public ScriptException(string message) : base(message) { }
    public ScriptException(string message, Exception inner) : base(message, inner) { }
}
