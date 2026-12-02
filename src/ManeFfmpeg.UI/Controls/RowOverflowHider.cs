using Avalonia.Controls;

namespace ManeFfmpeg.UI.Controls;

/// <summary>
/// Keeps a one-line bar of controls from overlapping when its window gets narrow: when the bar's Auto columns need
/// more width than it has, the optional controls are hidden, first one first, and come back once there is room again.
/// </summary>
/// <remarks>
/// An optional control's width is remembered from when it was last shown, so the decision depends only on the
/// width the bar has and never flips back and forth. A control whose parent is hidden costs nothing.
/// </remarks>
public sealed class RowOverflowHider
{
    private readonly Grid _row;
    private readonly Control[] _optional;
    private readonly double[] _widths;

    /// <param name="row">The bar: a one-row grid whose star columns give way (they are not counted).</param>
    /// <param name="optional">The controls that may be hidden, in the order they go.</param>
    private RowOverflowHider(Grid row, Control[] optional)
    {
        _row = row;
        _optional = optional;
        _widths = new double[optional.Length];
        row.LayoutUpdated += (_, _) => Update();
    }

    public static void Attach(Grid row, params Control[] optional) => _ = new RowOverflowHider(row, optional);

    private void Update()
    {
        var available = _row.Bounds.Width;
        if (available <= 0)
            return;

        // The width of the Auto columns' contents as they are now, less the optional controls shown in them.
        double needed = 0;
        foreach (var child in _row.Children)
        {
            var column = Grid.GetColumn(child);
            var isStar = column < _row.ColumnDefinitions.Count && _row.ColumnDefinitions[column].Width.IsStar;
            if (child.IsVisible && !isStar)
                needed += child.DesiredSize.Width;
        }

        for (var i = 0; i < _optional.Length; i++)
        {
            var control = _optional[i];
            if (control.IsVisible && IsParentShown(control))
            {
                _widths[i] = control.DesiredSize.Width + ((control.Parent as StackPanel)?.Spacing ?? 0);
                needed -= _widths[i];
            }
        }

        // Hide in order until the rest fits, then bring back any hidden one that still fits in what is left.
        var costs = new double[_optional.Length];
        var total = needed;
        for (var i = 0; i < _optional.Length; i++)
            total += costs[i] = IsParentShown(_optional[i]) ? _widths[i] : 0;
        var show = new bool[_optional.Length];
        Array.Fill(show, true);
        for (var i = 0; i < _optional.Length && total > available; i++)
        {
            show[i] = false;
            total -= costs[i];
        }
        for (var i = _optional.Length - 1; i >= 0; i--)
        {
            if (!show[i] && total + costs[i] <= available)
            {
                show[i] = true;
                total += costs[i];
            }
        }
        for (var i = 0; i < _optional.Length; i++)
        {
            if (_optional[i].IsVisible != show[i])
                _optional[i].IsVisible = show[i];
        }
    }

    private static bool IsParentShown(Control control) => control.Parent is not Control parent || parent.IsEffectivelyVisible;
}
