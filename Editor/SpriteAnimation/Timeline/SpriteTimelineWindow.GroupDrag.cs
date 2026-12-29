using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 고른 블록 여러 개를 함께 끌기.
    public sealed partial class SpriteTimelineWindow
    {
        #region Private Helpers - Group Drag

        //== 고른 블록 중 하나를 끌기 시작합니다. 모두 같은 시간만큼, 모든 대상 레이어가 있으면 같은 레이어 차이만큼 옮깁니다.
        private void BeginGroupDrag(SpriteTimeline timeline, int layerIndex, int blockIndex, float mouseX, int controlId)
        {
            SpriteTimelineBlock primary = GetBlock(GetLayer(timeline, layerIndex), blockIndex);
            if (primary == null)
            {
                return;
            }

            _groupItems.Clear();
            _groupRefs.Clear();
            foreach (Vector2Int key in _blockSelection)
            {
                SpriteTimelineBlock block = GetBlock(GetLayer(timeline, key.x), key.y);
                if (block != null && _groupRefs.Add(block))
                {
                    _groupItems.Add(new GroupItem { Block = block, OrigLayer = key.x, OrigIndex = key.y, OrigStart = block.startMs, Layer = key.x });
                }
            }

            _dragMode = DragMode.GroupMove;
            _dragBlockRef = primary;
            _dragOrigLayer = layerIndex;
            _dragOrigIndex = blockIndex;
            _dragStartX = mouseX;
            _dragOrigStart = primary.startMs;
            _dragOrigDuration = primary.durationMs;
            _dragChanged = false;
            _groupLayerDelta = 0;
            _isPlaying = false;
            _selectedLayer = layerIndex;
            _selectedBlock = blockIndex;

            //== 붙을 시각에서 고른 블록들은 뺍니다(서로에게 붙지 않음).
            BuildSnapTargets(timeline, -1, -1, _groupRefs);
            GUIUtility.hotControl = controlId;
        }

        private void HandleGroupDrag(SpriteTimeline timeline, UnityEngine.Event current, Rect tracks)
        {
            //== 끄는 중에 레이어가 줄었으면(Undo 등) 그 자리에서 마칩니다.
            foreach (GroupItem item in _groupItems)
            {
                if (GetLayer(timeline, item.Layer)?.blocks == null)
                {
                    FinishBlockDrag();
                    return;
                }
            }

            int delta = Mathf.RoundToInt((current.mousePosition.x - _dragStartX) / _pixelsPerMs);
            int primaryStart = SnapMove(_dragOrigStart + delta, _dragOrigDuration, !current.alt);
            int groupDelta = primaryStart - _dragOrigStart;

            //== 어느 블록도 0 ms 앞이나 최대 시각 뒤로 가지 않게 묶음 전체의 이동량을 줄입니다.
            int minStart = int.MaxValue;
            int maxStart = 0;
            foreach (GroupItem item in _groupItems)
            {
                minStart = Mathf.Min(minStart, item.OrigStart);
                maxStart = Mathf.Max(maxStart, item.OrigStart);
            }

            groupDelta = Mathf.Clamp(groupDelta, -minStart, MaxMs - maxStart);
            foreach (GroupItem item in _groupItems)
            {
                int start = item.OrigStart + groupDelta;
                if (item.Block.startMs != start)
                {
                    item.Block.startMs = start;
                    _dragChanged = true;
                    _isResolveDirty = true;
                }
            }

            //== 레이어 차이: 모든 블록의 대상 레이어가 있을 때만 함께 옮기고, 아니면 시간만 옮깁니다.
            int targetLayer = YToLayer(current.mousePosition.y - tracks.y, timeline.layers.Count);
            int layerDelta = targetLayer >= 0 ? targetLayer - _dragOrigLayer : _groupLayerDelta;
            bool canMove = true;
            foreach (GroupItem item in _groupItems)
            {
                int target = item.OrigLayer + layerDelta;
                canMove &= target >= 0 && target < timeline.layers.Count && timeline.layers[target] != null;
            }

            if (canMove && layerDelta != _groupLayerDelta)
            {
                foreach (GroupItem item in _groupItems)
                {
                    timeline.layers[item.Layer].blocks.Remove(item.Block);
                }

                foreach (GroupItem item in _groupItems)
                {
                    SpriteTimelineLayer target = timeline.layers[item.OrigLayer + layerDelta];
                    if (target.blocks == null)
                    {
                        target.blocks = new List<SpriteTimelineBlock>();
                    }

                    target.blocks.Add(item.Block);
                    item.Layer = item.OrigLayer + layerDelta;
                }

                //== 주 블록 번호를 지금 자리로 맞춰 미리보기 강조 등이 다른 블록을 가리키지 않게 합니다.
                _selectedLayer = _dragOrigLayer + layerDelta;
                _selectedBlock = timeline.layers[_selectedLayer].blocks.IndexOf(_dragBlockRef);
                _groupLayerDelta = layerDelta;
                _dragChanged = true;
                _isResolveDirty = true;
            }

            current.Use();
            Repaint();
        }

        //== 함께 옮기기를 마칩니다. 처음 상태로 되돌린 뒤 Undo 를 한 번 기록하고 마지막 상태를 다시 넣습니다. 움직이지 않았으면(클릭) 누른 블록 하나만 고릅니다.
        private void FinishGroupDrag()
        {
            SpriteTimeline timeline = SelectedTimeline;
            SpriteTimelineBlock primary = _dragBlockRef;
            if (!_dragChanged || timeline == null || _asset == null)
            {
                _dragChanged = false;
                if (timeline != null && primary != null)
                {
                    int layerIndex = FindBlockLayer(timeline, primary);
                    SelectSingleBlock(layerIndex, layerIndex >= 0 ? timeline.layers[layerIndex].blocks.IndexOf(primary) : -1);
                }

                _groupItems.Clear();
                _groupRefs.Clear();
                return;
            }

            _dragChanged = false;
            _tempBlocks.Clear();
            foreach (GroupItem item in _groupItems)
            {
                _tempBlocks.Add(item.Block);
            }

            //== 끄는 중에 Undo 등으로 목록이 바뀌었으면(블록이 사라졌거나 레이어가 없음) 기록 없이 지금 상태를 그대로 둡니다.
            bool isIntact = true;
            foreach (GroupItem item in _groupItems)
            {
                item.Layer = FindBlockLayer(timeline, item.Block);
                isIntact &= item.Layer >= 0 && GetLayer(timeline, item.OrigLayer) != null && GetLayer(timeline, item.OrigLayer + _groupLayerDelta) != null;
            }

            if (!isIntact)
            {
                SelectBlockRefs(timeline, _tempBlocks, primary);
                _groupItems.Clear();
                _groupRefs.Clear();
                MarkEdited();
                return;
            }

            //== 지금 자리에서 빼고, 원래 레이어의 원래 번호(작은 번호부터)로 되돌립니다.
            foreach (GroupItem item in _groupItems)
            {
                item.FinalStart = item.Block.startMs;
                timeline.layers[item.Layer].blocks.Remove(item.Block);
            }

            _groupItems.Sort((a, b) => a.OrigLayer != b.OrigLayer ? a.OrigLayer.CompareTo(b.OrigLayer) : a.OrigIndex.CompareTo(b.OrigIndex));
            foreach (GroupItem item in _groupItems)
            {
                List<SpriteTimelineBlock> blocks = timeline.layers[item.OrigLayer].blocks;
                blocks.Insert(Mathf.Clamp(item.OrigIndex, 0, blocks.Count), item.Block);
                item.Block.startMs = item.OrigStart;
            }

            //== 한 번 기록하고 마지막 상태를 다시 넣습니다. 레이어가 그대로면 목록 순서도 그대로 둡니다.
            RecordUndo("블록 여러 개 옮기기");
            foreach (GroupItem item in _groupItems)
            {
                if (_groupLayerDelta != 0)
                {
                    timeline.layers[item.OrigLayer].blocks.Remove(item.Block);
                    timeline.layers[item.OrigLayer + _groupLayerDelta].blocks.Add(item.Block);
                }

                item.Block.startMs = item.FinalStart;
            }

            SelectBlockRefs(timeline, _tempBlocks, primary);
            _groupItems.Clear();
            _groupRefs.Clear();
            MarkEdited();
        }

        #endregion
    }
}
