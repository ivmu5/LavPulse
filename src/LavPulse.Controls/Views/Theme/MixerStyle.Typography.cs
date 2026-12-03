using Microsoft.Maui.Layouts;

namespace Laveyana.LavPulse.Controls;

internal enum MixerTextRole
{
    Title, Section, TrackTitle, ListTitle, Artist, Body, Hint, Counter, MenuHeading
}

internal static partial class MixerStyle
{
    internal static Label RoleLabel(string text, MixerTextRole role, MixerColor? color = null)
    {
        var (size, bold, wrapping, lines) = role switch
        {
            MixerTextRole.Title => (18d, true, LineBreakMode.WordWrap, 2),
            MixerTextRole.Section => (16d, true, LineBreakMode.WordWrap, -1),
            MixerTextRole.TrackTitle => (PhoneFont(22, 18), true, LineBreakMode.TailTruncation, 2),
            MixerTextRole.ListTitle => (PhoneFont(13, 12), true, LineBreakMode.TailTruncation, 1),
            MixerTextRole.Artist => (PhoneFont(13, 11), false, LineBreakMode.TailTruncation, 2),
            MixerTextRole.Body => (13d, false, LineBreakMode.WordWrap, -1),
            MixerTextRole.Hint => (12d, false, LineBreakMode.WordWrap, -1),
            MixerTextRole.Counter => (PhoneFont(11, 10), false, LineBreakMode.NoWrap, 1),
            MixerTextRole.MenuHeading => (14d, true, LineBreakMode.TailTruncation, 2),
            _ => throw new ArgumentOutOfRangeException(nameof(role))
        };
        var label = Label(text, size, color ?? (role is MixerTextRole.Artist or MixerTextRole.Hint or MixerTextRole.Counter
            ? MixerColor.Muted : MixerColor.Text), bold);
        label.LineBreakMode = wrapping;
        label.MaxLines = lines;
        label.FontAutoScalingEnabled = true;
        return label;
    }

    internal static void StyleMenuOption(Button button)
    {
        button.FontSize = PhoneFont(13, 12);
        button.LineBreakMode = LineBreakMode.WordWrap;
        button.FontAutoScalingEnabled = true;
    }

    internal static FlexLayout ActionRow(params View[] actions)
    {
        var row = new FlexLayout
        {
            Wrap = FlexWrap.Wrap, AlignItems = FlexAlignItems.Center, AlignContent = FlexAlignContent.Start
        };
        foreach (var action in actions)
        {
            action.Margin = new Thickness(0, 0, 6, 6);
            row.Children.Add(action);
        }
        return row;
    }
}
