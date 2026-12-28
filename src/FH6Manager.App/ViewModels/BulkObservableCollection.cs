using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace FH6Manager.App.ViewModels;

/// <summary>
/// 支持批量原子替换的 ObservableCollection：
/// 内部一次性清空并填充后只触发一次 Reset 通知，避免 ListCollectionView 逐项插入与多次全量 Refresh。
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
            Items.Add(item);

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
