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

        //== 그리는 트리. 플레이 중에는 Layout 이벤트마다 매니저에서 다시 만들고, 아니면 목록 내용이 바뀔 때만 다시 만듭니다.
        private ReddotTree _tree;
        private bool _isRuntimeTree;
        private int _treeSignature;
        private Func<string, int, string, bool> _drawNode;
        private Func<string, int, string, bool> _expandNode;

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
            _drawNode = DrawNode;
            _expandNode = ExpandNode;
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
            DrawTree();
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

        #region Private Helpers - Tree

        private void DrawTree()
        {
            bool isPlaying = EditorApplication.isPlaying;
            _tree = GetTree(isPlaying, UnityEngine.Event.current.type == EventType.Layout);
            if (_tree == null)
            {
                EditorGUILayout.HelpBox("레드닷 목록 에셋이 없습니다. Create > Cocoa > Lib > Reddot Registry 로 만들고 Resources 폴더에 두세요.", MessageType.Info);
                return;
            }

            if (isPlaying && _tree.Roots.Count == 0)
            {
                EditorGUILayout.HelpBox("아직 레드닷이 없습니다. 레드닷 목록을 Resources/ReddotRegistry 에 두거나 ReddotManager.Initialize 를 부르세요.", MessageType.Info);
                return;
            }

            if (!isPlaying)
            {
                EditorGUILayout.HelpBox("플레이 중이 아니라 목록의 구조만 보입니다. 플레이하면 개수와 버튼이 나타납니다.", MessageType.None);
            }

            _tree.Walk(_drawNode);
        }

        //== 플레이 중에는 Layout 이벤트 때만 다시 만들어, 같은 프레임의 Layout 과 Repaint 가 같은 줄을 그리게 합니다(줄마다 매니저에 묻지 않음).
        //== 플레이 중이 아니면 목록 내용의 서명이 바뀔 때만 다시 만듭니다. 목록이 없으면 null.
        private ReddotTree GetTree(bool isPlaying, bool canRebuild)
        {
            if (isPlaying)
            {
                if (_tree == null || !_isRuntimeTree || canRebuild)
                {
                    _tree = ReddotTree.FromRuntime();
                    _isRuntimeTree = true;
                }

                return _tree;
            }

            ReddotRegistry registry = ReddotEditorUtility.FindRegistry();
            if (registry == null)
            {
                return null;
            }

            int signature = ReddotTree.ComputeSignature(registry);
            if (_tree == null || _isRuntimeTree || signature != _treeSignature)
            {
                _tree = ReddotTree.FromRegistry(registry);
                _isRuntimeTree = false;
                _treeSignature = signature;
            }

            return _tree;
        }

        //== 한 줄을 그리고 펼쳐졌는지 돌려줍니다(false 면 아래를 그리지 않음). 플레이 중이면 개수와 버튼을 함께 그립니다.
        private bool DrawNode(string key, int depth, string pathId)
        {
            bool isPlaying = EditorApplication.isPlaying;
            int count = isPlaying ? ReddotManager.GetCount(key) : 0;
            if (isPlaying && _onlyActive && count <= 0)
            {
                return false;
            }

            if (!_tree.SubtreeMatches(key, _search))
            {
                return false;
            }

            IReadOnlyList<string> parents = _tree.GetParents(key);
            bool hasChildren = _tree.GetChildren(key).Count > 0;
            bool expanded;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(depth * 14f);
                expanded = DrawFoldout(pathId, hasChildren, new GUIContent(BuildLabel(key, parents.Count > 1), BuildTooltip(_tree.Registry, key, parents)), count > 0);
                if (isPlaying)
                {
                    DrawRuntimeControls(key, count);
                }
            }

            return expanded;
        }

        private static void DrawRuntimeControls(string key, int count)
        {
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

        //== 다음 그리기에서 모든 자리를 펼치도록 루트부터 경로를 모읍니다.
        private void ExpandAll()
        {
            ReddotTree tree = GetTree(EditorApplication.isPlaying, true);
            if (tree != null)
            {
                tree.Walk(_expandNode);
            }
        }

        private bool ExpandNode(string key, int depth, string pathId)
        {
            _expanded.Add(pathId);
            return true;
        }

        private static string BuildLabel(string key, bool isShared)
        {
            return isShared ? key + " ↗" : key;
        }

        private static string BuildTooltip(ReddotRegistry registry, string key, IReadOnlyList<string> parents)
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
