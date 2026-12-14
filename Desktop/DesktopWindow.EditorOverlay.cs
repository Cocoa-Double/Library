#if UNITY_EDITOR
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    //== 에디터 모의 모드 시각화. 실제 창을 건드릴 수 없는 대신 클릭 통과 판정과 모의 창 상태를 게임 뷰와 씬 뷰에 그립니다.
    public sealed partial class DesktopWindow
    {
        #region Fields - Editor Overlay

        private Texture2D _overlayPixel;
        private GUIStyle _overlayLabelStyle;
        private Rect _overlayHoleA;
        private Rect _overlayHoleB;

        #endregion

        #region Unity Messages - Editor Overlay

        //== 오버레이는 게임 뷰 백버퍼에 그려지므로 PixelAlphaHitTester 가 프레임 끝에 읽는 화면에도 들어갑니다(H2).
        //== 그래서 커서 둘레(픽셀 테스터가 읽는 블록 + 여유) 사각형 안에는 아무 것도 그리지 않습니다. 테스터는 그 블록만 읽으므로 오버레이가 판정에 섞일 수 없습니다.
        //== 캡처하는 프레임에만 오버레이를 끄는 방식은 0.15 초마다 깜빡이고, 알파를 문턱 아래로 그리는 방식은 GUI 블렌딩과 문턱 설정에 기대게 되어 이 방식을 골랐습니다.
        private const int OverlayKeepOutRadius = PixelAlphaHitTester.SampleRadius + 3;

        private void OnGUI()
        {
            if (!_showEditorOverlay || !_isApplied || _current != this || UnityEngine.Event.current.type != EventType.Repaint)
            {
                return;
            }

            EnsureOverlayResources();

            //== 금지 구역 두 곳: 지금 커서, 그리고 마지막으로 판정을 요청한 지점(이번 프레임 끝에 복사할 블록의 가운데). 둘은 판정 간격 때문에 다를 수 있습니다.
            //== 에디터 모의 호스트의 커서는 게임 뷰 클라이언트 좌표(위가 0)라 GUI 좌표와 같습니다. 판정 지점은 화면 좌표(아래가 0)라 뒤집습니다.
            _overlayHoleA = new Rect(-1000f, -1000f, 0f, 0f);
            if (_host.TryGetCursor(out Vector2Int cursor))
            {
                _overlayHoleA = KeepOutRect(cursor.x, cursor.y);
            }

            Vector2 requested = LastHitScreenPoint;
            _overlayHoleB = KeepOutRect(Mathf.FloorToInt(requested.x), Screen.height - 1 - Mathf.FloorToInt(requested.y));
            Rect hole = _overlayHoleA;

            //== 테두리 색: 초록은 클릭을 받는 상태, 회색은 클릭 통과 중. 실제 빌드에서는 회색일 때 클릭이 뒤 창으로 갑니다.
            Color frame = IsSolid ? new Color(0.2f, 0.9f, 0.3f, 0.9f) : new Color(0.6f, 0.6f, 0.6f, 0.6f);
            DrawFrame(new Rect(0f, 0f, Screen.width, Screen.height), 3f, frame, hole);

            //== 마지막 판정 지점을 가운데를 비운 십자 눈금으로 표시합니다. 화면 좌표(아래가 0)를 GUI 좌표(위가 0)로 바꿉니다.
            Vector2 point = LastHitScreenPoint;
            Vector2 center = new Vector2(point.x, Screen.height - point.y);
            Color markerColor = LastHitResult == DesktopHitResult.Hit ? Color.green : LastHitResult == DesktopHitResult.Pending ? Color.yellow : Color.red;
            float gap = OverlayKeepOutRadius + 1f;
            DrawRectExcluding(new Rect(center.x - gap - 5f, center.y - 1f, 5f, 2f), markerColor, hole);
            DrawRectExcluding(new Rect(center.x + gap, center.y - 1f, 5f, 2f), markerColor, hole);
            DrawRectExcluding(new Rect(center.x - 1f, center.y - gap - 5f, 2f, 5f), markerColor, hole);
            DrawRectExcluding(new Rect(center.x - 1f, center.y + gap, 2f, 5f), markerColor, hole);

            //== 모의 작업 표시줄(가짜 모니터 작업 영역 아래쪽).
            if (_monitors.Count > 0)
            {
                RectInt work = _monitors[0].WorkArea;
                float top = work.yMax;
                if (top < Screen.height)
                {
                    DrawRectExcluding(new Rect(0f, top, Screen.width, Screen.height - top), new Color(0f, 0f, 0f, 0.25f), hole);
                }
            }

            //== 정보 상자는 커서와 겹치지 않는 모서리(왼쪽 위 → 오른쪽 위 → 왼쪽 아래 → 오른쪽 아래)에 둡니다. 글자를 잘라 그릴 수는 없어 상자째 옮깁니다.
            string text = BuildOverlayText();
            Vector2 size = _overlayLabelStyle.CalcSize(new GUIContent(text));
            float width = size.x + 12f;
            float height = size.y + 8f;
            Rect[] corners =
            {
                new Rect(8f, 8f, width, height),
                new Rect(Screen.width - width - 8f, 8f, width, height),
                new Rect(8f, Screen.height - height - 8f, width, height),
                new Rect(Screen.width - width - 8f, Screen.height - height - 8f, width, height),
            };

            for (int i = 0; i < corners.Length; i++)
            {
                if (corners[i].Overlaps(_overlayHoleA) || corners[i].Overlaps(_overlayHoleB))
                {
                    continue;
                }

                DrawRect(corners[i], new Color(0f, 0f, 0f, 0.6f));
                GUI.Label(new Rect(corners[i].x + 6f, corners[i].y + 4f, size.x, size.y), text, _overlayLabelStyle);
                break;
            }
        }

        private void OnDrawGizmosSelected()
        {
            if (!Application.isPlaying || !_isApplied || _current != this)
            {
                return;
            }

            //== 모니터 작업 영역을 월드에 그립니다. Overlay 모드에서 캐릭터가 서야 할 "바닥" 을 확인하는 데 씁니다.
            for (int i = 0; i < _monitors.Count; i++)
            {
                Rect world = DesktopSpace.GetWorkAreaWorld(_monitors[i]);
                Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.8f);
                Gizmos.DrawWireCube(world.center, world.size);
            }
        }

        partial void OnDisableEditorOverlay()
        {
            if (_overlayPixel != null)
            {
                Destroy(_overlayPixel);
                _overlayPixel = null;
            }
        }

        #endregion

        #region Private Methods - Editor Overlay

        private string BuildOverlayText()
        {
            DesktopWindowSettings settings = Settings;
            string state = !settings.clickThrough ? "클릭 통과 꺼짐" : IsSolid ? "클릭 받음" : "클릭 통과";
            string text = $"Desktop 모의 · {settings.mode} · {state} ({LastHitResult})";

            PixelAlphaHitTester pixel = GetComponent<PixelAlphaHitTester>();
            if (pixel != null && pixel.LastAlpha >= 0f)
            {
                text += $"\n픽셀 알파 {pixel.LastAlpha:0.00} / 문턱 {pixel.AlphaThreshold:0.00}";
            }

            if (settings.mode == DesktopWindowMode.CharacterWindow && _host.TryGetWindowRect(out RectInt rect))
            {
                text += $"\n모의 창 위치 {rect.position} (실제 창은 움직이지 않습니다)";
            }

            if (IsDragging)
            {
                text += "\n끄는 중";
            }

            return text;
        }

        private void EnsureOverlayResources()
        {
            if (_overlayPixel == null)
            {
                _overlayPixel = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
                _overlayPixel.SetPixel(0, 0, Color.white);
                _overlayPixel.Apply();
            }

            if (_overlayLabelStyle == null)
            {
                _overlayLabelStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, richText = false };
                _overlayLabelStyle.normal.textColor = Color.white;
            }
        }

        private void DrawRect(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, _overlayPixel);
            GUI.color = previous;
        }

        private void DrawFrame(Rect rect, float thickness, Color color, Rect hole)
        {
            DrawRectExcluding(new Rect(rect.xMin, rect.yMin, rect.width, thickness), color, hole);
            DrawRectExcluding(new Rect(rect.xMin, rect.yMax - thickness, rect.width, thickness), color, hole);
            DrawRectExcluding(new Rect(rect.xMin, rect.yMin, thickness, rect.height), color, hole);
            DrawRectExcluding(new Rect(rect.xMax - thickness, rect.yMin, thickness, rect.height), color, hole);
        }

        private void EmitPiece(Rect piece, Color color, bool firstPass)
        {
            if (firstPass)
            {
                SplitExcluding(piece, color, _overlayHoleB, false);
            }
            else
            {
                DrawRect(piece, color);
            }
        }

        private static Rect KeepOutRect(int x, int y)
        {
            return new Rect(x - OverlayKeepOutRadius, y - OverlayKeepOutRadius, OverlayKeepOutRadius * 2 + 1, OverlayKeepOutRadius * 2 + 1);
        }

        //== rect 에서 두 금지 구역을 뺀 부분만 그립니다. hole 인자는 첫 금지 구역(호출 쪽 호환용)이고, 두 번째는 OnGUI 에서 정한 _overlayHoleB 입니다.
        private void DrawRectExcluding(Rect rect, Color color, Rect hole)
        {
            SplitExcluding(rect, color, hole, true);
        }

        //== rect 에서 hole 을 뺀 조각(최대 4 개: 위, 아래, 왼쪽, 오른쪽)을 만들고, 첫 단계면 각 조각에서 두 번째 금지 구역을 다시 뺍니다.
        private void SplitExcluding(Rect rect, Color color, Rect hole, bool firstPass)
        {
            if (rect.width <= 0f || rect.height <= 0f)
            {
                return;
            }

            if (!rect.Overlaps(hole))
            {
                EmitPiece(rect, color, firstPass);
                return;
            }

            if (hole.yMin > rect.yMin)
            {
                EmitPiece(Rect.MinMaxRect(rect.xMin, rect.yMin, rect.xMax, hole.yMin), color, firstPass);
            }

            if (hole.yMax < rect.yMax)
            {
                EmitPiece(Rect.MinMaxRect(rect.xMin, hole.yMax, rect.xMax, rect.yMax), color, firstPass);
            }

            float yMin = Mathf.Max(rect.yMin, hole.yMin);
            float yMax = Mathf.Min(rect.yMax, hole.yMax);
            if (hole.xMin > rect.xMin)
            {
                EmitPiece(Rect.MinMaxRect(rect.xMin, yMin, hole.xMin, yMax), color, firstPass);
            }

            if (hole.xMax < rect.xMax)
            {
                EmitPiece(Rect.MinMaxRect(hole.xMax, yMin, rect.xMax, yMax), color, firstPass);
            }
        }

        #endregion
    }
}
#endif
