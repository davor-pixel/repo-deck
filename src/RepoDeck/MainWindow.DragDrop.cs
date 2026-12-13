using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using RepoDeck.Core.ViewModels;

namespace RepoDeck;

/// <summary>
/// Drag and drop in the My groups view. Dropping only changes RepoDeck's own list of groups;
/// no folder moves and no Git command runs.
/// </summary>
public partial class MainWindow
{
    private const string DragFormat = "RepoDeck.Repository";
    private const double ScrollEdge = 36;

    private Point? _dragStart;
    private RepoRowViewModel? _dragRow;
    private DropLineAdorner? _dropLine;
    private Border? _highlighted;

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private bool CanArrange => ViewModel?.Features.IsViewCustom == true;

    private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _dragRow = null;
        if (CanArrange && sender is FrameworkElement { DataContext: RepoRowViewModel row } card
            && !StartsOnControl(e.OriginalSource as DependencyObject, card))
        {
            _dragStart = e.GetPosition(this);
            _dragRow = row;
        }
    }

    private void OnCardMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _dragRow = null;
    }

    private void OnCardMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || _dragRow is not { } row || e.LeftButton != MouseButtonState.Pressed
            || sender is not DependencyObject card)
        {
            return;
        }

        var now = e.GetPosition(this);
        if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragStart = null;
        _dragRow = null;
        try
        {
            DragDrop.DoDragDrop(card, new DataObject(DragFormat, row), DragDropEffects.Move);
        }
        finally
        {
            ClearDropIndicator();
        }
    }

    private void OnCardDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!CanArrange || Dragged(e) is null || sender is not Border { DataContext: RepoRowViewModel target } card
            || GroupOf(target) is not { AcceptsDrops: true })
        {
            e.Effects = DragDropEffects.None;
            ClearDropIndicator();
            return;
        }

        e.Effects = DragDropEffects.Move;
        ShowDropLine(card, below: e.GetPosition(card).Y > card.ActualHeight / 2);
    }

    private void OnCardDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var below = sender is FrameworkElement element && e.GetPosition(element).Y > element.ActualHeight / 2;
        ClearDropIndicator();
        if (!CanArrange || Dragged(e) is not { } dragged || sender is not FrameworkElement { DataContext: RepoRowViewModel target }
            || ReferenceEquals(dragged, target) || GroupOf(target) is not { AcceptsDrops: true } group)
        {
            return;
        }

        RepoRowViewModel? before = target;
        if (below)
        {
            var index = group.Rows.IndexOf(target);
            // The next card on screen, so rows the filter hides don't get in between.
            before = group.Rows.Skip(index + 1).FirstOrDefault(r => r.IsVisible);
        }

        if (ReferenceEquals(before, dragged))
        {
            return; // dropped right where it already is
        }

        ViewModel!.MoveRepository(dragged, group, before);
    }

    private void OnGroupDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!CanArrange || Dragged(e) is null || sender is not Border { DataContext: RepoGroupViewModel { AcceptsDrops: true } } target)
        {
            e.Effects = DragDropEffects.None;
            ClearDropIndicator();
            return;
        }

        e.Effects = DragDropEffects.Move;
        Highlight(target);
    }

    private void OnGroupDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ClearDropIndicator();
        if (CanArrange && Dragged(e) is { } dragged
            && sender is FrameworkElement { DataContext: RepoGroupViewModel { AcceptsDrops: true } group })
        {
            ViewModel!.MoveRepository(dragged, group);
        }
    }

    private void OnDropTargetLeave(object sender, DragEventArgs e) => ClearDropIndicator();

    /// <summary>Scrolls the list while a repository is dragged near its top or bottom edge.</summary>
    private void OnScrollDragOver(object sender, DragEventArgs e)
    {
        var y = e.GetPosition(RepoScroll).Y;
        if (y < ScrollEdge)
        {
            RepoScroll.LineUp();
        }
        else if (y > RepoScroll.ActualHeight - ScrollEdge)
        {
            RepoScroll.LineDown();
        }
    }

    /// <summary>Hides "Move to group" outside the My groups view.</summary>
    private void OnCardMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu })
        {
            foreach (var item in menu.Items.OfType<MenuItem>().Where(i => Equals(i.Tag, "MoveToGroup")))
            {
                item.Visibility = CanArrange ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    /// <summary>Only your own groups have a menu (rename and delete).</summary>
    private void OnGroupMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepoGroupViewModel { IsCustom: true } })
        {
            e.Handled = true;
        }
    }

    private static RepoRowViewModel? Dragged(DragEventArgs e) =>
        e.Data.GetDataPresent(DragFormat) ? e.Data.GetData(DragFormat) as RepoRowViewModel : null;

    private RepoGroupViewModel? GroupOf(RepoRowViewModel row) =>
        ViewModel?.Groups.FirstOrDefault(g => g.Rows.Contains(row));

    /// <summary>True when the press starts on a button, the branch list or a text box, which keep their own clicks.</summary>
    private static bool StartsOnControl(DependencyObject? source, DependencyObject card)
    {
        for (var node = source; node is not null && !ReferenceEquals(node, card); node = ParentOf(node))
        {
            if (node is ButtonBase or ComboBox or TextBoxBase or ScrollBar)
            {
                return true;
            }
        }

        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    private void ShowDropLine(Border card, bool below)
    {
        if (_dropLine is { } line && ReferenceEquals(line.AdornedElement, card) && line.Below == below)
        {
            return;
        }

        ClearDropIndicator();
        if (AdornerLayer.GetAdornerLayer(card) is { } layer)
        {
            _dropLine = new DropLineAdorner(card, below, TryFindResource("AccentFillColorDefaultBrush") as Brush ?? SystemColors.HighlightBrush);
            layer.Add(_dropLine);
        }
    }

    private void Highlight(Border target)
    {
        if (ReferenceEquals(_highlighted, target))
        {
            return;
        }

        ClearDropIndicator();
        _highlighted = target;
        target.SetResourceReference(Border.BackgroundProperty, "SystemFillColorAttentionBackgroundBrush");
    }

    private void ClearDropIndicator()
    {
        if (_dropLine is { } line)
        {
            AdornerLayer.GetAdornerLayer(line.AdornedElement)?.Remove(line);
            _dropLine = null;
        }

        if (_highlighted is { } target)
        {
            target.ClearValue(Border.BackgroundProperty);
            _highlighted = null;
        }
    }

    /// <summary>A thin accent line above or below a card: where the dragged repository will land.</summary>
    private sealed class DropLineAdorner : Adorner
    {
        private readonly Brush _brush;

        public DropLineAdorner(UIElement card, bool below, Brush brush)
            : base(card)
        {
            Below = below;
            _brush = brush;
            IsHitTestVisible = false;
        }

        public bool Below { get; }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var size = AdornedElement.RenderSize;
            var y = Below ? size.Height + 1 : -4;
            drawingContext.DrawRoundedRectangle(_brush, null, new Rect(4, y, Math.Max(0, size.Width - 8), 3), 1.5, 1.5);
        }
    }
}
