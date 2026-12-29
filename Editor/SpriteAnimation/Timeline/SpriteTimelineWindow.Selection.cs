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
