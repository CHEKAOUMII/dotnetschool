using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Pencil2.App.StageRules;

/// <summary>
/// One reference-data section. The first six values match the tab order in
/// <c>StageRulesView.xaml</c>. Labels stay reachable for the label-edit workflow
/// without a tab of their own.
/// </summary>
public enum StageRulesSection
{
    Coefficients = 0,
    ExamCounts = 1,
    Weights = 2,
    MissingRules = 3,
    AgePolicy = 4,
    ChangeLog = 5,
    Labels = 6,
}

/// <summary>Replaces every item and raises a single reset notification.</summary>
internal sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        CheckReentrancy();
        Items.Clear();
        foreach (T item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
