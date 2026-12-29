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
        #region Private Helpers - Structure

        private static void EnsureInitialized()
        {
            if (_isInitialized)
            {
                return;
            }

            //== 다른 스레드에서 Resources.Load 가 실패해도 다음에 메인 스레드에서 다시 읽도록, 읽은 뒤에 표시합니다.
            ReddotRegistry registry = Resources.Load<ReddotRegistry>(ReddotRegistry.ResourcesName);
            _isInitialized = true;
            if (registry != null)
            {
                Initialize(registry);
            }
        }

        //== 쓰기 전에 목록을 읽고, 메인 스레드가 아니면 거부합니다. 서버 콜백이 다른 스레드에서 오면 내부 상태와 화면이 어긋나기 때문입니다.
        private static bool BeginWrite()
        {
            if (!IsMainThread())
            {
                Log.Error("[ReddotManager] 메인 스레드가 아닌 곳에서 불렸습니다. 서버 콜백이라면 메인 스레드로 넘긴 뒤 부르세요(UniTask.SwitchToMainThread 등).");
                return false;
            }

            EnsureInitialized();
            return true;
        }

        private static bool IsMainThread()
        {
            return _mainThreadId == 0 || Thread.CurrentThread.ManagedThreadId == _mainThreadId;
        }

        //== 정수 ID 경로에서 기본 키를 그대로 넘겨, 새 ID 레드닷을 만들 때 Substring 으로 다시 잘라내지 않게 합니다.
        //== 키에 이미 구분 기호가 있으면 기본 키가 첫 구분 기호 앞부분이라 넘기지 않습니다.
        private static string GetBaseKeyHint(string key)
        {
            return !string.IsNullOrEmpty(key) && key.IndexOf(IdSeparator) < 0 ? key : null;
        }

        //== baseKeyHint 는 key 의 첫 구분 기호 앞부분과 같을 때만 넘깁니다. null 이면 key 에서 잘라냅니다.
        private static Node GetOrCreate(string key, bool warnIfUnknown, string baseKeyHint)
        {
            if (string.IsNullOrEmpty(key))
            {
                Log.Warning("[ReddotManager] 빈 키는 쓸 수 없습니다.");
                return null;
            }

            if (_nodeByKey.TryGetValue(key, out Node node))
            {
                return node;
            }

            node = new Node(key);
            _nodeByKey.Add(key, node);

            //== "NewItem#22" 는 NewItem 의 자식입니다.
            int separator = key.IndexOf(IdSeparator);
            if (separator > 0)
            {
                Node baseNode = GetOrCreate(baseKeyHint ?? key.Substring(0, separator), warnIfUnknown, null);

                //== 새 ID 레드닷은 자식이 없어 다른 레드닷의 조상 목록이 바뀌지 않으므로 전체 캐시를 비우지 않습니다.
                node.Parents.Add(baseNode);
                baseNode.Children.Add(node);
            }
            else if (warnIfUnknown)
            {
                WarnIfUnknown(key);
            }

            return node;
        }

        //== 새로 이었으면 true.
        private static bool LinkCore(Node child, string parentKey)
        {
            if (child == null || string.IsNullOrEmpty(parentKey))
            {
                return false;
            }

            Node parent = GetOrCreate(parentKey, false, null);
            if (parent == null || child.Parents.Contains(parent))
            {
                return false;
            }

            //== 부모가 이미 자식의 아래에 있으면 순환이라 개수가 끝없이 오르므로 거부합니다.
            if (parent == child || IsDescendant(child, parent))
            {
                Log.Error($"[ReddotManager] '{child.Key}' → '{parent.Key}' 를 이으면 순환이 생겨 무시합니다.");
                return false;
            }

            AddEdge(child, parent);
            return true;
        }

        private static void AddEdge(Node child, Node parent)
        {
            child.Parents.Add(parent);
            parent.Children.Add(child);
            InvalidateAncestors();
        }

        //== 작업마다 새 표시 번호를 냅니다. 0 은 아직 표시된 적 없는 레드닷의 값이라 건너뜁니다.
        private static int NextStamp()
        {
            unchecked
            {
                _stamp++;
                if (_stamp == 0)
                {
                    _stamp = 1;
                }
            }

            return _stamp;
        }

        //== root 자신을 포함해 아래에 target 이 있는지. 찾는 즉시 멈춥니다.
        private static bool IsDescendant(Node root, Node target)
        {
            return ContainsDescendant(root, target, NextStamp());
        }

        private static bool ContainsDescendant(Node node, Node target, int stamp)
        {
            if (node.VisitStamp == stamp)
            {
                return false;
            }

            node.VisitStamp = stamp;
            if (node == target)
            {
                return true;
            }

            for (int i = 0; i < node.Children.Count; i++)
            {
                if (ContainsDescendant(node.Children[i], target, stamp))
                {
                    return true;
                }
            }

            return false;
        }

        private static void CollectDescendants(Node node, int stamp, List<Node> result)
        {
            if (node.VisitStamp == stamp)
            {
                return;
            }

            node.VisitStamp = stamp;
            result.Add(node);
            for (int i = 0; i < node.Children.Count; i++)
            {
                CollectDescendants(node.Children[i], stamp, result);
            }
        }

        private static List<Node> GetAncestors(Node node)
        {
            if (node.Ancestors != null && node.AncestorsVersion == _topologyVersion)
            {
                return node.Ancestors;
            }

            List<Node> ancestors;
            if (node.Parents.Count == 1)
            {
                //== 부모가 하나면 조상은 부모와 부모의 조상입니다. 순환이 없어 부모의 조상에는 부모 자신이 없고, 깊이 우선으로 모은 순서도 같습니다.
                //== ID 레드닷이 대부분 이 경우라, 새 ID 레드닷마다 HashSet 과 Stack 을 만들지 않고 목록 하나만 만듭니다.
                Node parent = node.Parents[0];
                List<Node> parentAncestors = GetAncestors(parent);
                ancestors = new List<Node>(parentAncestors.Count + 1);
                ancestors.Add(parent);
                ancestors.AddRange(parentAncestors);
            }
            else
            {
                ancestors = new List<Node>();
                int stamp = NextStamp();
                Stack<Node> stack = _ancestorStack;
                stack.Clear();
                for (int i = 0; i < node.Parents.Count; i++)
                {
                    stack.Push(node.Parents[i]);
                }

                while (stack.Count > 0)
                {
                    Node current = stack.Pop();
                    if (current.VisitStamp == stamp)
                    {
                        continue;
                    }

                    current.VisitStamp = stamp;
                    ancestors.Add(current);
                    for (int i = 0; i < current.Parents.Count; i++)
                    {
                        stack.Push(current.Parents[i]);
                    }
                }
            }

            node.Ancestors = ancestors;
            node.AncestorsVersion = _topologyVersion;
            return ancestors;
        }

        //== 레드닷마다 캐시를 비우지 않고 버전만 올립니다. Initialize 가 관계마다 부르므로 레드닷 수에 비례하는 일을 하지 않게 합니다.
        private static void InvalidateAncestors()
        {
            unchecked
            {
                _topologyVersion++;
            }
        }

        //== 관계가 바뀌면 합계를 처음부터 다시 셉니다. 관계는 자주 바뀌지 않아 단순하게 둡니다.
        private static void Recalculate()
        {
            List<Node> changed = RentNodeList();
            try
            {
                foreach (Node node in _nodeByKey.Values)
                {
                    node.PrevCount = node.Count;
                    node.Count = node.SelfCount;
                }

                foreach (Node node in _nodeByKey.Values)
                {
                    if (node.SelfCount == 0)
                    {
                        continue;
                    }

                    List<Node> ancestors = GetAncestors(node);
                    for (int i = 0; i < ancestors.Count; i++)
                    {
                        ancestors[i].Count += node.SelfCount;
                    }
                }

                //== 알림 중 구독자가 레드닷을 만들면 딕셔너리가 바뀌므로, 바뀐 것을 먼저 모은 뒤 알립니다.
                foreach (Node node in _nodeByKey.Values)
                {
                    if (node.Count != node.PrevCount)
                    {
                        changed.Add(node);
                    }
                }

                NotifyChanged(changed);
            }
            finally
            {
                ReturnNodeList(changed);
            }
        }

        #endregion
    }
}
