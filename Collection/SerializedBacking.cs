using System.Collections.Generic;
using System.Collections.Specialized;

namespace Cocoa.Lib.Collection
{
    /// <summary>
    /// 직렬화 컬렉션들이 함께 쓰는 내부 도우미입니다. 직렬화 백킹 리스트와 런타임 저장소(HashSet, Dictionary)를 오가는 복사, 공유 Reset 통지 인자를 둡니다.
    /// </summary>
    /// <remarks>
    /// 백킹 리스트는 런타임에만 쓰는 인스턴스에 미리 만들지 않도록 쓰기 직전에 만듭니다.
    /// 저장소는 JsonUtility 가 생성자를 부르지 않아 null 일 수 있으므로 읽기에서 방어적으로 만듭니다. 읽기는 저장소를 직접 채우므로 변경 이벤트가 나가지 않습니다.
    /// </remarks>
    internal static class SerializedBacking
    {
        #region Static Fields

        //== Reset 통지는 담는 내용이 없어 인스턴스를 하나 만들어 모든 관찰 컬렉션이 공유한다.
        public static readonly NotifyCollectionChangedEventArgs ResetArgs
            = new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset);

        #endregion

        #region Public API - Set

        /// <summary>집합 내용을 백킹 리스트로 복사합니다. entries 가 null 이면 빈 리스트가 됩니다.</summary>
        public static void WriteSet<T>(ref List<T> serialized, HashSet<T> entries)
        {
            if (serialized == null)
            {
                serialized = new List<T>();
            }
            serialized.Clear();
            if (entries == null)
            {
                return;
            }
            if (serialized.Capacity < entries.Count)
            {
                serialized.Capacity = entries.Count;
            }
            foreach (T item in entries)
            {
                serialized.Add(item);
            }
        }

        /// <summary>백킹 리스트로 집합을 다시 채웁니다. 중복 항목은 한 번만 들어갑니다.</summary>
        public static void ReadSet<T>(ref HashSet<T> entries, List<T> serialized)
        {
            if (entries == null)
            {
                entries = new HashSet<T>();
            }
            else
            {
                entries.Clear();
            }
            if (serialized == null)
            {
                return;
            }
            for (int i = 0; i < serialized.Count; i++)
            {
                entries.Add(serialized[i]);
            }
        }

        #endregion

        #region Public API - Dictionary

        /// <summary>
        /// 사전 내용을 백킹 리스트로 복사합니다. 이미 있는 UniPair 인스턴스는 값만 덮어써 재사용하고, 모자랄 때만 새로 만듭니다.
        /// </summary>
        public static void WriteDictionary<TKey, TValue>(ref List<UniPair<TKey, TValue>> serialized, Dictionary<TKey, TValue> entries)
        {
            if (serialized == null)
            {
                serialized = new List<UniPair<TKey, TValue>>();
            }
            if (entries == null)
            {
                serialized.Clear();
                return;
            }
            if (serialized.Capacity < entries.Count)
            {
                serialized.Capacity = entries.Count;
            }
            int index = 0;
            foreach (KeyValuePair<TKey, TValue> kvp in entries)
            {
                UniPairListUtility.Write(serialized, index, kvp.Key, kvp.Value);
                index++;
            }
            UniPairListUtility.TrimTo(serialized, index);
        }

        /// <summary>백킹 리스트로 사전을 다시 채웁니다. null 항목은 건너뛰고, 중복 키는 마지막 값이 남습니다(Add 의 예외 회피).</summary>
        public static void ReadDictionary<TKey, TValue>(ref Dictionary<TKey, TValue> entries, List<UniPair<TKey, TValue>> serialized)
        {
            if (entries == null)
            {
                entries = new Dictionary<TKey, TValue>();
            }
            else
            {
                entries.Clear();
            }
            if (serialized == null)
            {
                return;
            }
            for (int i = 0; i < serialized.Count; i++)
            {
                UniPair<TKey, TValue> pair = serialized[i];
                if (pair == null)
                {
                    continue;
                }
                entries[pair.key] = pair.value;
            }
        }

        #endregion
    }
}
