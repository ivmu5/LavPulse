namespace Laveyana.LavPulse.WinUI;

/// <summary>Loads the WinUI XAML resources for the Windows host.</summary>
public partial class App : MauiWinUIApplication
{
    internal const string PreviousExecutableName = "Laveyana.Audio.Maui.exe";

    public App()
    {
        // Register identity before the first window or media session is created.
        var executable = Environment.ProcessPath;
        if (executable is not null &&
            !Path.GetFileName(executable).Equals($"{typeof(App).Assembly.GetName().Name}.exe", StringComparison.OrdinalIgnoreCase))
            executable = null;

        WindowsMediaIdentity.Initialize(executable);
        if (executable is not null) WindowsFileAssociation.Initialize(executable);
        WindowsOperationNotifications.EnsureRegistered();
        // WinUI exceptions can bypass the managed debugger's normal break path.
        // Observe them without marking the exception handled.
        UnhandledException += (_, args) =>
        {
            if (args.Exception is { } failure)
                global::Laveyana.LavPulse.Controls.PlaybackUiDiagnostics.RecordFailure("WinUI", failure);
            else
                global::Laveyana.LavPulse.Controls.PlaybackUiDiagnostics.RecordFailure("WinUI", args.Message);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            global::Laveyana.LavPulse.Controls.PlaybackUiDiagnostics.RecordFailure("AppDomain", $"terminating={args.IsTerminating} {args.ExceptionObject}");
        global::Laveyana.LavPulse.Controls.PlaybackUiDiagnostics.Record("Startup",
            $"{typeof(App).Assembly.GetName().Version} {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        InitializeComponent();
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
