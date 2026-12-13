using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 아래 타임라인. 눈금자(재생 위치 끌기), 레이어 머리(이름, 끄기, 순서, 삭제), 블록 트랙(끌어 옮기기, 양 끝 끌어 길이 바꾸기, 우클릭 메뉴)을 다룹니다.
    //== 레이어는 위 줄이 위 레이어(번호가 큰 쪽)입니다. 여러 블록 고르기와 함께 옮기기는 SpriteTimelineWindow.Selection.cs 에 있습니다.
    public sealed partial class SpriteTimelineWindow
    {
        #region Nested Types

        private enum DragMode
        {
            None,
            Scrub,
            Move,
            ResizeStart,
            ResizeEnd,
            GroupMove
        }

        #endregion

        #region Constants

        private const float LayerHeaderWidth = 180f;
        private const float HeaderHeight = 20f;
        private const float RulerHeight = 20f;
        private const float RowHeight = 26f;
        private const float ScrollbarSize = 14f;
        private const int GridMs = 10;
        private const float SnapPixels = 8f;
        private const float MinPixelsPerMs = 0.02f;
        private const float MaxPixelsPerMs = 10f;

        //== 칸 경계선이 이보다 촘촘하면(픽셀) 그리지 않습니다.
        private const float MinTickSpacing = 3f;

        //== 왼쪽 패널의 컨트롤 수가 바뀌어도 끌기 중의 컨트롤 ID 가 흔들리지 않도록 힌트를 붙입니다.
        private static readonly int TracksControlHint = "Cocoa.Lib.SpriteTimeline.Tracks".GetHashCode();

        private static readonly int[] RulerSteps = { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000, 50000, 100000, 200000, 500000, 1000000 };

        #endregion

        #region Fields

        [SerializeField] private float _pixelsPerMs = 0.5f;
        [SerializeField] private float _scrollMs;
        [SerializeField] private float _layerScroll;

        //== 끌기 상태. 끌기 중에는 Undo 를 남기지 않고 값을 바로 바꾸며, 끝날 때 처음 값으로 되돌린 뒤 한 번 기록하고 마지막 값을 다시 넣습니다.
        private DragMode _dragMode;
        private int _tracksControlId;
        private SpriteTimelineBlock _dragBlockRef;
        private int _dragOrigLayer;
        private int _dragOrigIndex;
        private int _dragLayer;
        private int _dragBlock;
        private float _dragStartX;
        private int _dragOrigStart;
        private int _dragOrigDuration;
        private int _dragOrigOffset;
        private bool _dragChanged;
        private int _pendingLayerRemoval = -1;
        private readonly List<int> _snapTargets = new List<int>();
        private readonly List<int> _tempTimes = new List<int>();

        #endregion

        #region Private Helpers - Layout

        private void DrawTimeline(Rect area)
        {
            //== 컨트롤 ID 는 OnGUI 맨 앞에서 받아 둡니다(TakeControlIds).
            int controlId = _tracksControlId;
            _pixelsPerMs = Mathf.Clamp(_pixelsPerMs, MinPixelsPerMs, MaxPixelsPerMs);

            SpriteTimeline timeline = SelectedTimeline;
            Rect header = new Rect(area.x, area.y, area.width, HeaderHeight);
            DrawTimelineHeader(header, timeline);
            if (timeline == null)
            {
                return;
            }

            Rect ruler = new Rect(area.x + LayerHeaderWidth, header.yMax, area.width - LayerHeaderWidth - ScrollbarSize, RulerHeight);
            Rect tracks = new Rect(ruler.x, ruler.yMax, ruler.width, area.yMax - ruler.yMax - ScrollbarSize);
            Rect layerHeaders = new Rect(area.x, tracks.y, LayerHeaderWidth, tracks.height);
            Rect horizontalBar = new Rect(tracks.x, tracks.yMax, tracks.width, ScrollbarSize);
            Rect verticalBar = new Rect(tracks.xMax, tracks.y, ScrollbarSize, tracks.height);

            int length = GetDisplayLength(timeline);
            int layerCount = timeline.layers?.Count ?? 0;

            //== 스크롤 막대. 내용은 타임라인 길이보다 조금 더 넓게 잡아 뒤에 블록을 놓을 자리를 남깁니다.
            float visibleMs = tracks.width / _pixelsPerMs;
            float contentMs = Mathf.Max(length * 1.25f + 500f, _scrollMs + visibleMs);
            _scrollMs = Mathf.Max(0f, GUI.HorizontalScrollbar(horizontalBar, _scrollMs, visibleMs, 0f, contentMs));
            float contentHeight = layerCount * RowHeight;
            _layerScroll = contentHeight > tracks.height ? Mathf.Clamp(GUI.VerticalScrollbar(verticalBar, _layerScroll, tracks.height, 0f, contentHeight), 0f, contentHeight - tracks.height) : 0f;

            DrawRuler(ruler, length, controlId);
            DrawLayerHeaders(layerHeaders, timeline);
            DrawTracks(tracks, timeline, length, controlId);
            HandleZoomAndScroll(new Rect(ruler.x, ruler.y, ruler.width, ruler.height + tracks.height));
            HandleDrag(timeline, controlId, tracks, ruler);
        }

        //== 블록 끌기와 사각형 고르기의 컨트롤 ID 를 OnGUI 맨 앞, 다른 어떤 컨트롤보다 먼저 받습니다.
        //== 오른쪽 패널처럼 앞에 그리는 컨트롤의 수와 종류가 끌기 중에 바뀌면(블록을 고르면 패널 구성이 바뀜) 뒤에서 받은 ID 가 새 값으로 바뀌어 hotControl 과 어긋나므로, 앞에 아무것도 없는 자리에서 받습니다.
        private void TakeControlIds()
        {
            _tracksControlId = GUIUtility.GetControlID(TracksControlHint, FocusType.Passive);
            _marqueeControlId = GUIUtility.GetControlID(MarqueeControlHint, FocusType.Passive);
        }

        private void DrawTimelineHeader(Rect rect, SpriteTimeline timeline)
        {
            EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(0.2f, 0.2f, 0.2f) : new Color(0.78f, 0.78f, 0.78f));
            float x = rect.x + 4f;
            GUI.Label(new Rect(x, rect.y + 1f, 60f, rect.height), "레이어", EditorStyles.miniBoldLabel);
            x += 60f;
            using (new EditorGUI.DisabledScope(timeline == null))
            {
                if (GUI.Button(new Rect(x, rect.y + 2f, 80f, rect.height - 4f), new GUIContent("+ 레이어", "맨 위에 레이어를 추가합니다."), EditorStyles.miniButton))
                {
                    AddLayer();

                    //== 레이어 줄이 늘어 컨트롤 수가 바뀌므로 이번 그리기를 끝냅니다.
                    GUIUtility.ExitGUI();
                }
            }

            x = rect.x + LayerHeaderWidth;
            GUI.Label(new Rect(x, rect.y + 1f, rect.xMax - x - 170f, rect.height), "재료 끌어 놓기 · 우클릭: 블록 추가 · 끌기: 옮기기 · 양 끝: 길이 · Alt: 붙지 않기 · 빈 곳 끌기: 여러 개 고르기 · Shift+끌기: 블록 위에서도 더해 고르기 · 휠: 확대 · Shift+휠: 스크롤 · Delete: 삭제 · Space: 재생", EditorStyles.miniLabel);
            GUI.Label(new Rect(rect.xMax - 166f, rect.y + 1f, 36f, rect.height), "확대", EditorStyles.miniLabel);

            //== 배율은 로그 눈금으로 움직입니다. 바꿨을 때만 반영해 그리기마다 값이 조금씩 흔들리지 않게 합니다.
            EditorGUI.BeginChangeCheck();
            float zoom = GUI.HorizontalSlider(new Rect(rect.xMax - 130f, rect.y + 3f, 124f, rect.height - 4f), Mathf.Log(_pixelsPerMs), Mathf.Log(MinPixelsPerMs), Mathf.Log(MaxPixelsPerMs));
            if (EditorGUI.EndChangeCheck())
            {
                _pixelsPerMs = Mathf.Clamp(Mathf.Exp(zoom), MinPixelsPerMs, MaxPixelsPerMs);
            }
        }

        //== 표시용 길이. 길이를 정했으면 그 값, 아니면 마지막 블록 끝(꺼진 레이어 제외).
        private static int GetDisplayLength(SpriteTimeline timeline)
        {
            return timeline.lengthMs > 0 ? timeline.lengthMs : SpriteTimelineResolver.GetAutoLength(timeline);
        }

        private float TimeToX(float timeMs)
        {
            return (timeMs - _scrollMs) * _pixelsPerMs;
        }

        private float XToTime(float x)
        {
            return x / _pixelsPerMs + _scrollMs;
        }

        //== 레이어 번호를 화면의 줄 y(트랙 영역 기준)로. 위 줄이 번호가 큰 레이어입니다.
        private float LayerToY(int layerIndex, int layerCount)
        {
            return (layerCount - 1 - layerIndex) * RowHeight - _layerScroll;
        }

        private int YToLayer(float y, int layerCount)
        {
            int row = Mathf.FloorToInt((y + _layerScroll) / RowHeight);
            int layerIndex = layerCount - 1 - row;
            return row >= 0 && layerIndex >= 0 && layerIndex < layerCount ? layerIndex : -1;
        }

        #endregion

        #region Private Helpers - Ruler

        private void DrawRuler(Rect rect, int length, int controlId)
        {
            EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(0.16f, 0.16f, 0.16f) : new Color(0.72f, 0.72f, 0.72f));
            GUI.BeginClip(rect);

            //== 글자가 겹치지 않을 만큼 큰 눈금 간격을 고르고, 그 사이에 작은 눈금을 넣습니다.
            int major = RulerSteps[RulerSteps.Length - 1];
            foreach (int step in RulerSteps)
            {
                if (step * _pixelsPerMs >= 70f)
                {
                    major = step;
                    break;
                }
            }

            int minor = major % 5 == 0 && major / 5 * _pixelsPerMs >= 6f ? major / 5 : (major % 2 == 0 ? major / 2 : major);
            int first = Mathf.Max(0, Mathf.FloorToInt(_scrollMs / minor) * minor);
            float end = XToTime(rect.width);
            Color tickColor = EditorGUIUtility.isProSkin ? new Color(0.6f, 0.6f, 0.6f) : new Color(0.3f, 0.3f, 0.3f);
            for (int time = first; time <= end; time += minor)
            {
                float x = Mathf.Round(TimeToX(time));
                bool isMajor = time % major == 0;
                EditorGUI.DrawRect(new Rect(x, isMajor ? 4f : rect.height - 6f, 1f, isMajor ? rect.height - 4f : 6f), tickColor);
                if (isMajor)
                {
                    GUI.Label(new Rect(x + 2f, 0f, 70f, 14f), time.ToString(), EditorStyles.miniLabel);
                }
            }

            //== 타임라인 끝과 재생 위치.
            if (length > 0)
            {
                EditorGUI.DrawRect(new Rect(Mathf.Round(TimeToX(length)), 0f, 2f, rect.height), new Color(1f, 1f, 1f, 0.5f));
            }

            float head = Mathf.Round(TimeToX(_playheadMs));
            EditorGUI.DrawRect(new Rect(head - 4f, rect.height - 8f, 9f, 8f), Color.red);
            EditorGUI.DrawRect(new Rect(head, 0f, 1f, rect.height), Color.red);
            GUI.EndClip();

            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type == EventType.MouseDown && current.button == 0 && rect.Contains(current.mousePosition))
            {
                ClearFocus();
                _isPlaying = false;
                _dragMode = DragMode.Scrub;
                GUIUtility.hotControl = controlId;
                ScrubTo(current.mousePosition.x - rect.x, current.alt);
                current.Use();
            }
        }

        //== 재생 위치를 옮깁니다. Alt 를 누르지 않으면 가까운 구간 경계(보이는 그림이 바뀌는 시각)에 붙습니다.
        private void ScrubTo(float localX, bool noSnap)
        {
            int time = Mathf.RoundToInt(XToTime(localX));
            if (!noSnap && _resolved != null && _resolved.Error == null)
            {
                float threshold = SnapPixels / _pixelsPerMs;
                foreach (SpriteTimelineResolver.Segment segment in _resolved.Segments)
                {
                    if (Mathf.Abs(segment.StartMs - time) <= threshold)
                    {
                        time = segment.StartMs;
                        break;
                    }
                }
            }

            SetPlayhead(time);
        }

        #endregion

        #region Private Helpers - Layer Headers

        //== 레이어 머리는 화면 밖 줄도 모두 그립니다(잘려 보이지 않을 뿐). 건너뛰면 스크롤할 때 이름 칸의 컨트롤 ID 가 바뀌어 입력 중인 글자가 다른 줄로 갑니다.
        private void DrawLayerHeaders(Rect rect, SpriteTimeline timeline)
        {
            int layerCount = timeline.layers?.Count ?? 0;
            GUI.BeginClip(rect);
            for (int layerIndex = layerCount - 1; layerIndex >= 0; layerIndex--)
            {
                DrawLayerHeader(new Rect(0f, LayerToY(layerIndex, layerCount), rect.width, RowHeight), timeline, layerIndex);
            }

            GUI.EndClip();

            //== 확인 창은 클립 밖에서 띄웁니다.
            if (_pendingLayerRemoval >= 0)
            {
                int layerIndex = _pendingLayerRemoval;
                _pendingLayerRemoval = -1;
                RemoveLayer(timeline, layerIndex);
            }
        }

        private void DrawLayerHeader(Rect row, SpriteTimeline timeline, int layerIndex)
        {
            SpriteTimelineLayer layer = timeline.layers[layerIndex];
            if (layer == null)
            {
                return;
            }

            bool isSelected = layerIndex == _selectedLayer;
            EditorGUI.DrawRect(new Rect(row.x, row.y, row.width, row.height - 1f), isSelected ? new Color(0.24f, 0.48f, 0.9f, 0.35f) : (EditorGUIUtility.isProSkin ? new Color(0.22f, 0.22f, 0.22f) : new Color(0.82f, 0.82f, 0.82f)));

            float line = EditorGUIUtility.singleLineHeight;
            float y = row.y + (row.height - line) * 0.5f;
            Rect muteRect = new Rect(row.x + 4f, y, 22f, line);
            Rect nameRect = new Rect(muteRect.xMax + 3f, y, row.width - 100f, line);
            Rect upRect = new Rect(nameRect.xMax + 3f, y, 20f, line);
            Rect downRect = new Rect(upRect.xMax, y, 20f, line);
            Rect removeRect = new Rect(downRect.xMax + 2f, y, 20f, line);

            EditorGUI.BeginChangeCheck();
            bool muted = GUI.Toggle(muteRect, layer.muted, new GUIContent("M", "켜면 미리보기와 굽기에서 이 레이어를 뺍니다."), EditorStyles.miniButton);
            if (EditorGUI.EndChangeCheck())
            {
                RecordUndo("레이어 끄기");
                layer.muted = muted;
                MarkEdited();
            }

            EditorGUI.BeginChangeCheck();
            string name = EditorGUI.DelayedTextField(nameRect, SpriteTimelineResolver.GetLayerName(layer, layerIndex), EditorStyles.miniTextField);
            if (EditorGUI.EndChangeCheck())
            {
                RecordUndo("레이어 이름 바꾸기");
                layer.name = name.Trim();
                MarkEdited();
            }

            using (new EditorGUI.DisabledScope(layerIndex >= timeline.layers.Count - 1))
            {
                if (GUI.Button(upRect, new GUIContent("▲", "한 칸 위로(위에 그려짐)"), EditorStyles.miniButtonLeft))
                {
                    MoveLayer(timeline, layerIndex, layerIndex + 1);
                }
            }

            using (new EditorGUI.DisabledScope(layerIndex == 0))
            {
                if (GUI.Button(downRect, new GUIContent("▼", "한 칸 아래로"), EditorStyles.miniButtonRight))
                {
                    MoveLayer(timeline, layerIndex, layerIndex - 1);
                }
            }

            if (GUI.Button(removeRect, new GUIContent("×", "레이어 삭제"), EditorStyles.miniButton))
            {
                _pendingLayerRemoval = layerIndex;
            }

            //== 버튼이 아닌 곳을 누르면 레이어를 고릅니다.
            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type == EventType.MouseDown && current.button == 0 && row.Contains(current.mousePosition))
            {
                SelectSingleBlock(layerIndex, -1);
                current.Use();
                Repaint();
            }
        }

        #endregion

        #region Private Helpers - Tracks

        private void DrawTracks(Rect rect, SpriteTimeline timeline, int length, int controlId)
        {
            int layerCount = timeline.layers?.Count ?? 0;
            GUI.BeginClip(rect);
            Rect local = new Rect(0f, 0f, rect.width, rect.height);
            Color rowA = EditorGUIUtility.isProSkin ? new Color(0.19f, 0.19f, 0.19f) : new Color(0.76f, 0.76f, 0.76f);
            Color rowB = EditorGUIUtility.isProSkin ? new Color(0.21f, 0.21f, 0.21f) : new Color(0.8f, 0.8f, 0.8f);
            for (int layerIndex = layerCount - 1; layerIndex >= 0; layerIndex--)
            {
                float y = LayerToY(layerIndex, layerCount);
                if (y + RowHeight < 0f || y > rect.height)
                {
                    continue;
                }

                Rect row = new Rect(0f, y, rect.width, RowHeight - 1f);
                EditorGUI.DrawRect(row, layerIndex % 2 == 0 ? rowA : rowB);
                if (layerIndex == _selectedLayer)
                {
                    EditorGUI.DrawRect(row, new Color(0.24f, 0.48f, 0.9f, 0.12f));
                }

                DrawBlocks(row, timeline.layers[layerIndex], layerIndex);
            }

            //== 타임라인 끝 뒤는 어둡게, 재생 위치는 빨간 선.
            if (length > 0)
            {
                float endX = TimeToX(length);
                if (endX < rect.width)
                {
                    EditorGUI.DrawRect(new Rect(Mathf.Max(0f, endX), 0f, rect.width - Mathf.Max(0f, endX), rect.height), new Color(0f, 0f, 0f, 0.25f));
                }
            }

            EditorGUI.DrawRect(new Rect(Mathf.Round(TimeToX(_playheadMs)), 0f, 1f, rect.height), Color.red);
            if (UnityEngine.Event.current.type == EventType.Repaint)
            {
                DrawTrackHints(local, timeline);
                DrawMarquee();
            }

            //== 재료 목록에서 끌어온 항목을 놓습니다. 블록 클릭보다 먼저 봅니다(끌기 이벤트만 다룸).
            HandlePaletteDrop(local, timeline);
            HandleTrackClick(local, rect.position, timeline, controlId);
            GUI.EndClip();
        }

        private void DrawBlocks(Rect row, SpriteTimelineLayer layer, int layerIndex)
        {
            if (layer?.blocks == null || UnityEngine.Event.current.type != EventType.Repaint)
            {
                return;
            }

            //== 칸 경계선은 보이는 시간 범위만 구합니다.
            int visibleFrom = Mathf.FloorToInt(XToTime(0f));
            int visibleTo = Mathf.CeilToInt(XToTime(row.width));
            for (int blockIndex = 0; blockIndex < layer.blocks.Count; blockIndex++)
            {
                SpriteTimelineBlock block = layer.blocks[blockIndex];
                if (block == null || block.durationMs <= 0)
                {
                    continue;
                }

                Rect rect = GetBlockRect(row, block);
                if (rect.xMax < 0f || rect.x > row.xMax)
                {
                    continue;
                }

                //== 함께 옮기는 중에는 블록이 레이어 사이를 오가 번호가 바뀌므로 참조로 봅니다.
                bool isGroupDrag = _dragMode == DragMode.GroupMove;
                bool isSelected = isGroupDrag ? _groupRefs.Contains(block) : IsBlockSelected(layerIndex, blockIndex);
                bool isPrimary = isGroupDrag ? ReferenceEquals(block, _dragBlockRef) : layerIndex == _selectedLayer && blockIndex == _selectedBlock;
                bool isClip = block.kind == SpriteTimelineBlockKind.Clip;
                SpriteTimelineResolver.ClipSchedule schedule = isClip ? GetSchedule(block.source) : null;
                bool isMissing = isClip ? schedule == null : _asset.Sheet == null || _asset.Sheet.FindFrameIndex(block.source) < 0 || _asset.OwnsFrame(block.source);
                Color fill = isMissing ? new Color(0.7f, 0.3f, 0.3f) : (isClip ? new Color(0.3f, 0.48f, 0.75f) : new Color(0.32f, 0.6f, 0.4f));
                if (isSelected)
                {
                    fill = Color.Lerp(fill, Color.white, 0.25f);
                }

                if (layer.muted)
                {
                    fill.a = 0.35f;
                }

                EditorGUI.DrawRect(rect, fill);

                //== 애니메이션 블록 안에서 칸이 바뀌는 곳을 가는 선으로, 반복하지 않는 애니메이션이 끝난 뒤(마지막 칸 유지)는 어둡게 보여 줍니다.
                if (schedule != null)
                {
                    float spacing = (float)schedule.LengthMs / Mathf.Max(1, schedule.StepCount) * _pixelsPerMs;
                    if (spacing >= MinTickSpacing)
                    {
                        _tempTimes.Clear();
                        SpriteTimelineResolver.CollectClipBoundaries(block, schedule, _tempTimes, visibleFrom, visibleTo);
                        Color tick = new Color(0f, 0f, 0f, 0.35f);
                        foreach (int time in _tempTimes)
                        {
                            float x = Mathf.Round(TimeToX(time));
                            if (x > rect.x && x < rect.xMax)
                            {
                                EditorGUI.DrawRect(new Rect(x, rect.y + rect.height * 0.5f, 1f, rect.height * 0.5f), tick);
                            }
                        }
                    }

                    if (!SpriteTimelineResolver.IsLooping(block, schedule))
                    {
                        long clipEnd = (long)block.startMs - System.Math.Max(0, block.clipOffsetMs) + schedule.LengthMs;
                        if (clipEnd < block.EndMs)
                        {
                            float holdX = Mathf.Max(rect.x, TimeToX(clipEnd));
                            EditorGUI.DrawRect(new Rect(holdX, rect.y, rect.xMax - holdX, rect.height), new Color(0f, 0f, 0f, 0.25f));
                        }
                    }
                }

                //== 고른 블록은 흰 테두리, 여러 개를 골랐을 때 주 블록(오른쪽 패널·미리보기 기준)은 두꺼운 노란 테두리입니다.
                if (isSelected && isPrimary && BlockSelectionCount > 1)
                {
                    Color primaryColor = new Color(1f, 0.8f, 0.2f);
                    DrawOutline(rect, primaryColor);
                    DrawOutline(new Rect(rect.x + 1f, rect.y + 1f, rect.width - 2f, rect.height - 2f), primaryColor);
                }
                else if (isSelected)
                {
                    DrawOutline(rect, Color.white);
                }

                //== 양 끝에 마우스를 올리면 길이 바꾸기 커서를 보여 줍니다.
                float edge = Mathf.Min(6f, rect.width / 3f);
                EditorGUIUtility.AddCursorRect(new Rect(rect.x, rect.y, edge, rect.height), MouseCursor.ResizeHorizontal);
                EditorGUIUtility.AddCursorRect(new Rect(rect.xMax - edge, rect.y, edge, rect.height), MouseCursor.ResizeHorizontal);

                string label = string.IsNullOrEmpty(block.source) ? "(비어 있음)" : block.source;
                if (block.offset != Vector2Int.zero)
                {
                    label += $" ({block.offset.x},{block.offset.y})";
                }

                if (!string.IsNullOrEmpty(block.alignSocket))
                {
                    label += " ⌖" + block.alignSocket;
                }

                Rect labelRect = new Rect(Mathf.Max(rect.x, 0f) + 3f, rect.y, rect.xMax - Mathf.Max(rect.x, 0f) - 4f, rect.height * 0.6f);
                if (labelRect.width > 8f)
                {
                    GUI.Label(labelRect, label, EditorStyles.miniLabel);
                }
            }
        }

        private Rect GetBlockRect(Rect row, SpriteTimelineBlock block)
        {
            float x0 = Mathf.Round(TimeToX(block.startMs));
            float x1 = Mathf.Round(TimeToX(block.EndMs));
            return new Rect(x0, row.y + 2f, Mathf.Max(2f, x1 - x0), row.height - 4f);
        }

        //== 트랙 클릭: 블록을 고르고 끌기를 시작합니다. 우클릭은 블록 추가 메뉴입니다. local 은 트랙 영역 기준 좌표, clipOrigin 은 그 영역의 창 좌표입니다.
        private void HandleTrackClick(Rect local, Vector2 clipOrigin, SpriteTimeline timeline, int controlId)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            int layerCount = timeline.layers?.Count ?? 0;
            Vector2 mouse = current.mousePosition;
            if (!local.Contains(mouse))
            {
                return;
            }

            int layerIndex = YToLayer(mouse.y, layerCount);
            SpriteTimelineLayer layer = GetLayer(timeline, layerIndex);
            int blockIndex = -1;
            DragMode mode = DragMode.None;
            if (layer?.blocks != null)
            {
                Rect row = new Rect(0f, LayerToY(layerIndex, layerCount), local.width, RowHeight - 1f);
                for (int i = layer.blocks.Count - 1; i >= 0; i--)
                {
                    SpriteTimelineBlock block = layer.blocks[i];
                    if (block == null || block.durationMs <= 0)
                    {
                        continue;
                    }

                    Rect rect = GetBlockRect(row, block);
                    float edge = Mathf.Min(6f, rect.width / 3f);
                    if (rect.Contains(mouse))
                    {
                        blockIndex = i;
                        mode = mouse.x - rect.x <= edge ? DragMode.ResizeStart : (rect.xMax - mouse.x <= edge ? DragMode.ResizeEnd : DragMode.Move);
                        break;
                    }
                }
            }

            if (current.type == EventType.ContextClick)
            {
                if (layerIndex >= 0)
                {
                    ClearFocus();

                    //== 여러 개 고른 블록 중 하나를 우클릭하면 선택을 그대로 두고 선택 메뉴를 보여 줍니다.
                    if (blockIndex >= 0 && BlockSelectionCount > 1 && IsBlockSelected(layerIndex, blockIndex))
                    {
                        _selectedLayer = layerIndex;
                        _selectedBlock = blockIndex;
                    }
                    else
                    {
                        SelectSingleBlock(layerIndex, blockIndex);
                    }

                    ShowTrackMenu(layerIndex, blockIndex, SnapToGrid(Mathf.RoundToInt(XToTime(mouse.x)), current.alt));
                }

                current.Use();
                return;
            }

            if (current.type != EventType.MouseDown || current.button != 0)
            {
                return;
            }

            ClearFocus();

            //== 빈 곳: 사각형 고르기를 시작합니다. 끌지 않고 놓으면 예전처럼 그 레이어만 고른 상태가 됩니다.
            //== Shift·Ctrl/Cmd 를 누르고 블록 위에서 시작해도 사각형 고르기(더하기)입니다. 줄 전체를 덮는 블록 위에서도 고를 수 있게 하려는 것으로, 끌지 않고 놓으면 그 블록을 더하거나 뺍니다.
            bool isModifier = current.shift || EditorGUI.actionKey;
            if (blockIndex < 0 || isModifier)
            {
                BeginMarquee(timeline, new Rect(clipOrigin, local.size), mouse + clipOrigin, layerIndex, blockIndex, current);
                current.Use();
                Repaint();
                return;
            }

            //== 끌기 계산은 클립 밖(창 좌표)에서 하므로 시작 위치도 창 좌표로 둡니다.
            //== 여러 개 고른 블록의 가운데를 끌면 함께 옮기고, 양 끝은 그 블록 하나만 길이를 바꿉니다(선택은 유지).
            bool isInSelection = BlockSelectionCount > 1 && IsBlockSelected(layerIndex, blockIndex);
            if (isInSelection && mode == DragMode.Move)
            {
                BeginGroupDrag(timeline, layerIndex, blockIndex, mouse.x + clipOrigin.x, controlId);
            }
            else
            {
                if (isInSelection)
                {
                    _selectedLayer = layerIndex;
                    _selectedBlock = blockIndex;
                }
                else
                {
                    SelectSingleBlock(layerIndex, blockIndex);
                }

                BeginBlockDrag(timeline, layerIndex, blockIndex, mode, mouse.x + clipOrigin.x, controlId);
            }

            current.Use();
            Repaint();
        }

        #endregion

        #region Private Helpers - Drag

        private void BeginBlockDrag(SpriteTimeline timeline, int layerIndex, int blockIndex, DragMode mode, float mouseX, int controlId)
        {
            SpriteTimelineBlock block = GetBlock(GetLayer(timeline, layerIndex), blockIndex);
            if (block == null)
            {
                return;
            }

            _dragMode = mode;
            _dragBlockRef = block;
            _dragOrigLayer = layerIndex;
            _dragOrigIndex = blockIndex;
            _dragLayer = layerIndex;
            _dragBlock = blockIndex;
            _dragStartX = mouseX;
            _dragOrigStart = block.startMs;
            _dragOrigDuration = block.durationMs;
            _dragOrigOffset = Mathf.Max(0, block.clipOffsetMs);
            _dragChanged = false;
            _isPlaying = false;
            BuildSnapTargets(timeline, layerIndex, blockIndex);
            GUIUtility.hotControl = controlId;
        }

        //== 붙을 시각: 0, 재생 위치, 정한 길이, 다른 블록의 시작과 끝, 다른 애니메이션 블록 안에서 칸이 바뀌는 시각.
        //== 끄는 블록(dragLayer, dragBlock)과 exclude 에 든 블록(함께 옮기는 블록)은 뺍니다.
        private void BuildSnapTargets(SpriteTimeline timeline, int dragLayer, int dragBlock, HashSet<SpriteTimelineBlock> exclude = null)
        {
            _snapTargets.Clear();
            _snapTargets.Add(0);
            _snapTargets.Add(_playheadMs);
            if (timeline.lengthMs > 0)
            {
                _snapTargets.Add(timeline.lengthMs);
            }

            for (int layerIndex = 0; layerIndex < timeline.layers.Count; layerIndex++)
            {
                SpriteTimelineLayer layer = timeline.layers[layerIndex];
                if (layer?.blocks == null || layer.muted)
                {
                    continue;
                }

                for (int blockIndex = 0; blockIndex < layer.blocks.Count; blockIndex++)
                {
                    SpriteTimelineBlock block = layer.blocks[blockIndex];
                    if (block == null || block.durationMs <= 0 || (layerIndex == dragLayer && blockIndex == dragBlock) || (exclude != null && exclude.Contains(block)))
                    {
                        continue;
                    }

                    _snapTargets.Add(block.startMs);
                    _snapTargets.Add(block.EndMs);
                    SpriteTimelineResolver.ClipSchedule schedule = block.kind == SpriteTimelineBlockKind.Clip ? GetSchedule(block.source) : null;
                    if (schedule != null)
                    {
                        SpriteTimelineResolver.CollectClipBoundaries(block, schedule, _snapTargets);
                    }
                }
            }
        }

        private void HandleDrag(SpriteTimeline timeline, int controlId, Rect tracks, Rect ruler)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (_dragMode == DragMode.None)
            {
                return;
            }

            //== 다른 컨트롤이 마우스를 가져갔으면(창 밖에서 놓음 등) 끌기를 그 자리에서 마칩니다.
            if (GUIUtility.hotControl != controlId)
            {
                FinishBlockDrag();
                return;
            }

            EventType type = current.GetTypeForControl(controlId);
            if (type == EventType.MouseUp)
            {
                FinishBlockDrag();
                current.Use();
                Repaint();
                return;
            }

            if (type != EventType.MouseDrag)
            {
                return;
            }

            if (_dragMode == DragMode.Scrub)
            {
                ScrubTo(current.mousePosition.x - ruler.x, current.alt);
                current.Use();
                return;
            }

            if (_dragMode == DragMode.GroupMove)
            {
                HandleGroupDrag(timeline, current, tracks);
                return;
            }

            SpriteTimelineLayer layer = GetLayer(timeline, _dragLayer);
            SpriteTimelineBlock block = GetBlock(layer, _dragBlock);
            if (block == null || !ReferenceEquals(block, _dragBlockRef))
            {
                FinishBlockDrag();
                return;
            }

            bool snap = !current.alt;
            int delta = Mathf.RoundToInt((current.mousePosition.x - _dragStartX) / _pixelsPerMs);
            int origEnd = _dragOrigStart + _dragOrigDuration;
            int start = block.startMs;
            int duration = block.durationMs;
            int offset = block.clipOffsetMs;

            switch (_dragMode)
            {
                case DragMode.Move:
                    start = Mathf.Clamp(SnapMove(_dragOrigStart + delta, _dragOrigDuration, snap), 0, MaxMs);
                    break;

                case DragMode.ResizeStart:
                {
                    //== 앞쪽을 줄이면 애니메이션도 그만큼 뒤에서 시작해 보이는 내용이 제자리에 남습니다.
                    int minStart = block.kind == SpriteTimelineBlockKind.Clip ? Mathf.Max(0, _dragOrigStart - _dragOrigOffset) : 0;
                    start = Mathf.Clamp(SnapTime(_dragOrigStart + delta, snap), minStart, origEnd - 1);
                    duration = origEnd - start;
                    if (block.kind == SpriteTimelineBlockKind.Clip)
                    {
                        offset = _dragOrigOffset + (start - _dragOrigStart);
                    }

                    break;
                }

                case DragMode.ResizeEnd:
                {
                    int end = Mathf.Clamp(SnapTime(origEnd + delta, snap), _dragOrigStart + 1, MaxMs);
                    duration = end - _dragOrigStart;
                    break;
                }
            }

            //== 끌기 중에는 Undo 를 남기지 않고 값만 바꿉니다(끝날 때 한 번 기록).
            if (start != block.startMs || duration != block.durationMs || offset != block.clipOffsetMs)
            {
                block.startMs = start;
                block.durationMs = duration;
                block.clipOffsetMs = offset;
                _dragChanged = true;
                _isResolveDirty = true;
            }

            //== 옮기는 중에 다른 줄로 가면 그 레이어로 옮깁니다.
            if (_dragMode == DragMode.Move)
            {
                int targetLayer = YToLayer(current.mousePosition.y - tracks.y, timeline.layers.Count);
                SpriteTimelineLayer target = GetLayer(timeline, targetLayer);
                if (target != null && targetLayer != _dragLayer)
                {
                    layer.blocks.RemoveAt(_dragBlock);
                    if (target.blocks == null)
                    {
                        target.blocks = new List<SpriteTimelineBlock>();
                    }

                    target.blocks.Add(block);
                    _dragLayer = targetLayer;
                    _dragBlock = target.blocks.Count - 1;
                    SelectSingleBlock(_dragLayer, _dragBlock);
                    BuildSnapTargets(timeline, _dragLayer, _dragBlock);
                    _dragChanged = true;
                    _isResolveDirty = true;
                }
            }

            current.Use();
            Repaint();
        }

        //== 끌기를 마칩니다. 바뀐 것이 있으면 처음 상태로 되돌린 뒤 Undo 를 한 번 기록하고 마지막 상태를 다시 넣습니다.
        private void FinishBlockDrag()
        {
            DragMode mode = _dragMode;
            SpriteTimelineBlock block = _dragBlockRef;
            _dragMode = DragMode.None;
            if (GUIUtility.hotControl != 0 && mode != DragMode.None)
            {
                GUIUtility.hotControl = 0;
            }

            //== 함께 옮기기는 따로 마칩니다(누른 블록 참조가 필요해 비우기 전에 부름).
            if (mode == DragMode.GroupMove)
            {
                FinishGroupDrag();
                _dragBlockRef = null;
                return;
            }

            _dragBlockRef = null;

            if (mode == DragMode.None || mode == DragMode.Scrub || block == null || !_dragChanged || _asset == null)
            {
                _dragChanged = false;
                return;
            }

            _dragChanged = false;
            SpriteTimeline timeline = SelectedTimeline;
            SpriteTimelineLayer origLayer = GetLayer(timeline, _dragOrigLayer);
            int currentLayerIndex = FindBlockLayer(timeline, block);
            SpriteTimelineLayer currentLayer = GetLayer(timeline, currentLayerIndex);
            if (origLayer == null || currentLayer == null)
            {
                MarkEdited();
                return;
            }

            int finalStart = block.startMs;
            int finalDuration = block.durationMs;
            int finalOffset = block.clipOffsetMs;
            int finalIndex = currentLayer.blocks.IndexOf(block);

            //== 처음 상태(원래 레이어의 원래 번호)로 되돌립니다. 같은 레이어여도 번호까지 되돌려 Undo 기록이 처음 상태를 담게 합니다.
            currentLayer.blocks.Remove(block);
            origLayer.blocks.Insert(Mathf.Clamp(_dragOrigIndex, 0, origLayer.blocks.Count), block);
            block.startMs = _dragOrigStart;
            block.durationMs = _dragOrigDuration;
            block.clipOffsetMs = _dragOrigOffset;

            //== 한 번 기록하고 마지막 상태(레이어, 번호, 값)를 다시 넣습니다.
            RecordUndo(mode == DragMode.Move ? "블록 옮기기" : "블록 길이 바꾸기");
            origLayer.blocks.Remove(block);
            currentLayer.blocks.Insert(Mathf.Clamp(finalIndex, 0, currentLayer.blocks.Count), block);
            block.startMs = finalStart;
            block.durationMs = finalDuration;
            block.clipOffsetMs = finalOffset;

            //== 옮기기는 그 블록 하나만 고르고, 길이 바꾸기는 번호가 그대로라 여러 개 선택을 유지합니다.
            if (mode == DragMode.Move)
            {
                SelectSingleBlock(currentLayerIndex, currentLayer.blocks.IndexOf(block));
            }
            else
            {
                _selectedLayer = currentLayerIndex;
                _selectedBlock = currentLayer.blocks.IndexOf(block);
            }

            MarkEdited();
        }

        private static int FindBlockLayer(SpriteTimeline timeline, SpriteTimelineBlock block)
        {
            if (timeline?.layers == null)
            {
                return -1;
            }

            for (int i = 0; i < timeline.layers.Count; i++)
            {
                if (timeline.layers[i]?.blocks != null && timeline.layers[i].blocks.Contains(block))
                {
                    return i;
                }
            }

            return -1;
        }

        //== 블록의 시작이나 끝 중 붙을 시각에 더 가까운 쪽을 붙입니다. 붙을 시각이 없으면 시작을 10 ms 격자에 맞춥니다.
        private int SnapMove(int start, int duration, bool snap)
        {
            if (!snap)
            {
                return start;
            }

            bool hasStart = TryFindSnapTarget(start, out int startTarget, out int startDistance);
            bool hasEnd = TryFindSnapTarget(start + duration, out int endTarget, out int endDistance);
            if (hasStart && (!hasEnd || startDistance <= endDistance))
            {
                return startTarget;
            }

            if (hasEnd)
            {
                return endTarget - duration;
            }

            return SnapToGrid(start, false);
        }

        private int SnapTime(int time, bool snap)
        {
            if (!snap)
            {
                return time;
            }

            return TryFindSnapTarget(time, out int target, out _) ? target : SnapToGrid(time, false);
        }

        private bool TryFindSnapTarget(int time, out int target, out int distance)
        {
            target = time;
            distance = int.MaxValue;
            int threshold = Mathf.Max(1, Mathf.RoundToInt(SnapPixels / _pixelsPerMs));
            foreach (int candidate in _snapTargets)
            {
                int d = Mathf.Abs(candidate - time);
                if (d <= threshold && d < distance)
                {
                    distance = d;
                    target = candidate;
                }
            }

            return distance != int.MaxValue;
        }

        private static int SnapToGrid(int time, bool noSnap)
        {
            int value = noSnap ? time : Mathf.RoundToInt(time / (float)GridMs) * GridMs;
            return Mathf.Clamp(value, 0, MaxMs);
        }

        //== 휠은 마우스 위치를 중심으로 확대, Shift+휠은 좌우 스크롤입니다.
        private void HandleZoomAndScroll(Rect area)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type != EventType.ScrollWheel || !area.Contains(current.mousePosition))
            {
                return;
            }

            float wheel = Mathf.Abs(current.delta.y) > Mathf.Abs(current.delta.x) ? current.delta.y : current.delta.x;
            float localX = current.mousePosition.x - area.x;
            if (current.shift)
            {
                _scrollMs = Mathf.Max(0f, _scrollMs + wheel * 20f / _pixelsPerMs);
            }
            else
            {
                float time = XToTime(localX);
                _pixelsPerMs = Mathf.Clamp(_pixelsPerMs * (wheel > 0f ? 1f / 1.15f : 1.15f), MinPixelsPerMs, MaxPixelsPerMs);
                _scrollMs = Mathf.Max(0f, time - localX / _pixelsPerMs);
            }

            current.Use();
            Repaint();
        }

        #endregion

        #region Private Helpers - Layer And Block Edits

        private void AddLayer()
        {
            ClearFocus();
            SpriteTimeline timeline = SelectedTimeline;
            if (timeline == null)
            {
                return;
            }

            RecordUndo("레이어 추가");
            if (timeline.layers == null)
            {
                timeline.layers = new List<SpriteTimelineLayer>();
            }

            timeline.layers.Add(new SpriteTimelineLayer { name = $"layer {timeline.layers.Count}", muted = false });
            SelectSingleBlock(timeline.layers.Count - 1, -1);
            MarkEdited();
        }

        private void MoveLayer(SpriteTimeline timeline, int from, int to)
        {
            ClearFocus();
            if (GetLayer(timeline, from) == null || to < 0 || to >= timeline.layers.Count)
            {
                return;
            }

            RecordUndo("레이어 순서 바꾸기");
            SpriteTimelineLayer layer = timeline.layers[from];
            timeline.layers.RemoveAt(from);
            timeline.layers.Insert(to, layer);
            if (_selectedLayer == from)
            {
                _selectedLayer = to;
            }
            else if (_selectedLayer == to)
            {
                _selectedLayer = from;
            }

            //== 옆 레이어와 자리를 바꾸므로 선택한 블록의 레이어 번호도 서로 바꿉니다.
            SwapSelectionLayers(from, to);
            MarkEdited();
        }

        private void RemoveLayer(SpriteTimeline timeline, int layerIndex)
        {
            ClearFocus();
            SpriteTimelineLayer layer = GetLayer(timeline, layerIndex);
            if (layer == null)
            {
                return;
            }

            if (layer.blocks != null && layer.blocks.Count > 0
                && !EditorUtility.DisplayDialog("레이어 삭제", $"'{SpriteTimelineResolver.GetLayerName(layer, layerIndex)}' 과 블록 {layer.blocks.Count} 개를 지울까요? Undo 로 되돌릴 수 있습니다.", "삭제", "취소"))
            {
                GUIUtility.ExitGUI();
                return;
            }

            RecordUndo("레이어 삭제");
            timeline.layers.RemoveAt(layerIndex);
            _selectedLayer = -1;
            RemoveSelectionLayer(layerIndex);
            _selectedBlock = -1;
            SetPrimaryToLast();
            MarkEdited();
            GUIUtility.ExitGUI();
        }

        private void ShowTrackMenu(int layerIndex, int blockIndex, int timeMs)
        {
            GenericMenu menu = new GenericMenu();
            if (blockIndex >= 0 && BlockSelectionCount > 1 && IsBlockSelected(layerIndex, blockIndex))
            {
                AddSelectionMenuItems(menu);
            }
            else if (blockIndex >= 0)
            {
                menu.AddItem(new GUIContent("블록 복제"), false, () => DuplicateBlock(layerIndex, blockIndex));
                menu.AddItem(new GUIContent("블록 삭제"), false, () => DeleteBlock(layerIndex, blockIndex));
                menu.AddSeparator(string.Empty);
            }

            if (_clipNames.Length == 0)
            {
                menu.AddDisabledItem(new GUIContent($"애니메이션 블록 추가 ({timeMs} ms)/시트에 애니메이션이 없습니다"));
            }

            for (int i = 0; i < _clipNames.Length; i++)
            {
                string clipName = _clipNames[i];
                menu.AddItem(new GUIContent($"애니메이션 블록 추가 ({timeMs} ms)/{_clipLabels[i]}"), false, () =>
                {
                    SpriteTimelineResolver.ClipSchedule schedule = GetSchedule(clipName);
                    AddBlock(layerIndex, CreateBlock(SpriteTimelineBlockKind.Clip, clipName, timeMs, schedule != null ? schedule.LengthMs : 100));
                });
            }

            if (_frameNames.Length == 0)
            {
                menu.AddDisabledItem(new GUIContent($"프레임 블록 추가 ({timeMs} ms)/시트에 프레임이 없습니다"));
            }

            for (int i = 0; i < _frameNames.Length; i++)
            {
                string frameName = _frameNames[i];
                menu.AddItem(new GUIContent($"프레임 블록 추가 ({timeMs} ms)/{_frameLabels[i]}"), false, () => AddBlock(layerIndex, CreateBlock(SpriteTimelineBlockKind.Frame, frameName, timeMs, 100)));
            }

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("레이어 추가"), false, AddLayer);
            menu.ShowAsContext();
        }

        //== 메뉴 콜백은 메뉴를 띄운 뒤 Undo 등으로 목록이 바뀐 다음에 불릴 수 있으므로 번호를 다시 확인합니다.
        private void AddBlock(int layerIndex, SpriteTimelineBlock block)
        {
            SpriteTimelineLayer layer = GetLayer(SelectedTimeline, layerIndex);
            if (layer == null)
            {
                return;
            }

            RecordUndo("블록 추가");
            if (layer.blocks == null)
            {
                layer.blocks = new List<SpriteTimelineBlock>();
            }

            layer.blocks.Add(block);
            SelectSingleBlock(layerIndex, layer.blocks.Count - 1);
            MarkEdited();
        }

        private void DuplicateBlock(int layerIndex, int blockIndex)
        {
            SpriteTimelineBlock source = GetBlock(GetLayer(SelectedTimeline, layerIndex), blockIndex);
            if (source == null)
            {
                return;
            }

            //== 복제본은 원본 바로 뒤에 놓습니다.
            SpriteTimelineBlock copy = JsonUtility.FromJson<SpriteTimelineBlock>(JsonUtility.ToJson(source));
            copy.startMs = Mathf.Clamp(source.EndMs, 0, MaxMs);
            AddBlock(layerIndex, copy);
        }

        private void DeleteBlock(int layerIndex, int blockIndex)
        {
            SpriteTimelineLayer layer = GetLayer(SelectedTimeline, layerIndex);
            if (GetBlock(layer, blockIndex) == null)
            {
                return;
            }

            RecordUndo("블록 삭제");
            layer.blocks.RemoveAt(blockIndex);
            RemoveSelectionBlock(layerIndex, blockIndex);
            MarkEdited();
        }

        //== Delete 로 고른 블록을 모두 지우고(맥은 Cmd+Backspace 도), Ctrl/Cmd+D 로 모두 복제하고, Ctrl/Cmd+A 로 모든 블록을 고르고, Esc 로 선택을 비우고, Space 로 재생합니다.
        //== 글자를 입력하는 중에는 하지 않습니다. 그냥 Backspace 는 다른 곳을 고친다고 생각하고 누르는 일이 많아 블록을 지우지 않습니다.
        private void HandleKeyboard()
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (EditorGUIUtility.editingTextField)
            {
                return;
            }

            SpriteTimeline timeline = SelectedTimeline;
            bool hasBlock = BlockSelectionCount > 0;
            if (current.type == EventType.ValidateCommand || current.type == EventType.ExecuteCommand)
            {
                bool isDelete = current.commandName == "SoftDelete" || current.commandName == "Delete";
                bool isDuplicate = current.commandName == "Duplicate";
                bool isSelectAll = current.commandName == "SelectAll";
                if ((hasBlock && (isDelete || isDuplicate)) || (isSelectAll && timeline != null && HasAnyBlock(timeline)))
                {
                    current.Use();
                    if (current.type == EventType.ExecuteCommand)
                    {
                        if (isDelete)
                        {
                            DeleteSelectedBlocks();
                        }
                        else if (isDuplicate)
                        {
                            DuplicateSelectedBlocks();
                        }
                        else
                        {
                            SelectAllBlocks(timeline);
                        }

                        //== 블록 수나 오른쪽 패널 구성이 바뀌므로 이번 그리기를 끝냅니다.
                        GUIUtility.ExitGUI();
                    }
                }

                return;
            }

            if (current.type != EventType.KeyDown)
            {
                return;
            }

            bool isMacDelete = current.keyCode == KeyCode.Backspace && current.command && Application.platform == RuntimePlatform.OSXEditor;
            if (hasBlock && (current.keyCode == KeyCode.Delete || isMacDelete))
            {
                current.Use();
                DeleteSelectedBlocks();
                GUIUtility.ExitGUI();
            }
            else if (hasBlock && current.keyCode == KeyCode.Escape && GUIUtility.hotControl == 0)
            {
                current.Use();
                ClearBlockSelection();
                GUIUtility.ExitGUI();
            }
            else if (current.keyCode == KeyCode.Space)
            {
                TogglePlay();
                current.Use();
                Repaint();
            }
        }

        #endregion
    }
}
