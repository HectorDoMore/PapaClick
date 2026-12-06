namespace PapaClick.Core.Scripting;

/// <summary>
/// 运行选项：整脚本重复轮数与轮间隔（监测/盯屏类自动化的定时重复执行）。
/// </summary>
public sealed class RunOptions
{
    /// <summary>整脚本重复轮数：1 = 单次，0 = 无限循环，N &gt; 1 = 重复 N 轮。</summary>
    public int Rounds { get; set; } = 1;

    /// <summary>每轮之间的间隔毫秒数（0 = 无间隔）。</summary>
    public int IntervalMs { get; set; }
}

/// <summary>
/// 脚本解释器：按 AST 顺序执行节点（异步，可取消）。
/// 同一实例同一时刻只跑一个脚本；StepExecuted 在后台线程触发。
/// </summary>
public sealed class ScriptRunner
{
    private CancellationTokenSource? _cts;
    private long _executed;

    public bool IsRunning => _cts != null;

    /// <summary>随机偏移（防人机检测）：开启后每次点击在目标点附近 ±N 像素内随机落点。</summary>
    public bool JitterEnabled { get; set; }

    /// <summary>随机偏移幅度（像素，0 ~ 50）。</summary>
    public int JitterRangePx { get; set; } = 3;

    private static readonly Random JitterRandom = new();

    /// <summary>每执行完一个步骤触发（已执行步数, 描述）。后台线程触发。</summary>
    public event Action<long, string>? StepExecuted;

    /// <summary>每轮开始时触发（轮号，从 1 开始）。后台线程触发。</summary>
    public event Action<int>? RoundStarted;

    public async Task RunAsync(ScriptDocument doc, RunOptions? options = null)
    {
        if (IsRunning)
        {
            throw new ScriptException("脚本已在运行中");
        }

        var errors = doc.Validate();
        if (errors.Count > 0)
        {
            throw new ScriptException("脚本校验失败：" + string.Join("；", errors));
        }

        _cts = new CancellationTokenSource();
        _executed = 0;
        var opt = options ?? new RunOptions();
        // 0 = 无限循环；N>1 = 重复 N 轮
        var totalRounds = opt.Rounds <= 0 ? int.MaxValue : Math.Max(1, opt.Rounds);
        try
        {
            for (var round = 1; round <= totalRounds; round++)
            {
                RoundStarted?.Invoke(round);
                await ExecuteAsync(doc.Steps, _cts.Token).ConfigureAwait(false);
                if (round < totalRounds && opt.IntervalMs > 0)
                {
                    await Task.Delay(Math.Clamp(opt.IntervalMs, 1, 3_600_000), _cts.Token)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消，不视为错误
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void Stop() => _cts?.Cancel();

    private async Task ExecuteAsync(IList<ScriptNode> steps, CancellationToken ct)
    {
        foreach (var node in steps)
        {
            ct.ThrowIfCancellationRequested();
            await ExecuteNode(node, ct).ConfigureAwait(false);
            _executed++;
            StepExecuted?.Invoke(_executed, Describe(node));
        }
    }

    private async Task ExecuteNode(ScriptNode node, CancellationToken ct)
    {
        switch (node)
        {
            case ClickNode click:
                ExecuteClick(click);
                break;

            case MoveNode move:
                NativeMethods.TrySetCursorPos(move.X, move.Y);
                break;

            case WaitNode wait:
                await Task.Delay(Math.Clamp(wait.Ms, 1, 3_600_000), ct).ConfigureAwait(false);
                break;

            case KeyNode key:
                KeyParser.PressCombo(KeyParser.ParseCombo(key.Keys), key.PressMs);
                break;

            case TextNode text:
                KeyParser.TypeText(text.Content);
                break;

            case LoopNode loop:
                var count = loop.Count <= 0 ? int.MaxValue : loop.Count; // 0 = 无限
                for (var i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await ExecuteAsync(loop.Body, ct).ConfigureAwait(false);
                }
                break;

            default:
                throw new ScriptException($"未知脚本节点类型：{node.GetType().Name}");
        }
    }

    private void ExecuteClick(ClickNode click)
    {
        var range = JitterEnabled ? Math.Clamp(JitterRangePx, 0, 50) : 0;
        if (click.X >= 0 && click.Y >= 0)
        {
            NativeMethods.TrySetCursorPos(
                click.X + JitterRandom.Next(-range, range + 1),
                click.Y + JitterRandom.Next(-range, range + 1));
        }
        else if (range > 0)
        {
            // 无固定坐标：以当前光标位置为锚点随机偏移
            if (NativeMethods.TryGetCursorPos() is { } p)
            {
                NativeMethods.TrySetCursorPos(
                    p.X + JitterRandom.Next(-range, range + 1),
                    p.Y + JitterRandom.Next(-range, range + 1));
            }
        }

        var (down, up) = click.Button == "right"
            ? (NativeMethods.MOUSEEVENTF_RIGHTDOWN, NativeMethods.MOUSEEVENTF_RIGHTUP)
            : (NativeMethods.MOUSEEVENTF_LEFTDOWN, NativeMethods.MOUSEEVENTF_LEFTUP);

        NativeMethods.TrySendMouseFlag(down, out _);
        NativeMethods.TrySendMouseFlag(up, out _);

        if (click.Mode == "double")
        {
            Thread.Sleep(40);
            NativeMethods.TrySendMouseFlag(down, out _);
            NativeMethods.TrySendMouseFlag(up, out _);
        }
    }

    public static string Describe(ScriptNode node) => node.Label ?? (node switch
    {
        ClickNode c => $"点击 {c.Button} {(c.Mode == "double" ? "双击" : "单击")}" +
                       (c.X >= 0 ? $" @({c.X},{c.Y})" : ""),
        MoveNode m => $"移动到 ({m.X},{m.Y})",
        WaitNode w => $"等待 {w.Ms} ms",
        KeyNode k => $"按键 {k.Keys}" + (k.PressMs > 0 ? $"（按住 {k.PressMs} ms）" : ""),
        TextNode t => $"输入文本 \"{(t.Content.Length > 20 ? t.Content[..20] + "…" : t.Content)}\"",
        LoopNode l => $"循环 ×{(l.Count == 0 ? "∞" : l.Count)}",
        _ => node.GetType().Name,
    });
}
