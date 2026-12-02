using Laveyana.Audio.Playback;
using Microsoft.Maui.Controls.Shapes;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class TrackQueueView
{
    private sealed class TrackCard : VerticalStackLayout
    {
        private readonly Image _art = new() { Aspect = Aspect.AspectFill };
        private readonly Label _title = MixerStyle.Label("Трек не выбран", MixerStyle.PhoneFont(22, 18), bold: true);
        private readonly Label _artist = MixerStyle.Label("", MixerStyle.PhoneFont(13, 11), MixerColor.Muted);
        private readonly Label? _audioInfo;
        private readonly VerticalStackLayout? _infoHost;
        internal event Action? StorageChanged;
        internal string? StorageSummary => _storage.IsVisible ? _storage.Text : null;
        private readonly Label _state = MixerStyle.Label("", MixerStyle.PhoneFont(11, 10));
        private readonly Border _cover;
        private readonly Grid _coverRow;
        private readonly VerticalStackLayout _details;
        private CachedTrack? _displayed;
        private readonly Label _storage = MixerStyle.Label("", 10, MixerColor.Accent);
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

        public TrackCard(TextAlignment align, bool showAudioInfo = false)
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
            _title.MaxLines = 2;
            _title.LineBreakMode = LineBreakMode.TailTruncation;
            _artist.MaxLines = 1;
            _artist.LineBreakMode = LineBreakMode.TailTruncation;
            _artist.IsVisible = false;
            _state.HorizontalOptions = LayoutOptions.End;
            _state.VerticalOptions = LayoutOptions.End;
            MixerStyle.UseColor(_state, BackgroundColorProperty, MixerColor.Background);
            _state.Margin = 6;
            _state.Padding = new Thickness(5, 2);
            _coverRow = new Grid
            {
                ColumnSpacing = CoverInfoGap,
                ColumnDefinitions = showAudioInfo ? [new(GridLength.Auto), new(GridLength.Star)] : [new(GridLength.Star)]
            };
            _coverRow.Add(_cover);
            if (showAudioInfo)
            {
                _audioInfo = MixerStyle.Label("", MixerStyle.PhoneFont(11, 9.5), MixerColor.Muted);
                _audioInfo.HorizontalTextAlignment = TextAlignment.Start;
                _audioInfo.VerticalOptions = LayoutOptions.Center;
                _audioInfo.IsVisible = false;
                _infoHost = new VerticalStackLayout { Spacing = 5, VerticalOptions = LayoutOptions.Center, Children = { _audioInfo, _storage } };
                _coverRow.Add(_infoHost, column: 1);
            }
            _details = new VerticalStackLayout
            {
                Spacing = MixerStyle.IsPhone ? 4 : 7,
                Children = { _title, _artist }
            };
            Children.Add(_coverRow);
            Children.Add(_details);
            _storage.IsVisible = false;
            _storage.LineBreakMode = LineBreakMode.WordWrap;
            if (!showAudioInfo) _details.Children.Add(_storage);
            var info = new TapGestureRecognizer();
            info.Tapped += async (_, _) => { if (_displayed is { } track && OpenInfo is { } open) await open(track); };
            _storage.GestureRecognizers.Add(info);
            if (_audioInfo is not null) _audioInfo.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => { if (_displayed is { } track && OpenInfo is { } open) await open(track); }) });
            var menu = MixerStyle.Button("⋯"); menu.WidthRequest = 34; menu.HorizontalOptions = LayoutOptions.End;
            menu.Clicked += async (_, _) => { if (_displayed is { } track && OpenMenu is { } open) await open(track); };
            var titleRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 3 };
            _details.Children.Remove(_title); titleRow.Add(_title); titleRow.Add(menu, 1); _details.Children.Insert(0, titleRow);
            TokenContextGesture.Attach(_cover, async () => { if (_displayed is { } track && OpenMenu is { } open) await open(track); });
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
                if (_audioInfo is { } details)
                {
                    details.Text = track?.AudioInfo is { } audio ? FormatAudioInfo(audio) : "";
                    details.IsVisible = !_compact && track?.AudioInfo is not null;
                    SemanticProperties.SetDescription(_cover, details.Text);
                }
                RefreshMetadata();
            }
            SetState(state);
        }

        public void RefreshMetadata()
        {
            _title.Text = _displayed?.Title ?? "Трек не выбран";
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
            bool visible = text is not null;
            if (_storage.IsVisible == visible && (!visible || _storage.Text == text)) return;
            if (visible) _storage.Text = text;
            _storage.IsVisible = visible;
            StorageChanged?.Invoke();
        }

        /// <summary>Formats the source properties as four compact lines next to the cover.</summary>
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
            string bitrate = audio.IsVariableBitrate ? $"{audio.BitrateKbps} kbps · VBR" : $"{audio.BitrateKbps} kbps";
            return compact
                ? $"{audio.Codec} · {audio.SampleRate / 1000d:0.###} kHz\n{bitrate} · {mode}"
                : $"{audio.Codec}\n{audio.SampleRate / 1000d:0.###} kHz\n{bitrate}\n{mode}";
        }

        /// <summary>Fits the artwork and leaves the full column width for the title and artist.</summary>
        public CachedTrack? Displayed => _displayed;

        public void ResizeCover(double side, double columnWidth, bool compact)
        {
            _compact = compact;
            _cover.WidthRequest = _cover.HeightRequest = side;
            _coverRow.WidthRequest = _details.WidthRequest = columnWidth;
            if (_audioInfo is not null)
            {
                // In the narrow artwork rail, the cover takes precedence.
                // The central column displays the technical audio metadata.
                _audioInfo.IsVisible = !compact && _displayed?.AudioInfo is not null;
                if (_infoHost is not null) _infoHost.IsVisible = !compact;
                _coverRow.ColumnDefinitions[1].Width = compact ? new GridLength(0) : GridLength.Star;
             }
        }

     }
}
