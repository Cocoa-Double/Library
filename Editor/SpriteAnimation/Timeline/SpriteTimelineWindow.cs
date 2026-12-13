using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 시트의 애니메이션과 프레임을 레이어로 겹쳐 새 애니메이션을 만드는 타임라인 창입니다. 메뉴 Cocoa > Lib > Sprite Timeline, 또는 타임라인 에셋을 더블클릭해 엽니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 왼쪽은 타임라인 목록과 굽기, 가운데는 재생 위치의 겹친 모습, 오른쪽은 고른 블록의 설정, 아래는 레이어와 블록을 놓는 타임라인입니다.
    /// 트랙을 우클릭해 블록을 추가하고, 블록을 끌어 옮기거나 양 끝을 끌어 길이를 바꿉니다. 10 ms 격자, 다른 블록의 끝, 재료 프레임이 바뀌는 시각에 붙으며 Alt 를 누르면 붙지 않습니다.
    /// </para>
    /// <para>
    /// 미리보기는 굽기와 같은 배치 계산(SpriteTimelineResolver)을 쓰므로 보이는 위치가 구운 결과와 같습니다. 모든 편집은 Undo 가 됩니다.
    /// 시트 이름 목록·애니메이션 시간표는 시트가 바뀔 때만, 구간 나누기는 편집 뒤 Layout 이벤트에서 한 번만 다시 만듭니다.
    /// </para>
    /// </remarks>
    public sealed partial class SpriteTimelineWindow : EditorWindow
    {
        #region Constants

        private const float SidePanelWidth = 230f;
        private const float InspectorWidth = 270f;
        private const float TimelineHeight = 240f;
        private const int MaxMs = 3600000;
        private const string CreateForSheetMenu = "Assets/Create/Cocoa/Lib/Sprite Timeline for Sheet";

        #endregion

        #region Fields

        [SerializeField] private SpriteTimelineAsset _asset;
        [SerializeField] private int _selectedTimeline = -1;
        [SerializeField] private int _selectedLayer = -1;
        [SerializeField] private int _selectedBlock = -1;

        private Vector2 _sideScroll;
        private SpriteSheetBaker.Report _lastReport;
        private string _lastReportText;
        private MessageType _lastReportType;

        //== 시트가 바뀔 때만 다시 만드는 캐시: 이름 목록, 드롭다운 항목, 애니메이션 시간표, 기준점 항목.
        private bool _isSheetCacheDirty = true;
        private SpriteSheetAsset _cachedSheet;
        private readonly Dictionary<string, SpriteTimelineResolver.ClipSchedule> _schedules = new Dictionary<string, SpriteTimelineResolver.ClipSchedule>(StringComparer.Ordinal);
        private readonly Dictionary<string, GUIContent[]> _socketOptions = new Dictionary<string, GUIContent[]>(StringComparer.Ordinal);
        private readonly Dictionary<string, string[]> _socketNames = new Dictionary<string, string[]>(StringComparer.Ordinal);
        private readonly Dictionary<string, GUIContent[]> _missingSourceOptions = new Dictionary<string, GUIContent[]>(StringComparer.Ordinal);
        private string[] _clipNames = new string[0];
        private GUIContent[] _clipContents = new GUIContent[0];
        private string[] _clipLabels = new string[0];
        private string[] _frameNames = new string[0];
        private GUIContent[] _frameContents = new GUIContent[0];
        private string[] _frameLabels = new string[0];

        //== 편집 뒤 다시 만드는 캐시: 구간 나누기와 경고. Layout 이벤트에서만 다시 만듭니다.
        private bool _isResolveDirty = true;
        private SpriteTimelineResolver.Result _resolved;
        private string _warningText;

        private bool _isStaleDirty = true;
        private bool _isStale;
        private int _emptyTimelineCount;

        #endregion

        #region Public API

        [MenuItem("Cocoa/Lib/Sprite Timeline", priority = 111)]
        private static void OpenFromMenu()
        {
            Open();
        }

        /// <summary>창을 엽니다.</summary>
        public static SpriteTimelineWindow Open()
        {
            SpriteTimelineWindow window = GetWindow<SpriteTimelineWindow>();
            window.titleContent = new GUIContent("Sprite Timeline");
            window.minSize = new Vector2(900f, 560f);
            return window;
        }

        /// <summary>창을 열고 타임라인 에셋을 고릅니다.</summary>
        public static void Open(SpriteTimelineAsset asset)
        {
            Open().SelectAsset(asset);
        }

        /// <summary>
        /// 시트의 타임라인 에셋을 엽니다. 이미 그 시트를 대상으로 하는 에셋이 있으면 그것을, 없으면 시트 옆에 "시트이름_Timeline.asset" 을 만들어 엽니다.
        /// </summary>
        public static SpriteTimelineAsset OpenForSheet(SpriteSheetAsset sheet)
        {
            if (sheet == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(sheet)))
            {
                return null;
            }

            List<SpriteTimelineAsset> existing = SpriteTimelineBaker.FindAssetsFor(sheet);
            SpriteTimelineAsset asset = existing.Count > 0 ? existing[0] : null;
            if (asset == null)
            {
                string sheetPath = AssetDatabase.GetAssetPath(sheet);
                string directory = System.IO.Path.GetDirectoryName(sheetPath)?.Replace('\\', '/');
                string path = AssetDatabase.GenerateUniqueAssetPath($"{directory}/{sheet.name}_Timeline.asset");
                asset = CreateInstance<SpriteTimelineAsset>();
                asset.Sheet = sheet;
                AssetDatabase.CreateAsset(asset, path);
                AssetDatabase.SaveAssets();
            }

            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
            Open(asset);
            return asset;
        }

        #endregion

        #region Menu Items

        [MenuItem(CreateForSheetMenu, false, 214)]
        private static void CreateForSelectedSheet()
        {
            OpenForSheet(Selection.activeObject as SpriteSheetAsset);
        }

        [MenuItem(CreateForSheetMenu, true)]
        private static bool ValidateCreateForSelectedSheet()
        {
            return Selection.activeObject is SpriteSheetAsset;
        }

        #endregion

        #region Unity Messages

        //== 타임라인 에셋을 더블클릭하면 이 창으로 엽니다. Unity 6.3 이상에서 인스턴스 ID API 가 사용 중단 경고를 내므로 경고만 끕니다.
#pragma warning disable 618
        [OnOpenAsset]
        private static bool OnOpenAsset(int instanceId, int line)
        {
            if (EditorUtility.InstanceIDToObject(instanceId) is SpriteTimelineAsset asset)
            {
                Open(asset);
                return true;
            }

            return false;
        }
#pragma warning restore 618

        private void OnEnable()
        {
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.projectChanged += OnProjectChanged;
            EditorApplication.update += OnEditorUpdate;
            _isSheetCacheDirty = true;
            _isResolveDirty = true;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorApplication.projectChanged -= OnProjectChanged;
            EditorApplication.update -= OnEditorUpdate;
            FinishBlockDrag();
            _isPlaying = false;
        }

        //== 다른 창(시트 편집 창 등)에서 시트를 고쳤을 수 있으므로 돌아올 때 다시 계산합니다.
        private void OnFocus()
        {
            _isSheetCacheDirty = true;
            _isResolveDirty = true;
            _isStaleDirty = true;
        }

        //== 끌기 중에 다른 창으로 가면 끌기를 그 자리에서 마칩니다.
        private void OnLostFocus()
        {
            FinishBlockDrag();
        }

        private void OnGUI()
        {
            //== 컨트롤 수가 바뀌는 다시 계산은 Layout 이벤트에서만 해 Layout 과 다른 이벤트의 컨트롤이 어긋나지 않게 합니다.
            if (UnityEngine.Event.current.type == EventType.Layout)
            {
                RefreshCaches();
            }

            DrawToolbar();
            float top = EditorGUIUtility.singleLineHeight + 4f;
            if (_asset == null)
            {
                DrawEmpty(new Rect(12f, top + 12f, position.width - 24f, position.height - top - 24f));
                return;
            }

            Rect body = new Rect(0f, top, position.width, position.height - top);
            Rect side = new Rect(body.x, body.y, SidePanelWidth, body.height);
            Rect timeline = new Rect(side.xMax, body.yMax - TimelineHeight, body.width - side.width, TimelineHeight);
            Rect inspector = new Rect(body.xMax - InspectorWidth, body.y, InspectorWidth, body.height - TimelineHeight);
            Rect preview = new Rect(side.xMax, body.y, inspector.x - side.xMax, body.height - TimelineHeight);

            DrawSidePanel(side);
            DrawSeparator(new Rect(side.xMax - 1f, body.y, 1f, body.height));
            DrawPreview(preview);
            DrawSeparator(new Rect(inspector.x - 1f, body.y, 1f, inspector.height));
            DrawInspector(inspector);
            DrawSeparator(new Rect(timeline.x, timeline.y - 1f, timeline.width, 1f));
            DrawTimeline(timeline);
            HandleKeyboard();
        }

        #endregion

        #region Private Helpers - Toolbar

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUI.BeginChangeCheck();
                SpriteTimelineAsset picked = (SpriteTimelineAsset)EditorGUILayout.ObjectField(_asset, typeof(SpriteTimelineAsset), false, GUILayout.Width(220f));
                if (EditorGUI.EndChangeCheck())
                {
                    SelectAsset(picked);
                    GUIUtility.ExitGUI();
                }

                if (_asset != null)
                {
                    GUILayout.Label("시트", EditorStyles.miniLabel, GUILayout.Width(26f));
                    EditorGUI.BeginChangeCheck();
                    SpriteSheetAsset sheet = (SpriteSheetAsset)EditorGUILayout.ObjectField(_asset.Sheet, typeof(SpriteSheetAsset), false, GUILayout.Width(200f));
                    if (EditorGUI.EndChangeCheck())
                    {
                        //== 이전 시트의 결과를 지울지 묻고 소유 기록을 정리합니다.
                        SpriteTimelineBaker.ChangeSheet(_asset, sheet);
                        _isSheetCacheDirty = true;
                        MarkEdited();
                        GUIUtility.ExitGUI();
                    }

                    using (new EditorGUI.DisabledScope(_asset.Sheet == null))
                    {
                        if (GUILayout.Button(new GUIContent("시트 편집 창", "재료 애니메이션, 프레임, 기준점을 편집하는 창을 엽니다."), EditorStyles.toolbarButton, GUILayout.Width(76f)))
                        {
                            SpriteAnimationWindow.Open(_asset.Sheet);
                        }

                        if (GUILayout.Button(new GUIContent(_isStale ? "굽기 ●" : "굽기", _isStale ? "타임라인이나 재료가 바뀌어 다시 구워야 합니다." : "모든 타임라인을 다시 굽습니다."), EditorStyles.toolbarButton, GUILayout.Width(56f)))
                        {
                            BakeAsset();
                        }
                    }
                }

                GUILayout.FlexibleSpace();
                if (_resolved != null && _resolved.Error == null)
                {
                    GUILayout.Label($"길이 {_resolved.LengthMs} ms · 구간 {_resolved.Segments.Count}", EditorStyles.miniLabel);
                }
            }
        }

        private void DrawEmpty(Rect area)
        {
            GUILayout.BeginArea(area);
            GUILayout.Label("위에서 타임라인 에셋을 고르거나, 시트를 골라 타임라인 에셋을 만드세요.\n시트 에셋을 Project 창에서 우클릭해 Create > Cocoa > Lib > Sprite Timeline for Sheet 로도 만들 수 있습니다.", EditorStyles.wordWrappedLabel);
            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            SpriteSheetAsset sheet = (SpriteSheetAsset)EditorGUILayout.ObjectField(new GUIContent("시트로 만들기", "이 시트의 타임라인 에셋을 열거나 새로 만듭니다."), null, typeof(SpriteSheetAsset), false);
            if (EditorGUI.EndChangeCheck() && sheet != null)
            {
                OpenForSheet(sheet);
                GUIUtility.ExitGUI();
            }

            GUILayout.EndArea();
        }

        private void BakeAsset()
        {
            _isPlaying = false;
            FinishBlockDrag();
            _lastReport = SpriteTimelineBaker.Bake(_asset);
            if (_lastReport.Success)
            {
                bool hasFailures = SpriteTimelineBaker.IsPartial(_asset);
                ShowNotification(new GUIContent(hasFailures ? "일부 타임라인이 실패했습니다" : $"결과 프레임 {_lastReport.FrameCount} 개, 텍스처 {_lastReport.PageCount} 장"));
                string message = $"[SpriteTimeline] '{_asset.name}' 을 구웠습니다. 결과 프레임 {_lastReport.FrameCount} 개(텍스처에 들어간 그림 {_lastReport.UniqueCount} 개), 텍스처 {_lastReport.PageCount} 장.";
                if (hasFailures)
                {
                    Debug.LogWarning(message + "\n" + string.Join("\n", _lastReport.Warnings), _asset);
                }
                else
                {
                    Debug.Log(message, _asset);
                }
            }
            else
            {
                Debug.LogError($"[SpriteTimeline] '{_asset.name}' 굽기 실패: {_lastReport.Error}", _asset);
            }

            //== 보고서 글은 굽기마다 한 번만 만듭니다.
            if (!_lastReport.Success)
            {
                _lastReportText = "굽기 실패: " + _lastReport.Error;
                _lastReportType = MessageType.Error;
            }
            else
            {
                _lastReportText = $"결과 프레임 {_lastReport.FrameCount} 개 (텍스처에 들어간 그림 {_lastReport.UniqueCount} 개), 텍스처 {_lastReport.PageCount} 장.";
                if (_lastReport.Warnings.Count > 0)
                {
                    _lastReportText += "\n" + string.Join("\n", _lastReport.Warnings);
                }

                _lastReportType = _lastReport.Warnings.Count > 0 ? MessageType.Warning : MessageType.Info;
            }

            _isSheetCacheDirty = true;
            _isResolveDirty = true;
            _isStaleDirty = true;

            //== 오래 걸린 작업과 진행 표시줄 뒤에는 레이아웃이 어긋나므로 이번 그리기를 끝냅니다.
            GUIUtility.ExitGUI();
        }

        #endregion

        #region Private Helpers - Side Panel

        private void DrawSidePanel(Rect area)
        {
            GUILayout.BeginArea(new Rect(area.x + 6f, area.y + 4f, area.width - 10f, area.height - 8f));
            _sideScroll = EditorGUILayout.BeginScrollView(_sideScroll);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("타임라인", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("+", "타임라인 추가"), EditorStyles.miniButtonLeft, GUILayout.Width(24f)))
                {
                    AddTimeline();
                }

                using (new EditorGUI.DisabledScope(SelectedTimeline == null))
                {
                    if (GUILayout.Button(new GUIContent("복제", "고른 타임라인 복제"), EditorStyles.miniButtonMid, GUILayout.Width(40f)))
                    {
                        DuplicateTimeline();
                    }

                    if (GUILayout.Button(new GUIContent("-", "고른 타임라인 삭제"), EditorStyles.miniButtonRight, GUILayout.Width(24f)))
                    {
                        RemoveTimeline();
                    }
                }
            }

            List<SpriteTimeline> timelines = _asset.Timelines;
            for (int i = 0; i < timelines.Count; i++)
            {
                SpriteTimeline timeline = timelines[i];
                string label = string.IsNullOrEmpty(timeline?.name) ? "(이름 없음)" : timeline.name;
                Rect row = GUILayoutUtility.GetRect(new GUIContent(label), EditorStyles.label, GUILayout.ExpandWidth(true));
                if (i == _selectedTimeline)
                {
                    EditorGUI.DrawRect(row, new Color(0.24f, 0.48f, 0.9f, 0.3f));
                }

                if (GUI.Button(row, label, i == _selectedTimeline ? EditorStyles.boldLabel : EditorStyles.label))
                {
                    ClearFocus();
                    SelectTimeline(i);
                    GUIUtility.ExitGUI();
                }
            }

            if (timelines.Count == 0)
            {
                EditorGUILayout.HelpBox("+ 로 타임라인을 추가하세요. 타임라인 하나가 결과 애니메이션 하나가 됩니다.", MessageType.Info);
            }

            SpriteTimeline selected = SelectedTimeline;
            if (selected != null)
            {
                EditorGUILayout.Space(6f);
                DrawTimelineSettings(selected);
            }

            EditorGUILayout.Space(6f);
            DrawOutputSettings();
            EditorGUILayout.Space(6f);
            DrawBakeStatus();

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawTimelineSettings(SpriteTimeline timeline)
        {
            EditorGUI.BeginChangeCheck();
            string newName = EditorGUILayout.DelayedTextField(new GUIContent("이름", "결과 애니메이션 이름이 됩니다."), timeline.name ?? string.Empty);
            if (EditorGUI.EndChangeCheck())
            {
                RenameTimeline(timeline, newName.Trim());
            }

            EditorGUI.BeginChangeCheck();
            bool loop = EditorGUILayout.Toggle(new GUIContent("반복", "구운 애니메이션을 반복할지. 한 번만 재생할 애니메이션(예: 숨쉬기 + 깜빡임 한 바퀴)은 끄세요."), timeline.loop);
            int length = EditorGUILayout.DelayedIntField(new GUIContent("길이 (ms)", "0 이면 마지막 블록이 끝나는 시각입니다."), timeline.lengthMs);
            if (EditorGUI.EndChangeCheck())
            {
                bool wasAuto = timeline.lengthMs <= 0;
                RecordUndo("타임라인 설정");
                timeline.loop = loop;
                timeline.lengthMs = Mathf.Clamp(length, 0, MaxMs);
                MarkEdited();

                //== 자동 길이 안내 줄이 생기거나 사라지면 컨트롤 수가 바뀌므로 이번 그리기를 끝냅니다.
                if (wasAuto != timeline.lengthMs <= 0)
                {
                    GUIUtility.ExitGUI();
                }
            }

            if (timeline.lengthMs <= 0)
            {
                EditorGUILayout.LabelField($"자동 길이 {SpriteTimelineResolver.GetAutoLength(timeline)} ms", EditorStyles.miniLabel);
            }
        }

        private void DrawOutputSettings()
        {
            GUILayout.Label("굽기 설정", EditorStyles.boldLabel);
            SpriteTimelineOutputSettings output = _asset.Output;
            EditorGUI.BeginChangeCheck();
            int padding = EditorGUILayout.DelayedIntField(new GUIContent("Padding", "그림 사이 여백(픽셀)."), output.padding);
            int extrude = EditorGUILayout.DelayedIntField(new GUIContent("Extrude", "가장자리 픽셀을 바깥으로 늘릴 두께(픽셀)."), output.extrude);
            int maxSize = EditorGUILayout.DelayedIntField(new GUIContent("Max Size", "텍스처 한 장의 최대 크기. 넘치면 여러 장으로 나눕니다."), output.maxSize);
            bool trim = EditorGUILayout.Toggle(new GUIContent("Trim Transparent", "겹친 결과의 투명한 가장자리를 잘라 냅니다."), output.trimTransparent);
            if (EditorGUI.EndChangeCheck())
            {
                RecordUndo("굽기 설정");
                output.padding = Mathf.Clamp(padding, 0, 16);
                output.extrude = Mathf.Clamp(extrude, 0, 16);
                output.maxSize = Mathf.Clamp(maxSize, 64, 8192);
                output.trimTransparent = trim;
                MarkEdited();
            }

            if (_asset.Sheet != null)
            {
                SpriteSheetBakeSettings sheetSettings = _asset.Sheet.BakeSettings;
                EditorGUILayout.LabelField($"필터 {sheetSettings.filterMode}, PPU {sheetSettings.pixelsPerUnit} (시트 설정)", EditorStyles.miniLabel);
            }
        }

        private void DrawBakeStatus()
        {
            if (_asset.Sheet == null)
            {
                EditorGUILayout.HelpBox("위 툴바에서 시트를 지정하세요. 재료를 가져오고 결과를 넣을 시트입니다.", MessageType.Info);
                return;
            }

            if (_isStale)
            {
                string message = string.IsNullOrEmpty(_asset.BakedSignature)
                    ? "아직 굽지 않았습니다."
                    : (SpriteTimelineBaker.IsPartial(_asset) ? "지난 굽기에서 일부 타임라인이 실패했습니다. 고친 뒤 다시 구우세요." : "타임라인이나 재료가 바뀌었습니다. 다시 구워야 합니다.");
                EditorGUILayout.HelpBox(message, MessageType.Warning);
            }
            else if (_emptyTimelineCount == 0)
            {
                EditorGUILayout.HelpBox($"최신 상태입니다. 결과 애니메이션 {_asset.OwnedClips.Count} 개, 프레임 {_asset.OwnedFrames.Count} 개, 텍스처 {_asset.Pages.Count} 장.", MessageType.None);
            }

            //== 비어 있는 타임라인은 굽기에서 건너뛰고 예전 결과를 남기므로, 최신으로 보이지 않게 따로 알립니다.
            if (_emptyTimelineCount > 0)
            {
                EditorGUILayout.HelpBox($"비어 있는 타임라인 {_emptyTimelineCount}개: 예전 결과 유지. 블록을 넣거나 레이어를 켜야 다시 구워집니다.", MessageType.Warning);
            }

            if (GUILayout.Button(_isStale ? "굽기 (필요)" : "굽기", GUILayout.Height(26f)))
            {
                BakeAsset();
            }

            if (_lastReportText != null)
            {
                EditorGUILayout.HelpBox(_lastReportText, _lastReportType);
            }

            if (!string.IsNullOrEmpty(_warningText))
            {
                EditorGUILayout.HelpBox(_warningText, MessageType.Warning);
            }
        }

        #endregion

        #region Private Helpers - Timeline Edits

        private void AddTimeline()
        {
            ClearFocus();
            RecordUndo("타임라인 추가");
            SpriteTimeline timeline = new SpriteTimeline { name = MakeUniqueTimelineName("timeline"), loop = true, lengthMs = 0 };
            SpriteTimelineLayer layer = new SpriteTimelineLayer { name = "base", muted = false };
            timeline.layers.Add(layer);

            //== 시트의 첫 애니메이션을 바닥 레이어에 깔아 둡니다.
            if (_clipNames.Length > 0)
            {
                SpriteTimelineResolver.ClipSchedule schedule = GetSchedule(_clipNames[0]);
                layer.blocks.Add(CreateBlock(SpriteTimelineBlockKind.Clip, _clipNames[0], 0, schedule != null ? schedule.LengthMs : 100));
            }

            _asset.Timelines.Add(timeline);
            MarkEdited();
            SelectTimeline(_asset.Timelines.Count - 1);
            GUIUtility.ExitGUI();
        }

        private void DuplicateTimeline()
        {
            ClearFocus();
            SpriteTimeline source = SelectedTimeline;
            if (source == null)
            {
                return;
            }

            RecordUndo("타임라인 복제");
            SpriteTimeline copy = JsonUtility.FromJson<SpriteTimeline>(JsonUtility.ToJson(source));
            copy.name = MakeUniqueTimelineName((source.name ?? "timeline") + "_copy");
            _asset.Timelines.Insert(_selectedTimeline + 1, copy);
            MarkEdited();
            SelectTimeline(_selectedTimeline + 1);
            GUIUtility.ExitGUI();
        }

        private void RemoveTimeline()
        {
            ClearFocus();
            SpriteTimeline timeline = SelectedTimeline;
            if (timeline == null)
            {
                return;
            }

            if (!EditorUtility.DisplayDialog("타임라인 삭제", $"'{timeline.name}' 을 지울까요? 다시 구우면 이 타임라인이 만든 애니메이션도 시트에서 빠집니다. Undo 로 되돌릴 수 있습니다.", "삭제", "취소"))
            {
                GUIUtility.ExitGUI();
                return;
            }

            RecordUndo("타임라인 삭제");
            _asset.Timelines.RemoveAt(_selectedTimeline);
            MarkEdited();
            SelectTimeline(Mathf.Min(_selectedTimeline, _asset.Timelines.Count - 1));
            GUIUtility.ExitGUI();
        }

        private void RenameTimeline(SpriteTimeline timeline, string newName)
        {
            if (newName == timeline.name)
            {
                return;
            }

            if (newName.Length == 0)
            {
                ShowNotification(new GUIContent("이름을 비울 수 없습니다."));
                return;
            }

            if (GetReservedNames(timeline).Contains(newName))
            {
                ShowNotification(new GUIContent($"'{newName}' 은 이미 있는 타임라인이나 애니메이션 이름입니다."));
                return;
            }

            RecordUndo("타임라인 이름 바꾸기");
            timeline.name = newName;
            MarkEdited();
        }

        //== 타임라인 이름으로 쓸 수 없는 이름: 다른 타임라인 이름과, 이 에셋이 만들지 않은 시트의 애니메이션 이름.
        private HashSet<string> GetReservedNames(SpriteTimeline except)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteTimeline timeline in _asset.Timelines)
            {
                if (timeline != null && timeline != except && !string.IsNullOrEmpty(timeline.name))
                {
                    names.Add(timeline.name);
                }
            }

            if (_asset.Sheet != null)
            {
                foreach (SpriteClip clip in _asset.Sheet.Clips)
                {
                    if (clip != null && !string.IsNullOrEmpty(clip.name) && !_asset.OwnsClip(clip.name))
                    {
                        names.Add(clip.name);
                    }
                }
            }

            return names;
        }

        private string MakeUniqueTimelineName(string name)
        {
            return SpriteEditorGui.MakeUnique(name, GetReservedNames(null));
        }

        private static SpriteTimelineBlock CreateBlock(SpriteTimelineBlockKind kind, string source, int startMs, int durationMs)
        {
            return new SpriteTimelineBlock
            {
                kind = kind,
                source = source,
                startMs = Mathf.Clamp(startMs, 0, MaxMs),
                durationMs = Mathf.Clamp(durationMs, 1, MaxMs),
                clipOffsetMs = 0,
                loopMode = SpriteTimelineLoopMode.FollowClip,
                offset = Vector2Int.zero,
                alignSocket = string.Empty,
            };
        }

        #endregion

        #region Private Helpers - Selection

        private void SelectAsset(SpriteTimelineAsset asset)
        {
            ClearFocus();
            FinishBlockDrag();
            if (_asset != asset)
            {
                _selectedTimeline = asset != null && asset.Timelines.Count > 0 ? 0 : -1;
                _selectedLayer = -1;
                _selectedBlock = -1;
                _playheadMs = 0;
                _isPlaying = false;
                _lastReport = null;
                _lastReportText = null;
            }

            _asset = asset;
            _isSheetCacheDirty = true;
            _isResolveDirty = true;
            _isStaleDirty = true;
            Repaint();
        }

        private void SelectTimeline(int index)
        {
            if (index != _selectedTimeline)
            {
                _selectedLayer = -1;
                _selectedBlock = -1;
                _playheadMs = 0;
                _isPlaying = false;
            }

            _selectedTimeline = index;
            _isResolveDirty = true;
            Repaint();
        }

        private SpriteTimeline SelectedTimeline
        {
            get { return _asset != null && _selectedTimeline >= 0 && _selectedTimeline < _asset.Timelines.Count ? _asset.Timelines[_selectedTimeline] : null; }
        }

        private SpriteTimelineLayer SelectedLayer
        {
            get { return GetLayer(SelectedTimeline, _selectedLayer); }
        }

        private SpriteTimelineBlock SelectedBlock
        {
            get { return GetBlock(SelectedLayer, _selectedBlock); }
        }

        //== Undo 로 목록이 줄었을 수 있으므로 번호는 항상 범위를 확인해 꺼냅니다.
        private static SpriteTimelineLayer GetLayer(SpriteTimeline timeline, int index)
        {
            return timeline?.layers != null && index >= 0 && index < timeline.layers.Count ? timeline.layers[index] : null;
        }

        private static SpriteTimelineBlock GetBlock(SpriteTimelineLayer layer, int index)
        {
            return layer?.blocks != null && index >= 0 && index < layer.blocks.Count ? layer.blocks[index] : null;
        }

        private void ClampSelection()
        {
            int timelineCount = _asset != null ? _asset.Timelines.Count : 0;
            if (_selectedTimeline >= timelineCount)
            {
                _selectedTimeline = timelineCount - 1;
            }
            else if (_selectedTimeline < 0 && timelineCount > 0)
            {
                _selectedTimeline = 0;
            }

            SpriteTimeline timeline = SelectedTimeline;
            int layerCount = timeline?.layers?.Count ?? 0;
            if (_selectedLayer >= layerCount)
            {
                _selectedLayer = layerCount - 1;
            }

            int blockCount = SelectedLayer?.blocks?.Count ?? 0;
            if (_selectedBlock >= blockCount)
            {
                _selectedBlock = -1;
            }
        }

        //== 고른 대상이 바뀔 때 입력 중이던 글자가 새 대상에 들어가지 않게 입력 포커스를 풉니다.
        private static void ClearFocus()
        {
            GUIUtility.keyboardControl = 0;
            EditorGUIUtility.editingTextField = false;
        }

        #endregion

        #region Private Helpers - Data

        private void RecordUndo(string label)
        {
            Undo.RecordObject(_asset, label);
        }

        //== 편집을 반영합니다. 저장 표시를 하고, 구간 나누기를 다음 Layout 에서 다시 합니다.
        private void MarkEdited()
        {
            EditorUtility.SetDirty(_asset);
            _isResolveDirty = true;
            _isStaleDirty = true;
            Repaint();
        }

        private void OnUndoRedo()
        {
            _isSheetCacheDirty = true;
            _isResolveDirty = true;
            _isStaleDirty = true;
            Repaint();
        }

        private void OnProjectChanged()
        {
            _isSheetCacheDirty = true;
            _isResolveDirty = true;
            _isStaleDirty = true;
            Repaint();
        }

        //== Layout 이벤트에서만 부릅니다. 시트 캐시, 구간 나누기, 다시 굽기 필요 여부를 필요한 것만 다시 만듭니다.
        private void RefreshCaches()
        {
            SpriteSheetAsset sheet = _asset != null ? _asset.Sheet : null;
            if (sheet != _cachedSheet)
            {
                _isSheetCacheDirty = true;
            }

            if (_isSheetCacheDirty)
            {
                RebuildSheetCache(sheet);
                _isResolveDirty = true;
            }

            if (_isResolveDirty)
            {
                Resolve();
            }

            //== 다시 굽기 필요 여부는 끌기 중에는 미루고 한 번만 계산합니다.
            if (_isStaleDirty && _dragMode == DragMode.None)
            {
                _isStaleDirty = false;
                _isStale = _asset != null && SpriteTimelineBaker.IsStale(_asset);
                _emptyTimelineCount = SpriteTimelineBaker.CountEmptyTimelines(_asset);
            }
        }

        //== 시트가 바뀌었을 때만: 이름 목록과 드롭다운 항목, 애니메이션 시간표와 기준점 항목을 비우고 다시 만듭니다.
        private void RebuildSheetCache(SpriteSheetAsset sheet)
        {
            _isSheetCacheDirty = false;
            _cachedSheet = sheet;
            _schedules.Clear();
            _socketOptions.Clear();
            _socketNames.Clear();
            _missingSourceOptions.Clear();

            List<string> clipNames = new List<string>();
            List<string> frameNames = new List<string>();
            if (sheet != null)
            {
                //== 다른 창이나 Undo 로 시트가 바뀌었을 수 있으므로 시트의 이름 캐시와 재생용 시간표를 비웁니다.
                sheet.MarkDirty();
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (SpriteClip clip in sheet.Clips)
                {
                    if (clip != null && !string.IsNullOrEmpty(clip.name) && !_asset.OwnsClip(clip.name) && seen.Add(clip.name))
                    {
                        clipNames.Add(clip.name);
                    }
                }

                foreach (SpriteFrame frame in sheet.Frames)
                {
                    if (frame != null && !string.IsNullOrEmpty(frame.name) && !_asset.OwnsFrame(frame.name))
                    {
                        frameNames.Add(frame.name);
                    }
                }
            }

            _clipNames = clipNames.ToArray();
            _clipLabels = ToMenuLabels(_clipNames);
            _clipContents = ToContents(_clipLabels);
            _frameNames = frameNames.ToArray();
            _frameLabels = ToMenuLabels(_frameNames);
            _frameContents = ToContents(_frameLabels);
        }

        private void Resolve()
        {
            _isResolveDirty = false;
            ClampSelection();
            SpriteTimeline timeline = SelectedTimeline;
            _resolved = timeline != null && _asset != null && _asset.Sheet != null ? SpriteTimelineResolver.Resolve(_asset, timeline) : null;
            if (_resolved == null)
            {
                _warningText = null;
            }
            else if (_resolved.Error != null)
            {
                _warningText = _resolved.Error;
            }
            else
            {
                _warningText = _resolved.Warnings.Count > 0 ? string.Join("\n", _resolved.Warnings) : null;
            }

            if (_resolved != null && _resolved.Error == null && _playheadMs >= _resolved.LengthMs)
            {
                _playheadMs = Mathf.Max(0, _resolved.LengthMs - 1);
            }
        }

        //== 메뉴와 드롭다운은 / 를 하위 메뉴로 보므로 비슷한 글자로 바꿔 보여 줍니다.
        private static string[] ToMenuLabels(string[] names)
        {
            string[] labels = new string[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                labels[i] = names[i].Replace('/', '∕');
            }

            return labels;
        }

        private static GUIContent[] ToContents(string[] labels)
        {
            GUIContent[] contents = new GUIContent[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                contents[i] = new GUIContent(labels[i]);
            }

            return contents;
        }

        private SpriteTimelineResolver.ClipSchedule GetSchedule(string clipName)
        {
            if (string.IsNullOrEmpty(clipName) || _asset == null || _asset.Sheet == null || _asset.OwnsClip(clipName))
            {
                return null;
            }

            if (!_schedules.TryGetValue(clipName, out SpriteTimelineResolver.ClipSchedule schedule))
            {
                schedule = SpriteTimelineResolver.BuildSchedule(_asset.Sheet, clipName);
                _schedules.Add(clipName, schedule);
            }

            return schedule;
        }

        private static void DrawSeparator(Rect rect)
        {
            EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(0.1f, 0.1f, 0.1f) : new Color(0.6f, 0.6f, 0.6f));
        }

        #endregion
    }
}
