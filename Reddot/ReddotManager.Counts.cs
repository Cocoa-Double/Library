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
        #region Private Helpers - Count

        private static void OnCore(string key, string baseKeyHint)
        {
            if (!BeginWrite())
            {
                return;
            }

            Node node = GetOrCreate(key, true, baseKeyHint);
            if (node != null)
            {
                ApplySelfCount(node, Math.Max(node.SelfCount, 1));
            }
        }

        private static void SetCountCore(string key, string baseKeyHint, int count)
        {
            if (!BeginWrite())
            {
                return;
            }

            Node node = GetOrCreate(key, true, baseKeyHint);
            if (node == null)
            {
                return;
            }

            WarnIfOnlyChildren(node, count);
            ApplySelfCount(node, Math.Max(0, count));
        }

        //== 자기 개수를 바꾸고, 그 차이를 자신과 겹치지 않는 모든 조상에 한 번씩 더합니다.
        private static void ApplySelfCount(Node node, int count)
        {
            int delta = count - node.SelfCount;
            if (delta == 0)
            {
                //== Off 로 처음 만들어진 ID 레드닷처럼 바뀐 것이 없어도 남길 필요가 없으면 지웁니다.
                TryRelease(node);
                return;
            }

            node.SelfCount = count;
            node.Count += delta;

            //== 조상 목록 캐시는 만든 뒤 고치지 않고 관계가 바뀌면 새로 만들므로, 알림 도중 관계가 바뀌어도 이번 전파는 지금 목록으로 끝납니다.
            List<Node> ancestors = GetAncestors(node);
            for (int i = 0; i < ancestors.Count; i++)
            {
                ancestors[i].Count += delta;
            }

            //== 묶음 중이면 구독자를 부르지 않고 표시만 해 둡니다. 구독자가 불리지 않으므로 이전 합계(지금 합계 - delta)가 그대로 맞습니다.
            if (IsBatching)
            {
                MarkDirty(node, node.Count - delta);
                for (int i = 0; i < ancestors.Count; i++)
                {
                    MarkDirty(ancestors[i], ancestors[i].Count - delta);
                }
            }
            else
            {
                Notify(node);
                for (int i = 0; i < ancestors.Count; i++)
                {
                    Notify(ancestors[i]);
                }
            }

            TryRelease(node);
        }

        //== 자기 개수를 한꺼번에 0 으로 만들고, 각 레드닷의 자기 개수를 그 조상들에서만 빼 합계를 맞춥니다.
        //== 전체를 다시 세지 않으므로 지울 레드닷과 그 조상만큼만 일합니다. 바뀐 레드닷마다 알림은 한 번만 갑니다.
        private static void ClearNodes(List<Node> targets)
        {
            List<Node> touched = RentNodeList();
            try
            {
                //== 이 단계는 구독자를 부르지 않으므로 끼어드는 변경 없이 이전 합계를 정확히 적어 둡니다.
                int stamp = NextStamp();
                for (int i = 0; i < targets.Count; i++)
                {
                    Node target = targets[i];
                    int selfCount = target.SelfCount;
                    if (selfCount == 0)
                    {
                        continue;
                    }

                    target.SelfCount = 0;
                    Touch(target, stamp, touched);
                    target.Count -= selfCount;

                    List<Node> ancestors = GetAncestors(target);
                    for (int a = 0; a < ancestors.Count; a++)
                    {
                        Touch(ancestors[a], stamp, touched);
                        ancestors[a].Count -= selfCount;
                    }
                }

                if (touched.Count == 0)
                {
                    return;
                }

                //== 더하고 빼서 제자리로 돌아온 레드닷은 알리지 않습니다. 알림 전에 걸러 두어야 알림 도중의 변경에 판단이 흔들리지 않습니다.
                int write = 0;
                for (int i = 0; i < touched.Count; i++)
                {
                    if (touched[i].Count != touched[i].PrevCount)
                    {
                        touched[write++] = touched[i];
                    }
                }

                touched.RemoveRange(write, touched.Count - write);
                NotifyChanged(touched);

                for (int i = 0; i < targets.Count; i++)
                {
                    TryRelease(targets[i]);
                }
            }
            finally
            {
                ReturnNodeList(touched);
            }
        }

        private static void Touch(Node node, int stamp, List<Node> touched)
        {
            if (node.TouchStamp == stamp)
            {
                return;
            }

            node.TouchStamp = stamp;
            node.PrevCount = node.Count;
            touched.Add(node);
        }

        //== 합계가 바뀐 레드닷들을 알립니다. 묶음 중이면 표시만 해 둡니다. 호출 전 각 레드닷의 PrevCount 에 이전 합계가 있어야 합니다.
        private static void NotifyChanged(List<Node> changed)
        {
            if (IsBatching)
            {
                for (int i = 0; i < changed.Count; i++)
                {
                    MarkDirty(changed[i], changed[i].PrevCount);
                }

                return;
            }

            for (int i = 0; i < changed.Count; i++)
            {
                Notify(changed[i]);
            }
        }

        //== 꺼져 있고 보는 컴포넌트도 없는 ID 레드닷은 지웁니다. 스크롤로 지나간 아이템 ID 가 계속 쌓이지 않게 합니다.
        private static void TryRelease(Node node)
        {
            if (node.SelfCount != 0 || node.Children.Count != 0 || node.Key.IndexOf(IdSeparator) <= 0 || _subscribersByKey.ContainsKey(node.Key))
            {
                return;
            }

            //== Link 나 목록으로 기본 키 말고 다른 부모가 붙은 레드닷은, 다시 만들 때 그 관계를 잃지 않도록 남겨 둡니다.
            if (node.Parents.Count > 1 || (_registry != null && _registry.Find(node.Key) != null))
            {
                return;
            }

            if (!_nodeByKey.TryGetValue(node.Key, out Node current) || current != node)
            {
                return;
            }

            //== 자식이 없는 레드닷이라 다른 레드닷의 조상 목록에는 들어 있지 않아 캐시를 비울 필요가 없습니다.
            for (int i = 0; i < node.Parents.Count; i++)
            {
                node.Parents[i].Children.Remove(node);
            }

            node.Parents.Clear();
            _nodeByKey.Remove(node.Key);
        }

        private static List<Node> RentNodeList()
        {
            return _nodeListPool.Count > 0 ? _nodeListPool.Pop() : new List<Node>();
        }

        private static void ReturnNodeList(List<Node> list)
        {
            list.Clear();
            if (_nodeListPool.Count < MaxPooledListCount)
            {
                _nodeListPool.Push(list);
            }
        }

        #endregion
    }
}
