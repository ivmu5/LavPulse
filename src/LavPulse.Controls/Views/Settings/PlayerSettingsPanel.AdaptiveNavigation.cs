#if LAVPULSE_ADAPTIVE_SETTINGS
using System.Runtime.CompilerServices;
using Laveyana.Maui.UI.Animation;
using Laveyana.Maui.UI.Settings;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerSettingsPanel
{
    private readonly UiSettingsPanel _sectionNavigation = new();
    private readonly ConditionalWeakTable<View, List<NumericSettingInput>> _sectionNumbers = new();
    private List<NumericSettingInput>? _buildingNumbers;

    public void UseSectionAnimations(UiAnimationCoordinator? animations) => _sectionNavigation.UseAnimations(animations);

    private Grid CreateAdaptiveSettingsLayout(Grid header, Label heading, Button reset, Grid actions, string? appVersion)
    {
        _sectionNavigation.UseNavigation(new UiSettingsNavigationOptions
        {
            MinimumPaneWidth = 500,
            PaneWidth = 158,
            OpenFirstSection = true,
            RetainedSectionCount = 2,
            MaximumExpandedSections = 1,
            CollapseText = "Свернуть раздел",
            ExpandedText = "Развёрнут",
            CollapsedText = "Свёрнут",
            CreateButton = name => MixerStyle.Button(name)
        });
        foreach (var (id, name, group) in Sections)
        {
            if (id == SettingsSection.Diagnostics && _diagnostics is null) continue;
            if (group is not null) _sectionNavigation.NavigationItem(GroupHeading(group, id));
            _sectionNavigation.Section(id, name, () => BuildAdaptiveSection(id), CommitSectionNumbers,
                preferRetention: id == SettingsSection.Diagnostics);
        }
        if (!string.IsNullOrWhiteSpace(appVersion))
        {
            var version = MixerStyle.Label("LavPulse v" + appVersion, 11, MixerColor.Muted);
            version.HorizontalTextAlignment = TextAlignment.Center;
            _sectionNavigation.NavigationItem(version);
        }

        var error = MixerStyle.Label("Не удалось открыть раздел настроек.", 12, MixerColor.Text);
        error.IsVisible = false;
        _sectionNavigation.SectionOpenFailed += (_, _) => error.IsVisible = true;
        _sectionNavigation.SectionChanged += (_, _) => error.IsVisible = false;
        var layout = new Grid
        {
            RowSpacing = 8,
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)]
        };
        layout.Add(header);
        layout.Add(error, row: 1);
        layout.Add(_sectionNavigation, row: 2);
        layout.Add(actions, row: 3);
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
        ContentView? currentNavigation = null, currentActions = null;
        _setWorkspaceRails = (navigation, actionsHost) =>
        {
            if ((navigation is null) != (actionsHost is null))
                throw new ArgumentException("Both workspace rails must be supplied together.");
            if (ReferenceEquals(navigation, currentNavigation) && ReferenceEquals(actionsHost, currentActions)) return;
            if (navigation is not null && (navigation.Content is not null || actionsHost!.Content is not null))
                throw new InvalidOperationException("The workspace rails are already occupied.");

            _sectionNavigation.SetNavigationRail(navigation);
            if (currentActions is null) header.Children.Remove(reset);
            else currentActions.Content = null;
            currentNavigation = navigation;
            currentActions = actionsHost;
            reset.VerticalOptions = actionsHost is null ? LayoutOptions.Center : LayoutOptions.Start;
            if (actionsHost is null) header.Add(reset, 1);
            else actionsHost.Content = reset;
            header.IsVisible = actionsHost is null || heading.IsVisible;
        };
#endif
        return layout;
    }

    private View BuildAdaptiveSection(SettingsSection section)
    {
        var numbers = new List<NumericSettingInput>();
        _buildingNumbers = numbers;
        bool wasLoading = _loading;
        _loading = true;
        try
        {
            var content = CreateSection(section);
            _sectionNumbers.Add(content, numbers);
            return content;
        }
        finally
        {
            _loading = wasLoading;
            _buildingNumbers = null;
        }
    }

    private void CommitSectionNumbers(View section)
    {
        if (!_sectionNumbers.TryGetValue(section, out var numbers)) return;
        foreach (var input in numbers) input.CommitText();
    }
}
#endif
