using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 프레임 넘겨 보기. 프레임 격자를 누르거나 방향키로 옮기면 아래 미리보기가 그 프레임을 크게 보여 주고(애니메이션 재생은 멈춤),
    //== 여러 개를 고르면 그 범위를 격자 순서로 반복 재생해 볼 수 있습니다. 칸 목록에서도 방향키로 칸을 옮기며 그 칸 시작 시각을 봅니다.
    //== 애니메이션 나누기 지점을 고를 때 씁니다. 선택은 Undo 하지 않습니다.
    public sealed partial class SpriteAnimationWindow
    {
        #region Constants

        private static readonly GUIContent FrameHint = new GUIContent("← → 로 넘겨 보기 · Shift 로 범위 선택 · Space 로 선택 범위 재생 · '새 애니메이션' 으로 만들기");
        private static readonly GUIContent RangePlayContent = new GUIContent("선택 범위 재생 (Space)", "고른 프레임을 격자 순서대로 반복 재생합니다. 속도는 고른 애니메이션의 FPS(없으면 시트 기본 FPS)와 속도 막대를 따릅니다.");

        #endregion

        #region Fields

        //== 미리보기가 애니메이션 대신 고른 프레임을 보여 주는지와, 마지막으로 옮겨 간 프레임.
        private bool _isFrameView;
        private int _viewFrame = -1;

        //== 선택 범위 재생. 고른 프레임(격자 순서)을 반복합니다.
        private bool _isRangePlaying;
        private readonly List<int> _rangeFrames = new List<int>();
        private int _rangeStep;
        private double _rangeTime;

        //== 선택이 바뀔 때만 다시 만드는 글.
        private GUIContent _frameViewLabel = GUIContent.none;

        //== 시트 전체 프레임을 감싸는 피벗 기준 범위. 넘겨 볼 때 배율이 흔들리지 않게 합니다. 시트가 바뀌거나 편집되면 다시 계산합니다.
        private bool _isFrameBoundsDirty = true;
        private float _boundsLeft;
        private float _boundsRight;
        private float _boundsTop;
        private float _boundsBottom;

        //== 키보드 초점. 격자나 칸 목록을 누르면 그쪽으로 옮기고, 다른 곳을 누르면 풉니다. 위치는 지난 그리기의 창 좌표입니다.
        private bool _isGridFocused;
        private bool _isStepListFocused;
        private Rect _lastGridArea;
        private Rect _lastStepListArea;
        private int _gridColumns = 1;
        private float _gridViewHeight;

        #endregion

        #region Properties

        //== 프레임 보기가 유효한지. 다른 곳에서 선택을 비웠으면 애니메이션 보기로 돌아갑니다.
        private bool IsFrameViewActive
        {
            get { return _isFrameView && _sheet != null && _selectedFrames.Count > 0 && _viewFrame >= 0 && _viewFrame < _sheet.Frames.Count; }
        }

        //== 미리보기와 기준점 패널이 보여 줄 시트 프레임 번호.
        private int PreviewFrameIndex
        {
            get
            {
                if (IsFrameViewActive)
                {
                    return _isRangePlaying && _rangeFrames.Count > 0 ? _rangeFrames[Mathf.Clamp(_rangeStep, 0, _rangeFrames.Count - 1)] : _viewFrame;
                }

                return _previewState != null ? _previewState.GetFrameIndex(0) : -1;
            }
        }

        #endregion

        #region Private Helpers - Focus And Keys

        //== OnGUI 맨 앞에서 부릅니다. 툴바나 시트 목록이 이벤트를 쓰기 전에 rawType 으로 마우스를 누른 곳을 보고 키보드 초점을 정합니다.
        private void UpdateKeyboardFocus()
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.rawType != EventType.MouseDown)
            {
                return;
            }

            _isGridFocused = _lastGridArea.Contains(current.mousePosition);
            _isStepListFocused = _lastStepListArea.Contains(current.mousePosition);

            //== 격자를 누르면 입력 칸의 키보드 초점을 풀어 방향키가 글자 칸으로 가지 않게 합니다.
            if (_isGridFocused)
            {
                GUIUtility.keyboardControl = 0;
            }
        }

        //== 격자·칸 목록을 그리기 전에 부릅니다. 방향키·Home·End·Space 를 다른 컨트롤보다 먼저 처리합니다.
        private void HandleNavigationKeys()
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type != EventType.KeyDown || EditorGUIUtility.editingTextField)
            {
                return;
            }

            if (_isGridFocused)
            {
                HandleGridKeys(current);
            }
            else if (_isStepListFocused)
            {
                HandleStepKeys(current);
            }
        }

        private void HandleGridKeys(UnityEngine.Event current)
        {
            int count = _sheet.Frames.Count;
            if (count == 0)
            {
                return;
            }

            int focus = _viewFrame >= 0 && _viewFrame < count ? _viewFrame : (_anchorFrame >= 0 && _anchorFrame < count ? _anchorFrame : 0);
            int target;
            switch (current.keyCode)
            {
                case KeyCode.LeftArrow:
                    target = focus - 1;
                    break;
                case KeyCode.RightArrow:
                    target = focus + 1;
                    break;
                case KeyCode.UpArrow:
                    target = focus - _gridColumns;
                    break;
                case KeyCode.DownArrow:
                    target = focus + _gridColumns;
                    break;
                case KeyCode.Home:
                    target = 0;
                    break;
                case KeyCode.End:
                    target = count - 1;
                    break;
                case KeyCode.Space:
                    if (IsFrameViewActive && _selectedFrames.Count > 1)
                    {
                        SetRangePlaying(!_isRangePlaying);
                    }
                    else
                    {
                        ShowNotification(new GUIContent("두 개 이상 고르면 선택 범위를 재생합니다"));
                    }

                    current.Use();
                    Repaint();
                    GUIUtility.ExitGUI();
                    return;
                default:
                    return;
            }

            //== 끝에서 넘어가지 않습니다(되감기 없음). 아무것도 고르지 않았으면 첫 키로 지금 자리를 고릅니다.
            if (_selectedFrames.Count == 0)
            {
                target = focus;
            }

            MoveFrameSelection(Mathf.Clamp(target, 0, count - 1), current.shift);

            //== 선택과 미리보기 구성이 바뀌었으므로 이번 그리기를 끝냅니다(Layout 과 Repaint 의 컨트롤 수가 어긋나지 않게).
            current.Use();
            Repaint();
            GUIUtility.ExitGUI();
        }

        //== 칸 목록은 세로 목록이라 위·아래(왼쪽·오른쪽도 같음)로 칸을 옮기고, 미리보기는 그 칸 시작 시각에 멈춥니다.
        private void HandleStepKeys(UnityEngine.Event current)
        {
            SpriteClip clip = SelectedClip;
            int count = clip?.frames?.Count ?? 0;
            if (count == 0)
            {
                return;
            }

            int index = Mathf.Clamp(_selectedClipFrame, -1, count - 1);
            int target;
            switch (current.keyCode)
            {
                case KeyCode.UpArrow:
                case KeyCode.LeftArrow:
                    target = index - 1;
                    break;
                case KeyCode.DownArrow:
                case KeyCode.RightArrow:
                    target = index + 1;
                    break;
                case KeyCode.Home:
                    target = 0;
                    break;
                case KeyCode.End:
                    target = count - 1;
                    break;
                default:
                    return;
            }

            target = Mathf.Clamp(target, 0, count - 1);
            ExitFrameView();
            _selectedClipFrame = target;
            if (_clipFrameList != null)
            {
                _clipFrameList.index = target;
            }

            SeekPreviewToClipFrame(target);
            ScrollClipFrameListTo(target);
            current.Use();
            Repaint();
            GUIUtility.ExitGUI();
        }

        #endregion

        #region Private Helpers - Frame View

        //== 격자 선택을 target 으로 옮깁니다. extend 면 기준(anchor)부터 target 까지 이어서 고릅니다(Shift 클릭과 같음).
        private void MoveFrameSelection(int target, bool extend)
        {
            if (extend)
            {
                if (_anchorFrame < 0)
                {
                    _anchorFrame = _viewFrame >= 0 ? _viewFrame : target;
                }

                SelectFrame(target, true, false);
            }
            else
            {
                _selectedFrames.Clear();
                _selectedFrames.Add(target);
                _anchorFrame = target;
            }

            ShowFrame(target);
            ScrollGridTo(target);
        }

        //== 프레임 보기로 바꾸고 이 프레임을 보여 줍니다. 애니메이션 재생은 멈춥니다. 선택이 바뀐 뒤 부릅니다.
        private void ShowFrame(int frameIndex)
        {
            _isFrameView = true;
            _viewFrame = frameIndex;
            _isPlaying = false;
            OnFrameSelectionChanged();
        }

        //== 애니메이션 보기로 돌아갑니다(애니메이션을 고르거나 재생할 때).
        private void ExitFrameView()
        {
            if (!_isFrameView)
            {
                return;
            }

            _isFrameView = false;
            _isRangePlaying = false;
            Repaint();
        }

        //== 선택이 바뀌면 글과 범위 재생 목록을 다시 만듭니다. 두 개 미만이면 범위 재생을 끕니다.
        private void OnFrameSelectionChanged()
        {
            _rangeFrames.Clear();
            _rangeFrames.AddRange(_selectedFrames);
            _rangeFrames.Sort();
            if (_rangeFrames.Count < 2)
            {
                _isRangePlaying = false;
            }

            _rangeStep = Mathf.Max(0, _rangeFrames.IndexOf(_viewFrame));
            int count = _sheet != null ? _sheet.Frames.Count : 0;
            if (_rangeFrames.Count > 1)
            {
                string first = _sheet.Frames[_rangeFrames[0]]?.name;
                string last = _sheet.Frames[_rangeFrames[_rangeFrames.Count - 1]]?.name;
                _frameViewLabel = new GUIContent($"선택 {_rangeFrames.Count}개: {first} ~ {last}");
            }
            else if (_viewFrame >= 0 && _viewFrame < count)
            {
                _frameViewLabel = new GUIContent($"프레임: {_sheet.Frames[_viewFrame]?.name} ({_viewFrame + 1}/{count})");
            }
            else
            {
                _frameViewLabel = GUIContent.none;
            }

            Repaint();
        }

        private void SetRangePlaying(bool playing)
        {
            _isRangePlaying = playing && _rangeFrames.Count > 1;
            _rangeTime = 0d;
            _rangeStep = 0;
            _lastUpdateTime = EditorApplication.timeSinceStartup;
            Repaint();
        }

        //== EditorApplication.update 에서 부릅니다. 범위 재생의 칸을 시간에 맞춰 옮기고, 칸이 바뀔 때만 다시 그립니다.
        private void UpdateRangePlayback()
        {
            if (!_isRangePlaying || !IsFrameViewActive || _rangeFrames.Count < 2)
            {
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            _rangeTime += (now - _lastUpdateTime) * _previewSpeed;
            _lastUpdateTime = now;
            SpriteClip clip = SelectedClip;
            double fps = clip != null && clip.fps > 0f ? clip.fps : _sheet.DefaultFps;
            int step = (int)(_rangeTime * fps) % _rangeFrames.Count;
            if (step != _rangeStep)
            {
                _rangeStep = step;
                Repaint();
            }
        }

        //== 프레임 보기 아래 줄: 지금 프레임(또는 선택 범위)과 범위 재생 버튼.
        private void DrawFrameViewInfo(Rect rect)
        {
            GUI.Label(new Rect(rect.x, rect.y, rect.width, 16f), _frameViewLabel, EditorStyles.miniBoldLabel);
            if (_rangeFrames.Count < 2)
            {
                GUI.Label(new Rect(rect.x, rect.y + 18f, rect.width, 18f), "애니메이션을 고르거나 재생을 누르면 돌아갑니다.", EditorStyles.miniLabel);
                return;
            }

            EditorGUI.BeginChangeCheck();
            bool playing = GUI.Toggle(new Rect(rect.x, rect.y + 18f, 150f, 18f), _isRangePlaying, RangePlayContent, EditorStyles.miniButton);
            if (EditorGUI.EndChangeCheck())
            {
                SetRangePlaying(playing);
            }
        }

        //== 프레임 보기의 배율과 원점. 시트 전체 프레임을 감싸는 범위로 정해 넘겨 볼 때 크기가 흔들리지 않습니다.
        private bool TryGetFrameViewLayout(Rect view, out Vector2 origin, out float scale)
        {
            if (_isFrameBoundsDirty)
            {
                _isFrameBoundsDirty = false;
                _boundsLeft = 1f;
                _boundsRight = 1f;
                _boundsTop = 1f;
                _boundsBottom = 1f;
                foreach (SpriteFrame frame in _sheet.Frames)
                {
                    Sprite sprite = frame?.sprite;
                    if (sprite == null)
                    {
                        continue;
                    }

                    _boundsLeft = Mathf.Max(_boundsLeft, sprite.pivot.x);
                    _boundsRight = Mathf.Max(_boundsRight, sprite.rect.width - sprite.pivot.x);
                    _boundsBottom = Mathf.Max(_boundsBottom, sprite.pivot.y);
                    _boundsTop = Mathf.Max(_boundsTop, sprite.rect.height - sprite.pivot.y);
                }
            }

            const float margin = 12f;
            scale = Mathf.Min((view.width - margin * 2f) / (_boundsLeft + _boundsRight), (view.height - margin * 2f) / (_boundsTop + _boundsBottom));
            float extraX = view.width - margin * 2f - (_boundsLeft + _boundsRight) * scale;
            float extraY = view.height - margin * 2f - (_boundsTop + _boundsBottom) * scale;
            origin = new Vector2(view.x + margin + extraX * 0.5f + _boundsLeft * scale, view.y + margin + extraY * 0.5f + _boundsTop * scale);
            return scale > 0f;
        }

        //== 고른 프레임이 격자에 보이도록 세로 스크롤을 맞춥니다.
        private void ScrollGridTo(int frameIndex)
        {
            float rowHeight = _cellSize + 14f;
            float top = frameIndex / Mathf.Max(1, _gridColumns) * rowHeight;
            if (top < _frameScroll.y)
            {
                _frameScroll.y = top;
            }
            else if (top + rowHeight > _frameScroll.y + _gridViewHeight)
            {
                _frameScroll.y = top + rowHeight - _gridViewHeight;
            }
        }

        //== 칸 목록에서 고른 칸이 보이도록 스크롤을 맞춥니다(칸 높이 40, 머리 줄 높이 24 를 더함).
        private void ScrollClipFrameListTo(int index)
        {
            const float elementHeight = 40f;
            const float headerHeight = 24f;
            float top = headerHeight + index * elementHeight;
            float viewHeight = Mathf.Max(elementHeight, _lastStepListArea.height);
            if (top < _clipFrameScroll.y)
            {
                _clipFrameScroll.y = top;
            }
            else if (top + elementHeight > _clipFrameScroll.y + viewHeight)
            {
                _clipFrameScroll.y = top + elementHeight - viewHeight;
            }
        }

        #endregion
    }
}
