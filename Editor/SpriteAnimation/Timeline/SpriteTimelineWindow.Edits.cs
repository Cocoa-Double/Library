using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 레이어와 블록 고치기(더하기, 지우기, 옮기기).
    public sealed partial class SpriteTimelineWindow
    {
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
