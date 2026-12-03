namespace Laveyana.LavPulse.Controls;

/// <summary>Shows secondary page content on demand and retains it after collapsing.</summary>
public sealed class MixerDisclosure : ContentView
{
    private readonly Button _header = MixerStyle.Button("");
    private readonly ContentView _body = new();
    private readonly Func<View> _createBody;
    private string _title;

    public MixerDisclosure(string title, Func<View> createBody, bool expanded = false)
    {
        _title = title;
        _createBody = createBody;
        MixerStyle.StyleMenuOption(_header);
        _header.Clicked += (_, _) => SetExpanded(!IsExpanded);
        Content = new VerticalStackLayout { Spacing = 6, Children = { _header, _body } };
        SetExpanded(expanded);
    }

    public event Action<bool>? ExpansionChanged;
    public bool IsExpanded => _body.IsVisible;

    public string Title
    {
        get => _title;
        set
        {
            if (_title == value) return;
            _title = value;
            UpdateHeader();
        }
    }

    public void SetExpanded(bool expanded)
    {
        if (expanded) _body.Content ??= _createBody();
        bool changed = expanded != IsExpanded;
        _body.IsVisible = expanded;
        UpdateHeader();
        if (changed) ExpansionChanged?.Invoke(expanded);
    }

    private void UpdateHeader()
    {
        _header.Text = _title + (IsExpanded ? " ▴" : " ▾");
        SemanticProperties.SetDescription(_header, _title);
        SemanticProperties.SetHint(_header, IsExpanded ? "Свернуть" : "Развернуть");
    }
}
