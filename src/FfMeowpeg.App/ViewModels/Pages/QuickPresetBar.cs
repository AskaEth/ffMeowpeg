using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels.Pages;

public sealed partial class QuickPresetOption : ObservableObject
{
    public QuickPresetOption(string title, string summary, string hint, Action<QuickPresetOption> apply, Func<bool> canApply)
    {
        Title = title;
        Summary = summary;
        Hint = hint;
        ApplyCommand = new RelayCommand(() => apply(this), canApply);
    }

    public string Title { get; }
    public string Summary { get; }
    public string Hint { get; }
    public IRelayCommand ApplyCommand { get; }

    [ObservableProperty]
    private Visibility indicatorVisibility = Visibility.Collapsed;
}

/// <summary>
/// A preset changes only the fields captured by its page. Switching presets keeps a single
/// undo point. Editing one of those fields by hand starts a new custom configuration.
/// </summary>
public sealed partial class QuickPresetBar : ObservableObject
{
    private Action? restore;
    private Func<bool>? matches;
    private QuickPresetOption? active;

    [ObservableProperty]
    private Visibility barVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private bool isEnabled = true;

    public bool IsApplying { get; private set; }

    internal Action? AfterApply { get; set; }

    public IReadOnlyList<QuickPresetOption> Options { get; private set; } = [];

    internal void Configure<T>(
        Func<T> capture,
        Action<T> applyState,
        params (string Title, string Summary, string Hint, Action Apply)[] options)
    {
        Options = options.Select(item => new QuickPresetOption(
            item.Title, item.Summary, item.Hint, option =>
            {
                if (!IsEnabled || IsApplying)
                {
                    return;
                }

                if (restore is null)
                {
                    var original = capture();
                    restore = () => applyState(original);
                }

                IsApplying = true;
                try
                {
                    item.Apply();
                    var selected = capture();
                    matches = () => EqualityComparer<T>.Default.Equals(selected, capture());
                    SetActive(option);
                }
                finally
                {
                    IsApplying = false;
                    AfterApply?.Invoke();
                }
            }, () => IsEnabled)).ToArray();

        BarVisibility = Visibility.Visible;
    }

    internal void RefreshSelection()
    {
        if (!IsApplying && matches?.Invoke() == false)
        {
            SetActive(null);
        }
    }

    private void SetActive(QuickPresetOption? option)
    {
        if (active is not null)
        {
            active.IndicatorVisibility = Visibility.Collapsed;
        }

        active = option;
        if (active is not null)
        {
            active.IndicatorVisibility = Visibility.Visible;
        }
        else
        {
            restore = null;
            matches = null;
        }

        UndoCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsEnabledChanged(bool value)
    {
        foreach (var option in Options)
        {
            option.ApplyCommand.NotifyCanExecuteChanged();
        }

        UndoCommand.NotifyCanExecuteChanged();
    }

    private bool CanUndo => IsEnabled && restore is not null;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        IsApplying = true;
        try
        {
            restore?.Invoke();
            SetActive(null);
        }
        finally
        {
            IsApplying = false;
            AfterApply?.Invoke();
        }
    }
}
