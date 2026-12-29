using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Reddot
{
    public static partial class ReddotManager
    {
        #region Private Helpers - Batch

        private static void MarkDirty(Node node, int previousCount)
        {
            if (node.IsDirty)
            {
                return;
            }

            node.IsDirty = true;
            node.DirtyStartCount = previousCount;
            _dirtyNodes.Add(node);
        }

        private static void EndBatch(int token)
        {
            if (token == 0)
            {
                return;
            }

            if (!IsMainThread())
            {
                Log.Error("[ReddotManager] 메인 스레드가 아닌 곳에서 묶음을 닫으려 했습니다. 묶음은 연 스레드(메인 스레드)에서 닫으세요.");
                return;
            }

            //== 이미 닫힌 범위를 다시 Dispose 했거나, 도메인 리로드를 끈 에디터에서 이전 플레이의 범위가 닫히는 경우는 무시합니다.
            int index = _openBatches.LastIndexOf(token);
            if (index < 0)
            {
                return;
            }

            //== 이 범위 뒤에 열린 범위가 아직 남아 있으면 Dispose 를 빠뜨린 것입니다. 남겨 두면 알림이 영영 나가지 않으므로 함께 닫습니다.
            int leakedCount = _openBatches.Count - index - 1;
            if (leakedCount > 0)
            {
                Log.Warning($"[ReddotManager] 닫히지 않은 안쪽 묶음 {leakedCount} 개를 바깥 묶음과 함께 닫습니다. BeginBatch 는 using 으로 감싸세요.");
            }

            _openBatches.RemoveRange(index, _openBatches.Count - index);
            if (_openBatches.Count == 0)
            {
                FlushDirty();
            }
        }

        private static void FlushDirty()
        {
            if (_dirtyNodes.Count == 0)
            {
                return;
            }

            //== 알림 도중 구독자가 새 묶음을 열고 닫으면 다시 이곳으로 들어오므로, 순회할 목록을 먼저 떼어 냅니다.
            List<Node> nodes = _dirtyNodes;
            _dirtyNodes = _spareDirtyNodes ?? new List<Node>();
            _spareDirtyNodes = null;

            try
            {
                //== 표시를 먼저 모두 지워 두어야, 알림 도중의 변경이 다시 표시되거나 바로 알려집니다.
                for (int i = 0; i < nodes.Count; i++)
                {
                    nodes[i].IsDirty = false;
                }

                for (int i = 0; i < nodes.Count; i++)
                {
                    Node node = nodes[i];
                    bool isForced = node.ForceNotify;
                    node.ForceNotify = false;
                    if (!isForced && node.Count == node.DirtyStartCount)
                    {
                        continue;
                    }

                    if (_nodeByKey.TryGetValue(node.Key, out Node current))
                    {
                        //== 지워졌다가 같은 키로 다시 만들어진 레드닷이면 옛 값을 보내지 않습니다. 새 레드닷은 바뀌었다면 따로 표시되어 있습니다.
                        if (current == node)
                        {
                            Notify(node);
                        }

                        continue;
                    }

                    //== 묶음 도중 꺼져서 지워진 ID 레드닷. 구독자는 없지만 디버거가 꺼진 값을 볼 수 있게 Changed 만 보냅니다.
                    RaiseChanged(node);
                }
            }
            finally
            {
                nodes.Clear();
                if (_spareDirtyNodes == null)
                {
                    _spareDirtyNodes = nodes;
                }
            }
        }

        #endregion

        #region Private Helpers - Notify

        private static void Notify(Node node)
        {
            //== 알림 도중 지워졌다가 같은 키로 다시 만들어진 레드닷이면, 옛 값을 새 구독자에게 보내지 않습니다.
            if (!_nodeByKey.TryGetValue(node.Key, out Node current) || current != node)
            {
                return;
            }

            if (_subscribersByKey.TryGetValue(node.Key, out SubscriberList subscribers))
            {
                _notifyDepth++;
                try
                {
                    //== 알림 도중에는 목록이 줄지 않고(풀린 자리는 null) 뒤에만 붙으므로, 시작할 때의 개수까지만 인덱스로 돌면 그때의 구독자를 빠짐없이 한 번씩 부릅니다.
                    List<Subscription> items = subscribers.Items;
                    int count = items.Count;
                    for (int i = 0; i < count; i++)
                    {
                        Subscription subscription = items[i];
                        if (subscription != null && subscription.IsActive)
                        {
                            InvokeSafely(subscription, node.Key, node.Count);
                        }
                    }
                }
                finally
                {
                    _notifyDepth--;
                    if (_notifyDepth == 0)
                    {
                        CompactPendingLists();
                    }
                }
            }

            RaiseChanged(node);
        }

        //== 캐시한 배열은 고치지 않고 구독이 바뀌면 새로 만드므로, 순회 도중 구독이 바뀌어도 이번 순회는 지금 배열로 끝납니다.
        private static void RaiseChanged(Node node)
        {
            Delegate[] list = SafeEvent.GetCachedInvocationList(_changed, ref _changedInvocationList);
            SafeEvent.Raise(list, node.Key, node.Count, "[ReddotManager]", nameof(Changed));
        }

        private static void InvokeSafely(Subscription subscription, string key, int count)
        {
            try
            {
                subscription.Invoke(count);
            }
            catch (Exception exception)
            {
                Log.Error($"[ReddotManager] '{key}' 구독자에서 예외 발생: {exception}");
            }
        }

        private static void Unsubscribe(string key, Subscription subscription)
        {
            if (!_subscribersByKey.TryGetValue(key, out SubscriberList subscribers))
            {
                return;
            }

            int index = subscribers.Items.IndexOf(subscription);
            if (index < 0)
            {
                return;
            }

            //== 알림 도중이면 자리를 비워 두기만 합니다. 빼면 순회 중인 인덱스가 밀려 남은 구독자를 건너뜁니다.
            if (_notifyDepth > 0)
            {
                subscribers.Items[index] = null;
                if (!subscribers.NeedsCompact)
                {
                    subscribers.NeedsCompact = true;
                    _pendingCompactLists.Add(subscribers);
                }
            }
            else
            {
                subscribers.Items.RemoveAt(index);
            }

            subscribers.ActiveCount--;
            if (subscribers.ActiveCount > 0)
            {
                return;
            }

            //== 순회 중인 알림은 목록 자체를 붙잡고 있으므로 딕셔너리에서는 바로 빼도 됩니다. 같은 키로 다시 구독하면 새 목록을 씁니다.
            _subscribersByKey.Remove(key);

            //== 알림 도중에는 아직 순회 중일 수 있어 풀에 돌려주지 않습니다.
            if (_notifyDepth == 0 && _subscriberListPool.Count < MaxPooledListCount)
            {
                subscribers.Items.Clear();
                _subscriberListPool.Push(subscribers);
            }

            if (_nodeByKey.TryGetValue(key, out Node node))
            {
                TryRelease(node);
            }
        }

        //== 알림 도중 비워 둔 자리를 당깁니다. 모든 알림이 끝난 뒤(깊이 0)에만 부릅니다.
        private static void CompactPendingLists()
        {
            for (int i = 0; i < _pendingCompactLists.Count; i++)
            {
                SubscriberList subscribers = _pendingCompactLists[i];
                subscribers.NeedsCompact = false;

                List<Subscription> items = subscribers.Items;
                int write = 0;
                for (int read = 0; read < items.Count; read++)
                {
                    if (items[read] != null)
                    {
                        items[write++] = items[read];
                    }
                }

                items.RemoveRange(write, items.Count - write);
            }

            _pendingCompactLists.Clear();
        }

        #endregion

        #region Private Helpers - Warnings

        //== 아래 레드닷 때문에 켜진 부모에 Subtract/Off 를 쓰면 아무 일도 없어 헷갈리므로 한 번 알려 줍니다.
        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private static void WarnIfOnlyChildren(Node node, int next)
        {
            if (node.SelfCount != 0 || next != 0 || node.Count == 0 || !_warnedKeys.Add("children:" + node.Key))
            {
                return;
            }

            Log.Warning($"[ReddotManager] '{node.Key}' 는 자기 개수가 0 이고 아래 레드닷 때문에 켜져 있어 줄어들지 않습니다. 묶음 전체를 끄려면 Clear 를 쓰세요.");
        }

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private static void WarnIfUnknown(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            int separator = key.IndexOf(IdSeparator);
            if (separator > 0)
            {
                key = key.Substring(0, separator);
            }

            if (_registry == null || _registry.Contains(key) || !_warnedKeys.Add(key))
            {
                return;
            }

            Log.Warning($"[ReddotManager] '{key}' 는 레드닷 목록({_registry.name})에 없어 부모로 올라가지 않습니다. 오타가 아닌지 확인하세요.");
        }

        #endregion
    }
}
