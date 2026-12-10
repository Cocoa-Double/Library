using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 가운데 프레임 격자. 클릭, Ctrl/Cmd 클릭, Shift 클릭으로 고르고, 고른 프레임을 오른쪽 칸 목록으로 끌어다 놓습니다.
    public sealed partial class SpriteAnimationWindow
    {
        #region Constants

        private const string DragKey = "Cocoa.Lib.SpriteAnimation.Frames";

        #endregion

        #region Fields

        private readonly HashSet<int> _selectedFrames = new HashSet<int>();
        private Vector2 _frameScroll;
        private float _cellSize = 72f;
        private int _anchorFrame = -1;
        private int _pressedFrame = -1;
        private Vector2 _pressPosition;

        #endregion

        #region Private Helpers - Frame Grid

        private void DrawFrameGrid(Rect area)
        {
            Rect header = new Rect(area.x + 4f, area.y + 2f, area.width - 8f, EditorGUIUtility.singleLineHeight);
            DrawFrameHeader(header);

            Rect gridArea = new Rect(area.x, header.yMax + 4f, area.width, area.height - header.height - 6f);
            List<SpriteFrame> frames = _sheet.Frames;
            int columns = Mathf.Max(1, Mathf.FloorToInt((gridArea.width - 16f) / _cellSize));
            int rows = Mathf.CeilToInt(frames.Count / (float)columns);
            float labelHeight = 14f;
            Rect content = new Rect(0f, 0f, gridArea.width - 16f, rows * (_cellSize + labelHeight));

            HashSet<string> usedNames = GetUsedFrameNames();
            _frameScroll = GUI.BeginScrollView(gridArea, _frameScroll, content);
            for (int i = 0; i < frames.Count; i++)
            {
                SpriteFrame frame = frames[i];
                Rect cell = new Rect(i % columns * _cellSize, i / columns * (_cellSize + labelHeight), _cellSize, _cellSize + labelHeight);

                //== 보이지 않는 칸은 그리지 않아 프레임이 많아도 가볍게 합니다.
                if (cell.yMax < _frameScroll.y || cell.y > _frameScroll.y + gridArea.height)
                {
                    continue;
                }

                DrawFrameCell(cell, i, frame, usedNames.Contains(frame?.name ?? string.Empty));
                HandleFrameInput(cell, i);
            }

            GUI.EndScrollView();

            //== 빈 곳을 클릭하면 선택을 풉니다.
            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type == EventType.MouseDown && current.button == 0 && gridArea.Contains(current.mousePosition))
            {
                _selectedFrames.Clear();
                _anchorFrame = -1;
                current.Use();
                Repaint();
            }

            if (current.type == EventType.MouseUp)
            {
                _pressedFrame = -1;
            }
        }

        private void DrawFrameHeader(Rect rect)
        {
            float x = rect.x;
            GUI.Label(new Rect(x, rect.y, 110f, rect.height), $"프레임 ({_selectedFrames.Count})", EditorStyles.boldLabel);
            x += 112f;

            using (new EditorGUI.DisabledScope(_selectedFrames.Count == 0))
            {
                if (GUI.Button(new Rect(x, rect.y, 96f, rect.height), new GUIContent("새 애니메이션", "고른 프레임으로 애니메이션을 만듭니다. 이름은 프레임 이름에서 정합니다."), EditorStyles.miniButton))
                {
                    CreateClipFromSelection();
                }

                x += 100f;
                using (new EditorGUI.DisabledScope(SelectedClip == null))
                {
                    if (GUI.Button(new Rect(x, rect.y, 72f, rect.height), new GUIContent("끝에 추가", "고른 프레임을 지금 애니메이션의 끝에 붙입니다."), EditorStyles.miniButton))
                    {
                        AppendFramesToClip(GetSelectedFrameNames());
                    }
                }
            }

            x += 76f;
            float sliderWidth = Mathf.Min(90f, rect.xMax - x);
            if (sliderWidth > 30f)
            {
                _cellSize = GUI.HorizontalSlider(new Rect(rect.xMax - sliderWidth, rect.y + 4f, sliderWidth, rect.height), _cellSize, 48f, 140f);
            }
        }

        private void DrawFrameCell(Rect cell, int index, SpriteFrame frame, bool isUsed)
        {
            Rect thumb = new Rect(cell.x + 2f, cell.y + 2f, cell.width - 4f, cell.width - 4f);
            SpriteEditorGui.DrawChecker(thumb);
            SpriteEditorGui.DrawSpriteFit(thumb, frame?.sprite);

            if (_selectedFrames.Contains(index))
            {
                EditorGUI.DrawRect(thumb, new Color(0.24f, 0.48f, 0.9f, 0.35f));
            }

            //== 지금 애니메이션에 쓰인 프레임은 오른쪽 위에 점으로 표시합니다.
            if (isUsed)
            {
                EditorGUI.DrawRect(new Rect(thumb.xMax - 8f, thumb.y + 2f, 6f, 6f), new Color(1f, 0.75f, 0.2f));
            }

            string name = frame?.name ?? "(비어 있음)";
            GUI.Label(new Rect(cell.x, thumb.yMax, cell.width, 14f), new GUIContent(name, name), SpriteEditorGui.CenteredMiniLabel);
        }

        private void HandleFrameInput(Rect cell, int index)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (!cell.Contains(current.mousePosition))
            {
                return;
            }

            if (current.type == EventType.MouseDown && current.button == 0)
            {
                if (current.clickCount == 2 && SelectedClip != null)
                {
                    //== 두 번 클릭하면 지금 애니메이션 끝에 붙입니다.
                    AppendFramesToClip(new List<string> { _sheet.Frames[index].name });
                }
                else
                {
                    SelectFrame(index, current.shift, EditorGUI.actionKey);
                }

                _pressedFrame = index;
                _pressPosition = current.mousePosition;
                current.Use();
            }
            else if (current.type == EventType.MouseDrag && _pressedFrame >= 0 && (current.mousePosition - _pressPosition).sqrMagnitude > 25f)
            {
                StartFrameDrag();
                _pressedFrame = -1;
                current.Use();
            }
            else if (current.type == EventType.MouseUp)
            {
                _pressedFrame = -1;
            }
        }

        private void SelectFrame(int index, bool range, bool toggle)
        {
            if (range && _anchorFrame >= 0)
            {
                _selectedFrames.Clear();
                int from = Mathf.Min(_anchorFrame, index);
                int to = Mathf.Max(_anchorFrame, index);
                for (int i = from; i <= to; i++)
                {
                    _selectedFrames.Add(i);
                }
            }
            else if (toggle)
            {
                if (!_selectedFrames.Remove(index))
                {
                    _selectedFrames.Add(index);
                }

                _anchorFrame = index;
            }
            else
            {
                if (!_selectedFrames.Contains(index))
                {
                    _selectedFrames.Clear();
                    _selectedFrames.Add(index);
                }

                _anchorFrame = index;
            }

            Repaint();
        }

        //== 고른 프레임 이름을 격자 순서대로 끌기 데이터에 담습니다. 칸 목록 위에 놓으면 추가됩니다.
        private void StartFrameDrag()
        {
            List<string> names = GetSelectedFrameNames();
            if (names.Count == 0)
            {
                return;
            }

            DragAndDrop.PrepareStartDrag();
            DragAndDrop.SetGenericData(DragKey, names);
            DragAndDrop.objectReferences = new Object[0];
            DragAndDrop.StartDrag(names.Count == 1 ? names[0] : $"프레임 {names.Count} 개");
        }

        private List<string> GetSelectedFrameNames()
        {
            List<int> indices = new List<int>(_selectedFrames);
            indices.Sort();
            List<string> names = new List<string>(indices.Count);
            foreach (int index in indices)
            {
                if (index >= 0 && index < _sheet.Frames.Count && !string.IsNullOrEmpty(_sheet.Frames[index]?.name))
                {
                    names.Add(_sheet.Frames[index].name);
                }
            }

            return names;
        }

        private HashSet<string> GetUsedFrameNames()
        {
            HashSet<string> names = new HashSet<string>();
            SpriteClip clip = SelectedClip;
            if (clip?.frames != null)
            {
                foreach (SpriteClipFrame frame in clip.frames)
                {
                    if (frame != null && frame.frame != null)
                    {
                        names.Add(frame.frame);
                    }
                }
            }

            return names;
        }

        #endregion
    }
}
