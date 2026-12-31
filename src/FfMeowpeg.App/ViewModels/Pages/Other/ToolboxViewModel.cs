using FfMeowpeg.App.Services;
using FfMeowpeg.Core.Contracts;
using Microsoft.UI.Dispatching;

namespace FfMeowpeg.App.ViewModels.Pages.Other;

/// <summary>
/// The subtitle page and each tool own separate inputs and parameters for the session.
/// They share a single progress subscription, including while their pages are off screen.
/// </summary>
public sealed class ToolboxViewModel
{
    private readonly IReadOnlyDictionary<OtherOperation, OtherPageViewModel> workspaces;

    public ToolboxViewModel(
        IJobQueue jobQueue,
        IMediaProbe mediaProbe,
        IProgressAggregator progressAggregator,
        ISettingsService settingsService,
        DispatcherQueue dispatcher)
    {
        workspaces = OtherPageViewModel.Operations.ToDictionary(
            option => option.Operation,
            option => new OtherPageViewModel(jobQueue, mediaProbe, progressAggregator, settingsService, option));

        MediaTools = [GetTool(OtherOperation.Snapshot), GetTool(OtherOperation.AudioConcat), GetTool(OtherOperation.ImageSequence)];
        FileTools = [GetTool(OtherOperation.Remux), GetTool(OtherOperation.Metadata), GetTool(OtherOperation.Repair)];

        progressAggregator.JobProgressChanged += (_, progress) => dispatcher.TryEnqueue(() =>
        {
            foreach (var workspace in workspaces.Values)
            {
                workspace.ApplyJobProgress(progress);
            }
        });
    }

    public OtherPageViewModel Subtitle => GetTool(OtherOperation.Subtitle);

    public IReadOnlyList<OtherPageViewModel> MediaTools { get; }

    public IReadOnlyList<OtherPageViewModel> FileTools { get; }

    public OtherPageViewModel GetTool(OtherOperation operation) => workspaces[operation];
}
