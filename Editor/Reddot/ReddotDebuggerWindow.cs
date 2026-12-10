using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Reddot;

namespace Cocoa.Lib.Editor.Reddot
{
    /// <summary>
    /// 레드닷 디버거 창입니다. 플레이 중에는 매니저의 모든 레드닷을 트리로 보여 주고 개수를 직접 바꿀 수 있습니다.
    /// </summary>
    /// <remarks>
    /// 줄마다 "키  자기/합계" 를 보여 줍니다. + 는 자기 개수 1 증가, - 는 1 감소, 0 은 자기 개수만 끄기, C 는 아래까지 모두 끄기(Clear) 입니다.
    /// 부모가 여럿인 레드닷은 여러 곳에 나타나며 이름 뒤에 ↗ 표시가 붙습니다. 플레이 중이 아니면 목록 에셋의 구조만 보여 줍니다.
    /// 메뉴: Cocoa > Lib > Reddot Debugger
    /// </remarks>
    public sealed class ReddotDebuggerWindow : EditorWindow, ISerializationCallbackReceiver
    {
        #region Constants

        //== 게임이 매 프레임 개수를 바꿔도 창을 초당 10 번까지만 다시 그립니다.
        private const double RepaintInterval = 0.1d;

        #endregion

        #region Fields

        private readonly HashSet<string> _expanded = new HashSet<string>(StringComparer.Ordinal);

        //== HashSet 은 직렬화되지 않아 플레이 진입(도메인 리로드) 때 펼침 상태가 사라지므로 리스트로 옮겨 저장합니다.
        [SerializeField] private List<string> _expandedSerialized = new List<string>();
        [SerializeField] private Vector2 _scroll;
        [SerializeField] private string _search = string.Empty;
        [SerializeField] private bool _onlyActive;

        private bool _isDirty;
        private double _lastRepaintTime;
        private GUIStyle _foldoutOnStyle;
        private GUIStyle _labelOnStyle;

        #endregion

        #region Public API

        [MenuItem("Cocoa/Lib/Reddot Debugger", priority = 120)]
        public static void Open()
        {
            GetWindow<ReddotDebuggerWindow>("Reddot");
        }

        #endregion

        #region Unity Messages

        private void OnEnable()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            if (EditorApplication.isPlaying)
            {
                Subscribe();
            }
        }

        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            ReddotManager.Changed -= OnReddotChanged;
        }

        private void OnGUI()
        {
            DrawToolbar();

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            if (EditorApplication.isPlaying)
            {
                DrawRuntime();
            }
            else
            {
                DrawRegistry();
            }

            EditorGUILayout.EndScrollView();
        }

        private void Update()
        {
            if (!_isDirty || EditorApplication.timeSinceStartup - _lastRepaintTime < RepaintInterval)
            {
                return;
            }

            _isDirty = false;
            _lastRepaintTime = EditorApplication.timeSinceStartup;
            Repaint();
        }

        //== 플레이 중이 아닐 때 목록 에셋을 고치면 창에 바로 보이게 합니다.
        private void OnInspectorUpdate()
        {
            if (!EditorApplication.isPlaying)
            {
                Repaint();
            }
        }

        #endregion

        #region ISerializationCallbackReceiver

        public void OnBeforeSerialize()
        {
            _expandedSerialized.Clear();
            _expandedSerialized.AddRange(_expanded);
        }

        public void OnAfterDeserialize()
        {
            _expanded.Clear();
            if (_expandedSerialized == null)
            {
                return;
            }

            foreach (string pathId in _expandedSerialized)
            {
                _expanded.Add(pathId);
            }
        }

        #endregion

        #region Private Helpers - Toolbar

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _search = GUILayout.TextField(_search ?? string.Empty, EditorStyles.toolbarSearchField, GUILayout.MinWidth(120f));
                using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
                {
                    _onlyActive = GUILayout.Toggle(_onlyActive, "켜진 것만", EditorStyles.toolbarButton, GUILayout.Width(70f));
                }

                if (GUILayout.Button("모두 펼치기", EditorStyles.toolbarButton, GUILayout.Width(70f)))
                {
                    ExpandAll();
                }

                if (GUILayout.Button("모두 접기", EditorStyles.toolbarButton, GUILayout.Width(60f)))
                {
                    _expanded.Clear();
                }

                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
                {
                    if (GUILayout.Button("전부 끄기", EditorStyles.toolbarButton, GUILayout.Width(60f)))
                    {
                        ReddotManager.ClearAll();
                    }
                }
            }
        }

        #endregion

        #region Private Helpers - Runtime

        private void DrawRuntime()
        {
            List<string> roots = ReddotManager.GetRoots();
            if (roots.Count == 0)
            {
                EditorGUILayout.HelpBox("아직 레드닷이 없습니다. 레드닷 목록을 Resources/ReddotRegistry 에 두거나 ReddotManager.Initialize 를 부르세요.", MessageType.Info);
                return;
            }

            ReddotRegistry registry = ReddotManager.Registry;
            for (int i = 0; i < roots.Count; i++)
            {
                DrawRuntimeNode(registry, roots[i], 0, roots[i], new HashSet<string>(StringComparer.Ordinal));
            }
        }

        private void DrawRuntimeNode(ReddotRegistry registry, string key, int depth, string pathId, HashSet<string> visiting)
        {
            if (!visiting.Add(key))
            {
                return;
            }

            int count = ReddotManager.GetCount(key);
            List<string> children = ReddotManager.GetChildren(key);
            bool isVisible = (!_onlyActive || count > 0) && (string.IsNullOrEmpty(_search) || SubtreeMatches(key, ReddotManager.GetChildren, new HashSet<string>(StringComparer.Ordinal)));
            if (!isVisible)
            {
                visiting.Remove(key);
                return;
            }

            List<string> parents = ReddotManager.GetParents(key);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(depth * 14f);
                string label = BuildLabel(key, parents.Count > 1);
                string tooltip = BuildTooltip(registry, key, parents);
                bool expanded = DrawFoldout(pathId, children.Count > 0, new GUIContent(label, tooltip), count > 0);

                GUILayout.FlexibleSpace();
                GUILayout.Label($"{ReddotManager.GetSelfCount(key)} / {count}", GUILayout.Width(60f));
                if (GUILayout.Button("+", EditorStyles.miniButtonLeft, GUILayout.Width(22f)))
                {
                    ReddotManager.Add(key);
                }

                if (GUILayout.Button("-", EditorStyles.miniButtonMid, GUILayout.Width(22f)))
                {
                    ReddotManager.Subtract(key);
                }

                if (GUILayout.Button(new GUIContent("0", "자기 개수만 끄기 (Off)"), EditorStyles.miniButtonMid, GUILayout.Width(22f)))
                {
                    ReddotManager.Off(key);
                }

                if (GUILayout.Button(new GUIContent("C", "아래까지 모두 끄기 (Clear)"), EditorStyles.miniButtonRight, GUILayout.Width(22f)))
                {
                    ReddotManager.Clear(key);
                }

                if (!expanded)
                {
                    children.Clear();
                }
            }

            for (int i = 0; i < children.Count; i++)
            {
                DrawRuntimeNode(registry, children[i], depth + 1, pathId + "/" + children[i], visiting);
            }

            visiting.Remove(key);
        }

        #endregion

        #region Private Helpers - Registry

        private void DrawRegistry()
        {
            ReddotRegistry registry = ReddotEditorUtility.FindRegistry();
            if (registry == null)
            {
                EditorGUILayout.HelpBox("레드닷 목록 에셋이 없습니다. Create > Cocoa > Lib > Reddot Registry 로 만들고 Resources 폴더에 두세요.", MessageType.Info);
                return;
            }

            EditorGUILayout.HelpBox("플레이 중이 아니라 목록의 구조만 보입니다. 플레이하면 개수와 버튼이 나타납니다.", MessageType.None);

            List<string> roots = new List<string>();
            Dictionary<string, List<string>> children = ReddotEditorUtility.BuildChildren(registry, roots);
            for (int i = 0; i < roots.Count; i++)
            {
                DrawRegistryNode(registry, children, roots[i], 0, roots[i], new HashSet<string>(StringComparer.Ordinal));
            }
        }

        private void DrawRegistryNode(ReddotRegistry registry, Dictionary<string, List<string>> children, string key, int depth, string pathId, HashSet<string> visiting)
        {
            if (!visiting.Add(key))
            {
                return;
            }

            Func<string, List<string>> getChildren = k => children.TryGetValue(k, out List<string> list) ? list : new List<string>();
            if (!string.IsNullOrEmpty(_search) && !SubtreeMatches(key, getChildren, new HashSet<string>(StringComparer.Ordinal)))
            {
                visiting.Remove(key);
                return;
            }

            ReddotRegistry.Entry entry = registry.Find(key);
            List<string> parents = new List<string>();
            if (entry != null && entry.parents != null)
            {
                foreach (string parent in entry.parents)
                {
                    if (!string.IsNullOrEmpty(parent))
                    {
                        parents.Add(parent);
                    }
                }
            }
            List<string> childKeys = getChildren(key);

            bool expanded;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(depth * 14f);
                expanded = DrawFoldout(pathId, childKeys.Count > 0, new GUIContent(BuildLabel(key, parents.Count > 1), BuildTooltip(registry, key, parents)), false);
            }

            if (!expanded)
            {
                visiting.Remove(key);
                return;
            }

            for (int i = 0; i < childKeys.Count; i++)
            {
                DrawRegistryNode(registry, children, childKeys[i], depth + 1, pathId + "/" + childKeys[i], visiting);
            }

            visiting.Remove(key);
        }

        #endregion

        #region Private Helpers - Common

        //== 펼침 상태는 키가 아니라 루트부터의 경로로 기억합니다. 부모가 여럿인 레드닷도 자리마다 따로 펼칩니다.
        private bool DrawFoldout(string pathId, bool hasChildren, GUIContent content, bool isOn)
        {
            GUIStyle style = hasChildren ? EditorStyles.foldout : EditorStyles.label;
            if (isOn)
            {
                style = hasChildren ? GetOnStyle(ref _foldoutOnStyle, EditorStyles.foldout) : GetOnStyle(ref _labelOnStyle, EditorStyles.label);
            }

            if (!hasChildren)
            {
                GUILayout.Label(content, style);
                return false;
            }

            //== 검색 중에는 맞는 항목이 보이도록 모두 펼쳐서 그립니다.
            bool isSearching = !string.IsNullOrEmpty(_search);
            bool expanded = isSearching || _expanded.Contains(pathId);
            bool next = EditorGUILayout.Foldout(expanded, content, true, style);
            if (next != expanded && !isSearching)
            {
                if (next)
                {
                    _expanded.Add(pathId);
                }
                else
                {
                    _expanded.Remove(pathId);
                }
            }

            return next;
        }

        //== 켜진 레드닷용 스타일은 한 번만 만들어 둡니다. 줄마다 새로 만들면 레드닷이 많을 때 창이 느려집니다.
        private static GUIStyle GetOnStyle(ref GUIStyle cache, GUIStyle source)
        {
            if (cache == null)
            {
                cache = new GUIStyle(source) { fontStyle = FontStyle.Bold };
                cache.normal.textColor = cache.onNormal.textColor = new Color(1f, 0.4f, 0.4f);
            }

            return cache;
        }

        private bool SubtreeMatches(string key, Func<string, List<string>> getChildren, HashSet<string> visited)
        {
            if (string.IsNullOrEmpty(_search))
            {
                return true;
            }

            if (!visited.Add(key))
            {
                return false;
            }

            if (key.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            List<string> children = getChildren(key);
            for (int i = 0; i < children.Count; i++)
            {
                if (SubtreeMatches(children[i], getChildren, visited))
                {
                    return true;
                }
            }

            return false;
        }

        private void ExpandAll()
        {
            //== 다음 그리기에서 모든 자리를 펼치도록 루트부터 경로를 모읍니다.
            if (EditorApplication.isPlaying)
            {
                foreach (string root in ReddotManager.GetRoots())
                {
                    CollectPathIds(root, root, ReddotManager.GetChildren, new HashSet<string>(StringComparer.Ordinal));
                }

                return;
            }

            ReddotRegistry registry = ReddotEditorUtility.FindRegistry();
            List<string> roots = new List<string>();
            Dictionary<string, List<string>> children = ReddotEditorUtility.BuildChildren(registry, roots);
            foreach (string root in roots)
            {
                CollectPathIds(root, root, k => children.TryGetValue(k, out List<string> list) ? list : new List<string>(), new HashSet<string>(StringComparer.Ordinal));
            }
        }

        private void CollectPathIds(string key, string pathId, Func<string, List<string>> getChildren, HashSet<string> visiting)
        {
            if (!visiting.Add(key))
            {
                return;
            }

            _expanded.Add(pathId);
            foreach (string child in getChildren(key))
            {
                CollectPathIds(child, pathId + "/" + child, getChildren, visiting);
            }

            visiting.Remove(key);
        }

        private static string BuildLabel(string key, bool isShared)
        {
            return isShared ? key + " ↗" : key;
        }

        private static string BuildTooltip(ReddotRegistry registry, string key, List<string> parents)
        {
            string description = registry != null ? registry.GetDescription(key) : string.Empty;
            string parentText = parents.Count > 0 ? "부모: " + string.Join(", ", parents) : "맨 위 레드닷";
            return description.Length > 0 ? description + "\n" + parentText : parentText;
        }

        private void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                Subscribe();
            }
            else if (change == PlayModeStateChange.ExitingPlayMode)
            {
                ReddotManager.Changed -= OnReddotChanged;
            }

            Repaint();
        }

        private void Subscribe()
        {
            ReddotManager.Changed -= OnReddotChanged;
            ReddotManager.Changed += OnReddotChanged;
        }

        private void OnReddotChanged(string key, int count)
        {
            _isDirty = true;
        }

        #endregion
    }
}
