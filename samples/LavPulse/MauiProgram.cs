using System.Diagnostics;
#if LAVPULSE_V1_UI
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;
#endif
#if ANDROID || WINDOWS
using Laveyana.LavPulse.Controls;
#endif
#if WINDOWS
using Microsoft.Maui.LifecycleEvents;
#endif

namespace Laveyana.LavPulse;

public static class MauiProgram
{
    /// <summary>Registers the application and its font, and traces the full exception if startup fails.</summary>
    public static MauiApp CreateMauiApp()
    {
        try
        {
            var builder = MauiApp.CreateBuilder()
                .UseMauiApp<App>()
                .ConfigureFonts(fonts => fonts.AddFont("InterVariable.ttf", "Inter"))
#if ANDROID
                .ConfigureMauiHandlers(AndroidPlaybackGraphics.Register)
#endif
#if WINDOWS
                .ConfigureLifecycleEvents(events => events.AddWindows(windows =>
                    windows.OnPlatformWindowSubclassed((window, _) => WindowsWindowChrome.PrepareNativeCaption(window))))
#endif
                ;
#if LAVPULSE_V1_UI
            int cpu = Math.Clamp(Environment.ProcessorCount - 1, 1, 6);
            builder.Services.AddLaveyanaUiCore()
                .AddLaveyanaResources(new(new(cpu, Reads: cpu, Writes: 2)))
                .AddLaveyanaJobs(capacity: 64);
#endif
            return builder.Build();
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception.ToString(), "LavPulse startup");
            throw;
        }
    }
}
