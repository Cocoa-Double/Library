using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Collection
{
    /// <summary>
    /// Unity Inspector에서 내용을 확인할 수 있고, 변경을 통지하는 큐.
    /// Enqueue/Dequeue 등 모든 변경 시점에 이벤트가 발화되며,
    /// Inspector 미러는 지연 동기화 방식으로 런타임 오버헤드를 최소화합니다.
    /// </summary>
    [Serializable]
    public class UniObservableQueue<T>
        : UniObservableCollectionBase<T>,
          IReadOnlyCollection<T>
    {
        #region Fields

        private Queue<T> _queue;

        #endregion

        #region Events

        //== 큐 도메인 별칭 이벤트

        /// <summary>Enqueue 시 발화됩니다. ItemAdded와 동일 시점.</summary>
        public event Action<T> ItemEnqueued
        {
            add { ItemAdded += value; }
            remove { ItemAdded -= value; }
        }

        /// <summary>Dequeue 시 발화됩니다. ItemRemoved와 동일 시점.</summary>
        public event Action<T> ItemDequeued
        {
            add { ItemRemoved += value; }
            remove { ItemRemoved -= value; }
        }

        #endregion

        #region Properties

        /// <summary>현재 큐에 있는 항목 수.</summary>
        public int Count
        {
            get { return _queue.Count; }
        }

        /// <summary>큐가 비어 있는지 여부.</summary>
        public bool IsEmpty
        {
            get { return _queue.Count == 0; }
        }

        #endregion

        #region Constructors

        public UniObservableQueue()
        {
            _queue = new Queue<T>();
        }

        public UniObservableQueue(int capacity)
        {
            _queue = new Queue<T>(capacity);
        }

        public UniObservableQueue(IEnumerable<T> source)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }
            _queue = new Queue<T>(source);
        }

        #endregion

        #region Queue Operations

        /// <summary>항목을 큐의 끝에 추가합니다.</summary>
        public void Enqueue(T item)
        {
            _queue.Enqueue(item);
            RaiseAdded(item);
        }

        /// <summary>여러 항목을 한 번에 추가합니다. 각 항목마다 이벤트가 발화됩니다.</summary>
        public void EnqueueRange(IEnumerable<T> items)
        {
            if (items == null)
            {
                throw new ArgumentNullException(nameof(items));
            }
            foreach (var item in items)
            {
                Enqueue(item);
            }
        }

        /// <summary>큐의 가장 앞 항목을 꺼냅니다. 큐가 비어 있으면 예외 발생.</summary>
        public T Dequeue()
        {
            T item = _queue.Dequeue();
            RaiseRemoved(item);
            return item;
        }

        /// <summary>큐의 가장 앞 항목을 안전하게 꺼냅니다. 비어 있으면 false 반환.</summary>
        public bool TryDequeue(out T item)
        {
            if (_queue.TryDequeue(out item))
            {
                RaiseRemoved(item);
                return true;
            }
            return false;
        }

        /// <summary>큐의 가장 앞 항목을 꺼내지 않고 확인합니다. 큐가 비어 있으면 예외 발생.</summary>
        public T Peek()
        {
            return _queue.Peek();
        }

        /// <summary>큐의 가장 앞 항목을 안전하게 확인합니다. 비어 있으면 false 반환.</summary>
        public bool TryPeek(out T item)
        {
            return _queue.TryPeek(out item);
        }

        /// <summary>큐의 모든 항목을 제거합니다.</summary>
        public void Clear()
        {
            if (_queue.Count == 0)
            {
                return;
            }
            _queue.Clear();
            RaiseReset();
        }

        #endregion

        #region Queries

        /// <summary>특정 항목이 큐에 포함되어 있는지 확인합니다.</summary>
        public bool Contains(T item)
        {
            return _queue.Contains(item);
        }

        /// <summary>큐 내용을 배열로 복사하여 반환합니다.</summary>
        public T[] ToArray()
        {
            return _queue.ToArray();
        }

        /// <summary>큐 내용을 지정한 배열에 복사합니다.</summary>
        public void CopyTo(T[] array, int arrayIndex)
        {
            _queue.CopyTo(array, arrayIndex);
        }

        #endregion

        #region Enumeration

        /// <summary>
        /// 구조체 열거자를 반환합니다. foreach 에서 박싱 없이 순회합니다.
        /// 인터페이스(IEnumerable&lt;T&gt;)로 받아 순회하면 기존처럼 박싱됩니다.
        /// </summary>
        public Queue<T>.Enumerator GetEnumerator()
        {
            return _queue.GetEnumerator();
        }

        IEnumerator<T> IEnumerable<T>.GetEnumerator()
        {
            return _queue.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return _queue.GetEnumerator();
        }

        #endregion

        #region Serialization

        //== 백킹 리스트는 front → back 순서입니다.
        protected override void WriteSerialized(List<T> serialized)
        {
            if (_queue == null)
            {
                return;
            }
            if (serialized.Capacity < _queue.Count)
            {
                serialized.Capacity = _queue.Count;
            }
            foreach (T item in _queue)
            {
                serialized.Add(item);
            }
        }

        protected override void ReadSerialized(List<T> serialized)
        {
            if (_queue == null)
            {
                _queue = new Queue<T>();
            }
            else
            {
                _queue.Clear();
            }
            if (serialized == null)
            {
                return;
            }
            for (int i = 0; i < serialized.Count; i++)
            {
                _queue.Enqueue(serialized[i]);
            }
        }

        #endregion
    }
}