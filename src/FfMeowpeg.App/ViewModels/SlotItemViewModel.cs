using CommunityToolkit.Mvvm.ComponentModel;
using FfMeowpeg.Core.Contracts;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels;

public sealed partial class SlotItemViewModel : ObservableObject
{
    public SlotItemViewModel(int slotIndex)
    {
        SlotIndex = slotIndex;
    }

    public int SlotIndex { get; }

    public Guid? JobId { get; private set; }

    [ObservableProperty]
    private string fileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    private double percent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedText))]
    private double speed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemainingText))]
    private TimeSpan? remaining;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FailureVisibility))]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private JobState state;

    [ObservableProperty]
    private string? message;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionVisibility))]
    private bool isSelected;

    public string PercentText => $"{Percent:0}%";

    public string SpeedText => Speed > 0 ? $"{Speed:0.00}x" : "—";

    public string RemainingText => Remaining is { } value
        ? value.TotalHours >= 1
            ? value.ToString(@"h\:mm\:ss")
            : value.ToString(@"mm\:ss")
        : "—";

    public string StateText => State switch
    {
        JobState.Pending => "等待",
        JobState.Probing => "探测",
        JobState.Queued => "排队",
        JobState.Running => "进行中",
        JobState.Completed => "成功",
        JobState.Failed => "失败",
        JobState.Cancelled => "已取消",
        JobState.Skipped => "已跳过",
        _ => string.Empty,
    };

    public Visibility SelectionVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;

    public Visibility FailureVisibility => State is JobState.Failed or JobState.Cancelled
        ? Visibility.Visible
        : Visibility.Collapsed;

    public void Update(SlotProgress slot)
    {
        JobId = slot.JobId;
        FileName = slot.FileName;
        Percent = double.IsFinite(slot.Percent) ? Math.Clamp(slot.Percent, 0, 100) : 0;
        Speed = double.IsFinite(slot.Speed) && slot.Speed >= 0 ? slot.Speed : 0;
        Remaining = slot.Remaining is { } remaining && remaining >= TimeSpan.Zero ? remaining : null;
        State = slot.State;
        Message = slot.Message;
    }
}
