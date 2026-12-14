using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 왼쪽 아래 재료 목록. 시트의 애니메이션(길이 표시)과 프레임(작은 그림)을 검색해 보여 주고,
    //== 레이어 줄로 끌어다 놓으면 놓은 시각에 블록을 만들며(맨 아래 빈 곳이면 새 레이어), 두 번 클릭하면 재생 위치에 놓습니다.
    public sealed partial class SpriteTimelineWindow
    {
        #region Nested Types

        //== 재료 목록의 한 줄. 끌기 데이터로도 씁니다.
        private sealed class PaletteItem
        {
            public SpriteTimelineBlockKind Kind;
            public string Name;
            public int DurationMs;
            public GUIContent Label;
            public Sprite Sprite;
        }

        #endregion

        #region Constants

        private const string PaletteDragKey = "Cocoa.Lib.SpriteTimeline.PaletteItem";
        private const float PaletteRowHeight = 20f;
        private const int FrameBlockMs = 100;

        private static readonly GUIContent ClipHeader = new GUIContent("애니메이션");
        private static readonly GUIContent FrameHeader = new GUIContent("프레임");
        private static readonly GUIContent EmptyTracksHint = new GUIContent("왼쪽 목록에서 애니메이션을 끌어다 놓으세요\n위 줄(번호가 큰 레이어)이 아래 레이어를 덮습니다 · 레이어 아래 빈 곳에 놓으면 새 레이어");
        private static readonly GUIContent NewLayerHint = new GUIContent("여기에 놓으면 새 레이어(맨 위)");
        private static readonly GUIContent SameSheetHint = new GUIContent("타임라인은 같은 시트의 애니메이션만 쓸 수 있습니다. 다른 GIF·이미지는 시트 설정의 'GIF·이미지 추가'로 이 시트에 넣으세요");
        private static readonly GUIContent OpenSheetContent = new GUIContent("시트 설정 열기", "Sprite Animation 창에서 이 시트를 엽니다. 시트 설정의 'GIF·이미지 추가' 로 재료를 더하세요.");
        private static readonly GUIContent NoTimelineHint = new GUIContent("먼저 왼쪽 위에서 타임라인을 고르거나 + 로 추가하세요.");
        private static readonly GUIContent NoSocketHint = new GUIContent("두 그림의 캔버스 크기가 같으면 맞춤 없이 그대로 겹쳐집니다. 머리처럼 움직이는 부위에 붙이려면 기준점을 만드세요");

        #endregion

        #region Fields

        [SerializeField] private string _paletteSearch = string.Empty;

        private Vector2 _paletteScroll;

        //== 시트가 바뀔 때 다시 만드는 전체 목록과, 검색어가 바뀔 때 다시 거르는 목록.
        private readonly List<PaletteItem> _paletteAll = new List<PaletteItem>();
        private readonly List<PaletteItem> _paletteVisible = new List<PaletteItem>();
        private int _paletteClipCount;
        private string _paletteFilteredFor;
        private PaletteItem _pressedPaletteItem;
        private Vector2 _pressedPalettePosition;

        //== 마우스를 올린 목록 줄(머리 줄 포함, 목록 밖이면 -1). 바뀔 때만 다시 그립니다.
        private int _paletteHoverRow = -1;

        //== 끌어다 놓는 중인 자리(미리 보기 상자). 레이어 -1 은 새 레이어입니다.
        private bool _hasDropGhost;
        private int _dropGhostLayer;
        private int _dropGhostStart;
        private int _dropGhostDuration;

        //== 기준점 맞춤 제안 캐시. 고른 블록이나 편집 번호가 바뀔 때만 다시 찾습니다.
        private SpriteTimelineBlock _socketHintBlock;
        private int _socketHintVersion = -1;
        private string _socketHint;
        private GUIContent _socketHintButton;

        //== 기준점을 만들 프레임(맞출 기준점이 없을 때 버튼이 여는 프레임).
        private string _socketHintFrame;
        private GUIContent _socketHintFrameButton;

        #endregion

        #region Private Helpers - Palette

        //== 시트 캐시를 다시 만든 뒤 부릅니다. 이 에셋이 만든 결과는 재료가 아니므로 _clipNames, _frameNames 를 그대로 씁니다.
        private void RebuildPalette()
        {
            _paletteAll.Clear();
            _paletteFilteredFor = null;
            SpriteSheetAsset sheet = _asset != null ? _asset.Sheet : null;
            if (sheet == null)
            {
                return;
            }

            foreach (string clipName in _clipNames)
            {
                SpriteTimelineResolver.ClipSchedule schedule = GetSchedule(clipName);
                int length = schedule != null ? schedule.LengthMs : FrameBlockMs;
                _paletteAll.Add(new PaletteItem
                {
                    Kind = SpriteTimelineBlockKind.Clip,
                    Name = clipName,
                    DurationMs = length,
                    Label = new GUIContent($"{clipName}  ({length} ms)", "끌어다 레이어에 놓거나, 두 번 클릭해 재생 위치에 놓습니다."),
                });
            }

            _paletteClipCount = _paletteAll.Count;
            foreach (string frameName in _frameNames)
            {
                _paletteAll.Add(new PaletteItem
                {
                    Kind = SpriteTimelineBlockKind.Frame,
                    Name = frameName,
                    DurationMs = FrameBlockMs,
                    Label = new GUIContent(frameName, "끌어다 레이어에 놓거나, 두 번 클릭해 재생 위치에 놓습니다(100 ms)."),
                    Sprite = sheet.GetFrame(sheet.FindFrameIndex(frameName))?.sprite,
                });
            }
        }

        private void FilterPalette()
        {
            string search = _paletteSearch ?? string.Empty;
            if (_paletteFilteredFor == search)
            {
                return;
            }

            _paletteFilteredFor = search;
            _paletteVisible.Clear();
            foreach (PaletteItem item in _paletteAll)
            {
                if (search.Length == 0 || item.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _paletteVisible.Add(item);
                }
            }
        }

        private void DrawPalette(Rect area)
        {
            Rect header = new Rect(area.x + 4f, area.y + 2f, area.width - 8f, EditorGUIUtility.singleLineHeight);
            GUI.Label(new Rect(header.x, header.y, 60f, header.height), "재료", EditorStyles.miniBoldLabel);
            _paletteSearch = EditorGUI.TextField(new Rect(header.x + 40f, header.y, header.width - 40f, header.height), _paletteSearch ?? string.Empty, EditorStyles.toolbarSearchField);
            FilterPalette();

            Rect list = new Rect(area.x, header.yMax + 2f, area.width, area.yMax - header.yMax - 2f);
            if (_asset.Sheet == null)
            {
                GUI.Label(new Rect(list.x + 6f, list.y + 4f, list.width - 12f, 40f), "위 툴바에서 시트를 지정하세요.", EditorStyles.wordWrappedMiniLabel);
                return;
            }

            if (SelectedTimeline == null)
            {
                GUI.Label(new Rect(list.x + 6f, list.y, list.width - 12f, 30f), NoTimelineHint, EditorStyles.wordWrappedMiniLabel);
                list = new Rect(list.x, list.y + 30f, list.width, list.height - 30f);
            }

            //== 목록이 비었거나 찾는 이름이 없으면, 다른 GIF·이미지는 이 시트에 넣어야 쓸 수 있다고 알립니다.
            if (_paletteVisible.Count == 0)
            {
                string reason = _paletteAll.Count == 0 ? "시트에 애니메이션과 프레임이 없습니다." : "찾는 이름이 없습니다.";
                GUI.Label(new Rect(list.x + 6f, list.y + 4f, list.width - 12f, 18f), reason, EditorStyles.miniBoldLabel);
                GUI.Label(new Rect(list.x + 6f, list.y + 22f, list.width - 12f, 60f), SameSheetHint, EditorStyles.wordWrappedMiniLabel);
                if (GUI.Button(new Rect(list.x + 6f, list.y + 86f, list.width - 12f, 20f), OpenSheetContent, EditorStyles.miniButton))
                {
                    SpriteAnimationWindow.Open(_asset.Sheet);
                    GUIUtility.ExitGUI();
                }

                return;
            }

            //== 줄마다 높이가 같으므로 보이는 줄만 그립니다. 애니메이션과 프레임 앞에 머리 줄이 하나씩 붙습니다.
            int clipCount = 0;
            foreach (PaletteItem item in _paletteVisible)
            {
                if (item.Kind == SpriteTimelineBlockKind.Clip)
                {
                    clipCount++;
                }
            }

            int frameCount = _paletteVisible.Count - clipCount;
            int rowCount = _paletteVisible.Count + (clipCount > 0 ? 1 : 0) + (frameCount > 0 ? 1 : 0);
            Rect content = new Rect(0f, 0f, list.width - 16f, rowCount * PaletteRowHeight);
            _paletteScroll = GUI.BeginScrollView(list, _paletteScroll, content);
            int row = 0;
            int index = 0;
            if (clipCount > 0)
            {
                DrawPaletteHeader(row++, content.width, ClipHeader);
            }

            for (; index < clipCount; index++)
            {
                DrawPaletteRow(row++, content.width, list.height, _paletteVisible[index]);
            }

            if (frameCount > 0)
            {
                DrawPaletteHeader(row++, content.width, FrameHeader);
            }

            for (; index < _paletteVisible.Count; index++)
            {
                DrawPaletteRow(row++, content.width, list.height, _paletteVisible[index]);
            }

            GUI.EndScrollView();

            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type == EventType.MouseUp)
            {
                _pressedPaletteItem = null;
            }

            //== 마우스를 올린 줄을 밝게 보이도록, 올린 줄이 바뀔 때만 다시 그립니다(wantsMouseMove). 목록 밖으로 나가면 밝은 줄을 지웁니다.
            if (current.type == EventType.MouseMove)
            {
                int hoverRow = list.Contains(current.mousePosition) ? Mathf.FloorToInt((current.mousePosition.y - list.y + _paletteScroll.y) / PaletteRowHeight) : -1;
                if (hoverRow != _paletteHoverRow)
                {
                    _paletteHoverRow = hoverRow;
                    Repaint();
                }
            }
        }

        private void DrawPaletteHeader(int row, float width, GUIContent label)
        {
            GUI.Label(new Rect(2f, row * PaletteRowHeight, width - 2f, PaletteRowHeight), label, EditorStyles.miniBoldLabel);
        }

        private void DrawPaletteRow(int row, float width, float viewHeight, PaletteItem item)
        {
            Rect rect = new Rect(0f, row * PaletteRowHeight, width, PaletteRowHeight);
            if (rect.yMax < _paletteScroll.y || rect.y > _paletteScroll.y + viewHeight)
            {
                return;
            }

            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type == EventType.Repaint && rect.Contains(current.mousePosition))
            {
                EditorGUI.DrawRect(rect, new Color(0.24f, 0.48f, 0.9f, 0.18f));
            }

            float x = rect.x + 6f;
            if (item.Kind == SpriteTimelineBlockKind.Frame)
            {
                Rect thumb = new Rect(x, rect.y + 2f, PaletteRowHeight - 4f, PaletteRowHeight - 4f);
                SpriteEditorGui.DrawSpriteFit(thumb, item.Sprite);
                x = thumb.xMax + 4f;
            }
            else
            {
                EditorGUI.DrawRect(new Rect(x, rect.y + 6f, 8f, 8f), new Color(0.3f, 0.48f, 0.75f));
                x += 12f;
            }

            GUI.Label(new Rect(x, rect.y + 1f, rect.xMax - x, rect.height - 2f), item.Label, EditorStyles.miniLabel);

            if (!rect.Contains(current.mousePosition))
            {
                return;
            }

            if (current.type == EventType.MouseDown && current.button == 0)
            {
                ClearFocus();
                if (current.clickCount == 2)
                {
                    _pressedPaletteItem = null;
                    current.Use();
                    AddPaletteItemAtPlayhead(item);

                    //== 레이어나 블록이 늘어 컨트롤 수가 바뀌므로 이번 그리기를 끝냅니다.
                    GUIUtility.ExitGUI();
                }

                _pressedPaletteItem = item;
                _pressedPalettePosition = current.mousePosition;
                current.Use();
            }
            else if (current.type == EventType.MouseDrag && _pressedPaletteItem == item && (current.mousePosition - _pressedPalettePosition).sqrMagnitude > 25f)
            {
                _pressedPaletteItem = null;

                //== 붙을 시각은 끌기를 시작할 때 한 번만 모읍니다. 놓을 자리를 움직이는 동안에는 다시 모으지 않습니다.
                SpriteTimeline timeline = SelectedTimeline;
                if (timeline != null)
                {
                    BuildSnapTargets(timeline, -1, -1);
                }

                DragAndDrop.PrepareStartDrag();
                DragAndDrop.SetGenericData(PaletteDragKey, item);
                DragAndDrop.objectReferences = new UnityEngine.Object[0];
                DragAndDrop.StartDrag(item.Name);
                current.Use();
            }
        }

        //== 두 번 클릭: 고른 레이어(없으면 맨 위 레이어, 레이어가 없으면 새 레이어)의 재생 위치에 놓습니다.
        private void AddPaletteItemAtPlayhead(PaletteItem item)
        {
            SpriteTimeline timeline = SelectedTimeline;
            if (timeline == null)
            {
                ShowNotification(new GUIContent("먼저 왼쪽 위 + 로 타임라인을 추가하세요."));
                return;
            }

            int layerIndex = GetLayer(timeline, _selectedLayer) != null ? _selectedLayer : (timeline.layers != null ? timeline.layers.Count - 1 : -1);
            AddPaletteBlock(timeline, item, layerIndex, _playheadMs);
        }

        //== 블록 하나를 놓습니다. layerIndex 가 -1 이면 맨 위에 새 레이어를 만들어 놓습니다. Undo 한 번으로 되돌립니다.
        private void AddPaletteBlock(SpriteTimeline timeline, PaletteItem item, int layerIndex, int startMs)
        {
            RecordUndo("블록 추가");
            if (timeline.layers == null)
            {
                timeline.layers = new List<SpriteTimelineLayer>();
            }

            SpriteTimelineLayer layer = GetLayer(timeline, layerIndex);
            if (layer == null)
            {
                layer = new SpriteTimelineLayer { name = timeline.layers.Count == 0 ? "base" : $"layer {timeline.layers.Count}", muted = false };
                timeline.layers.Add(layer);
                layerIndex = timeline.layers.Count - 1;
            }

            if (layer.blocks == null)
            {
                layer.blocks = new List<SpriteTimelineBlock>();
            }

            layer.blocks.Add(CreateBlock(item.Kind, item.Name, startMs, item.DurationMs));
            SelectSingleBlock(layerIndex, layer.blocks.Count - 1);
            MarkEdited();
        }

        #endregion

        #region Private Helpers - Track Drop

        //== 트랙 영역(local, 클립 안 좌표)에 재료를 끌어다 놓습니다. 시작 시각은 블록 끌기와 같은 규칙으로 붙습니다(Alt 로 끄기).
        private void HandlePaletteDrop(Rect local, SpriteTimeline timeline)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type == EventType.DragExited)
            {
                ClearDropGhost();
                return;
            }

            if (current.type != EventType.DragUpdated && current.type != EventType.DragPerform)
            {
                return;
            }

            if (!(DragAndDrop.GetGenericData(PaletteDragKey) is PaletteItem item))
            {
                return;
            }

            if (!local.Contains(current.mousePosition))
            {
                ClearDropGhost();
                return;
            }

            int layerCount = timeline.layers?.Count ?? 0;
            int layerIndex = YToLayer(current.mousePosition.y, layerCount);
            int start = Mathf.Clamp(SnapMove(Mathf.RoundToInt(XToTime(current.mousePosition.x)), item.DurationMs, !current.alt), 0, MaxMs);
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                ClearDropGhost();
                AddPaletteBlock(timeline, item, layerIndex, start);
            }
            else
            {
                _hasDropGhost = true;
                _dropGhostLayer = layerIndex;
                _dropGhostStart = start;
                _dropGhostDuration = item.DurationMs;
                Repaint();
            }

            current.Use();
        }

        private void ClearDropGhost()
        {
            if (_hasDropGhost)
            {
                _hasDropGhost = false;
                Repaint();
            }
        }

        //== 트랙 위 안내: 블록이 하나도 없으면 사용법, 끄는 중이면 놓일 자리와 새 레이어 자리를 그립니다. Repaint 에서만 부릅니다.
        private void DrawTrackHints(Rect local, SpriteTimeline timeline)
        {
            int layerCount = timeline.layers?.Count ?? 0;
            float rowsBottom = layerCount * RowHeight - _layerScroll;
            bool isPaletteDrag = DragAndDrop.GetGenericData(PaletteDragKey) is PaletteItem;

            if (!HasAnyBlock(timeline))
            {
                GUI.Label(new Rect(local.x + 8f, Mathf.Max(rowsBottom, 0f), local.width - 16f, Mathf.Max(40f, local.height - Mathf.Max(rowsBottom, 0f))), EmptyTracksHint, SpriteEditorGui.HintLabel);
            }
            else if (isPaletteDrag && rowsBottom < local.height - 8f)
            {
                GUI.Label(new Rect(local.x, rowsBottom, local.width, local.height - rowsBottom), NewLayerHint, SpriteEditorGui.HintLabel);
            }

            if (!_hasDropGhost || !isPaletteDrag)
            {
                return;
            }

            float y = _dropGhostLayer >= 0 ? LayerToY(_dropGhostLayer, layerCount) : rowsBottom;
            float x0 = Mathf.Round(TimeToX(_dropGhostStart));
            float x1 = Mathf.Round(TimeToX(_dropGhostStart + _dropGhostDuration));
            Rect ghost = new Rect(x0, y + 2f, Mathf.Max(2f, x1 - x0), RowHeight - 5f);
            EditorGUI.DrawRect(ghost, new Color(1f, 1f, 1f, 0.18f));
            DrawOutline(ghost, new Color(1f, 1f, 1f, 0.7f));
        }

        private static bool HasAnyBlock(SpriteTimeline timeline)
        {
            if (timeline.layers == null)
            {
                return false;
            }

            foreach (SpriteTimelineLayer layer in timeline.layers)
            {
                if (layer?.blocks != null && layer.blocks.Count > 0)
                {
                    return true;
                }
            }

            return false;
        }

        #endregion

        #region Private Helpers - Socket Hint

        //== 기준점 맞춤이 비어 있는 위쪽 레이어 블록이, 시간이 겹치는 아래 레이어 블록과 같은 이름의 기준점을 가지면 한 번에 맞추도록 제안합니다.
        //== 같은 이름이 없으면 그냥 겹치는 규칙과, 기준점을 만들 수 있는 Sprite Animation 창을 안내합니다.
        private void DrawSocketHint(SpriteTimeline timeline, int layerIndex, SpriteTimelineBlock block)
        {
            if (layerIndex <= 0 || !string.IsNullOrEmpty(block.alignSocket))
            {
                return;
            }

            if (_socketHintBlock != block || _socketHintVersion != _editVersion)
            {
                _socketHintBlock = block;
                _socketHintVersion = _editVersion;
                _socketHint = FindCommonSocket(timeline, layerIndex, block);
                _socketHintButton = _socketHint != null ? new GUIContent($"기준점 맞춤: {_socketHint}", $"이 블록의 '{_socketHint}' 기준점이 아래 레이어의 같은 기준점에 겹치도록 옮깁니다.") : null;
                _socketHintFrame = _socketHint == null ? FindBlockFrame(block) : null;
                _socketHintFrameButton = _socketHintFrame != null ? new GUIContent($"'{_socketHintFrame}' 에 기준점 만들기", "Sprite Animation 창에서 이 프레임을 열어 기준점을 만듭니다. 아래 레이어의 프레임에도 같은 이름으로 만들면 여기서 맞출 수 있습니다.") : null;
            }

            if (_socketHint == null)
            {
                EditorGUILayout.HelpBox(NoSocketHint.text, MessageType.None);
                if (_socketHintFrameButton != null && GUILayout.Button(_socketHintFrameButton, EditorStyles.miniButton))
                {
                    SpriteAnimationWindow.OpenAtFrame(_asset.Sheet, _socketHintFrame);
                    GUIUtility.ExitGUI();
                }

                return;
            }

            EditorGUILayout.HelpBox($"아래 레이어와 같은 이름의 기준점 '{_socketHint}' 이 있습니다. 맞추면 아래 그림이 움직여도 따라갑니다.", MessageType.Info);
            if (GUILayout.Button(_socketHintButton, EditorStyles.miniButton))
            {
                RecordUndo("기준점 맞춤 바꾸기");
                block.alignSocket = _socketHint;
                MarkEdited();
                GUIUtility.ExitGUI();
            }
        }

        //== 블록이 지금(재생 위치가 블록 안이면 그 시각, 아니면 블록 시작) 보여 주는 시트 프레임 이름. 없으면 null.
        private string FindBlockFrame(SpriteTimelineBlock block)
        {
            if (block.kind == SpriteTimelineBlockKind.Frame)
            {
                return string.IsNullOrEmpty(block.source) ? null : block.source;
            }

            SpriteTimelineResolver.ClipSchedule schedule = GetSchedule(block.source);
            if (schedule == null || schedule.StepCount == 0)
            {
                return null;
            }

            int time = _playheadMs >= block.startMs && _playheadMs < block.EndMs ? _playheadMs : block.startMs;
            int step = Mathf.Clamp(SpriteTimelineResolver.FindClipStep(block, schedule, time), 0, schedule.StepCount - 1);
            return schedule.Frames[step]?.name;
        }

        private string FindCommonSocket(SpriteTimeline timeline, int layerIndex, SpriteTimelineBlock block)
        {
            string[] own = GetSocketNames(GetSocketKey(block), block);
            if (own.Length <= 1)
            {
                return null;
            }

            for (int lower = layerIndex - 1; lower >= 0; lower--)
            {
                SpriteTimelineLayer layer = GetLayer(timeline, lower);
                if (layer?.blocks == null || layer.muted)
                {
                    continue;
                }

                foreach (SpriteTimelineBlock other in layer.blocks)
                {
                    if (other == null || other.durationMs <= 0 || other.startMs >= block.EndMs || other.EndMs <= block.startMs)
                    {
                        continue;
                    }

                    string[] names = GetSocketNames(GetSocketKey(other), other);
                    for (int i = 1; i < own.Length; i++)
                    {
                        if (Array.IndexOf(names, own[i], 1) >= 0)
                        {
                            return own[i];
                        }
                    }
                }
            }

            return null;
        }

        private static string GetSocketKey(SpriteTimelineBlock block)
        {
            return (block.kind == SpriteTimelineBlockKind.Clip ? "c:" : "f:") + (block.source ?? string.Empty);
        }

        #endregion
    }
}
