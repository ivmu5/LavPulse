using Laveyana.Audio.Playback;
using Microsoft.Maui.Controls.Shapes;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class TrackQueueView
{
    private sealed class TrackCard : VerticalStackLayout
    {
        private readonly Image _art = new() { Aspect = Aspect.AspectFill };
        private readonly Label _title = MixerStyle.RoleLabel("Трек не выбран", MixerTextRole.TrackTitle);
        private readonly Label _artist = MixerStyle.RoleLabel("", MixerTextRole.Artist);
        private readonly Label _trackInfo;
        internal event Action? StorageChanged;
        private string? _storageSummary;
        private readonly Label _state = MixerStyle.Label("", MixerStyle.PhoneFont(11, 10));
        private readonly Border _cover;
        private readonly Grid _coverRow;
        private readonly VerticalStackLayout _details;
        private CachedTrack? _displayed;
        private CachedTrack? _linkedTrack;
        private string? _linkedArtist;
        private ArtistCreditDraft[]? _linkedCredits;
        private int _storageGeneration;
        internal Func<CachedTrack, ArtistCreditDraft[]?>? ReadCredits { get; set; }
        internal Func<CachedTrack, Task<(long? Audio, long? Data)>>? ReadStorage { get; set; }
        internal Func<CachedTrack, Task>? OpenInfo { get; set; }
        internal Func<CachedTrack, Task>? OpenMenu { get; set; }
        private bool _compact;
        private PlayerColors _palette = MixerTheme.Default.Artwork;

        public TrackCard(TextAlignment align)
        {
            Spacing = 7;
            bool right = align == TextAlignment.End;
            _cover = new Border
            {
                WidthRequest = 116,
                HeightRequest = 116,
                HorizontalOptions = right ? LayoutOptions.End : LayoutOptions.Start,
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 10 },
                Content = new Grid { Children = { _art, _state } }
            };
            UpdateCoverBackground();
            _title.HorizontalTextAlignment = _artist.HorizontalTextAlignment = align;
            _artist.IsVisible = false;
            _state.HorizontalOptions = LayoutOptions.End;
            _state.VerticalOptions = LayoutOptions.End;
            MixerStyle.UseColor(_state, BackgroundColorProperty, MixerColor.Background);
            _state.Margin = 6;
            _state.Padding = new Thickness(5, 2);
            _coverRow = new Grid
            {
                ColumnSpacing = CoverInfoGap,
                ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)]
            };
            _coverRow.Add(_cover);
            _trackInfo = MixerStyle.Label("", MixerStyle.PhoneFont(11, 10), MixerColor.Muted);
            _trackInfo.HorizontalTextAlignment = TextAlignment.Start;
            _trackInfo.VerticalOptions = LayoutOptions.Center;
            _trackInfo.LineBreakMode = LineBreakMode.WordWrap;
            _trackInfo.IsVisible = false;
            _coverRow.Add(_trackInfo, column: 1);
            _details = new VerticalStackLayout
            {
                Spacing = MixerStyle.IsPhone ? 4 : 7,
                Children = { _title, _artist }
            };
            Children.Add(_coverRow);
            Children.Add(_details);
            var info = new TapGestureRecognizer();
            info.Tapped += async (_, _) => { if (_displayed is { } track && OpenInfo is { } open) await open(track); };
            _trackInfo.GestureRecognizers.Add(info);
            SemanticProperties.SetHint(_trackInfo, "Открывает информацию о треке");
            async Task OpenTrackMenuAsync()
            {
                if (_displayed is { } track && OpenMenu is { } open) await open(track);
            }
            var trackActions = new TapGestureRecognizer();
            trackActions.Tapped += async (_, _) => await OpenTrackMenuAsync();
            _title.GestureRecognizers.Add(trackActions);
            SemanticProperties.SetHint(_title, "Открывает действия трека");
            TokenContextGesture.Attach(_title, OpenTrackMenuAsync);
            TokenContextGesture.Attach(_cover, OpenTrackMenuAsync);
        }

        public void ApplyPalette(PlayerColors colors)
        {
            if (_palette == colors) return;
            _palette = colors;
            UpdateCoverBackground();
        }

        private void UpdateCoverBackground() => _cover.Background =
            _displayed is { Artwork.IsEmpty: false } ? null : TrackCover.CreateGradient(_palette, _displayed?.Name);

        /// <summary>Shows imported tags and audio properties, with a gradient as the artwork fallback.</summary>
        public void Show(CachedTrack? track, string state = "")
        {
            if (!ReferenceEquals(_displayed, track))
            {
                _displayed = track;
                SetStorageText(null);
                _ = RefreshStorageAsync();
                UpdateCoverBackground();
                _art.Source = TrackCover.FromArtwork(track?.Artwork ?? default);
                UpdateTrackInfo();
                SemanticProperties.SetDescription(_cover, track?.AudioInfo is { } audio ? FormatAudioInfo(audio, compact: true) : "");
                RefreshMetadata();
            }
            SetState(state);
        }

        public void RefreshMetadata()
        {
            string title = _displayed?.Title ?? "Трек не выбран";
            if (_title.Text != title)
            {
                _title.Text = title;
                SemanticProperties.SetDescription(_title, title);
            }
            _artist.IsVisible = _displayed is not null;
            var credits = _displayed is { } track ? ReadCredits?.Invoke(track) : null;
            if (ReferenceEquals(_linkedTrack, _displayed) && _linkedArtist == _displayed?.Artist &&
                ReferenceEquals(_linkedCredits, credits)) return;
            _linkedTrack = _displayed; _linkedArtist = _displayed?.Artist; _linkedCredits = credits;
            if (_displayed is null) { _artist.FormattedText = null; _artist.Text = ""; return; }
            var player = PlayerView.FindPlayerFor(this);
            ArtistCreditLinks.Set(_artist, credits ?? TrackCatalogText.SplitCredits(_displayed.Artist),
                player?.Theme[MixerColor.Accent] ?? MixerTheme.Default[MixerColor.Accent], player?.ArtistRequested);
        }

        internal async Task RefreshStorageAsync()
        {
            int generation = ++_storageGeneration;
            var track = _displayed;
            if (track is null || ReadStorage is not { } read) { SetStorageText(null); return; }
            try
            {
                var size = await read(track);
                if (generation != _storageGeneration || !ReferenceEquals(track, _displayed)) return;
                SetStorageText($"Аудио: {PlayerView.Bytes(size.Audio)}\nДанные: {PlayerView.Bytes(size.Data)}");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void SetStorageText(string? text)
        {
            if (_storageSummary == text) return;
            _storageSummary = text;
            UpdateTrackInfo();
            StorageChanged?.Invoke();
        }

        // Both orientations use the same metadata source and one label.
        // Storage is asynchronous; an outdated result is rejected above.
        internal string FormatTrackInfo(bool compact)
        {
            if (_displayed is null) return "";
            string audio = _displayed.AudioInfo is { } info
                ? FormatAudioInfo(info, compact)
                : "Параметры аудио недоступны";
            return _storageSummary is { } storage
                ? audio + "\n" + (compact ? storage.Replace("\n", " · ") : storage)
                : audio;
        }

        private void UpdateTrackInfo()
        {
            string text = FormatTrackInfo(compact: false);
            if (_trackInfo.Text != text) _trackInfo.Text = text;
            bool visible = !_compact && text.Length > 0;
            if (_trackInfo.IsVisible != visible) _trackInfo.IsVisible = visible;
        }

        /// <summary>Updates the playback badge on the artwork.</summary>
        public void SetState(string state)
        {
            if (_state.Text != state) _state.Text = state;
            bool visible = state.Length > 0;
            if (_state.IsVisible != visible) _state.IsVisible = visible;
        }

        public static string FormatAudioInfo(TrackAudioInfo audio, bool compact = false)
        {
            string mode = audio.ChannelMode switch
            {
                TrackChannelMode.JointStereo => "Joint Stereo",
                TrackChannelMode.DualChannel => "Dual Channel",
                TrackChannelMode.Mixed => "Смешанный режим",
                _ => audio.ChannelMode.ToString()
            };
            string bitrate = $"{audio.BitrateKbps}\u00a0kbps" + (audio.IsVariableBitrate ? " · VBR" : "");
            return compact
                ? $"{audio.Codec} · {audio.SampleRate / 1000d:0.###}\u00a0kHz\n{bitrate} · {mode}"
                : $"{audio.Codec}\n{audio.SampleRate / 1000d:0.###}\u00a0kHz\n{bitrate}\n{mode}";
        }

        /// <summary>Fits the artwork and leaves the full column width for the title and artist.</summary>
        public CachedTrack? Displayed => _displayed;

        public void ResizeCover(double side, double columnWidth, bool compact)
        {
            _compact = compact;
            _cover.WidthRequest = _cover.HeightRequest = side;
            _coverRow.WidthRequest = _details.WidthRequest = columnWidth;
            // The narrow landscape rail is reserved for artwork and title;
            // the central column renders the same information above the deck.
            _coverRow.ColumnDefinitions[1].Width = compact ? new GridLength(0) : GridLength.Star;
            UpdateTrackInfo();
        }

     }
}
