using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Desktop;

namespace Cocoa.Lib.Editor.Desktop
{
    /// <summary>
    /// DesktopWindow 인스펙터. 기본 필드 아래에 프로젝트 설정 점검과, 플레이 중 상태·트레이 메뉴 모의를 보여 줍니다.
    /// </summary>
    [CustomEditor(typeof(DesktopWindow))]
    public sealed class DesktopWindowEditor : UnityEditor.Editor
    {
        #region Fields

        private List<DesktopProjectChecker.Issue> _issues;
        private Vector2 _issueScroll;
        private bool _showIssues = true;
        private bool _showRuntime = true;
        private bool _showTray = true;

        #endregion

        #region Editor

        public override bool RequiresConstantRepaint()
        {
            return Application.isPlaying;
        }

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            EditorGUILayout.Space(8f);
            DrawChecker();

            if (!Application.isPlaying)
            {
                return;
            }

            DesktopWindow window = (DesktopWindow)target;
            if (DesktopWindow.Current != window)
            {
                EditorGUILayout.HelpBox("활성 인스턴스가 아닙니다. 씬에 DesktopWindow 가 둘 이상 있는지 확인하세요.", MessageType.Warning);
                return;
            }

            EditorGUILayout.Space(8f);
            DrawRuntime(window);
            EditorGUILayout.Space(4f);
            DrawTray();
        }

        #endregion

        #region Private Methods

        private void DrawChecker()
        {
            if (_issues == null)
            {
                _issues = DesktopProjectChecker.Collect();
            }

            int required = 0;
            for (int i = 0; i < _issues.Count; i++)
            {
                required += _issues[i].IsRequired ? 1 : 0;
            }

            string title = _issues.Count == 0 ? "프로젝트 설정 점검: 문제 없음" : $"프로젝트 설정 점검: 필수 {required} · 권장 {_issues.Count - required}";
            _showIssues = EditorGUILayout.Foldout(_showIssues, title, true);
            if (!_showIssues)
            {
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("다시 점검"))
                {
                    _issues = DesktopProjectChecker.Collect();
                }

                using (new EditorGUI.DisabledScope(!_issues.Exists(issue => issue.CanBatchFix)))
                {
                    if (GUILayout.Button(new GUIContent("필수 항목 고치기", "확인 없이 고칠 수 있는 필수 항목만 고칩니다. 그래픽 API 와 권장 항목은 각 항목에서 고치세요.")))
                    {
                        DesktopProjectChecker.FixRequired(_issues);
                        _issues = DesktopProjectChecker.Collect();
                    }
                }

                if (GUILayout.Button("점검 창 열기"))
                {
                    DesktopProjectCheckerWindow.Open();
                }
            }

            if (_issues.Count > 0)
            {
                DesktopProjectCheckerGui.DrawIssues(_issues, ref _issueScroll, () => _issues = DesktopProjectChecker.Collect());
            }
        }

        private void DrawRuntime(DesktopWindow window)
        {
            _showRuntime = EditorGUILayout.Foldout(_showRuntime, "실행 상태", true);
            if (!_showRuntime)
            {
                return;
            }

            using (new EditorGUI.IndentLevelScope())
            {
                DesktopWindowSettings settings = window.Settings;
                EditorGUILayout.LabelField("호스트", window.IsNative ? "Win32 (실제 창)" : "모의 (에디터 창은 건드리지 않음)");
                EditorGUILayout.LabelField("모드", settings.mode.ToString());
                EditorGUILayout.LabelField("클릭", !settings.clickThrough ? "클릭 통과 꺼짐" : window.IsSolid ? "받음" : "통과");
                EditorGUILayout.LabelField("마지막 판정", $"{window.LastHitResult} @ {window.LastHitScreenPoint}");
                EditorGUILayout.LabelField("끌기", window.IsDragging ? $"중 ({(window.DragTarget != null ? window.DragTarget.name : "창")})" : "아님");
                EditorGUILayout.LabelField("모니터 배치", window.LayoutKey);
                if (window.TryGetWindowRect(out RectInt rect))
                {
                    EditorGUILayout.LabelField("창 사각형", rect.ToString());
                }

                IReadOnlyList<DesktopMonitor> monitors = DesktopSpace.Monitors;
                for (int i = 0; i < monitors.Count; i++)
                {
                    EditorGUILayout.LabelField($"모니터 {i}", monitors[i].ToString());
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(window.Settings.mode == DesktopWindowMode.CharacterWindow ? "Overlay 로 전환" : "캐릭터 창으로 전환"))
                {
                    window.SetMode(window.Settings.mode == DesktopWindowMode.CharacterWindow ? DesktopWindowMode.Overlay : DesktopWindowMode.CharacterWindow);
                }

                if (GUILayout.Button("설정 초기화"))
                {
                    window.ResetSettings();
                }
            }
        }

        private void DrawTray()
        {
            _showTray = EditorGUILayout.Foldout(_showTray, DesktopTray.IsSupported ? "트레이 메뉴" : "트레이 메뉴 (모의: 눌러서 시험)", true);
            if (!_showTray)
            {
                return;
            }

            if (GUILayout.Button("아이콘 왼쪽 클릭"))
            {
                DesktopTray.SimulateLeftClick();
            }

            DrawEntries(DesktopTray.Snapshot.Entries, 0);
        }

        private static void DrawEntries(DesktopTrayMenuEntry[] entries, int depth)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                DesktopTrayMenuEntry entry = entries[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(depth * 16f);
                    if (entry.IsSeparator)
                    {
                        Rect line = GUILayoutUtility.GetRect(1f, 9f, GUILayout.ExpandWidth(true));
                        EditorGUI.DrawRect(new Rect(line.x, line.center.y, line.width, 1f), new Color(0.5f, 0.5f, 0.5f, 0.5f));
                        continue;
                    }

                    string label = (entry.IsChecked ? "✓ " : "   ") + entry.Label + (entry.Children != null ? "  ▸" : string.Empty);
                    using (new EditorGUI.DisabledScope(!entry.IsEnabled || entry.Children != null))
                    {
                        if (GUILayout.Button(label, EditorStyles.miniButtonLeft))
                        {
                            DesktopTray.SimulateCommand(entry.Id);
                        }
                    }
                }

                if (entry.Children != null)
                {
                    DrawEntries(entry.Children, depth + 1);
                }
            }
        }

        #endregion
    }
}
