using FfMeowpeg.App.Services;
using FfMeowpeg.App.ViewModels;
using FfMeowpeg.App.ViewModels.Pages.Audio;
using FfMeowpeg.App.ViewModels.Pages.Image;
using FfMeowpeg.App.ViewModels.Pages.Inspector;
using FfMeowpeg.App.ViewModels.Pages.Other;
using FfMeowpeg.App.ViewModels.Pages.Video;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Execution;
using FfMeowpeg.Core.Inspector;
using FfMeowpeg.Core.Jobs;
using FfMeowpeg.Core.Output;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;

namespace FfMeowpeg.App.Composition;

/// <summary>
/// Single composition root for the shell. Every Core interface is resolved here; ViewModels and views
/// depend only on the interfaces.
/// </summary>
public static class AppServices
{
    private const int MaxConcurrency = 16;

    public static IServiceProvider Build()
    {
        var services = new ServiceCollection();

        services.AddSingleton<DispatcherQueue>(_ => DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("The composition root must be built on the UI thread."));
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<MediaToolchain>();

        RegisterCoreServices(services);

        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<VideoPageViewModel>();
        services.AddSingleton<AudioPageViewModel>();
        services.AddSingleton<ImagePageViewModel>();
        services.AddSingleton<ToolboxViewModel>();
        services.AddSingleton<InspectorPageViewModel>();
        services.AddSingleton<MainWindow>();

        var provider = services.BuildServiceProvider();

        // Build the queue up-front so it receives every later settings save. The aggregator it shares with
        // the shell is created in the same call and gets the persisted slot count.
        provider.GetRequiredService<IJobQueue>();

        return provider;
    }

    /// <summary>
    /// Wires the real Core implementations. The single <see cref="ProgressAggregator"/> instance is exposed
    /// both as the shell-facing <see cref="IProgressAggregator"/> and as the <see cref="IProgressSink"/> fed
    /// by <see cref="JobQueue"/>.
    /// </summary>
    private static void RegisterCoreServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(_ => TimeProvider.System);

        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IOutputPlanner, OutputPlanner>();
        services.AddSingleton<IMediaProbe, SettingsMediaProbe>();
        services.AddSingleton<IEncoderCatalog, SettingsEncoderCatalog>();
        services.AddSingleton(provider =>
        {
            var toolchain = provider.GetRequiredService<MediaToolchain>();
            return new AudioCoverReader(() => toolchain.FfmpegExecutable);
        });
        services.AddSingleton<IFfprobeInspectionService>(provider =>
        {
            var toolchain = provider.GetRequiredService<MediaToolchain>();
            return new FfprobeInspectionService(
                provider.GetRequiredService<IProcessRunner>(),
                () => toolchain.FfprobeExecutable);
        });

        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<ISettingsService>();
            var slotCount = Math.Clamp(settings.Current.Concurrency, 1, MaxConcurrency);
            return new ProgressAggregator(provider.GetRequiredService<TimeProvider>(), slotCount);
        });
        services.AddSingleton<IProgressAggregator>(provider => provider.GetRequiredService<ProgressAggregator>());
        services.AddSingleton<IProgressSink>(provider => provider.GetRequiredService<ProgressAggregator>());

        services.AddSingleton<IJobQueue, JobQueueCoordinator>();

#if DEBUG
        // The demo entry point is compiled out of Release builds; SettingsViewModel discovers it
        // through IEnumerable<IProgressDemo>, which is empty in Release.
        services.AddSingleton<IProgressDemo, AggregatorProgressDemo>();
#endif
    }
}
