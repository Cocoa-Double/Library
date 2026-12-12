using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Event
{
    /// <summary>
    /// 타입 기반 이벤트 버스. 메시지 타입 자체가 채널 키 역할을 한다.
    /// 인스턴스로 만들어 쓸 수 있고, 별도 분리가 필요 없으면 정적 Default를 쓴다.
    /// </summary>
    /// <remarks>
    /// 채널을 문자열이나 enum이 아니라 타입으로 잡았기 때문에 발행과 구독의 시그니처가 컴파일 타임에 검증된다.
    /// 다만 채널은 정적 타입으로 결정되므로, 파생 타입 인스턴스를 기반 타입 변수에 담아 발행하면 기반 타입 구독자만 호출된다.
    /// </remarks>
    public class EventBus
    {
        #region Nested Types

        //== 구독 한 건. 발행 경로에서 배열에 인라인으로 담기도록 구조체로 둔다.
        internal readonly struct Subscription
        {
            public readonly Delegate Handler;
            public readonly int Priority;

            //== 발급 순서이자 토큰 식별자. 같은 우선순위 안에서 등록 순서를 보장하는 데 쓴다.
            public readonly long Id;

            public Subscription(Delegate handler, int priority, long id)
            {
                Handler = handler;
                Priority = priority;
                Id = id;
            }
        }

        //== 이벤트 타입 하나의 구독 목록.
        //== 변경은 _lock 안에서 가변 리스트에 하고, 발행은 그 리스트를 복사해 둔 스냅샷 배열만 읽는다.
        //== 스냅샷은 변경 시 버리고 다음 발행에서 한 번만 다시 만든다. 구독이 몰려도 구독마다 배열을 새로 만들지 않는다.
        internal sealed class Channel
        {
            //== 우선순위 순으로 정렬된 구독. _lock 안에서만 읽고 쓴다.
            public readonly List<Subscription> Items = new List<Subscription>();

            //== 발행 경로가 읽는 스냅샷. 한 번 만든 배열은 수정하지 않는다. null 이면 다시 만들어야 한다.
            public volatile Subscription[] Snapshot = Array.Empty<Subscription>();
        }

        /// <summary>
        /// 구독 한 건을 가리키는 해제용 토큰. Dispose하면 구독이 풀린다.
        /// 여러 번 호출해도 안전하다.
        /// </summary>
        public sealed class SubscriptionToken : IDisposable
        {
            private EventBus _bus;
            private Channel _channel;
            private readonly long _subscriptionId;

            internal SubscriptionToken(EventBus bus, Channel channel, long subscriptionId)
            {
                _bus = bus;
                _channel = channel;
                _subscriptionId = subscriptionId;
            }

            /// <summary>이미 해제되었는지 여부.</summary>
            public bool IsDisposed
            {
                get { return _bus == null; }
            }

            public void Dispose()
            {
                //== 여러 스레드가 동시에 Dispose 해도 해제는 한 번만 일어나도록 버스 참조를 원자적으로 가져가며 끊는다.
                //== 버스 참조를 끊어 토큰이 버스를 붙잡고 있지 않게도 한다.
                EventBus bus = Interlocked.Exchange(ref _bus, null);
                if (bus == null)
                {
                    return;
                }

                Channel channel = _channel;
                _channel = null;

                bus.RemoveSubscription(channel, _subscriptionId);
            }
        }

        #endregion

        #region Static

        /// <summary>
        /// 라이브러리가 제공하는 공용 인스턴스. 버스를 따로 나눌 이유가 없을 때 쓴다.
        /// </summary>
        public static EventBus Default { get; } = new EventBus();

        #endregion

        #region Fields

        //== 이벤트 타입 -> 채널.
        //== 사전 자체도 copy-on-write 로 다룬다. 채널이 처음 생길 때만 새 사전으로 교체하고, 한 번 내놓은 사전은 수정하지 않는다.
        //== 그래서 발행 경로는 락 없이 읽어도 안전하다. 채널은 구독이 모두 빠져도 지우지 않고 빈 채로 재사용한다.
        private volatile Dictionary<Type, Channel> _channelsByEventType = new Dictionary<Type, Channel>();

        private readonly object _lock = new object();

        //== 마지막으로 발급한 구독 ID. 항상 증가한다.
        private long _lastSubscriptionId;

        #endregion

        #region Properties

        /// <summary>구독자가 하나라도 있는 이벤트 타입의 수.</summary>
        public int SubscribedTypeCount
        {
            get
            {
                lock (_lock)
                {
                    int count = 0;
                    foreach (Channel channel in _channelsByEventType.Values)
                    {
                        if (channel.Items.Count > 0)
                        {
                            count++;
                        }
                    }

                    return count;
                }
            }
        }

        #endregion

        #region Subscribe

        /// <summary>
        /// 이벤트 타입에 핸들러를 등록한다.
        /// 반환된 토큰을 Dispose하거나 Unsubscribe를 호출해 해제한다.
        /// </summary>
        /// <typeparam name="T">구독할 이벤트 타입.</typeparam>
        /// <param name="handler">이벤트가 발행되면 호출할 핸들러.</param>
        /// <param name="priority">클수록 먼저 호출된다. 같으면 등록 순서를 따른다.</param>
        /// <returns>구독을 해제할 수 있는 토큰.</returns>
        public SubscriptionToken Subscribe<T>(Action<T> handler, int priority = 0)
        {
            //== 구독이 조용히 실패하면 이벤트가 오지 않는 원인을 추적하기 어렵다. 계약 위반이므로 즉시 던진다.
            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            Type eventType = typeof(T);

            lock (_lock)
            {
                long id = ++_lastSubscriptionId;
                Subscription subscription = new Subscription(handler, priority, id);

                Channel channel = GetOrCreateChannel(eventType);
                InsertSorted(channel.Items, subscription);
                channel.Snapshot = null;

                return new SubscriptionToken(this, channel, id);
            }
        }

        /// <summary>
        /// GameObject의 수명에 묶인 구독. owner가 파괴되면 자동으로 해제된다.
        /// 토큰을 따로 들고 있다가 Dispose할 필요가 없다.
        /// </summary>
        /// <param name="owner">구독 수명을 맞출 대상.</param>
        /// <param name="handler">이벤트가 발행되면 호출할 핸들러.</param>
        /// <param name="priority">클수록 먼저 호출된다. 같으면 등록 순서를 따른다.</param>
        public SubscriptionToken SubscribeFor<T>(MonoBehaviour owner, Action<T> handler, int priority = 0)
        {
            if (owner == null)
            {
                throw new ArgumentNullException(nameof(owner));
            }

            SubscriptionToken token = Subscribe(handler, priority);
            GetOrCreateBinder(owner.gameObject).Bind(token);

            return token;
        }

        #endregion

        #region Unsubscribe

        /// <summary>
        /// 핸들러 참조로 구독을 해제한다. 토큰을 들고 있다면 그쪽이 더 빠르고 정확하다.
        /// 같은 핸들러가 여러 번 등록되어 있으면 가장 먼저 등록된 하나만 제거한다.
        /// </summary>
        /// <returns>제거된 구독이 있었는지 여부.</returns>
        public bool Unsubscribe<T>(Action<T> handler)
        {
            if (handler == null)
            {
                return false;
            }

            Type eventType = typeof(T);

            lock (_lock)
            {
                if (!_channelsByEventType.TryGetValue(eventType, out Channel channel))
                {
                    return false;
                }

                List<Subscription> items = channel.Items;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Handler.Equals(handler))
                    {
                        items.RemoveAt(i);
                        channel.Snapshot = null;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>해당 이벤트 타입의 구독을 전부 해제한다.</summary>
        public void UnsubscribeAll<T>()
        {
            Type eventType = typeof(T);

            lock (_lock)
            {
                if (_channelsByEventType.TryGetValue(eventType, out Channel channel))
                {
                    ClearChannel(channel);
                }
            }
        }

        /// <summary>모든 이벤트 타입의 구독을 전부 해제한다.</summary>
        public void Clear()
        {
            lock (_lock)
            {
                foreach (Channel channel in _channelsByEventType.Values)
                {
                    ClearChannel(channel);
                }
            }
        }

        #endregion

        #region Publish

        /// <summary>
        /// 이벤트를 발행한다. 등록된 핸들러가 우선순위 순으로 호출된다.
        /// 한 핸들러가 예외를 던져도 나머지 핸들러는 그대로 호출된다.
        /// 발행 도중에 추가되거나 해제된 구독은 다음 발행부터 반영된다.
        /// </summary>
        public void Publish<T>(T message)
        {
            Type eventType = typeof(T);

            //== 사전과 스냅샷 배열은 교체만 되고 수정되지 않으므로 락 없이 참조만 꺼내면 된다. 발행마다 복사본을 뜨지 않는다.
            if (!_channelsByEventType.TryGetValue(eventType, out Channel channel))
            {
                return;
            }

            Subscription[] handlers = channel.Snapshot;
            if (handlers == null)
            {
                handlers = RebuildSnapshot(channel);
            }

            //== 핸들러 호출은 락 밖에서. 핸들러가 다시 버스를 건드려도 교착에 빠지지 않는다.
            for (int i = 0; i < handlers.Length; i++)
            {
                try
                {
                    ((Action<T>)handlers[i].Handler).Invoke(message);
                }
                catch (Exception e)
                {
                    Log.Error($"[EventBus] {eventType.Name} 핸들러에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        #endregion

        #region Queries

        /// <summary>해당 이벤트 타입에 등록된 핸들러 수.</summary>
        public int GetSubscriberCount<T>()
        {
            Type eventType = typeof(T);

            lock (_lock)
            {
                if (!_channelsByEventType.TryGetValue(eventType, out Channel channel))
                {
                    return 0;
                }

                return channel.Items.Count;
            }
        }

        /// <summary>해당 이벤트 타입에 구독자가 있는지 여부.</summary>
        public bool HasSubscribers<T>()
        {
            return GetSubscriberCount<T>() > 0;
        }

        #endregion

        #region Private Helpers

        //== 호출 시점에 이미 _lock 을 잡고 있어야 한다.
        private Channel GetOrCreateChannel(Type eventType)
        {
            Dictionary<Type, Channel> current = _channelsByEventType;
            if (current.TryGetValue(eventType, out Channel channel))
            {
                return channel;
            }

            //== 발행 경로가 락 없이 읽고 있을 수 있으므로 기존 사전은 건드리지 않고 복사본에 추가한 뒤 교체한다.
            //== 이벤트 타입마다 한 번만 일어나는 일이라 복사 비용은 문제되지 않는다.
            Dictionary<Type, Channel> next = new Dictionary<Type, Channel>(current);
            channel = new Channel();
            next.Add(eventType, channel);
            _channelsByEventType = next;

            return channel;
        }

        //== 정렬된 자리에 끼워 넣는다. ID가 항상 증가하므로 같은 우선순위끼리는 등록 순서가 유지된다.
        //== 대부분 같은 우선순위로 등록되어 끝에 붙으므로 뒤에서부터 자리를 찾는다.
        private static void InsertSorted(List<Subscription> items, Subscription target)
        {
            int index = items.Count;
            while (index > 0 && ShouldPlaceBefore(target, items[index - 1]))
            {
                index--;
            }

            items.Insert(index, target);
        }

        private static bool ShouldPlaceBefore(Subscription target, Subscription current)
        {
            if (target.Priority != current.Priority)
            {
                return target.Priority > current.Priority;
            }

            return target.Id < current.Id;
        }

        //== 호출 시점에 이미 _lock 을 잡고 있어야 한다.
        private static void ClearChannel(Channel channel)
        {
            if (channel.Items.Count == 0)
            {
                return;
            }

            channel.Items.Clear();
            channel.Snapshot = null;
        }

        //== 스냅샷이 버려진 뒤 첫 발행에서 한 번만 새로 만든다.
        private Subscription[] RebuildSnapshot(Channel channel)
        {
            lock (_lock)
            {
                //== 다른 스레드가 먼저 만들었을 수 있다.
                Subscription[] snapshot = channel.Snapshot;
                if (snapshot != null)
                {
                    return snapshot;
                }

                List<Subscription> items = channel.Items;
                snapshot = items.Count > 0 ? items.ToArray() : Array.Empty<Subscription>();
                channel.Snapshot = snapshot;

                return snapshot;
            }
        }

        private void RemoveSubscription(Channel channel, long subscriptionId)
        {
            lock (_lock)
            {
                List<Subscription> items = channel.Items;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Id == subscriptionId)
                    {
                        items.RemoveAt(i);
                        channel.Snapshot = null;
                        return;
                    }
                }
            }
        }

        private static EventSubscriptionBinder GetOrCreateBinder(GameObject owner)
        {
            if (owner.TryGetComponent(out EventSubscriptionBinder binder))
            {
                return binder;
            }

            binder = owner.AddComponent<EventSubscriptionBinder>();
            binder.hideFlags = HideFlags.HideInInspector;

            return binder;
        }

        #endregion
    }
}
