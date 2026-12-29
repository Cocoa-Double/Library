using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Collection
{
    /// <summary>
    /// Unity Inspector에서 내용을 확인할 수 있고, 변경을 통지하는 스택.
    /// Push/Pop 등 모든 변경 시점에 이벤트가 발화되며,
    /// Inspector 미러는 지연 동기화 방식으로 런타임 오버헤드를 최소화합니다.
    /// 열거 순서는 Stack<T> 표준과 동일하게 top → bottom 입니다.
    /// </summary>
    [Serializable]
    public class UniObservableStack<T>
        : UniObservableCollectionBase<T>,
          IReadOnlyCollection<T>
    {
        #region Fields

        private Stack<T> _stack;

        #endregion

        #region Events

        //== 스택 도메인 별칭 이벤트

        /// <summary>Push 시 발화됩니다. ItemAdded와 동일 시점.</summary>
        public event Action<T> ItemPushed
        {
            add { ItemAdded += value; }
            remove { ItemAdded -= value; }
        }

        /// <summary>Pop 시 발화됩니다. ItemRemoved와 동일 시점.</summary>
        public event Action<T> ItemPopped
        {
            add { ItemRemoved += value; }
            remove { ItemRemoved -= value; }
        }

        #endregion

        #region Properties

        /// <summary>현재 스택에 있는 항목 수.</summary>
        public int Count
        {
            get { return _stack.Count; }
        }

        /// <summary>스택이 비어 있는지 여부.</summary>
        public bool IsEmpty
        {
            get { return _stack.Count == 0; }
        }

        #endregion

        #region Constructors

        public UniObservableStack()
        {
            _stack = new Stack<T>();
        }

        public UniObservableStack(int capacity)
        {
            _stack = new Stack<T>(capacity);
        }

        public UniObservableStack(IEnumerable<T> source)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }
            //== Stack<T>(IEnumerable)은 입력 순서대로 push하므로
            //== 입력의 마지막 항목이 top에 위치함
            _stack = new Stack<T>(source);
        }

        #endregion

        #region Stack Operations

        /// <summary>항목을 스택의 맨 위에 추가합니다.</summary>
        public void Push(T item)
        {
            _stack.Push(item);
            RaiseAdded(item);
        }

        /// <summary>여러 항목을 순서대로 push합니다. 마지막 항목이 top이 됩니다.</summary>
        public void PushRange(IEnumerable<T> items)
        {
            if (items == null)
            {
                throw new ArgumentNullException(nameof(items));
            }
            foreach (var item in items)
            {
                Push(item);
            }
        }

        /// <summary>스택의 맨 위 항목을 꺼냅니다. 스택이 비어 있으면 예외 발생.</summary>
        public T Pop()
        {
            T item = _stack.Pop();
            RaiseRemoved(item);
            return item;
        }

        /// <summary>스택의 맨 위 항목을 안전하게 꺼냅니다. 비어 있으면 false 반환.</summary>
        public bool TryPop(out T item)
        {
            if (_stack.TryPop(out item))
            {
                RaiseRemoved(item);
                return true;
            }
            return false;
        }

        /// <summary>스택의 맨 위 항목을 꺼내지 않고 확인합니다. 스택이 비어 있으면 예외 발생.</summary>
        public T Peek()
        {
            return _stack.Peek();
        }

        /// <summary>스택의 맨 위 항목을 안전하게 확인합니다. 비어 있으면 false 반환.</summary>
        public bool TryPeek(out T item)
        {
            return _stack.TryPeek(out item);
        }

        /// <summary>스택의 모든 항목을 제거합니다.</summary>
        public void Clear()
        {
            if (_stack.Count == 0)
            {
                return;
            }
            _stack.Clear();
            RaiseReset();
        }

        #endregion

        #region Queries

        /// <summary>특정 항목이 스택에 포함되어 있는지 확인합니다.</summary>
        public bool Contains(T item)
        {
            return _stack.Contains(item);
        }

        /// <summary>스택 내용을 배열로 복사하여 반환합니다 (top → bottom 순서).</summary>
        public T[] ToArray()
        {
            return _stack.ToArray();
        }

        /// <summary>스택 내용을 지정한 배열에 복사합니다 (top → bottom 순서).</summary>
        public void CopyTo(T[] array, int arrayIndex)
        {
            _stack.CopyTo(array, arrayIndex);
        }

        #endregion

        #region Enumeration

        /// <summary>
        /// 스택을 top → bottom 순서로 열거하는 구조체 열거자를 반환합니다. foreach 에서 박싱 없이 순회합니다.
        /// 인터페이스(IEnumerable&lt;T&gt;)로 받아 순회하면 기존처럼 박싱됩니다.
        /// </summary>
        public Stack<T>.Enumerator GetEnumerator()
        {
            return _stack.GetEnumerator();
        }

        IEnumerator<T> IEnumerable<T>.GetEnumerator()
        {
            return _stack.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return _stack.GetEnumerator();
        }

        #endregion

        #region Serialization

        //== 백킹 리스트는 top → bottom 순서입니다(Stack<T> 열거 순서).
        protected override void WriteSerialized(List<T> serialized)
        {
            if (_stack == null)
            {
                return;
            }
            if (serialized.Capacity < _stack.Count)
            {
                serialized.Capacity = _stack.Count;
            }
            foreach (T item in _stack)
            {
                serialized.Add(item);
            }
        }

        //== 원래 top 이 top 으로 복원되도록 bottom(마지막)부터 push 합니다.
        protected override void ReadSerialized(List<T> serialized)
        {
            if (_stack == null)
            {
                _stack = new Stack<T>();
            }
            else
            {
                _stack.Clear();
            }
            if (serialized == null)
            {
                return;
            }
            for (int i = serialized.Count - 1; i >= 0; i--)
            {
                _stack.Push(serialized[i]);
            }
        }

        #endregion
    }
}