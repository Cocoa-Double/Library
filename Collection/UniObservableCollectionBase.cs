using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using UnityEngine;

namespace Cocoa.Lib.Collection
{
    /// <summary>
    /// 교체 개념이 없는 관찰 컬렉션(큐, 스택, 집합)의 공통 바탕입니다. 변경 이벤트와 직렬화 백킹 리스트를 둡니다.
    /// </summary>
    /// <remarks>
    /// 파생은 런타임 저장소를 들고, 백킹 리스트와 오가는 순서 규칙만 <see cref="WriteSerialized"/>/<see cref="ReadSerialized"/> 로 정합니다.
    /// 백킹 필드 이름(_serialized)은 저장된 에셋과 JSON 이 그대로 읽히도록 바꾸지 않습니다.
    /// CollectionChanged 구독자가 있으면 변경마다 NotifyCollectionChangedEventArgs 를 만들고 값 타입 항목은 박싱됩니다. 할당 없이 받으려면 ItemAdded/ItemRemoved 를 구독하세요.
    /// </remarks>
    [Serializable]
    public abstract class UniObservableCollectionBase<T> : IUniObservableCollection<T>, ISerializationCallbackReceiver
    {
        #region Fields

        //== 직렬화 백킹 (모든 빌드 컴파일, JsonUtility/Newtonsoft round-trip).
        //== 런타임에만 쓰는 인스턴스에 빈 리스트를 미리 만들지 않도록 OnBeforeSerialize 에서 필요할 때 만든다.
        [SerializeField] private List<T> _serialized;

        #endregion

        #region Events

        /// <summary>항목이 들어간 뒤 발화됩니다.</summary>
        public event Action<T> ItemAdded;

        /// <summary>항목이 빠진 뒤 발화됩니다.</summary>
        public event Action<T> ItemRemoved;

        public event NotifyCollectionChangedEventHandler CollectionChanged;

        #endregion

        #region Serialization Callbacks

        /// <summary>직렬화 직전 호출. 저장소 내용을 직렬화 백킹 리스트로 복사합니다.</summary>
        public void OnBeforeSerialize()
        {
            if (_serialized == null)
            {
                _serialized = new List<T>();
            }
            _serialized.Clear();
            WriteSerialized(_serialized);
        }

        /// <summary>
        /// 역직렬화 직후 호출. 백킹 리스트로부터 저장소를 재구성합니다.
        /// 저장소를 직접 채우므로 로드 시 변경 이벤트는 발화되지 않습니다.
        /// </summary>
        public void OnAfterDeserialize()
        {
            ReadSerialized(_serialized);
        }

        #endregion

        #region Protected API

        /// <summary>저장소 내용을 비어 있는 serialized 에 채웁니다. 저장소가 아직 없으면(null) 비워 둡니다.</summary>
        protected abstract void WriteSerialized(List<T> serialized);

        /// <summary>serialized(null 일 수 있음)로 저장소를 다시 만듭니다. JsonUtility 는 생성자를 부르지 않으므로 저장소가 null 일 수 있습니다.</summary>
        protected abstract void ReadSerialized(List<T> serialized);

        protected void RaiseAdded(T item)
        {
            ItemAdded?.Invoke(item);
            CollectionChanged?.Invoke(this,
                new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Add, item));
        }

        protected void RaiseRemoved(T item)
        {
            ItemRemoved?.Invoke(item);
            CollectionChanged?.Invoke(this,
                new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Remove, item));
        }

        protected void RaiseReset()
        {
            CollectionChanged?.Invoke(this, SerializedBacking.ResetArgs);
        }

        #endregion
    }
}
