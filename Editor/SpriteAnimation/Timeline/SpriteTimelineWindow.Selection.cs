using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 블록 여러 개 고르기. 빈 트랙을 누르고 끌면 사각형으로 고르고(Shift·Ctrl/Cmd 는 더하기, Windows 의 Ctrl 은 뒤집기), Shift·Ctrl/Cmd 클릭으로 하나씩 더하거나 뺍니다.
    //== 고른 블록은 함께 옮기고(같은 시간·레이어 차이), 지우고, 복제하고, 정렬합니다. 각 동작은 Undo 한 번입니다.
    //== 선택은 (레이어 번호, 블록 번호) 목록과 주 블록(_selectedLayer, _selectedBlock)으로 남겨 도메인 리로드 뒤에도 유지되며, Undo·삭제·레이어 순서 바꾸기 뒤에 범위를 확인합니다.
    public sealed partial class SpriteTimelineWindow
    {
        #region Nested Types

        //== 사각형 고르기에서 한 번 모아 두는 블록 위치(시간과 레이어).
        private struct HitBlock
        {
            public int Layer;
            public int Block;
            public int StartMs;
            public int EndMs;
        }

        //== 함께 옮기는 블록 하나. 끝날 때 처음 상태로 되돌려 Undo 를 한 번 기록하는 데 씁니다.
        private sealed class GroupItem
        {
            public SpriteTimelineBlock Block;
            public int OrigLayer;
            public int OrigIndex;
            public int OrigStart;
            public int Layer;
            public int FinalStart;
        }

        #endregion

        #region Constants

        private static readonly int MarqueeControlHint = "Cocoa.Lib.SpriteTimeline.Marquee".GetHashCode();

        //== 이 거리(픽셀)보다 덜 움직이면 사각형 고르기가 아니라 클릭으로 봅니다.
        private const float MarqueeMinDrag = 4f;

        //== 트랙 가장자리에서 이 거리(픽셀) 안으로 끌면 자동으로 스크롤합니다.
        private const float AutoScrollEdge = 20f;

        #endregion

        #region Fields

        //== 고른 블록. x 는 레이어 번호, y 는 블록 번호입니다. 주 블록도 들어 있습니다.
        [SerializeField] private List<Vector2Int> _blockSelection = new List<Vector2Int>();

        //== _blockSelection 을 빨리 찾는 집합. 선택이 바뀌면 다시 만듭니다.
        private HashSet<Vector2Int> _blockSelectionSet;

        //== 사각형 고르기 상태. 시작·끝은 시간(ms)과 내용 기준 y(레이어 스크롤 포함)입니다.
        private int _marqueeControlId;
        private bool _isMarquee;
        private bool _isMarqueeMoved;
        private bool _isMarqueeAdditive;
        private bool _isMarqueeToggle;
        private float _marqueeStartMs;
        private float _marqueeStartY;
        private float _marqueeEndMs;
        private float _marqueeEndY;
        private Vector2 _marqueeDownPosition;
        private Vector2Int _marqueeClickBlock;
        private Vector2 _marqueeLastMouse;
        private Rect _marqueeTracks;
        private Rect _marqueeLastRect;
        private double _marqueeLastTime;
        private readonly List<Vector2Int> _marqueeBase = new List<Vector2Int>();
        private readonly HashSet<Vector2Int> _marqueeBaseSet = new HashSet<Vector2Int>();
        private readonly HashSet<Vector2Int> _marqueeHitSet = new HashSet<Vector2Int>();
        private readonly List<HitBlock> _marqueeHits = new List<HitBlock>();

        //== 함께 옮기기 상태.
        private readonly List<GroupItem> _groupItems = new List<GroupItem>();
        private readonly HashSet<SpriteTimelineBlock> _groupRefs = new HashSet<SpriteTimelineBlock>();
        private int _groupLayerDelta;

        //== 여러 블록 작업에 다시 쓰는 목록.
        private readonly List<SpriteTimelineBlock> _tempBlocks = new List<SpriteTimelineBlock>();
        private readonly List<int> _tempLayers = new List<int>();

        #endregion

        #region Private Helpers - Selection Model

        private int BlockSelectionCount
        {
            get { return _blockSelection.Count; }
        }

        private bool IsBlockSelected(int layerIndex, int blockIndex)
        {
            EnsureSelectionSet();
            return _blockSelectionSet.Contains(new Vector2Int(layerIndex, blockIndex));
        }

        private void EnsureSelectionSet()
        {
            if (_blockSelectionSet == null || _blockSelectionSet.Count != _blockSelection.Count)
            {
                _blockSelectionSet = new HashSet<Vector2Int>(_blockSelection);
            }
        }

        private void OnBlockSelectionChanged()
        {
            _blockSelectionSet = null;
            Repaint();
        }

        //== 블록 하나만 고릅니다. blockIndex 가 -1 이면 레이어만 고르고 블록 선택은 비웁니다.
        private void SelectSingleBlock(int layerIndex, int blockIndex)
        {
            _blockSelection.Clear();
            if (blockIndex >= 0)
            {
                _blockSelection.Add(new Vector2Int(layerIndex, blockIndex));
            }

            _selectedLayer = layerIndex;
            _selectedBlock = blockIndex;
            OnBlockSelectionChanged();
        }

        private void ClearBlockSelection()
        {
            _blockSelection.Clear();
            _selectedBlock = -1;
            OnBlockSelectionChanged();
        }

        //== Shift·Ctrl/Cmd 클릭: 고르지 않았으면 더해 주 블록으로, 골랐으면 뺍니다(주 블록이면 남은 것 중 마지막이 주 블록).
        private void ToggleBlockSelection(int layerIndex, int blockIndex)
        {
            Vector2Int key = new Vector2Int(layerIndex, blockIndex);
            if (_blockSelection.Remove(key))
            {
                if (_selectedLayer == layerIndex && _selectedBlock == blockIndex)
                {
                    SetPrimaryToLast();
                }
            }
            else
            {
                _blockSelection.Add(key);
                _selectedLayer = layerIndex;
                _selectedBlock = blockIndex;
            }

            OnBlockSelectionChanged();
        }

        private void SetPrimaryToLast()
        {
            if (_blockSelection.Count > 0)
            {
                Vector2Int last = _blockSelection[_blockSelection.Count - 1];
                _selectedLayer = last.x;
                _selectedBlock = last.y;
            }
            else
            {
                _selectedBlock = -1;
            }
        }

        //== 지금 타임라인에 없는 번호를 빼고, 주 블록이 선택에 없으면 맞춥니다. Undo·삭제 뒤와 Resolve 에서 부릅니다.
        private void ValidateBlockSelection(SpriteTimeline timeline)
        {
            int before = _blockSelection.Count;
            _blockSelection.RemoveAll(key => GetBlock(GetLayer(timeline, key.x), key.y) == null);
            bool primaryValid = GetBlock(GetLayer(timeline, _selectedLayer), _selectedBlock) != null && _blockSelection.Contains(new Vector2Int(_selectedLayer, _selectedBlock));
            if (!primaryValid)
            {
                if (_selectedBlock >= 0 && GetBlock(GetLayer(timeline, _selectedLayer), _selectedBlock) != null && _blockSelection.Count == 0)
                {
                    //== 예전 창 상태처럼 주 블록만 있고 목록이 비었으면 목록에 넣습니다.
                    _blockSelection.Add(new Vector2Int(_selectedLayer, _selectedBlock));
                }
                else
                {
                    SetPrimaryToLast();
                }
            }

            if (before != _blockSelection.Count || !primaryValid)
            {
                _blockSelectionSet = null;
            }
        }

        //== 고른 블록을 (레이어, 블록) 순서로 모읍니다. 결과는 _tempLayers, _tempBlocks 에 같은 순서로 들어갑니다.
        private void CollectSelectedBlocks(SpriteTimeline timeline)
        {
            _tempLayers.Clear();
            _tempBlocks.Clear();
            foreach (Vector2Int key in _blockSelection)
            {
                SpriteTimelineBlock block = GetBlock(GetLayer(timeline, key.x), key.y);
                if (block != null)
                {
                    _tempLayers.Add(key.x);
                    _tempBlocks.Add(block);
                }
            }
        }

        //== 블록 참조로 선택을 다시 만듭니다(번호가 바뀌는 작업 뒤). primary 가 없으면 마지막 블록이 주 블록입니다.
        private void SelectBlockRefs(SpriteTimeline timeline, List<SpriteTimelineBlock> blocks, SpriteTimelineBlock primary)
        {
            _blockSelection.Clear();
            _selectedBlock = -1;
            for (int layerIndex = 0; timeline?.layers != null && layerIndex < timeline.layers.Count; layerIndex++)
            {
                List<SpriteTimelineBlock> layerBlocks = timeline.layers[layerIndex]?.blocks;
                if (layerBlocks == null)
                {
                    continue;
                }

                for (int blockIndex = 0; blockIndex < layerBlocks.Count; blockIndex++)
                {
                    SpriteTimelineBlock block = layerBlocks[blockIndex];
                    if (block == null || !blocks.Contains(block))
                    {
                        continue;
                    }

                    _blockSelection.Add(new Vector2Int(layerIndex, blockIndex));
                    if (ReferenceEquals(block, primary))
                    {
                        _selectedLayer = layerIndex;
                        _selectedBlock = blockIndex;
                    }
                }
            }

            if (_selectedBlock < 0)
            {
                SetPrimaryToLast();
            }

            OnBlockSelectionChanged();
        }

        //== 레이어 두 개의 자리를 바꿨을 때 선택 번호를 따라 바꿉니다.
        private void SwapSelectionLayers(int a, int b)
        {
            for (int i = 0; i < _blockSelection.Count; i++)
            {
                Vector2Int key = _blockSelection[i];
                if (key.x == a)
                {
                    _blockSelection[i] = new Vector2Int(b, key.y);
                }
                else if (key.x == b)
                {
                    _blockSelection[i] = new Vector2Int(a, key.y);
                }
            }

            OnBlockSelectionChanged();
        }

        //== 레이어를 지웠을 때 그 레이어의 선택을 빼고 위 레이어 번호를 하나씩 내립니다.
        private void RemoveSelectionLayer(int layerIndex)
        {
            for (int i = _blockSelection.Count - 1; i >= 0; i--)
            {
                Vector2Int key = _blockSelection[i];
                if (key.x == layerIndex)
                {
                    _blockSelection.RemoveAt(i);
                }
                else if (key.x > layerIndex)
                {
                    _blockSelection[i] = new Vector2Int(key.x - 1, key.y);
                }
            }

            OnBlockSelectionChanged();
        }

        //== 블록 하나를 지웠을 때 그 블록을 빼고 같은 레이어 뒤쪽 번호를 하나씩 내립니다.
        private void RemoveSelectionBlock(int layerIndex, int blockIndex)
        {
            for (int i = _blockSelection.Count - 1; i >= 0; i--)
            {
                Vector2Int key = _blockSelection[i];
                if (key.x != layerIndex)
                {
                    continue;
                }

                if (key.y == blockIndex)
                {
                    _blockSelection.RemoveAt(i);
                }
                else if (key.y > blockIndex)
                {
                    _blockSelection[i] = new Vector2Int(key.x, key.y - 1);
                }
            }

            if (_selectedLayer == layerIndex && _selectedBlock > blockIndex)
            {
                _selectedBlock--;
            }
            else if (_selectedLayer == layerIndex && _selectedBlock == blockIndex)
            {
                SetPrimaryToLast();
            }

            OnBlockSelectionChanged();
        }

        private void SelectAllBlocks(SpriteTimeline timeline)
        {
            _blockSelection.Clear();
            for (int layerIndex = 0; timeline?.layers != null && layerIndex < timeline.layers.Count; layerIndex++)
            {
                List<SpriteTimelineBlock> blocks = timeline.layers[layerIndex]?.blocks;
                for (int blockIndex = 0; blocks != null && blockIndex < blocks.Count; blockIndex++)
                {
                    if (blocks[blockIndex] != null)
                    {
                        _blockSelection.Add(new Vector2Int(layerIndex, blockIndex));
                    }
                }
            }

            if (!_blockSelection.Contains(new Vector2Int(_selectedLayer, _selectedBlock)))
            {
                SetPrimaryToLast();
            }

            OnBlockSelectionChanged();
        }

        #endregion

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

        #region Private Helpers - Group Edits

        //== 고른 블록을 모두 지웁니다(Undo 한 번).
        private void DeleteSelectedBlocks()
        {
            SpriteTimeline timeline = SelectedTimeline;
            CollectSelectedBlocks(timeline);
            if (_tempBlocks.Count == 0)
            {
                return;
            }

            RecordUndo(_tempBlocks.Count > 1 ? "블록 여러 개 삭제" : "블록 삭제");
            for (int i = 0; i < _tempBlocks.Count; i++)
            {
                timeline.layers[_tempLayers[i]].blocks.Remove(_tempBlocks[i]);
            }

            ClearBlockSelection();
            MarkEdited();
        }

        //== 고른 블록을 모두 복제해 고른 범위의 끝 바로 뒤(같은 레이어)에 놓고 복제본을 고릅니다(Undo 한 번).
        private void DuplicateSelectedBlocks()
        {
            SpriteTimeline timeline = SelectedTimeline;
            CollectSelectedBlocks(timeline);
            if (_tempBlocks.Count == 0)
            {
                return;
            }

            int minStart = int.MaxValue;
            int maxEnd = 0;
            foreach (SpriteTimelineBlock block in _tempBlocks)
            {
                minStart = Mathf.Min(minStart, block.startMs);
                maxEnd = Mathf.Max(maxEnd, block.EndMs);
            }

            int shift = maxEnd - minStart;
            RecordUndo(_tempBlocks.Count > 1 ? "블록 여러 개 복제" : "블록 복제");
            List<SpriteTimelineBlock> copies = new List<SpriteTimelineBlock>(_tempBlocks.Count);
            for (int i = 0; i < _tempBlocks.Count; i++)
            {
                SpriteTimelineBlock copy = JsonUtility.FromJson<SpriteTimelineBlock>(JsonUtility.ToJson(_tempBlocks[i]));
                copy.startMs = Mathf.Clamp(_tempBlocks[i].startMs + shift, 0, MaxMs);
                timeline.layers[_tempLayers[i]].blocks.Add(copy);
                copies.Add(copy);
            }

            SelectBlockRefs(timeline, copies, null);
            MarkEdited();
        }

        //== 고른 블록의 시작을 가장 이른 시작으로 맞춥니다(Undo 한 번).
        private void AlignSelectedBlocksLeft()
        {
            SpriteTimeline timeline = SelectedTimeline;
            CollectSelectedBlocks(timeline);
            if (_tempBlocks.Count < 2)
            {
                return;
            }

            int minStart = int.MaxValue;
            foreach (SpriteTimelineBlock block in _tempBlocks)
            {
                minStart = Mathf.Min(minStart, block.startMs);
            }

            RecordUndo("블록 왼쪽 정렬");
            foreach (SpriteTimelineBlock block in _tempBlocks)
            {
                block.startMs = minStart;
            }

            MarkEdited();
        }

        //== 레이어마다 고른 블록을 시작 순서대로 빈틈없이 이어 붙입니다. 첫 블록은 제자리에 둡니다(Undo 한 번).
        private void PackSelectedBlocks()
        {
            SpriteTimeline timeline = SelectedTimeline;
            CollectSelectedBlocks(timeline);
            if (_tempBlocks.Count < 2)
            {
                return;
            }

            RecordUndo("블록 붙여 놓기");
            for (int layerIndex = 0; layerIndex < timeline.layers.Count; layerIndex++)
            {
                List<SpriteTimelineBlock> onLayer = new List<SpriteTimelineBlock>();
                for (int i = 0; i < _tempBlocks.Count; i++)
                {
                    if (_tempLayers[i] == layerIndex)
                    {
                        onLayer.Add(_tempBlocks[i]);
                    }
                }

                onLayer.Sort((a, b) => a.startMs.CompareTo(b.startMs));
                for (int i = 1; i < onLayer.Count; i++)
                {
                    onLayer[i].startMs = Mathf.Clamp(onLayer[i - 1].EndMs, 0, MaxMs);
                }
            }

            MarkEdited();
        }

        //== 고른 블록 여러 개에 대한 우클릭 메뉴 항목. 트랙 메뉴의 맨 앞에 붙습니다.
        private void AddSelectionMenuItems(GenericMenu menu)
        {
            int count = BlockSelectionCount;
            menu.AddItem(new GUIContent($"복제 ({count}개)"), false, DuplicateSelectedBlocks);
            menu.AddItem(new GUIContent($"삭제 ({count}개)"), false, DeleteSelectedBlocks);
            menu.AddItem(new GUIContent("왼쪽 정렬 (시작을 가장 이른 시작으로)"), false, AlignSelectedBlocksLeft);
            menu.AddItem(new GUIContent("붙여 놓기 (레이어마다 시작 순서로 이어 붙이기)"), false, PackSelectedBlocks);
            menu.AddSeparator(string.Empty);
        }

        #endregion
    }
}
