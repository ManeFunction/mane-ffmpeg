using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManeFfmpeg.UI.Services;

/// <summary>
/// A modal question drawn inside a window: a card over a dimmed backdrop that takes the window's clicks, with
/// Tab kept among the card's buttons and the window's shortcuts switched off. Used where a separate dialog window can't
/// keep focus (see <c>Dialogs.ShowsInsideOwner</c>).
/// </summary>
internal sealed class InWindowQuestion
{
    private const double CardWidth = 440;

    private static readonly HashSet<Window> Open = [];

    private readonly Window _owner;
    private readonly OverlayLayer _layer;
    private readonly Panel _host;
    private readonly TaskCompletionSource _completion = new();
    private List<KeyBinding> _ownerKeyBindings = [];

    /// <summary>Finishes when the question has closed.</summary>
    public Task Completion => _completion.Task;

    private InWindowQuestion(Window owner, OverlayLayer layer, Control content)
    {
        _owner = owner;
        _layer = layer;
        var card = new Border
        {
            Width = Math.Min(CardWidth, Math.Max(0, owner.Bounds.Width - 40)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 8 24 0 #66000000"),
            Child = content,
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("PanelBrush"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("PanelBorderBrush"));
        // The backdrop takes every click meant for the window underneath.
        _host = new Panel { Background = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)), Children = { card } };
        KeyboardNavigation.SetTabNavigation(_host, KeyboardNavigationMode.Cycle);
    }

    /// <summary>True while <paramref name="owner"/> shows a question: its own shortcuts must wait for the answer.</summary>
    public static bool IsOpenOver(Window owner) => Open.Contains(owner);

    /// <summary>
    /// Shows <paramref name="content"/> as a question over <paramref name="owner"/> and focuses
    /// <paramref name="focus"/>. False when the window already shows a question, or has no overlay layer yet
    /// (it hasn't been shown).
    /// </summary>
    public static bool TryStart(Window owner, Control content, Control? focus, out InWindowQuestion question)
    {
        question = null!;
        if (Open.Contains(owner) || OverlayLayer.GetOverlayLayer(owner) is not { } layer)
            return false;
        question = new InWindowQuestion(owner, layer, content);
        question.Show(focus);
        return true;
    }

    private void Show(Control? focus)
    {
        Open.Add(_owner);
        FitToLayer();
        _layer.PropertyChanged += OnLayerPropertyChanged;
        _layer.Children.Add(_host);
        // Tunnel, so Esc cancels the question before the window's own Esc handler sees it (that one closes the window).
        _owner.AddHandler(InputElement.KeyDownEvent, OnOwnerKeyDown, RoutingStrategies.Tunnel);
        _owner.Closing += OnOwnerClosing;
        // Menu shortcuts (Ctrl+S, Ctrl+Z…) would act on the window behind the question; they come back on close.
        _ownerKeyBindings = [.. _owner.KeyBindings];
        _owner.KeyBindings.Clear();
        focus?.Focus(NavigationMethod.Tab);
    }

    /// <summary>Closes the question; the caller's result is whatever it recorded before.</summary>
    public void Close()
    {
        if (_completion.Task.IsCompleted)
            return;
        _owner.Closing -= OnOwnerClosing;
        _owner.KeyBindings.AddRange(_ownerKeyBindings);
        _owner.RemoveHandler(InputElement.KeyDownEvent, OnOwnerKeyDown);
        _layer.PropertyChanged -= OnLayerPropertyChanged;
        _layer.Children.Remove(_host);
        Open.Remove(_owner);
        _completion.SetResult();
    }

    private void OnOwnerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Close();
        }
    }

    /// <summary>The window waits for the answer, as it would behind a dialog window.</summary>
    private static void OnOwnerClosing(object? sender, WindowClosingEventArgs e) => e.Cancel = true;

    private void OnLayerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.BoundsProperty)
            FitToLayer();
    }

    /// <summary>The overlay layer is a canvas: size the backdrop to cover it.</summary>
    private void FitToLayer()
    {
        var size = _layer.Bounds.Size;
        _host.Width = size.Width;
        _host.Height = size.Height;
    }
}
