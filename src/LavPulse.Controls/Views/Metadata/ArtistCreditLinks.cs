using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

internal static class ArtistCreditLinks
{
    internal static void Set(Label label, IEnumerable<ArtistCreditDraft> credits, Color color,
        Func<ArtistCreditDraft, Task>? open)
    {
        var formatted = new FormattedString();
        foreach (var credit in credits)
        {
            if (string.IsNullOrWhiteSpace(credit.Name)) continue;
            if (formatted.Spans.Count > 0) formatted.Spans.Add(new Span
            { Text = string.IsNullOrWhiteSpace(credit.JoinPhrase) ? ", " : credit.JoinPhrase });
            var span = new Span { Text = credit.Name.Trim() };
            if (open is not null)
            {
                span.TextColor = color;
                var tap = new TapGestureRecognizer();
                tap.Tapped += async (_, _) => await open(credit);
                span.GestureRecognizers.Add(tap);
            }
            formatted.Spans.Add(span);
        }
        if (formatted.Spans.Count == 0) formatted.Spans.Add(new Span { Text = "Неизвестный исполнитель" });
        label.FormattedText = formatted;
    }
}
