using Laveyana.Audio.Analysis.Scheduling;
using Laveyana.LavPulse.AudioOutput;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Tracks;
using Laveyana.LavPulse.Settings;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse;

/// <summary>Coordinates the native player, its local library and one continuous playback queue.</summary>
public sealed partial class MainPage : ContentPage
{
    private static readonly TimeSpan VisibleRefreshInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan HiddenRefreshInterval = TimeSpan.FromMilliseconds(250);

    private readonly PlayerView _view = new();
    internal PlayerView PlayerSurface => _view;
#if LAVPULSE_EXPERIMENTAL_PCM
    private readonly QueuePlaybackSession _playback = new(experimentalPcmPrefetch: true);
#else
    private readonly QueuePlaybackSession _playback = new();
#endif
    private readonly ISystemPlaybackIntegration _systemPlayback = new PlatformSystemPlaybackIntegration();
    private volatile bool _windowVisible = true;
    private long _lastSystemUpdate;
    private SystemPlaybackState? _lastSystemState;
    private readonly CancellationTokenSource _lifetime;
    private readonly LocalTrackStore _trackStore = new(AppLibraryStorage.Initialize());
    private readonly TrackReportStore _reports = new(Path.Combine(FileSystem.AppDataDirectory, "track-reports-v1.json"));
    private readonly PlayerLibrary _library;
    private readonly IDispatcherTimer _positions;
    private readonly PlaybackQueue _queue = new();
    private readonly QueueTrackAnalysis _queueAnalysis;
    private Task _analysisWorker = Task.CompletedTask;
    private CancellationTokenSource? _stop;
    private Task? _worker;
    private Task? _coverAnimation;
    private TrackFile? _selected;
    private TrackFile? _armed;
    private CancellationTokenSource? _selectionLoad;
    private bool _selectedByUser;
    private CachedTrack? _shownCurrent;
    private CachedTrack? _shownIncoming;
    private PlayerSettings _settings = PlayerPreferences.Load();
    private EqualizerSettings _equalizer = PlayerPreferences.LoadEqualizer();
    private bool _repeatOne;
    private bool _recommendations;
    private bool _pausing;
    private bool _pickerOpen;
    private CancellationTokenSource? _firstLoad;
    private TrackFile? _firstLoadFile;
    private bool _queueRefreshPending;
    private bool _closed;
    private Task? _closeTask;

    private bool IsLoadingFirst => _firstLoad is not null;
    private bool IsStopping => _pausing || _stop?.IsCancellationRequested == true;
    private bool IsPlayerVisible => _windowVisible && _view.Panel is null;
#if ANDROID
    internal bool ShowOnLockScreen => _settings.ShowOnLockScreen;
#endif

    public MainPage() : this(CancellationToken.None) { }

    internal MainPage(CancellationToken ownerStopping)
    {
        _lifetime = ownerStopping.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(ownerStopping)
            : new CancellationTokenSource();
#if ANDROID
        var preparation = new TrackPreparation(_trackStore.PcmDirectory, AndroidMp3Decoder.Open);
#elif WINDOWS
        var preparation = new TrackPreparation(_trackStore.PcmDirectory, WindowsAudioDecoder.Open);
#else
        var preparation = new TrackPreparation(_trackStore.PcmDirectory);
#endif
        _library = new PlayerLibrary(preparation, _trackStore, _lifetime.Token, _reports);
        InitializeDiagnostics();
        _trackStore.TrackStorageChanged += OnTrackStorageChanged;
        _view.ConfigureMixRhythm(_library.ReadMixRhythm);
        _library.MixRhythmChanged += OnMixRhythmChanged;
        if (AppLibraryStorage.StartupError is { } storageError)
        {
            _view.Status.Text = $"Хранилище: {storageError}";
            _diagnostics.Record(Diagnostics.DiagnosticCategory.Catalog, "storage.startup", severity: Diagnostics.DiagnosticSeverity.Warning);
        }
        _queueAnalysis = new QueueTrackAnalysis(file => _library.GetPrepared(file) is not null,
            _library.PrepareAsync, OnQueueAnalysisProgress, _lifetime.Token, _library.HasAnalysis, _library.AnalyzeAsync);
#if IOS
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container);
#else
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.Container);
#endif
        BackgroundColor = _view.BackgroundColor;
        Content = _view;

        _view.PlayRequested += async () => await TogglePlaybackAsync();
        _view.NextRequested += async () => await StartMixAsync();
        _view.PreviousRequested += async () => await PreviousAsync();
        _view.RestartCurrentRequested += RestartCurrent;
        _view.AutoMixChanged += ToggleAutoMix;
        _view.RepeatOneChanged += ToggleRepeatOne;
        _view.EqualizerRequested += () => OpenEqualizer();
        _view.EqualizerToggled += ToggleEqualizer;
        _view.SettingsRequested += () => OpenSettings();
        _view.LibraryRequested += () => OpenTrackLibrary();
#if !LAVPULSE_OWNED_WORKSPACE
        _view.QueueEditingChanged += OnQueueEditingChanged;
#endif
        _view.RecommendationsSelected += SelectRecommendations;
        _view.RecommendationRequested += async file => await SelectRecommendedTrackAsync(file);
        _view.RecommendationsRefreshRequested += () => _ = EnsureRecommendationsAsync(force: true);
        _view.QueueRequested += async file => await ChooseAsync(file);
        _view.HistoryRequested += async file => await ReplayHistoryAsync(file);
        _view.QueueClearRequested += async () => await ClearQueueAsync();
        _view.QueueMoveRequested += async (from, to, after) => await MoveQueueAsync(from, to, after);
        _view.QueueRemoveRequested += async file => await RemoveQueueTrackAsync(file);
        _view.QueueActionsRequested = ShowQueueActionsAsync;
        _view.OperationNoticeChanged += OnOperationNoticeChanged;
#if LAVPULSE_NEXT_SHARED_UI
        _view.ConfigureQueueSearch(file => _library.GetDisplayMetadata(file) ??
            (_library.GetMetadata(file) is { } tags ? new TrackDisplayMetadata(tags.Title, tags.Artist) : null));
#endif
        _view.TrackDetailsRequested = ReadTrackDetailsAsync;
        _view.TrackInformationRequested = file => RunListActionAsync(() => ShowTrackInfoAsync(file));
        _view.ArtistRequested = OpenArtistAsync;
        _view.ConfigureTrackCardDetails(CurrentArtistCredits, CurrentStorageSummaryAsync, CurrentTrackInfoAsync, CurrentTrackMenuAsync);
        _view.QueueSelectionActionRequested = ExecuteQueueSelectionActionAsync;
        _view.QueueSwipeRequested = ExecuteQueueSwipeAsync;
        _view.BindFileDrops(() => !_closed && IsPlayerVisible, AddFilesAsync);
        _systemPlayback.CommandReceived += OnSystemPlaybackCommand;
        _view.CurrentDeck.SeekRequested += Seek;
        _view.IncomingDeck.SeekRequested += Seek;
        _view.CurrentDeck.ReportMarkRequested += OpenReportMarker;
        _view.IncomingDeck.ReportMarkRequested += OpenReportMarker;
        _view.CurrentDeck.BassBeatTapped += RecordBassTap;
        _view.IncomingDeck.BassBeatTapped += RecordBassTap;
        _view.CurrentDeck.AnalysisFeedbackRequested += RecordAnalysisFeedback;
        _view.IncomingDeck.AnalysisFeedbackRequested += RecordAnalysisFeedback;
        _view.CurrentDeck.AdaptiveGridRequested += SelectAdaptiveGrid;
        _view.IncomingDeck.AdaptiveGridRequested += SelectAdaptiveGrid;
        _view.CurrentDeck.AcceptedGridRequested += SetAcceptedGrid;
        _view.IncomingDeck.AcceptedGridRequested += SetAcceptedGrid;
        _view.CurrentDeck.DisplayedTrackChanged += RestoreDeckGrid;
        _view.IncomingDeck.DisplayedTrackChanged += RestoreDeckGrid;

        _positions = Dispatcher.CreateTimer();
        _positions.Interval = VisibleRefreshInterval;
        _positions.Tick += (_, _) =>
        {
            try
            {
                SampleVisualDelay();
                UpdatePositions();
                ProcessSystemTrackRequests();
                SamplePlaybackDiagnostics();
            }
            catch (Exception ex)
            {
                global::Laveyana.LavPulse.Controls.PlaybackUiDiagnostics.RecordFailure("position.update", ex);
#if ANDROID
                global::Android.Util.Log.Error("LavPulse.Deck", "Position update failed: " + ex);
#endif
                throw;
            }
        };
        ApplyEqualizer(_equalizer);
#if WINDOWS
        // Start in the manual queue workflow; the existing AutoMix switch restores the old workflow.
        _settings = _settings with { AutoMix = false };
#endif
        ApplySettings(_settings, save: false);
        if (_experimentalComputePressure)
            _computePressureWorker = Task.Run(() => MonitorComputePressureAsync(_lifetime.Token));
    }

}




