using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using FfMeowpeg.Core.Contracts;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IProgressAggregator aggregator;
    private readonly DispatcherQueue dispatcher;
    private readonly Dictionary<int, SlotItemViewModel> slotsByIndex = [];
    private bool disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverallPercentText))]
    private double overallPercent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsVisibility))]
    [NotifyPropertyChangedFor(nameof(SlotsVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyStateVisibility))]
    [NotifyPropertyChangedFor(nameof(FailureVisibility))]
    [NotifyPropertyChangedFor(nameof(ToggleGlyph))]
    [NotifyPropertyChangedFor(nameof(ToggleAutomationName))]
    private bool isProgressExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FailureSummary))]
    [NotifyPropertyChangedFor(nameof(FailureVisibility))]
    private int failedJobs;

    [ObservableProperty]
    private int completedJobs;

    [ObservableProperty]
    private int skippedJobs;

    [ObservableProperty]
    private int remainingJobs;

    [ObservableProperty]
    private int totalJobs;

    [ObservableProperty]
    private bool isIndeterminate;

    [ObservableProperty]
    private SlotItemViewModel? selectedSlot;

    public MainWindowViewModel(IProgressAggregator aggregator, DispatcherQueue dispatcher)
    {
        this.aggregator = aggregator;
        this.dispatcher = dispatcher;

        Slots.CollectionChanged += OnSlotsChanged;
        aggregator.OverallProgressChanged += OnOverallProgressChanged;
        ApplyOverall(aggregator.Current);
    }

    public ObservableCollection<SlotItemViewModel> Slots { get; } = [];

    public string OverallPercentText => $"{OverallPercent:0}%";

    public string FailureSummary => $"有 {FailedJobs} 个任务失败";

    public string ToggleGlyph => IsProgressExpanded ? "\uE70E" : "\uE70D";

    public string ToggleAutomationName => IsProgressExpanded ? "折叠进度详情" : "展开进度详情";

    public Visibility DetailsVisibility =>
        IsProgressExpanded ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SlotsVisibility =>
        IsProgressExpanded && Slots.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility EmptyStateVisibility =>
        IsProgressExpanded && Slots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility FailureVisibility =>
        IsProgressExpanded && FailedJobs > 0 ? Visibility.Visible : Visibility.Collapsed;

    public void SelectSlot(SlotItemViewModel? slot)
    {
        SelectedSlot = slot;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        aggregator.OverallProgressChanged -= OnOverallProgressChanged;
        Slots.CollectionChanged -= OnSlotsChanged;
    }

    partial void OnSelectedSlotChanged(SlotItemViewModel? value)
    {
        foreach (var slot in Slots)
        {
            slot.IsSelected = ReferenceEquals(slot, value);
        }
    }

    private void OnSlotsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(SlotsVisibility));
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(FailureVisibility));
    }

    private void OnOverallProgressChanged(object? sender, OverallProgress progress)
    {
        if (dispatcher.HasThreadAccess)
        {
            ApplyOverall(progress);
            return;
        }

        dispatcher.TryEnqueue(() => ApplyOverall(progress));
    }

    private void ApplyOverall(OverallProgress progress)
    {
        OverallPercent = double.IsFinite(progress.Percent) ? Math.Clamp(progress.Percent, 0, 100) : 0;
        IsIndeterminate = progress.IsIndeterminate;
        TotalJobs = progress.TotalJobs;
        CompletedJobs = progress.CompletedJobs;
        FailedJobs = progress.FailedJobs;
        SkippedJobs = progress.SkippedJobs;

        var cancelledJobs = progress.Slots?.Count(slot => slot.JobId is not null && slot.State == JobState.Cancelled) ?? 0;
        RemainingJobs = Math.Max(
            0,
            progress.TotalJobs - progress.CompletedJobs - progress.FailedJobs - progress.SkippedJobs - cancelledJobs);

        SyncSlots(progress.Slots);
    }

    private void SyncSlots(IReadOnlyList<SlotProgress>? incomingSlots)
    {
        var slots = incomingSlots ?? Array.Empty<SlotProgress>();
        var seen = new HashSet<int>();

        foreach (var slot in slots)
        {
            if (slot.JobId is null)
            {
                // Idle slots are not jobs; keep the bar empty until work is assigned.
                continue;
            }

            seen.Add(slot.SlotIndex);
            if (!slotsByIndex.TryGetValue(slot.SlotIndex, out var item))
            {
                item = new SlotItemViewModel(slot.SlotIndex);
                slotsByIndex.Add(slot.SlotIndex, item);
                Slots.Add(item);
            }

            item.Update(slot);
        }

        foreach (var slotIndex in slotsByIndex.Keys.Where(index => !seen.Contains(index)).ToList())
        {
            var item = slotsByIndex[slotIndex];
            slotsByIndex.Remove(slotIndex);
            Slots.Remove(item);
        }

        if (SelectedSlot is not null && !Slots.Contains(SelectedSlot))
        {
            SelectedSlot = null;
        }

        var ordered = Slots.OrderBy(slot => slot.SlotIndex).ToList();
        for (var targetIndex = 0; targetIndex < ordered.Count; targetIndex++)
        {
            var currentIndex = Slots.IndexOf(ordered[targetIndex]);
            if (currentIndex != targetIndex)
            {
                Slots.Move(currentIndex, targetIndex);
            }
        }
    }
}
