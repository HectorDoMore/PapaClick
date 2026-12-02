using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PapaClick.Core.Scripting;

namespace PapaClick.GUI.Controls;

/// <summary>
/// 积木编辑器（Scratch 风格）：块列表方式编辑脚本节点。
/// 循环块为 C 形容器，子积木直接嵌在循环体中，可无限层级嵌套；
/// 每块右上角悬浮 ↑/↓/✕ 操作按钮；支持按住拖拽重排与拖入/拖出循环体。
/// Load() 从目标列表载入显示，Commit() 把编辑结果写回目标列表。
/// </summary>
public partial class StepsEditor : UserControl
{
    private const string DragFormat = "PapaClickNode";

    public ObservableCollection<ScriptNode> Steps { get; } = new();

    private IList<ScriptNode>? _target;

    public StepsEditor()
    {
        InitializeComponent();
        StepsList.ItemsSource = Steps;
    }

    /// <summary>从目标列表载入（拷贝引用，不复制对象）。</summary>
    public void Load(IList<ScriptNode> target)
    {
        _target = target;
        Steps.Clear();
        foreach (var node in target)
        {
            Steps.Add(node);
        }
    }

    /// <summary>把当前编辑结果写回目标列表（顺序与成员一致）。</summary>
    public void Commit()
    {
        if (_target == null)
        {
            return;
        }
        _target.Clear();
        foreach (var node in Steps)
        {
            _target.Add(node);
        }
    }

    private ScriptNode? Selected => StepsList.SelectedItem as ScriptNode;

    private void AddNode(ScriptNode node)
    {
        Steps.Add(node);
        StepsList.SelectedItem = node;
        StepsList.ScrollIntoView(node);
    }

    private void AddClick(object sender, RoutedEventArgs e) => AddNode(new ClickNode());

    private void AddMove(object sender, RoutedEventArgs e) => AddNode(new MoveNode());

    private void AddWait(object sender, RoutedEventArgs e) => AddNode(new WaitNode { Ms = 500 });

    private void AddKey(object sender, RoutedEventArgs e) => AddNode(new KeyNode { Keys = "ctrl+c" });

    private void AddText(object sender, RoutedEventArgs e) => AddNode(new TextNode { Content = "要输入的文字" });

    private void AddLoop(object sender, RoutedEventArgs e)
        => AddNode(new LoopNode { Count = 2, Body = { new WaitNode { Ms = 300 } } });

    // ---------- 悬浮行内操作：↑ ↓ ✕（作用于该块所在的集合，顶层或任意层循环体） ----------

    private static ObservableCollection<ScriptNode>? OwningList(object source)
    {
        DependencyObject? d = source as DependencyObject;
        while (d is not null)
        {
            if (d is ItemsControl { ItemsSource: ObservableCollection<ScriptNode> oc })
            {
                return oc;
            }
            d = VisualTreeHelper.GetParent(d) ?? (LogicalTreeHelper.GetParent(d) as DependencyObject);
        }
        return null;
    }

    private void RowUp_Click(object sender, RoutedEventArgs e)
    {
        var list = OwningList(sender);
        var node = (sender as FrameworkElement)?.DataContext as ScriptNode;
        if (list is null || node is null)
        {
            return;
        }
        var index = list.IndexOf(node);
        if (index > 0)
        {
            list.Move(index, index - 1);
        }
    }

    private void RowDown_Click(object sender, RoutedEventArgs e)
    {
        var list = OwningList(sender);
        var node = (sender as FrameworkElement)?.DataContext as ScriptNode;
        if (list is null || node is null)
        {
            return;
        }
        var index = list.IndexOf(node);
        if (index >= 0 && index < list.Count - 1)
        {
            list.Move(index, index + 1);
        }
    }

    private void RowDelete_Click(object sender, RoutedEventArgs e)
    {
        var list = OwningList(sender);
        var node = (sender as FrameworkElement)?.DataContext as ScriptNode;
        if (list is null || node is null)
        {
            return;
        }
        list.Remove(node);
    }

    // ---------- 循环体右键菜单：向循环内加入积木 ----------

    private void AddIntoLoop_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string kind, DataContext: LoopNode loop })
        {
            return;
        }

        ScriptNode node = kind switch
        {
            "click" => new ClickNode(),
            "move" => new MoveNode(),
            "wait" => new WaitNode { Ms = 500 },
            "key" => new KeyNode { Keys = "ctrl+c" },
            "text" => new TextNode { Content = "要输入的文字" },
            "loop" => new LoopNode { Count = 2, Body = { new WaitNode { Ms = 300 } } },
            _ => throw new InvalidOperationException("未知积木类型"),
        };
        loop.Body.Add(node);
    }

    // ---------- 拖拽：重排 + 拖入/拖出循环体 ----------

    private Point _mouseDownPoint;
    private bool _mouseDownOnBlock;
    private bool _dragging;

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _mouseDownPoint = e.GetPosition(this);
        _mouseDownOnBlock = NodeUnderMouse(e) is not null;
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_dragging || !_mouseDownOnBlock || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        var delta = e.GetPosition(this) - _mouseDownPoint;
        if (Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y) < 6)
        {
            return;
        }

        var node = NodeUnderMouse(e);
        _mouseDownOnBlock = false;
        if (node is null)
        {
            return;
        }

        _dragging = true;
        try
        {
            DragDrop.DoDragDrop(this, new DataObject(DragFormat, node), DragDropEffects.Move);
        }
        finally
        {
            _dragging = false;
        }
    }

    /// <summary>鼠标下方的积木节点。悬停在文本框/下拉框/按钮上时不触发拖拽。</summary>
    private static ScriptNode? NodeUnderMouse(InputEventArgs e)
    {
        DependencyObject? d = (e.OriginalSource as DependencyObject) ?? (Mouse.DirectlyOver as DependencyObject);
        while (d is not null)
        {
            switch (d)
            {
                case TextBox or ComboBox or ButtonBase:
                    return null;
                case FrameworkElement { DataContext: ScriptNode node }:
                    return node;
            }
            d = VisualTreeHelper.GetParent(d) ?? (LogicalTreeHelper.GetParent(d) as DependencyObject);
        }
        return null;
    }

    private void Any_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Any_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DragFormat) is not ScriptNode node)
        {
            return;
        }
        var target = TargetList(sender);
        if (target is null)
        {
            return;
        }
        if (IsInSubtree(node, target))
        {
            return; // 禁止把循环拖进它自己的子树
        }

        var owner = FindOwner(node);
        var index = DropIndex(sender, e);
        if (owner is null)
        {
            target.Insert(Math.Clamp(index, 0, target.Count), node);
            e.Handled = true;
            return;
        }

        var oldIndex = owner.IndexOf(node);
        if (owner == target && oldIndex < index)
        {
            index--;
        }
        owner.RemoveAt(oldIndex);
        target.Insert(Math.Clamp(index, 0, target.Count), node);
        e.Handled = true;
    }

    /// <summary>放置目标集合：顶层列表或循环体凹槽。</summary>
    private ObservableCollection<ScriptNode>? TargetList(object sender)
    {
        if (sender is ListBox)
        {
            return Steps;
        }
        if (sender is not DependencyObject d)
        {
            return null;
        }
        // 循环体凹槽是 Grid，取其模板内绑定 Body 的 ItemsControl
        return FindDescendantList(d) ?? OwningList(d as FrameworkElement ?? this);
    }

    private static ObservableCollection<ScriptNode>? FindDescendantList(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ItemsControl { ItemsSource: ObservableCollection<ScriptNode> oc })
            {
                return oc;
            }
            var result = FindDescendantList(child);
            if (result is not null)
            {
                return result;
            }
        }
        return null;
    }

    /// <summary>按放置位置计算插入索引（以行中点为界）。</summary>
    private int DropIndex(object sender, DragEventArgs e)
    {
        var ic = sender as ItemsControl;
        if (ic is null && sender is FrameworkElement fe)
        {
            ic = FindDescendantItemsControl(fe);
        }
        if (ic is null)
        {
            return 0;
        }

        var point = e.GetPosition(ic);
        for (var i = 0; i < ic.Items.Count; i++)
        {
            if (ic.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement row)
            {
                var mid = row.TranslatePoint(new Point(0, row.ActualHeight / 2), ic);
                if (point.Y < mid.Y)
                {
                    return i;
                }
            }
        }
        return ic.Items.Count;
    }

    private static ItemsControl? FindDescendantItemsControl(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ItemsControl ic)
            {
                return ic;
            }
            var result = FindDescendantItemsControl(child);
            if (result is not null)
            {
                return result;
            }
        }
        return null;
    }

    /// <summary>节点当前所在的集合（顶层或任意层循环体）。</summary>
    private ObservableCollection<ScriptNode>? FindOwner(ScriptNode node)
    {
        if (Steps.Contains(node))
        {
            return Steps;
        }
        return FindOwnerIn(Steps, node);
    }

    private static ObservableCollection<ScriptNode>? FindOwnerIn(IEnumerable<ScriptNode> list, ScriptNode node)
    {
        foreach (var n in list)
        {
            if (n is LoopNode loop)
            {
                if (loop.Body.Contains(node))
                {
                    return loop.Body;
                }
                var result = FindOwnerIn(loop.Body, node);
                if (result is not null)
                {
                    return result;
                }
            }
        }
        return null;
    }

    /// <summary>目标集合是否位于 node 的子树内（防止把循环拖进自己）。</summary>
    private static bool IsInSubtree(ScriptNode node, ObservableCollection<ScriptNode> target)
    {
        if (node is LoopNode loop)
        {
            if (ReferenceEquals(loop.Body, target))
            {
                return true;
            }
            return loop.Body.Any(child => IsInSubtree(child, target));
        }
        return false;
    }
}
