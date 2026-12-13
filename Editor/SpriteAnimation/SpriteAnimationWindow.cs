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
    /// 왼쪽은 프로젝트의 시트 목록, 가운데는 프레임 격자, 오른쪽은 애니메이션과 칸 목록, 아래는 미리보기와 타임라인입니다.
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

        #endregion

        #region Fields

        [SerializeField] private SpriteSheetAsset _sheet;
        [SerializeField] private int _selectedClip = -1;
        [SerializeField] private int _selectedClipFrame = -1;
        [SerializeField] private string _sheetSearch = string.Empty;

        private SerializedObject _serialized;
        private Vector2 _sheetScroll;
        private List<SpriteSheetAsset> _sheets = new List<SpriteSheetAsset>();
        private HashSet<SpriteSheetAsset> _staleSheets = new HashSet<SpriteSheetAsset>();
        private bool _isListChanged;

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

        #endregion

        #region Unity Messages

        //== 시트 에셋을 더블클릭하면 이 창으로 엽니다.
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

        private void OnEnable()
        {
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
            StopPreview();
        }

        private void OnGUI()
        {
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

            if (_sheet == null || _serialized == null)
            {
                GUI.Label(new Rect(frameRect.x + 12f, frameRect.y + 12f, 520f, 60f), "왼쪽에서 시트를 고르거나, 위의 \"폴더에서 새 시트\" 로 만드세요.\n프레임 이미지 폴더를 Project 창에서 우클릭해 Create > Cocoa > Lib > Sprite Sheet from Folder 로도 만들 수 있습니다.", EditorStyles.wordWrappedLabel);
                return;
            }

            DrawFrameGrid(frameRect);
            DrawSeparator(new Rect(clipRect.x - 1f, body.y, 1f, clipRect.height));
            DrawClipPanel(clipRect);
            DrawSeparator(new Rect(bottomRect.x, bottomRect.y - 1f, bottomRect.width, 1f));
            DrawBottom(bottomRect);

            //== 칸 목록이 순서 바꾸기·삭제를 이미 적용했어도 미리보기를 다시 맞추도록 함께 봅니다.
            bool applied = _serialized.ApplyModifiedProperties();
            if (applied || _isListChanged)
            {
                _isListChanged = false;
                OnSheetEdited();
            }
        }

        #endregion

        #region Private Helpers - Toolbar

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUI.BeginChangeCheck();
                SpriteSheetAsset picked = (SpriteSheetAsset)EditorGUILayout.ObjectField(_sheet, typeof(SpriteSheetAsset), false, GUILayout.Width(220f));
                if (EditorGUI.EndChangeCheck())
                {
                    SelectSheet(picked);
                }

                if (GUILayout.Button(new GUIContent("폴더에서 새 시트", "프레임 이미지 폴더를 골라 시트를 만들고 굽습니다."), EditorStyles.toolbarButton, GUILayout.Width(100f)))
                {
                    CreateSheetFromFolder();
                }

                if (GUILayout.Button(new GUIContent("JSON 가져오기", "Aseprite 나 TexturePacker 에서 내보낸 JSON 으로 시트를 만듭니다. 텍스처는 JSON 과 함께 프로젝트에 있어야 합니다."), EditorStyles.toolbarButton, GUILayout.Width(84f)))
                {
                    CreateSheetFromJson();
                }

                using (new EditorGUI.DisabledScope(_sheet == null))
                {
                    bool isStale = _sheet != null && _staleSheets.Contains(_sheet);
                    string bakeLabel = SpriteSheetBaker.IsImported(_sheet) ? "다시 가져오기" : "굽기";
                    if (GUILayout.Button(new GUIContent(isStale ? bakeLabel + " ●" : bakeLabel, isStale ? "원본이나 설정이 바뀌어 다시 구워야 합니다." : "원본으로 다시 만듭니다."), EditorStyles.toolbarButton, GUILayout.Width(84f)))
                    {
                        BakeCurrent();
                    }

                    if (GUILayout.Button(new GUIContent("굽기 설정", "인스펙터에서 원본 폴더와 굽기 설정을 봅니다."), EditorStyles.toolbarButton, GUILayout.Width(64f)))
                    {
                        Selection.activeObject = _sheet;
                        EditorGUIUtility.PingObject(_sheet);
                    }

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

        private void CreateSheetFromFolder()
        {
            string absolute = EditorUtility.OpenFolderPanel("프레임 이미지 폴더", Application.dataPath, string.Empty);
            if (string.IsNullOrEmpty(absolute))
            {
                return;
            }

            string projectRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..")).Replace('\\', '/');
            absolute = absolute.Replace('\\', '/');
            if (!absolute.StartsWith(projectRoot + "/Assets/", StringComparison.OrdinalIgnoreCase))
            {
                EditorUtility.DisplayDialog("Sprite Animation", "프로젝트의 Assets 안에 있는 폴더(Assets 자체 제외)를 골라 주세요.", "확인");
                GUIUtility.ExitGUI();
                return;
            }

            string folder = absolute.Substring(projectRoot.Length + 1);
            SpriteSheetAsset sheet = SpriteSheetMenu.CreateSheet(folder);
            if (sheet != null)
            {
                ScheduleRefreshSheetList();
                SelectSheet(sheet);
            }

            GUIUtility.ExitGUI();
        }

        private void CreateSheetFromJson()
        {
            string absolute = EditorUtility.OpenFilePanel("Aseprite / TexturePacker JSON", Application.dataPath, "json");
            if (string.IsNullOrEmpty(absolute))
            {
                GUIUtility.ExitGUI();
                return;
            }

            string projectRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..")).Replace('\\', '/');
            absolute = absolute.Replace('\\', '/');
            if (!absolute.StartsWith(projectRoot + "/Assets/", StringComparison.OrdinalIgnoreCase))
            {
                EditorUtility.DisplayDialog("Sprite Animation", "프로젝트의 Assets 안에 있는 JSON 을 골라 주세요.", "확인");
                GUIUtility.ExitGUI();
                return;
            }

            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(absolute.Substring(projectRoot.Length + 1));
            if (sheet != null)
            {
                ScheduleRefreshSheetList();
                SelectSheet(sheet);
            }

            GUIUtility.ExitGUI();
        }

        private void BakeCurrent()
        {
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

            _serialized?.Update();
            _selectedFrames.Clear();
            ScheduleRefreshSheetList();
            RestartPreview();
            GUIUtility.ExitGUI();
        }

        #endregion

        #region Private Helpers - Sheet List

        private void DrawSheetList(Rect area)
        {
            GUILayout.BeginArea(area);
            _sheetSearch = EditorGUILayout.TextField(_sheetSearch ?? string.Empty, EditorStyles.toolbarSearchField);
            _sheetScroll = EditorGUILayout.BeginScrollView(_sheetScroll);
            foreach (SpriteSheetAsset sheet in _sheets)
            {
                if (sheet == null || (!string.IsNullOrEmpty(_sheetSearch) && sheet.name.IndexOf(_sheetSearch, StringComparison.OrdinalIgnoreCase) < 0))
                {
                    continue;
                }

                string label = _staleSheets.Contains(sheet) ? sheet.name + "  ●" : sheet.name;
                GUIStyle style = sheet == _sheet ? EditorStyles.boldLabel : EditorStyles.label;
                Rect row = GUILayoutUtility.GetRect(new GUIContent(label), style, GUILayout.ExpandWidth(true));
                if (sheet == _sheet)
                {
                    EditorGUI.DrawRect(row, new Color(0.24f, 0.48f, 0.9f, 0.3f));
                }

                if (GUI.Button(row, new GUIContent(label, _staleSheets.Contains(sheet) ? "다시 굽기 필요" : AssetDatabase.GetAssetPath(sheet)), style))
                {
                    SelectSheet(sheet);
                }
            }

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        //== 굽기와 저장처럼 프로젝트 변경이 몰려도 목록과 다시 굽기 표시는 한 번만 다시 계산합니다.
        private void ScheduleRefreshSheetList()
        {
            EditorApplication.delayCall -= RefreshSheetList;
            EditorApplication.delayCall += RefreshSheetList;
        }

        private void RefreshSheetList()
        {
            if (this == null)
            {
                return;
            }

            _sheets.Clear();
            _staleSheets.Clear();
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(SpriteSheetAsset)))
            {
                SpriteSheetAsset sheet = AssetDatabase.LoadAssetAtPath<SpriteSheetAsset>(AssetDatabase.GUIDToAssetPath(guid));
                if (sheet == null)
                {
                    continue;
                }

                _sheets.Add(sheet);
                if ((SpriteSheetBaker.IsImported(sheet) || !string.IsNullOrEmpty(sheet.BakeSettings.sourceFolder)) && SpriteSheetBaker.IsStale(sheet))
                {
                    _staleSheets.Add(sheet);
                }
            }

            _sheets.Sort((a, b) => NaturalStringComparer.Instance.Compare(a.name, b.name));
            _timelineOwners = SpriteTimelineBaker.FindAssetsFor(_sheet);
            Repaint();
        }

        #endregion

        #region Private Helpers - Selection

        private void SelectSheet(SpriteSheetAsset sheet)
        {
            ClearFocus();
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
            _serialized = _sheet != null ? new SerializedObject(_sheet) : null;
            _timelineOwners = SpriteTimelineBaker.FindAssetsFor(_sheet);
            _clipFrameList = null;
            ClampSelection();
            RestartPreview();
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

            _serialized?.Update();
            _clipFrameList = null;
            OnSheetEdited();
            Repaint();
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
