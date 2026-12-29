using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;

using Cocoa.Lib.Reddot;

namespace Cocoa.Lib.Editor.Reddot
{
    /// <summary>
    /// 레드닷 에디터 도구가 함께 쓰는 목록 찾기, 관계 계산, 플레이 중 다시 그리기입니다.
    /// </summary>
    [InitializeOnLoad]
    internal static class ReddotEditorUtility
    {
        #region Static Fields

        private static ReddotRegistry _registry;
        private static bool _isSearched;
        private static bool _isRepaintQueued;
        private static double _lastRepaintTime;
        private static readonly EditorApplication.CallbackFunction _repaintWhenDue = RepaintWhenDue;

        #endregion

        #region Constants

        //== 게임이 매 프레임 개수를 바꿔도 모든 창을 초당 10 번까지만 다시 그립니다(디버거 창과 같은 간격).
        private const double RepaintInterval = 0.1d;

        #endregion

        #region Initialization

        //== 플레이 중 레드닷 개수가 바뀌면 인스펙터를 다시 그립니다. 인스펙터는 입력이 있을 때만 다시 그려 숫자가 멈춰 보이기 때문입니다.
        //== 매니저는 플레이를 시작할 때 구독을 비우므로, 시작이 끝난 뒤(EnteredPlayMode)에 구독합니다.
        static ReddotEditorUtility()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                ReddotManager.Changed -= OnReddotChanged;
                ReddotManager.Changed += OnReddotChanged;

                //== 구독하기 전, 첫 씬이 시작되며 바뀐 개수도 보이도록 한 번 다시 그립니다.
                OnReddotChanged(null, 0);
            }
            else if (change == PlayModeStateChange.ExitingPlayMode)
            {
                ReddotManager.Changed -= OnReddotChanged;
            }
        }

        private static void OnReddotChanged(string key, int count)
        {
            //== 여러 레드닷이 바뀌어도 한 번만, 마지막으로 다시 그린 뒤 RepaintInterval 이 지난 다음 에디터 틱에 다시 그립니다.
            if (_isRepaintQueued)
            {
                return;
            }

            _isRepaintQueued = true;
            EditorApplication.update += _repaintWhenDue;
        }

        private static void RepaintWhenDue()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - _lastRepaintTime < RepaintInterval)
            {
                return;
            }

            EditorApplication.update -= _repaintWhenDue;
            _isRepaintQueued = false;
            _lastRepaintTime = now;
            InternalEditorUtility.RepaintAllViews();
        }

        #endregion

        #region Public API

        /// <summary>
        /// 쓸 레드닷 목록. 플레이 중이면 매니저가 읽은 목록, 아니면 Resources/ReddotRegistry 를 먼저, 없으면 프로젝트의 첫 번째 목록. 없으면 null.
        /// </summary>
        public static ReddotRegistry FindRegistry()
        {
            if (EditorApplication.isPlaying && ReddotManager.Registry != null)
            {
                return ReddotManager.Registry;
            }

            if (_registry != null)
            {
                return _registry;
            }

            //== 없는 목록을 매번 찾지 않도록 한 번 찾고 나면 에셋이 바뀔 때까지 기억합니다.
            if (_isSearched)
            {
                return null;
            }

            _isSearched = true;
            string[] guids = AssetDatabase.FindAssets("t:" + nameof(ReddotRegistry));
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                ReddotRegistry registry = AssetDatabase.LoadAssetAtPath<ReddotRegistry>(path);
                if (registry == null)
                {
                    continue;
                }

                if (_registry == null || (path.Contains("/Resources/") && registry.name == ReddotRegistry.ResourcesName))
                {
                    _registry = registry;
                }
            }

            return _registry;
        }

        /// <summary>목록의 키를 정렬해 돌려줍니다. 부모로만 적힌 키도 넣습니다.</summary>
        public static List<string> CollectKeys(ReddotRegistry registry)
        {
            SortedSet<string> keys = new SortedSet<string>(StringComparer.Ordinal);
            if (registry != null)
            {
                foreach (ReddotRegistry.Entry entry in registry.Entries)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.key))
                    {
                        continue;
                    }

                    keys.Add(entry.key);
                    if (entry.parents == null)
                    {
                        continue;
                    }

                    foreach (string parent in entry.parents)
                    {
                        if (!string.IsNullOrEmpty(parent))
                        {
                            keys.Add(parent);
                        }
                    }
                }
            }

            return new List<string>(keys);
        }

        /// <summary>목록에서 부모 → 자식 관계를 만듭니다. roots 에는 부모가 없는 키가 들어갑니다.</summary>
        public static Dictionary<string, List<string>> BuildChildren(ReddotRegistry registry, List<string> roots)
        {
            Dictionary<string, List<string>> children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            HashSet<string> hasParent = new HashSet<string>(StringComparer.Ordinal);
            List<string> keys = CollectKeys(registry);
            foreach (string key in keys)
            {
                children[key] = new List<string>();
            }

            if (registry != null)
            {
                foreach (ReddotRegistry.Entry entry in registry.Entries)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.key) || entry.parents == null)
                    {
                        continue;
                    }

                    foreach (string parent in entry.parents)
                    {
                        if (string.IsNullOrEmpty(parent) || children[parent].Contains(entry.key))
                        {
                            continue;
                        }

                        children[parent].Add(entry.key);
                        hasParent.Add(entry.key);
                    }
                }
            }

            foreach (List<string> list in children.Values)
            {
                list.Sort(StringComparer.Ordinal);
            }

            if (roots != null)
            {
                roots.Clear();
                HashSet<string> reached = new HashSet<string>(StringComparer.Ordinal);
                foreach (string key in keys)
                {
                    if (!hasParent.Contains(key))
                    {
                        roots.Add(key);
                        MarkReached(key, children, reached);
                    }
                }

                //== 순환에만 걸린 키는 부모가 있어 맨 위로 잡히지 않으므로, 어디서도 닿지 않는 키를 맨 위로 더해 트리에서 사라지지 않게 합니다.
                foreach (string key in keys)
                {
                    if (!reached.Contains(key))
                    {
                        roots.Add(key);
                        MarkReached(key, children, reached);
                    }
                }
            }

            return children;
        }

        private static void MarkReached(string key, Dictionary<string, List<string>> children, HashSet<string> reached)
        {
            if (!reached.Add(key))
            {
                return;
            }

            foreach (string child in children[key])
            {
                MarkReached(child, children, reached);
            }
        }

        /// <summary>캐시를 비웁니다. 목록 에셋이 새로 생기거나 지워졌을 때 불립니다.</summary>
        public static void Invalidate()
        {
            _registry = null;
            _isSearched = false;
        }

        #endregion

        #region Nested Types

        //== 목록 에셋이 새로 생기거나 지워지거나 옮겨지면 캐시를 비웁니다.
        internal sealed class RegistryPostprocessor : AssetPostprocessor
        {
            private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                if (imported.Length > 0 || deleted.Length > 0 || moved.Length > 0)
                {
                    Invalidate();
                }
            }
        }

        #endregion
    }
}
