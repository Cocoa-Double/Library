using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 스프라이트 시트와 애니메이션을 편집하는 창입니다. 메뉴 Cocoa > Lib > Sprite Animation, 또는 시트 에셋을 더블클릭해 엽니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 새 시트는 이 창에 이미지 폴더, PNG 여러 장, GIF, Aseprite/TexturePacker JSON, 격자 시트 PNG 를 끌어다 놓아 만듭니다(프로젝트 밖 파일은 Assets 로 복사).
    /// 만들기 패널에서 이름, 저장 폴더, 도트 여부, 피벗, PPU 를 정하면 시트를 굽고 첫 애니메이션을 바로 재생합니다. 굽기 설정은 가운데 위의 "시트 설정" 에서 고치고 다시 굽습니다.
    /// </para>
    /// <para>
    /// 왼쪽은 프로젝트의 시트 목록, 가운데는 프레임 격자, 오른쪽은 애니메이션과 칸 목록, 아래는 미리보기와 타임라인입니다.
    /// 시트나 애니메이션을 Scene·Hierarchy 창으로 끌거나 "씬에 배치" 를 누르면 캐릭터 오브젝트를 만듭니다.
    /// 프레임을 여러 개 골라 애니메이션을 만들거나 오른쪽 칸 목록으로 끌어다 놓고, 칸 순서는 끌어서 바꿉니다.
    /// 타임라인에서 칸을 고르면 그 칸의 이벤트를 편집하고, 미리보기 위를 클릭해 보이는 프레임의 기준점을 찍습니다.
    /// </para>
    /// <para>모든 편집은 SerializedObject 로 하므로 Undo 가 되고 에셋 저장 표시도 자동으로 됩니다.</para>
    /// </remarks>
    public sealed partial class SpriteAnimationWindow : EditorWindow
    {
        #region Constants

        private const float SheetListWidth = 180f;
        private const float ClipPanelWidth = 340f;
        private const float BottomHeight = 250f;
        private const float SettingsHeaderHeight = 20f;
        private const float MaxSettingsHeight = 380f;

        #endregion

        #region Fields

        [SerializeField] private SpriteSheetAsset _sheet;
        [SerializeField] private int _selectedClip = -1;
        [SerializeField] private int _selectedClipFrame = -1;
        [SerializeField] private string _sheetSearch = string.Empty;
        [SerializeField] private bool _showSettings;

        private SerializedObject _serialized;
        private Vector2 _sheetScroll;
        private List<SpriteSheetAsset> _sheets = new List<SpriteSheetAsset>();
        private HashSet<SpriteSheetAsset> _staleSheets = new HashSet<SpriteSheetAsset>();
        private bool _isListChanged;

        //== 시트 목록을 마지막으로 다시 계산한 변경 기록 위치. 그 뒤에 바뀐 경로와 관련된 시트만 다시 굽기 필요를 다시 계산합니다(-1 이면 모두).
        private int _changeCursor = -1;
        private readonly HashSet<string> _changedPaths = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<SpriteSheetAsset> _checkedSheets = new HashSet<SpriteSheetAsset>();

        //== 시트 목록 줄의 글자. 이름이나 다시 굽기 표시가 바뀔 때만 다시 만듭니다.
        private readonly Dictionary<SpriteSheetAsset, GUIContent> _sheetRowContents = new Dictionary<SpriteSheetAsset, GUIContent>();

        //== 가운데 위 "시트 설정". 시트 인스펙터와 같은 그리기 코드입니다.
        private SpriteSheetSettingsGui _settingsGui;
        private Vector2 _settingsScroll;

        //== 시트 목록 줄을 눌러 끌기 시작했는지(Scene·Hierarchy 로 끌어 배치).
        private SpriteSheetAsset _pressedSheet;
        private Vector2 _pressedSheetPosition;

        //== 글자 칸 입력을 반영한 뒤에 할 일(다시 굽기, 시트 바꾸기)과, 요청 뒤 지난 그리기 횟수.
        private Action _afterTextCommit;
        private int _afterTextCommitPasses;
        private bool _isRunningAfterTextCommit;

        //== 지금 시트에 결과를 넣는 타임라인 에셋. 그 결과 애니메이션과 프레임을 고치면 다시 구울 때 덮어써지므로 알립니다.
        private List<SpriteTimelineAsset> _timelineOwners = new List<SpriteTimelineAsset>();

        #endregion

        #region Public API

        [MenuItem("Cocoa/Lib/Sprite Animation", priority = 110)]
        private static void OpenFromMenu()
        {
            Open();
        }

        /// <summary>창을 엽니다.</summary>
        public static SpriteAnimationWindow Open()
        {
            SpriteAnimationWindow window = GetWindow<SpriteAnimationWindow>();
            window.titleContent = new GUIContent("Sprite Animation");
            window.minSize = new Vector2(900f, 560f);
            return window;
        }

        /// <summary>창을 열고 시트를 고릅니다.</summary>
        public static void Open(SpriteSheetAsset sheet)
        {
            Open().SelectSheet(sheet);
        }

        /// <summary>창을 열고 시트를 고른 뒤 "시트 설정" 을 펼칩니다(원본과 굽기 설정).</summary>
        public static void OpenSettings(SpriteSheetAsset sheet)
        {
            SpriteAnimationWindow window = Open();
            window.SelectSheet(sheet);
            window._showSettings = true;
            window.Repaint();
        }

        /// <summary>창을 열고 시트의 프레임을 고릅니다. 그 프레임을 쓰는 애니메이션을 골라 그 칸에 멈춰, 기준점을 바로 편집할 수 있게 합니다.</summary>
        public static void OpenAtFrame(SpriteSheetAsset sheet, string frameName)
        {
            SpriteAnimationWindow window = Open();
            window.SelectSheet(sheet);
            window.FocusFrame(frameName);
        }

        #endregion

        #region Unity Messages

        //== 시트 에셋을 더블클릭하면 이 창으로 엽니다. Unity 6.3 이상에서 인스턴스 ID API 가 사용 중단 경고를 내므로 경고만 끕니다.
#pragma warning disable 618
        [OnOpenAsset]
        private static bool OnOpenAsset(int instanceId, int line)
        {
            if (EditorUtility.InstanceIDToObject(instanceId) is SpriteSheetAsset sheet)
            {
                Open(sheet);
                return true;
            }

            return false;
        }
#pragma warning restore 618

        private void OnEnable()
        {
            _settingsGui = new SpriteSheetSettingsGui(Repaint);
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.projectChanged += ScheduleRefreshSheetList;
            EditorApplication.update += UpdatePreview;
            RefreshSheetList();
            BindSheet();
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorApplication.projectChanged -= ScheduleRefreshSheetList;
            EditorApplication.delayCall -= RefreshSheetList;
            EditorApplication.update -= UpdatePreview;
            _settingsGui?.CancelScheduledRefresh();
            StopPreview();
        }

        //== "UI 에 배치" 는 Hierarchy 에서 고른 오브젝트가 Canvas 아래일 때만 켜지므로 고른 것이 바뀌면 다시 그립니다.
        private void OnSelectionChange()
        {
            Repaint();
        }

        private void OnGUI()
        {
            //== 키보드 초점은 다른 컨트롤이 마우스 이벤트를 쓰기 전에 정합니다.
            UpdateKeyboardFocus();

            //== 열어 둔 시트가 지워졌으면 붙잡고 있던 직렬화 객체를 놓습니다.
            if (_sheet == null && _serialized != null)
            {
                _serialized = null;
                _clipFrameList = null;
                StopPreview();
            }

            if (_sheet != null && (_serialized == null || _serialized.targetObject != _sheet))
            {
                BindSheet();
            }

            _serialized?.Update();
            DrawToolbar();

            Rect body = new Rect(0f, EditorGUIUtility.singleLineHeight + 4f, position.width, position.height - EditorGUIUtility.singleLineHeight - 4f);
            Rect sheetRect = new Rect(body.x, body.y, SheetListWidth, body.height);
            Rect clipRect = new Rect(body.xMax - ClipPanelWidth, body.y, ClipPanelWidth, body.height - BottomHeight);
            Rect frameRect = new Rect(sheetRect.xMax, body.y, clipRect.x - sheetRect.xMax, body.height - BottomHeight);
            Rect bottomRect = new Rect(sheetRect.xMax, body.yMax - BottomHeight, body.width - SheetListWidth, BottomHeight);

            DrawSheetList(sheetRect);
            DrawSeparator(new Rect(sheetRect.xMax - 1f, body.y, 1f, body.height));

            //== 새 시트 만들기 단계(복사, 만들기 패널, 빈 화면 안내)는 시트 목록 오른쪽 전체를 씁니다.
            Rect content = new Rect(sheetRect.xMax, body.y, body.width - SheetListWidth, body.height);
            if (IsCreating || _sheet == null || _serialized == null)
            {
                DrawCreateArea(content);
                HandleWindowDrop(body);
                DrawDropHint(body);
                RunAfterTextCommit();
                return;
            }

            //== 방향키는 다른 컨트롤보다 먼저 처리해 격자·칸 목록 넘겨 보기에만 쓰이게 합니다.
            HandleNavigationKeys();

            //== 가운데 위: 접을 수 있는 시트 설정. 펼치면 프레임 격자를 아래로 밀어냅니다.
            Rect settingsHeader = new Rect(frameRect.x, frameRect.y, frameRect.width, SettingsHeaderHeight);
            DrawSettingsHeader(settingsHeader);
            Rect gridRect = new Rect(frameRect.x, settingsHeader.yMax, frameRect.width, frameRect.height - SettingsHeaderHeight);
            if (_showSettings)
            {
                float height = Mathf.Min(MaxSettingsHeight, gridRect.height * 0.65f);
                DrawSheetSettings(new Rect(gridRect.x, gridRect.y, gridRect.width, height));
                DrawSeparator(new Rect(gridRect.x, gridRect.y + height, gridRect.width, 1f));
                gridRect = new Rect(gridRect.x, gridRect.y + height + 1f, gridRect.width, gridRect.height - height - 1f);
            }

            DrawFrameGrid(gridRect);
            DrawSeparator(new Rect(clipRect.x - 1f, body.y, 1f, clipRect.height));
            DrawClipPanel(clipRect);
            DrawSeparator(new Rect(bottomRect.x, bottomRect.y - 1f, bottomRect.width, 1f));
            DrawBottom(bottomRect);
            HandleWindowDrop(body);
            DrawDropHint(body);

            //== 칸 목록이 순서 바꾸기·삭제를 이미 적용했어도 미리보기를 다시 맞추도록 함께 봅니다.
            bool applied = _serialized.ApplyModifiedProperties();
            if (applied || _isListChanged)
            {
                _isListChanged = false;
                OnSheetEdited();
            }

            RunAfterTextCommit();
        }

        //== 글자 칸을 고치던 중이면 입력을 끝내고, 그 칸이 다시 그려져 값이 시트에 반영된 뒤(요청한 그리기와 다음 그리기를 지난 뒤) action 을 합니다.
        //== 고치던 칸이 없거나 입력을 끝낼 수 없으면 false 이며, 부른 쪽이 바로 합니다.
        private bool DeferUntilTextCommitted(Action action)
        {
            //== 미뤄 둔 일을 하는 중에는 다시 미루지 않습니다(입력이 끝나지 않았어도 되풀이하지 않게).
            if (_isRunningAfterTextCommit || !SpriteEditorGui.EndEditingActiveTextField())
            {
                return false;
            }

            _afterTextCommit = action;
            _afterTextCommitPasses = 0;
            Repaint();
            return true;
        }

        private void RunAfterTextCommit()
        {
            if (_afterTextCommit == null || ++_afterTextCommitPasses < 2)
            {
                return;
            }

            Action action = _afterTextCommit;
            _afterTextCommit = null;
            _serialized?.ApplyModifiedProperties();
            _isRunningAfterTextCommit = true;
            try
            {
                action();
            }
            finally
            {
                _isRunningAfterTextCommit = false;
            }

            //== 화면 구성이 바뀌었을 수 있으므로 이번 그리기를 끝냅니다.
            GUIUtility.ExitGUI();
        }

        #endregion

        #region Private Helpers - Toolbar

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUI.BeginChangeCheck();
                SpriteSheetAsset picked = (SpriteSheetAsset)EditorGUILayout.ObjectField(_sheet, typeof(SpriteSheetAsset), false, GUILayout.Width(220f));
                if (EditorGUI.EndChangeCheck() && !DeferUntilTextCommitted(() => SelectSheet(picked)))
                {
                    SelectSheet(picked);
                }

                if (GUILayout.Button(new GUIContent("+ 새 시트", "이미지 폴더, PNG, GIF, JSON 으로 새 시트를 만듭니다. 창에 바로 끌어다 놓아도 됩니다."), EditorStyles.toolbarButton, GUILayout.Width(64f)))
                {
                    OpenNewSheet();
                }

                using (new EditorGUI.DisabledScope(_sheet == null))
                {
                    bool isStale = _sheet != null && _staleSheets.Contains(_sheet);
                    SpriteSheetSourceKind bakeKind = SpriteSheetBaker.GetSourceKind(_sheet);
                    //== 추가 원본이 있으면 원본 종류와 상관없이 원본들을 합쳐 굽습니다.
                    string bakeLabel = _sheet != null && SpriteSheetBaker.HasExtraSources(_sheet.BakeSettings)
                        ? "다시 굽기"
                        : bakeKind == SpriteSheetSourceKind.Json ? "다시 가져오기" : (bakeKind == SpriteSheetSourceKind.Sliced ? "다시 읽기" : "다시 굽기");
                    if (GUILayout.Button(new GUIContent(isStale ? bakeLabel + " ●" : bakeLabel, isStale ? "원본이나 설정이 바뀌어 다시 구워야 합니다." : "원본으로 다시 만듭니다."), EditorStyles.toolbarButton, GUILayout.Width(84f)))
                    {
                        BakeCurrent();
                    }

                    _showSettings = GUILayout.Toggle(_showSettings, new GUIContent("시트 설정", "원본과 굽기 설정(도트, 피벗, PPU 등)을 이 창에서 보고 고칩니다."), EditorStyles.toolbarButton, GUILayout.Width(64f));

                    if (GUILayout.Button(new GUIContent("이름 상수 생성", "애니메이션과 이벤트 이름을 C# 상수로 만듭니다."), EditorStyles.toolbarButton, GUILayout.Width(88f)))
                    {
                        SpriteAnimationConstantsGenerator.Generate(_sheet);

                        //== 파일 저장 창을 띄운 뒤에는 레이아웃이 어긋나므로 이번 그리기를 끝냅니다.
                        GUIUtility.ExitGUI();
                    }
                }

                GUILayout.FlexibleSpace();
                if (_sheet != null)
                {
                    GUILayout.Label($"프레임 {_sheet.Frames.Count} · 애니메이션 {_sheet.Clips.Count}", EditorStyles.miniLabel);
                }
            }
        }

        //== 새 시트 안내 화면을 엽니다. 시트가 열려 있어도 보여 주고, 취소하면 돌아갑니다.
        private void OpenNewSheet()
        {
            ClearFocus();
            ResetCreateState();
            _showNewSheet = true;
            Repaint();
        }

        private void BakeCurrent()
        {
            //== 고치던 글자 칸이 있으면 그 값을 먼저 반영하고 굽습니다(DeferUntilTextCommitted). 직렬화 객체의 바뀐 값도 굽기 전에 넣습니다.
            if (DeferUntilTextCommitted(BakeCurrent))
            {
                return;
            }

            _serialized?.ApplyModifiedProperties();
            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(_sheet);
            if (report.Success)
            {
                string removed = report.Removed.Count > 0 ? $"\n사라진 프레임: {string.Join(", ", report.Removed)}" : string.Empty;
                ShowNotification(new GUIContent($"프레임 {report.FrameCount} 개, 텍스처 {report.PageCount} 장{removed}"));
            }
            else
            {
                EditorUtility.DisplayDialog("굽기 실패", report.Error, "확인");
            }

            //== 시트 설정과 목록은 미뤄 둔 RefreshSheetList 에서 한 번만 다시 계산합니다(굽기가 일으키는 프로젝트 변경과 함께).
            _serialized?.Update();
            _selectedFrames.Clear();
            ScheduleRefreshSheetList();
            RestartPreview();
            GUIUtility.ExitGUI();
        }

        #endregion

        #region Private Helpers - Sheet Settings

        private void DrawSettingsHeader(Rect rect)
        {
            EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(0.2f, 0.2f, 0.2f) : new Color(0.8f, 0.8f, 0.8f));
            string label = _settingsGui.IsStale ? "시트 설정  · 원본이나 설정이 바뀌어 다시 구워야 합니다 ●" : "시트 설정";
            _showSettings = EditorGUI.Foldout(new Rect(rect.x + 4f, rect.y + 1f, rect.width - 8f, rect.height - 2f), _showSettings, label, true);
        }

        private void DrawSheetSettings(Rect area)
        {
            GUILayout.BeginArea(new Rect(area.x + 6f, area.y + 2f, area.width - 10f, area.height - 4f));
            _settingsScroll = EditorGUILayout.BeginScrollView(_settingsScroll);
            if (_settingsGui.Draw(_serialized))
            {
                ShowNotification(new GUIContent(_settingsGui.IsStale ? "굽기를 마쳤지만 아직 다시 굽기가 필요합니다" : $"프레임 {_sheet.Frames.Count} 개, 텍스처 {_sheet.Pages.Count} 장"));
                _serialized.Update();
                _selectedFrames.Clear();
                ScheduleRefreshSheetList();
                RestartPreview();

                //== 오래 걸린 작업과 진행 표시줄 뒤에는 레이아웃이 어긋나므로 이번 그리기를 끝냅니다.
                GUIUtility.ExitGUI();
            }

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        #endregion

        #region Private Helpers - Sheet List

        private void DrawSheetList(Rect area)
        {
            GUILayout.BeginArea(area);
            if (GUILayout.Button(new GUIContent("+ 새 시트", "이미지 폴더, PNG 여러 장, GIF, JSON, 격자 시트 PNG 로 새 시트를 만듭니다. 창에 바로 끌어다 놓아도 됩니다."), GUILayout.Height(24f)))
            {
                OpenNewSheet();
            }

            _sheetSearch = EditorGUILayout.TextField(_sheetSearch ?? string.Empty, EditorStyles.toolbarSearchField);
            _sheetScroll = EditorGUILayout.BeginScrollView(_sheetScroll);
            foreach (SpriteSheetAsset sheet in _sheets)
            {
                if (sheet == null || (!string.IsNullOrEmpty(_sheetSearch) && sheet.name.IndexOf(_sheetSearch, StringComparison.OrdinalIgnoreCase) < 0))
                {
                    continue;
                }

                GUIContent content = GetSheetRowContent(sheet);
                GUIStyle style = sheet == _sheet ? EditorStyles.boldLabel : EditorStyles.label;
                Rect row = GUILayoutUtility.GetRect(content, style, GUILayout.ExpandWidth(true));
                if (sheet == _sheet)
                {
                    EditorGUI.DrawRect(row, new Color(0.24f, 0.48f, 0.9f, 0.3f));
                }

                GUI.Label(row, content, style);
                HandleSheetRowInput(row, sheet);
            }

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        //== 누르면 고르고, 누른 채 끌면 시트를 Scene·Hierarchy 로 끌어 배치하게 합니다.
        private void HandleSheetRowInput(Rect row, SpriteSheetAsset sheet)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type == EventType.MouseDown && current.button == 0 && row.Contains(current.mousePosition))
            {
                bool changed = IsCreating || sheet != _sheet;

                //== 다른 시트로 바꿀 때 고치던 글자 칸이 있으면 지금 시트에 반영한 뒤 바꿉니다.
                if (changed && DeferUntilTextCommitted(() =>
                    {
                        if (IsCreating)
                        {
                            ResetCreateState();
                        }

                        SelectSheet(sheet);
                    }))
                {
                    _pressedSheet = sheet;
                    _pressedSheetPosition = current.mousePosition;
                    current.Use();
                    return;
                }

                if (IsCreating)
                {
                    ResetCreateState();
                }

                SelectSheet(sheet);
                _pressedSheet = sheet;
                _pressedSheetPosition = current.mousePosition;
                current.Use();

                //== 화면 구성이 바뀌었으면 이번 그리기를 끝냅니다(끌기 시작 상태는 남김).
                if (changed)
                {
                    GUIUtility.ExitGUI();
                }
            }
            else if (current.type == EventType.MouseDrag && _pressedSheet == sheet && (current.mousePosition - _pressedSheetPosition).sqrMagnitude > 25f)
            {
                _pressedSheet = null;
                SpriteSceneCreator.StartDrag(sheet, null);
                current.Use();
            }
            else if (current.type == EventType.MouseUp)
            {
                _pressedSheet = null;
            }
        }

        //== 굽기와 저장처럼 프로젝트 변경이 몰려도 목록과 다시 굽기 표시는 한 번만 다시 계산합니다.
        private void ScheduleRefreshSheetList()
        {
            EditorApplication.delayCall -= RefreshSheetList;
            EditorApplication.delayCall += RefreshSheetList;
        }

        //== 다시 굽기 필요 표시는 지난번 뒤에 바뀐 경로와 관련된 시트, 저장하지 않은 편집이 있는 시트, 처음 보는 시트만 다시 계산합니다.
        //== 변경 기록을 알 수 없으면(처음, 기록이 넘침) 모두 다시 계산합니다. 열린 시트는 시트 설정이 계산한 값을 씁니다.
        private void RefreshSheetList()
        {
            if (this == null)
            {
                return;
            }

            bool isKnown = _changeCursor >= 0 && SpriteSheetChangeLog.TryCollect(_changeCursor, _changedPaths);
            _changeCursor = SpriteSheetChangeLog.Position;
            _settingsGui?.Refresh();

            HashSet<SpriteSheetAsset> previousStale = _staleSheets;
            HashSet<SpriteSheetAsset> previousChecked = new HashSet<SpriteSheetAsset>(_checkedSheets);
            _staleSheets = new HashSet<SpriteSheetAsset>();
            _checkedSheets.Clear();
            _sheets.Clear();
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(SpriteSheetAsset)))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                SpriteSheetAsset sheet = AssetDatabase.LoadAssetAtPath<SpriteSheetAsset>(path);
                if (sheet == null)
                {
                    continue;
                }

                _sheets.Add(sheet);
                _checkedSheets.Add(sheet);
                bool isStale;
                if (_settingsGui != null && _settingsGui.Sheet == sheet)
                {
                    isStale = _settingsGui.IsStale;
                }
                else if (isKnown && previousChecked.Contains(sheet) && !EditorUtility.IsDirty(sheet) && !SpriteSheetChangeLog.MayAffect(sheet, path, _changedPaths))
                {
                    isStale = previousStale.Contains(sheet);
                }
                else
                {
                    isStale = SpriteSheetBaker.GetSourceKind(sheet) != SpriteSheetSourceKind.None && SpriteSheetBaker.IsStale(sheet);
                }

                if (isStale)
                {
                    _staleSheets.Add(sheet);
                }
            }

            _sheets.Sort((a, b) => NaturalStringComparer.Instance.Compare(a.name, b.name));
            _sheetRowContents.Clear();
            _timelineOwners = SpriteTimelineBaker.FindAssetsFor(_sheet);
            Repaint();
        }

        //== 시트 목록 줄의 글자와 도움말. 이름이 바뀌었으면 다시 만듭니다.
        private GUIContent GetSheetRowContent(SpriteSheetAsset sheet)
        {
            bool isStale = _staleSheets.Contains(sheet);
            string label = isStale ? sheet.name + "  ●" : sheet.name;
            if (!_sheetRowContents.TryGetValue(sheet, out GUIContent content) || content.text != label)
            {
                content = new GUIContent(label, isStale ? "다시 굽기 필요. Scene·Hierarchy 로 끌면 캐릭터를 만듭니다." : AssetDatabase.GetAssetPath(sheet) + "\nScene·Hierarchy 로 끌면 캐릭터를 만듭니다.");
                _sheetRowContents[sheet] = content;
            }

            return content;
        }

        #endregion

        #region Private Helpers - Selection

        private void SelectSheet(SpriteSheetAsset sheet)
        {
            ClearFocus();

            //== 시트를 고르면 새 시트 만들기 단계는 닫습니다.
            if (sheet != null)
            {
                ResetCreateState();
            }

            if (_sheet != sheet)
            {
                _selectedClip = sheet != null && sheet.Clips.Count > 0 ? 0 : -1;
                _previewLoop = _selectedClip < 0 || sheet.Clips[_selectedClip] == null || sheet.Clips[_selectedClip].loop;
                _selectedClipFrame = -1;
                _selectedFrames.Clear();
            }

            _sheet = sheet;
            BindSheet();
            Repaint();
        }

        private void BindSheet()
        {
            InvalidateViewCaches();
            _serialized = _sheet != null ? new SerializedObject(_sheet) : null;
            _settingsGui?.Bind(_sheet);
            _timelineOwners = SpriteTimelineBaker.FindAssetsFor(_sheet);
            _clipFrameList = null;
            ClampSelection();
            RestartPreview();
        }

        //== 프레임을 격자에서 고르고, 그 프레임을 쓰는 첫 애니메이션의 그 칸으로 미리보기를 옮깁니다.
        private void FocusFrame(string frameName)
        {
            int frameIndex = _sheet != null ? _sheet.FindFrameIndex(frameName) : -1;
            if (frameIndex < 0)
            {
                return;
            }

            ExitFrameView();
            _selectedFrames.Clear();
            _selectedFrames.Add(frameIndex);
            _anchorFrame = frameIndex;
            for (int clipIndex = 0; clipIndex < _sheet.Clips.Count; clipIndex++)
            {
                SpriteClip clip = _sheet.Clips[clipIndex];
                int step = clip?.frames != null ? clip.frames.FindIndex(clipFrame => clipFrame != null && clipFrame.frame == frameName) : -1;
                if (step < 0)
                {
                    continue;
                }

                _selectedClip = clipIndex;
                _clipFrameList = null;
                _previewLoop = clip.loop;
                RestartPreview();
                _selectedClipFrame = step;
                SeekPreviewToClipFrame(step);
                ShowNotification(new GUIContent($"'{frameName}' · 오른쪽 아래에서 기준점을 만드세요"));
                Repaint();
                return;
            }

            ShowNotification(new GUIContent($"'{frameName}' 을 쓰는 애니메이션이 없어 기준점을 편집할 수 없습니다. 먼저 애니메이션에 넣으세요."));
            Repaint();
        }

        private void ClampSelection()
        {
            int clipCount = _sheet != null ? _sheet.Clips.Count : 0;
            if (_selectedClip >= clipCount)
            {
                _selectedClip = clipCount - 1;
            }

            SpriteClip clip = SelectedClip;
            int frameCount = clip?.frames?.Count ?? 0;
            if (_selectedClipFrame >= frameCount)
            {
                _selectedClipFrame = frameCount - 1;
            }
        }

        private SpriteClip SelectedClip
        {
            get { return _sheet != null && _selectedClip >= 0 && _selectedClip < _sheet.Clips.Count ? _sheet.Clips[_selectedClip] : null; }
        }

        private SerializedProperty SelectedClipProperty
        {
            get
            {
                if (_serialized == null || SelectedClip == null)
                {
                    return null;
                }

                SerializedProperty clips = _serialized.FindProperty("_clips");
                return _selectedClip < clips.arraySize ? clips.GetArrayElementAtIndex(_selectedClip) : null;
            }
        }

        //== 편집이 반영되면 재생용 시간표를 다시 만들고 미리보기를 새 내용으로 이어 갑니다.
        private void OnSheetEdited()
        {
            InvalidateViewCaches();
            _sheet.MarkDirty();
            ClampSelection();
            RestartPreview(keepTime: true);
        }

        private void OnUndoRedo()
        {
            if (_sheet == null)
            {
                return;
            }

            InvalidateViewCaches();

            _serialized?.Update();
            _clipFrameList = null;

            //== Undo 로 타임라인 에셋의 소유 목록이 바뀌었을 수 있으므로 이름 캐시를 비웁니다.
            foreach (SpriteTimelineAsset owner in _timelineOwners)
            {
                owner?.InvalidateCaches();
            }

            OnSheetEdited();
            _settingsGui?.Refresh();
            Repaint();
        }

        //== 편집·Undo·시트 바꾸기 뒤에 그리기용 캐시(쓰인 프레임 이름, 미리보기 범위)를 다시 만들게 합니다.
        private void InvalidateViewCaches()
        {
            _isUsedFramesDirty = true;
            _isLayoutDirty = true;
        }

        //== 고른 대상이 바뀔 때 입력 중이던 글자가 새 대상에 들어가지 않게 입력 포커스를 풉니다.
        private static void ClearFocus()
        {
            GUIUtility.keyboardControl = 0;
            EditorGUIUtility.editingTextField = false;
        }

        //== 같은 이름이 둘 이상이거나 이름이 비어 있으면 이름으로 찾는 미리보기가 다른 애니메이션을 가리키므로 따로 다룹니다.
        private bool IsSelectedClipValid
        {
            get
            {
                SpriteClip clip = SelectedClip;
                return clip != null && !string.IsNullOrEmpty(clip.name) && _sheet.FindClip(clip.name) == clip;
            }
        }

        //== 이 이름의 애니메이션(isClip) 또는 프레임을 만든 타임라인 에셋. 없으면 null.
        private SpriteTimelineAsset FindTimelineOwner(string name, bool isClip)
        {
            foreach (SpriteTimelineAsset owner in _timelineOwners)
            {
                if (owner != null && (isClip ? owner.OwnsClip(name) : owner.OwnsFrame(name)))
                {
                    return owner;
                }
            }

            return null;
        }

        private static void DrawSeparator(Rect rect)
        {
            EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(0.1f, 0.1f, 0.1f) : new Color(0.6f, 0.6f, 0.6f));
        }

        #endregion
    }
}
