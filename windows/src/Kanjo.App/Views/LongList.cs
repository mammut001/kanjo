using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace Kanjo.App.Views;

/// <summary>几百行以上的列表：只创建看得见的行，由外面的滚动区域决定是哪些。</summary>
public static class LongList
{
    /// <summary>超过这么多行才值得这样做；少的时候照常全部创建，动画和焦点都更简单。</summary>
    public const int Threshold = 200;

    /// <param name="count">行数。</param>
    /// <param name="build">按序号建一行；滚出去再滚回来时会重新建。</param>
    public static Control Make(int count, Func<int, Control> build) => new ItemsControl
    {
        ItemsSource = Enumerable.Range(0, count).Select(i => new Row(i)).ToList(),
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
        // 滚出去的行回收时，模板会收到空的项。
        ItemTemplate = new FuncDataTemplate<Row>((row, _) => row is null ? null : build(row.Index)),
    };

    private sealed record Row(int Index);
}
