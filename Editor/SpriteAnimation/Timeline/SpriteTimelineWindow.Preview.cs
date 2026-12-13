using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 가운데 미리보기. 재생 위치의 구간을 굽기와 같은 배치로 레이어마다 그립니다. 정수 배율이라 도트가 흐트러지지 않습니다.
    public sealed partial class SpriteTimelineWindow
    {
        #region Nested Types

        private enum PreviewBackground
        {
            Checker,
            Dark,
            Light
        }

        #endregion

        #region Constants

        private static readonly int[] ZoomValues = { 0, 1, 2, 3, 4, 6, 8, 12, 16 };
        private static readonly string[] ZoomLabels = { "자동", "1x", "2x", "3x", "4x", "6x", "8x", "12x", "16x" };
        private static readonly string[] BackgroundLabels = { "체크무늬", "어둡게", "밝게" };

        #endregion

        #region Fields

        [SerializeField] private int _playheadMs;
        [SerializeField] private int _previewZoom;
        [SerializeField] private PreviewBackground _background;
        [SerializeField] private bool _showPivot = true;
        [SerializeField] private bool _showSockets = true;
        [SerializeField] private bool _loopPreview = true;

        private bool _isPlaying;
        private double _playTime;
        private double _lastUpdateTime;
        private double _lastRepaintTime;

        #endregion

        #region Private Helpers - Preview

        private void DrawPreview(Rect area)
        {
            Rect controls = new Rect(area.x + 6f, area.y + 4f, area.width - 12f, EditorGUIUtility.singleLineHeight);
            DrawPreviewControls(controls);

            Rect view = new Rect(area.x + 6f, controls.yMax + 4f, area.width - 12f, area.height - controls.height - 12f);
            switch (_background)
            {
                case PreviewBackground.Dark:
                    EditorGUI.DrawRect(view, new Color(0.12f, 0.12f, 0.12f));
                    break;
                case PreviewBackground.Light:
                    EditorGUI.DrawRect(view, new Color(0.85f, 0.85f, 0.85f));
                    break;
                default:
                    SpriteEditorGui.DrawChecker(view);
                    break;
            }

            if (_resolved == null || _resolved.Error != null)
            {
                string message = SelectedTimeline == null ? "왼쪽에서 타임라인을 고르거나 추가하세요." : (_resolved?.Error ?? "시트를 지정하세요.");
                GUI.Label(new Rect(view.x + 8f, view.y + 8f, view.width - 16f, 40f), message, EditorStyles.wordWrappedMiniLabel);
                return;
            }

            SpriteTimelineResolver.Segment segment = _resolved.FindSegment(Mathf.Clamp(_playheadMs, 0, _resolved.LengthMs - 1));
            if (segment == null || !_resolved.HasBounds)
            {
                return;
            }

            //== 타임라인 전체의 그림 영역이 들어가는 정수 배율로, 그 영역의 가운데를 화면 가운데에 둡니다. 원점은 정수 픽셀에 맞춥니다.
            RectInt bounds = _resolved.Bounds;
            int zoom = _previewZoom > 0 ? _previewZoom : Mathf.Max(1, Mathf.FloorToInt(Mathf.Min((view.width - 16f) / Mathf.Max(1, bounds.width), (view.height - 16f) / Mathf.Max(1, bounds.height))));
            float originX = Mathf.Round(view.width * 0.5f - (bounds.x + bounds.width * 0.5f) * zoom);
            float originY = Mathf.Round(view.height * 0.5f + (bounds.y + bounds.height * 0.5f) * zoom);

            GUI.BeginClip(view);
            SpriteTimelineBlock selectedBlock = SelectedBlock;
            foreach (SpriteTimelineResolver.PlacedLayer placed in segment.Layers)
            {
                Vector2Int origin = placed.Origin;
                RectInt rect = placed.TextureRect;
                Rect drawRect = new Rect(originX + origin.x * zoom, originY - (origin.y + rect.height) * zoom, rect.width * zoom, rect.height * zoom);
                SpriteEditorGui.DrawSpriteRect(drawRect, placed.Sprite);

                //== 고른 블록이 지금 그려지고 있으면 영역을 테두리로 보여 줍니다.
                if (selectedBlock != null && placed.LayerIndex == _selectedLayer && placed.BlockIndex == _selectedBlock)
                {
                    DrawOutline(drawRect, new Color(1f, 0.8f, 0.2f, 0.9f));
                }
            }

            if (_showPivot)
            {
                Color pivotColor = new Color(1f, 1f, 1f, 0.7f);
                EditorGUI.DrawRect(new Rect(originX - 6f, originY, 13f, 1f), pivotColor);
                EditorGUI.DrawRect(new Rect(originX, originY - 6f, 1f, 13f), pivotColor);
            }

            if (_showSockets)
            {
                foreach (SpriteSocket socket in segment.Sockets)
                {
                    Vector2 point = new Vector2(originX + socket.position.x * zoom, originY - socket.position.y * zoom);
                    EditorGUI.DrawRect(new Rect(point.x - 2f, point.y - 2f, 5f, 5f), new Color(0.3f, 0.9f, 1f));
                    GUI.Label(new Rect(point.x + 4f, point.y - 8f, 120f, 16f), socket.name, EditorStyles.miniLabel);
                }
            }

            GUI.EndClip();

            GUI.Label(new Rect(view.x + 4f, view.yMax - 18f, view.width - 8f, 16f), $"{zoom}x · 구간 {segment.StartMs}~{segment.EndMs} ms · 레이어 {segment.Layers.Count}{(segment.Events.Count > 0 ? " · 이벤트 " + segment.Events.Count : string.Empty)}", EditorStyles.miniLabel);
        }

        private void DrawPreviewControls(Rect rect)
        {
            float x = rect.x;
            using (new EditorGUI.DisabledScope(_resolved == null || _resolved.Error != null))
            {
                if (GUI.Button(new Rect(x, rect.y, 44f, rect.height), _isPlaying ? "정지" : "재생", EditorStyles.miniButton))
                {
                    TogglePlay();
                }
            }

            x += 48f;
            _loopPreview = GUI.Toggle(new Rect(x, rect.y, 44f, rect.height), _loopPreview, new GUIContent("반복", "미리보기를 반복 재생합니다."), EditorStyles.miniButton);
            x += 48f;

            int length = _resolved != null && _resolved.Error == null ? _resolved.LengthMs : 0;
            GUI.Label(new Rect(x, rect.y, 110f, rect.height), $"{_playheadMs} / {length} ms", EditorStyles.miniLabel);
            x += 112f;

            int zoomIndex = System.Array.IndexOf(ZoomValues, _previewZoom);
            int newZoomIndex = EditorGUI.Popup(new Rect(x, rect.y, 56f, rect.height), Mathf.Max(0, zoomIndex), ZoomLabels, EditorStyles.miniPullDown);
            _previewZoom = ZoomValues[newZoomIndex];
            x += 60f;

            _background = (PreviewBackground)EditorGUI.Popup(new Rect(x, rect.y, 70f, rect.height), (int)_background, BackgroundLabels, EditorStyles.miniPullDown);
            x += 74f;

            _showPivot = GUI.Toggle(new Rect(x, rect.y, 44f, rect.height), _showPivot, new GUIContent("피벗", "결과 프레임의 피벗(원점)을 십자로 보여 줍니다."), EditorStyles.miniButton);
            x += 48f;
            _showSockets = GUI.Toggle(new Rect(x, rect.y, 52f, rect.height), _showSockets, new GUIContent("기준점", "결과 프레임의 기준점을 보여 줍니다."), EditorStyles.miniButton);
        }

        private static void DrawOutline(Rect rect, Color color)
        {
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1f), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1f, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - 1f, rect.y, 1f, rect.height), color);
        }

        #endregion

        #region Private Helpers - Playback

        private void TogglePlay()
        {
            ClearFocus();
            int length = _resolved != null && _resolved.Error == null ? _resolved.LengthMs : 0;
            if (_isPlaying || length <= 0)
            {
                _isPlaying = false;
                return;
            }

            //== 끝에 멈춰 있으면 처음부터 재생합니다.
            if (_playheadMs >= length - 1)
            {
                _playheadMs = 0;
            }

            _playTime = _playheadMs;
            _lastUpdateTime = EditorApplication.timeSinceStartup;
            _isPlaying = true;
        }

        private void SetPlayhead(int timeMs)
        {
            int length = _resolved != null && _resolved.Error == null ? _resolved.LengthMs : 0;
            _playheadMs = Mathf.Clamp(timeMs, 0, Mathf.Max(0, length - 1));
            _playTime = _playheadMs;
            Repaint();
        }

        private void OnEditorUpdate()
        {
            //== 사각형 고르기 중에 마우스가 트랙 가장자리에 머물러 있으면 계속 스크롤합니다.
            UpdateMarqueeAutoScroll();
            if (!_isPlaying)
            {
                return;
            }

            int length = _resolved != null && _resolved.Error == null ? _resolved.LengthMs : 0;
            if (length <= 0)
            {
                _isPlaying = false;
                Repaint();
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            _playTime += (now - _lastUpdateTime) * 1000d;
            _lastUpdateTime = now;
            if (_playTime >= length)
            {
                if (_loopPreview)
                {
                    _playTime %= length;
                }
                else
                {
                    _playTime = length - 1;
                    _isPlaying = false;
                }
            }

            _playheadMs = (int)_playTime;

            //== 30fps 정도로만 다시 그립니다.
            if (now - _lastRepaintTime > 1d / 30d || !_isPlaying)
            {
                _lastRepaintTime = now;
                Repaint();
            }
        }

        #endregion
    }
}
