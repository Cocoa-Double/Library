using System;
using System.Collections.Specialized;

namespace Cocoa.Lib.Collection
{
    /// <summary>항목 추가와 제거를 알리는 관찰 컬렉션의 계약입니다.</summary>
    public interface IUniObservableCollection<T> : INotifyCollectionChanged
    {
        event Action<T> ItemAdded;
        event Action<T> ItemRemoved;
    }

    /// <summary>자리(index)의 항목 교체까지 알리는 관찰 리스트의 계약입니다. 인자는 (자리, 이전 항목, 새 항목)입니다.</summary>
    public interface IUniObservableList<T> : IUniObservableCollection<T>
    {
        event Action<int, T, T> ItemReplaced;
    }
}
