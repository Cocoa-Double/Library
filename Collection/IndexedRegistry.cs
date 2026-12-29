using System;
using System.Collections.Generic;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Collection
{
    /// <summary>
    /// 항목이 자기 자리 번호를 기억해 등록과 해제를 O(1)(swap-remove)로 하는 목록입니다. 알림 대상, 매 프레임 진행 대상처럼 자주 켜고 끄는 항목에 씁니다.
    /// </summary>
    /// <remarks>
    /// 자리 번호는 항목 쪽 필드에 두고 생성자에 넘긴 getIndex/setIndex 로 읽고 씁니다. 등록되지 않은 항목의 번호는 -1 입니다.
    /// 기억한 번호가 실제로 그 자리를 가리킬 때만 등록된 것으로 봅니다. 도메인 리로드를 끈 에디터에서 목록이 비워졌거나 번호가 어긋난 항목도 다시 등록됩니다.
    /// 순회는 두 가지입니다.
    /// <see cref="ForEach{TArg}"/>: 제자리 순회. 순회 중 해제된 항목은 자리만 비워 두었다가(건너뜀) 순회가 끝난 뒤 한 번에 당기고, 순회 중 등록된 항목은 다음 순회부터 돕니다.
    /// <see cref="ForEachSnapshot{TArg}"/>: 지금 목록을 버퍼에 복사해 돕니다. 순회 중 해제된 항목도 이번 순회에서는 불립니다.
    /// 두 순회 모두 항목 하나의 예외가 나머지를 막지 않게 따로 잡아 onError 로 넘깁니다. 스레드에 안전하지 않습니다(메인 스레드 전용).
    /// </remarks>
    public sealed class IndexedRegistry<T> where T : class
    {
        #region Fields

        private readonly List<T> _items;
        private readonly Func<T, int> _getIndex;
        private readonly Action<T, int> _setIndex;

        //== 스냅샷 순회 버퍼. 순회가 끝나면 비워 파괴된 항목을 붙잡지 않습니다.
        private T[] _buffer = Array.Empty<T>();
        private int _snapshotDepth;

        //== 제자리 순회 깊이와 비운 자리 수.
        private int _iterationDepth;
        private int _holeCount;

        #endregion

        #region Properties

        /// <summary>등록된 항목 수(순회 중 비운 자리는 빼고 셉니다).</summary>
        public int Count
        {
            get { return _items.Count - _holeCount; }
        }

        #endregion

        #region Constructors

        /// <param name="getIndex">항목이 기억한 자리 번호를 읽습니다. 정적 람다를 넘기면 할당이 없습니다.</param>
        /// <param name="setIndex">항목의 자리 번호를 씁니다. 해제되면 -1 을 씁니다.</param>
        /// <param name="capacity">처음 용량.</param>
        public IndexedRegistry(Func<T, int> getIndex, Action<T, int> setIndex, int capacity = 0)
        {
            _getIndex = getIndex ?? throw new ArgumentNullException(nameof(getIndex));
            _setIndex = setIndex ?? throw new ArgumentNullException(nameof(setIndex));
            _items = new List<T>(capacity);
        }

        #endregion

        #region Public API

        /// <summary>등록돼 있는지(기억한 번호가 실제로 그 자리를 가리키는지) 확인합니다.</summary>
        public bool Contains(T item)
        {
            if (item == null)
            {
                return false;
            }

            int index = _getIndex(item);
            return index >= 0 && index < _items.Count && ReferenceEquals(_items[index], item);
        }

        /// <summary>항목을 등록합니다. 이미 등록돼 있거나 null 이면 false. O(1).</summary>
        public bool Add(T item)
        {
            if (item == null || Contains(item))
            {
                return false;
            }

            _setIndex(item, _items.Count);
            _items.Add(item);
            return true;
        }

        /// <summary>
        /// 항목을 해제하고 번호를 -1 로 씁니다. 마지막 항목을 빈 자리로 옮기고 그 번호를 고칩니다(swap-remove). 등록돼 있지 않았으면 false. O(1).
        /// 제자리 순회 중에는 자리만 비워 두고 순회가 끝난 뒤 정리합니다.
        /// </summary>
        public bool Remove(T item)
        {
            if (item == null)
            {
                return false;
            }

            int index = _getIndex(item);
            _setIndex(item, -1);
            if (index < 0 || index >= _items.Count || !ReferenceEquals(_items[index], item))
            {
                return false;
            }

            if (_iterationDepth > 0)
            {
                _items[index] = null;
                _holeCount++;
                return true;
            }

            int last = _items.Count - 1;
            if (index != last)
            {
                T moved = _items[last];
                _items[index] = moved;
                _setIndex(moved, index);
            }

            _items.RemoveAt(last);
            return true;
        }

        /// <summary>
        /// 모든 항목의 번호를 -1 로 쓰고 비웁니다.
        /// 제자리 순회 중에는 모든 자리를 비워 두기만 하고(남은 항목은 건너뜀) 순회가 끝난 뒤 정리합니다.
        /// </summary>
        public void Clear()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                T item = _items[i];
                if (item != null)
                {
                    _setIndex(item, -1);
                }
            }

            if (_iterationDepth > 0)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    _items[i] = null;
                }

                _holeCount = _items.Count;
                return;
            }

            _items.Clear();
            _holeCount = 0;
        }

        /// <summary>
        /// 제자리에서 등록된 항목마다 action(항목, arg)을 부릅니다. 할당이 없습니다(정적 람다와 값 타입 arg 일 때).
        /// 순회 중 해제된 항목은 건너뛰고, 순회 중 등록된 항목은 이번 순회에서 부르지 않습니다.
        /// </summary>
        /// <param name="onError">항목이 던진 예외를 받습니다. null 이면 Log.Error 로 남깁니다.</param>
        public void ForEach<TArg>(Action<T, TArg> action, TArg arg, Action<T, Exception> onError = null)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            _iterationDepth++;
            try
            {
                int count = _items.Count;
                for (int i = 0; i < count && i < _items.Count; i++)
                {
                    T item = _items[i];
                    if (item == null)
                    {
                        continue;
                    }

                    try
                    {
                        action(item, arg);
                    }
                    catch (Exception exception)
                    {
                        ReportError(onError, item, exception);
                    }
                }
            }
            finally
            {
                _iterationDepth--;
            }

            if (_iterationDepth == 0 && _holeCount > 0)
            {
                Compact();
            }
        }

        /// <summary>
        /// 지금 목록을 버퍼에 복사한 뒤 항목마다 action(항목, arg)을 부릅니다. 항목이 알림 안에서 다른 항목을 등록·해제해도 이번 순회는 복사본으로 끝납니다.
        /// 다 돈 뒤 버퍼를 비워 항목을 붙잡지 않습니다. 순회 안에서 다시 스냅샷 순회를 부르면 그 순회는 새 배열을 씁니다.
        /// </summary>
        /// <param name="onError">항목이 던진 예외를 받습니다. null 이면 Log.Error 로 남깁니다.</param>
        public void ForEachSnapshot<TArg>(Action<T, TArg> action, TArg arg, Action<T, Exception> onError = null)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            int count = _items.Count;
            if (count == 0)
            {
                return;
            }

            T[] buffer;
            if (_snapshotDepth > 0)
            {
                buffer = new T[count];
            }
            else
            {
                if (_buffer.Length < count)
                {
                    _buffer = new T[Math.Max(count, _buffer.Length * 2)];
                }

                buffer = _buffer;
            }

            _items.CopyTo(buffer);
            _snapshotDepth++;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    T item = buffer[i];
                    if (item == null)
                    {
                        continue;
                    }

                    try
                    {
                        action(item, arg);
                    }
                    catch (Exception exception)
                    {
                        ReportError(onError, item, exception);
                    }
                }
            }
            finally
            {
                _snapshotDepth--;
                Array.Clear(buffer, 0, count);
            }
        }

        #endregion

        #region Private Helpers

        //== 비운 자리를 지우고 남은 항목의 번호를 다시 매깁니다.
        private void Compact()
        {
            int write = 0;
            for (int read = 0; read < _items.Count; read++)
            {
                T item = _items[read];
                if (item == null)
                {
                    continue;
                }

                if (write != read)
                {
                    _items[write] = item;
                    _setIndex(item, write);
                }

                write++;
            }

            _items.RemoveRange(write, _items.Count - write);
            _holeCount = 0;
        }

        private static void ReportError(Action<T, Exception> onError, T item, Exception exception)
        {
            if (onError != null)
            {
                onError(item, exception);
                return;
            }

            Log.Error($"[IndexedRegistry<{typeof(T).Name}>] 항목 처리 중 예외 발생: {exception}");
        }

        #endregion
    }
}
