using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 트랙의 블록 끌기, 맞춤, 확대.
    public sealed partial class SpriteTimelineWindow
    {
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
    }
}
