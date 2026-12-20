using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Codalus.Shell.Views;

/// <summary>The workloads as cards with the details pane (ADR 0140): the setup's Workloads step and the window's Workloads tab.</summary>
public sealed partial class WorkloadPickerView : UserControl
{
    /// <summary>The narrowest a card gets before a column goes; the space between two cards (the card's right margin).</summary>
    private const double MinCardWidth = 260, CardGap = 10;

    public WorkloadPickerView()
    {
        InitializeComponent();
        CardScroller.SizeChanged += (_, e) => FitCards(e.NewSize.Width);

        // The details pane gives up some of its width when the view is narrow, so the cards keep room for their text.
        SizeChanged += (_, e) => DetailsPane.Width = Math.Clamp(Math.Floor(e.NewSize.Width * 0.3), MinDetailsWidth, MaxDetailsWidth);
    }

    private const double MinDetailsWidth = 180, MaxDetailsWidth = 250;

    /// <summary>
    /// The cards share the list's width in as many columns as fit at <see cref="MinCardWidth"/> (two on the setup's step,
    /// more in a wide window, one when narrow), so a row has no gap at its right.
    /// </summary>
    private void FitCards(double width)
    {
        var room = width - GroupList.Margin.Right;
        if (room <= 0)
        {
            return;
        }

        var columns = Math.Max(1, (int)((room + CardGap) / (MinCardWidth + CardGap)));
        var cardWidth = Math.Floor((room - (CardGap * columns)) / columns);
        if (!Resources.TryGetValue("WorkloadCardWidth", out var current) || current is not double old || Math.Abs(old - cardWidth) >= 1)
        {
            Resources["WorkloadCardWidth"] = Math.Max(cardWidth, 120);
        }
    }

    /// <summary>Moves the keyboard focus to the first card that can be changed (a step or tab shown).</summary>
    public bool FocusFirstCard()
    {
        var card = GroupList.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(b => b.IsEffectivelyEnabled);
        return card?.Focus() == true;
    }
}
