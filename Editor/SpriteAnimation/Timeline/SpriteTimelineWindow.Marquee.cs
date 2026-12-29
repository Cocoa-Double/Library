using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 사각형으로 블록 여러 개 고르기.
    public sealed partial class SpriteTimelineWindow
    {
        #region Private Helpers - Marquee

        //== 빈 트랙(또는 Shift·Ctrl/Cmd 를 누르고 블록 위)을 눌렀을 때 부릅니다(창 좌표). blockIndex 는 누른 블록(없으면 -1)입니다.
        //== 클릭만 하고 끝나면: 빈 곳은 예전처럼 그 레이어를 고르고 블록 선택을 비우며(더하기 키를 눌렀으면 그대로), 블록 위는 그 블록을 더하거나 뺍니다.
        private void BeginMarquee(SpriteTimeline timeline, Rect tracks, Vector2 windowMouse, int layerIndex, int blockIndex, UnityEngine.Event current)
        {
            _isMarquee = true;
            _isMarqueeMoved = false;
            _marqueeClickBlock = new Vector2Int(layerIndex, blockIndex);
            _isMarqueeToggle = Application.platform == RuntimePlatform.WindowsEditor && current.control;
            _isMarqueeAdditive = current.shift || EditorGUI.actionKey;
            _marqueeDownPosition = windowMouse;
            _marqueeLastMouse = windowMouse;
            _marqueeTracks = tracks;
            _marqueeStartMs = XToTime(windowMouse.x - tracks.x);
            _marqueeStartY = windowMouse.y - tracks.y + _layerScroll;
            _marqueeEndMs = _marqueeStartMs;
            _marqueeEndY = _marqueeStartY;
            _marqueeLastRect = new Rect();
            _marqueeLastTime = EditorApplication.timeSinceStartup;

            _marqueeBase.Clear();
            _marqueeBaseSet.Clear();
            if (_isMarqueeAdditive || _isMarqueeToggle)
            {
                _marqueeBase.AddRange(_blockSelection);
                _marqueeBaseSet.UnionWith(_blockSelection);
            }
            else
            {
                SelectSingleBlock(layerIndex, -1);
            }

            //== 끄는 동안 다시 훑지 않도록 블록 위치를 한 번 모아 둡니다(꺼진 레이어 포함).
            _marqueeHits.Clear();
            for (int layer = 0; layer < timeline.layers.Count; layer++)
            {
                List<SpriteTimelineBlock> blocks = timeline.layers[layer]?.blocks;
                for (int index = 0; blocks != null && index < blocks.Count; index++)
                {
                    SpriteTimelineBlock block = blocks[index];
                    if (block != null && block.durationMs > 0)
                    {
                        _marqueeHits.Add(new HitBlock { Layer = layer, Block = index, StartMs = block.startMs, EndMs = block.EndMs });
                    }
                }
            }

            GUIUtility.hotControl = _marqueeControlId;
        }

        //== 사각형 고르기의 끌기와 놓기. OnGUI 맨 앞에서 매 이벤트 부르며, 끌기·놓기 이벤트를 먼저 써 버려 다른 컨트롤(블록, 레이어 머리 등)이 받지 않게 합니다.
        //== 마우스가 블록 위를 지나거나 트랙 밖으로 나가도 끝나지 않고, 놓거나 다른 컨트롤이 마우스를 가져갔을 때만 끝납니다.
        private void HandleMarquee(SpriteTimeline timeline)
        {
            if (!_isMarquee)
            {
                return;
            }

            UnityEngine.Event current = UnityEngine.Event.current;
            if (timeline?.layers == null || GUIUtility.hotControl != _marqueeControlId)
            {
                EndMarquee();
                return;
            }

            EventType type = current.GetTypeForControl(_marqueeControlId);
            if (type == EventType.MouseUp)
            {
                //== 끌지 않고 블록 위에서 놓으면(Shift·Ctrl/Cmd 클릭) 그 블록을 더하거나 뺍니다.
                if (!_isMarqueeMoved && _marqueeClickBlock.y >= 0 && GetBlock(GetLayer(timeline, _marqueeClickBlock.x), _marqueeClickBlock.y) != null)
                {
                    ToggleBlockSelection(_marqueeClickBlock.x, _marqueeClickBlock.y);
                }

                EndMarquee();
                current.Use();
                return;
            }

            if (type != EventType.MouseDrag)
            {
                return;
            }

            _marqueeLastMouse = current.mousePosition;
            if (!_isMarqueeMoved && (current.mousePosition - _marqueeDownPosition).sqrMagnitude < MarqueeMinDrag * MarqueeMinDrag)
            {
                current.Use();
                return;
            }

            _isMarqueeMoved = true;
            UpdateMarqueeEnd(timeline);
            current.Use();
        }

        //== 마우스 위치로 사각형 끝을 정하고 겹치는 블록을 고릅니다. 사각형이 바뀌었을 때만 다시 그립니다.
        private void UpdateMarqueeEnd(SpriteTimeline timeline)
        {
            _marqueeEndMs = XToTime(_marqueeLastMouse.x - _marqueeTracks.x);
            _marqueeEndY = _marqueeLastMouse.y - _marqueeTracks.y + _layerScroll;

            float fromMs = Mathf.Min(_marqueeStartMs, _marqueeEndMs);
            float toMs = Mathf.Max(_marqueeStartMs, _marqueeEndMs);
            float fromY = Mathf.Min(_marqueeStartY, _marqueeEndY);
            float toY = Mathf.Max(_marqueeStartY, _marqueeEndY);
            int layerCount = timeline.layers.Count;

            //== 사각형에 걸린 블록(내용 기준 y: 위 줄이 번호가 큰 레이어).
            _marqueeHitSet.Clear();
            foreach (HitBlock hit in _marqueeHits)
            {
                float rowTop = (layerCount - 1 - hit.Layer) * RowHeight;
                if (hit.StartMs < toMs && hit.EndMs > fromMs && rowTop < toY && rowTop + RowHeight > fromY)
                {
                    _marqueeHitSet.Add(new Vector2Int(hit.Layer, hit.Block));
                }
            }

            //== 처음 선택(더하기·뒤집기일 때) + 걸린 블록. 뒤집기면 처음 선택 중 걸린 블록은 뺍니다.
            _blockSelection.Clear();
            foreach (Vector2Int key in _marqueeBase)
            {
                if (!_isMarqueeToggle || !_marqueeHitSet.Contains(key))
                {
                    _blockSelection.Add(key);
                }
            }

            foreach (HitBlock hit in _marqueeHits)
            {
                Vector2Int key = new Vector2Int(hit.Layer, hit.Block);
                if (_marqueeHitSet.Contains(key) && !_marqueeBaseSet.Contains(key))
                {
                    _blockSelection.Add(key);
                }
            }

            if (!_blockSelection.Contains(new Vector2Int(_selectedLayer, _selectedBlock)))
            {
                SetPrimaryToLast();
            }

            _blockSelectionSet = null;
            Rect rect = Rect.MinMaxRect(fromMs, fromY, toMs, toY);
            if (rect != _marqueeLastRect)
            {
                _marqueeLastRect = rect;
                Repaint();
            }
        }

        private void EndMarquee()
        {
            if (!_isMarquee)
            {
                return;
            }

            _isMarquee = false;
            if (GUIUtility.hotControl == _marqueeControlId)
            {
                GUIUtility.hotControl = 0;
            }

            _marqueeHits.Clear();
            _marqueeBase.Clear();
            _marqueeBaseSet.Clear();
            _marqueeHitSet.Clear();
            Repaint();
        }

        //== EditorApplication.update 에서 부릅니다. 끄는 마우스가 트랙 가장자리 가까이 있으면 그쪽으로 스크롤하며 사각형을 늘립니다.
        private void UpdateMarqueeAutoScroll()
        {
            double now = EditorApplication.timeSinceStartup;
            float deltaTime = (float)(now - _marqueeLastTime);
            _marqueeLastTime = now;
            if (!_isMarquee || !_isMarqueeMoved)
            {
                return;
            }

            SpriteTimeline timeline = SelectedTimeline;
            if (timeline == null)
            {
                return;
            }

            //== 가장자리에 가까울수록 빠르게, 초당 최대 화면 너비(높이)의 절반 정도를 움직입니다.
            float horizontal = 0f;
            float vertical = 0f;
            //== 누른 자리가 이미 가장자리 안이어도, 그쪽으로 끌어갔을 때만 스크롤합니다(왼쪽 끝에서 오른쪽으로 끄는데 왼쪽으로 스크롤하지 않게).
            Vector2 mouse = _marqueeLastMouse;
            Vector2 down = _marqueeDownPosition;
            if (mouse.x < _marqueeTracks.x + AutoScrollEdge && mouse.x < down.x)
            {
                horizontal = -1f;
            }
            else if (mouse.x > _marqueeTracks.xMax - AutoScrollEdge && mouse.x > down.x)
            {
                horizontal = 1f;
            }

            if (mouse.y < _marqueeTracks.y + AutoScrollEdge && mouse.y < down.y)
            {
                vertical = -1f;
            }
            else if (mouse.y > _marqueeTracks.yMax - AutoScrollEdge && mouse.y > down.y)
            {
                vertical = 1f;
            }

            if (horizontal == 0f && vertical == 0f)
            {
                return;
            }

            float contentHeight = timeline.layers.Count * RowHeight;
            _scrollMs = Mathf.Clamp(_scrollMs + horizontal * deltaTime * _marqueeTracks.width * 0.5f / _pixelsPerMs, 0f, MaxMs);
            _layerScroll = Mathf.Clamp(_layerScroll + vertical * deltaTime * _marqueeTracks.height * 0.5f, 0f, Mathf.Max(0f, contentHeight - _marqueeTracks.height));
            UpdateMarqueeEnd(timeline);
            Repaint();
        }

        //== 트랙 영역 안(클립 좌표)에 사각형을 그립니다. Repaint 에서만 부릅니다.
        private void DrawMarquee()
        {
            if (!_isMarquee || !_isMarqueeMoved)
            {
                return;
            }

            float x0 = TimeToX(Mathf.Min(_marqueeStartMs, _marqueeEndMs));
            float x1 = TimeToX(Mathf.Max(_marqueeStartMs, _marqueeEndMs));
            float y0 = Mathf.Min(_marqueeStartY, _marqueeEndY) - _layerScroll;
            float y1 = Mathf.Max(_marqueeStartY, _marqueeEndY) - _layerScroll;
            Rect rect = Rect.MinMaxRect(x0, y0, x1, y1);
            EditorGUI.DrawRect(rect, new Color(0.35f, 0.6f, 1f, 0.15f));
            DrawOutline(rect, new Color(0.45f, 0.7f, 1f, 0.9f));
        }

        #endregion
    }
}
