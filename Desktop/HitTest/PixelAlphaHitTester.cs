using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 커서 아래 픽셀의 최종 알파로 판정하는 기본 히트 테스터. 보이는 곳이면 무엇이든(스프라이트, 메시, Spine, UI, 파티클) 클릭을 받습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 동작: 판정 요청이 있을 때만 그 프레임 끝(WaitForEndOfFrame)에 ScreenCapture.CaptureScreenshotIntoRenderTexture 로 백버퍼를 같은 크기의 렌더 텍스처에 복사하고,
    /// AsyncGPUReadback 으로 커서를 가운데 둔 작은 블록((2 × SampleRadius + 1)², 기본 9×9 = 324 바이트)을 읽습니다.
    /// 결과는 보통 1~2 프레임 뒤 메인 스레드 콜백으로 옵니다. 그 사이에는 Pending 을 돌려 현재 상태를 유지합니다.
    /// </para>
    /// <para>
    /// 블록을 읽는 이유: 1 픽셀만 읽으면 결과가 오는 1~2 프레임 사이에 커서가 다른 픽셀로 가 버려, 커서가 계속 움직이는 동안에는 결과를 한 번도 쓰지 못합니다.
    /// 블록을 읽어 두면 결과가 도착한 뒤 ResultMaxAgeFrames 프레임 안에 커서가 블록 안에 있는 한, "근처 값" 이 아니라 지금 커서 픽셀의 정확한 값으로 답합니다.
    /// 결과 나이를 제한하는 것은 애니메이션으로 모양이 바뀐 뒤의 낡은 값을 쓰지 않기 위해서입니다.
    /// </para>
    /// <para>
    /// 왜 이 방식인가: 프레임 끝의 백버퍼에는 Overlay 캔버스를 포함해 화면에 실제로 그려진 모든 것이 들어 있습니다.
    /// 카메라 렌더 텍스처를 따로 만들거나 Camera.Render 를 다시 부르면 URP 와 Built-in 에서 경로가 달라지고 Overlay UI 가 빠지지만,
    /// CaptureScreenshotIntoRenderTexture 는 두 파이프라인 모두에서 같은 결과(창에 보이는 그대로)를 주므로 렌더링 경로를 건드리지 않습니다.
    /// 복사는 GPU 안에서만 일어나고 CPU 로는 블록만 옵니다. 판정은 커서가 움직이거나 0.15 초마다만 요청됩니다.
    /// 다만 복사 자체는 화면 전체 크기라 Overlay 모드(모니터 크기 창)에서는 DesktopWindow 가 판정 최소 간격을 기본 0.05 초로 둡니다.
    /// </para>
    /// <para>
    /// 상하 반전: 화면 좌표는 아래가 0 이지만, Direct3D 처럼 SystemInfo.graphicsUVStartsAtTop 이 true 인 API 에서는 복사한 텍스처의 0 번 줄이 화면 위쪽입니다.
    /// 그래서 그때는 뒤집은 줄을 읽습니다. 환경에 따라 맞지 않으면 flipMode 로 강제할 수 있습니다(에디터 오버레이로 확인하세요).
    /// 비동기 읽기를 못 하는 환경의 동기 대체 경로(ReadPixels)는 유니티가 왼쪽 아래 원점으로 맞춰 주므로 뒤집지 않습니다.
    /// </para>
    /// <para>
    /// 읽는 동안 커서가 요청한 블록 밖으로 나가면 그 요청을 버리고 다음 프레임에 새로 복사합니다(시간 초과를 기다리지 않음).
    /// 읽기 요청이 RequestTimeoutFrames 프레임 안에 돌아오지 않거나 컴포넌트를 껐다 켜면 그 요청을 버리고(늦게 온 콜백은 요청 번호로 걸러 냄) 새로 복사합니다.
    /// </para>
    /// <para>
    /// 알파가 남아 있어야 합니다: 카메라는 알파 0 으로 지우고, URP 에서는 HDR 을 끄거나(또는 알파가 있는 64 비트 HDR) 후처리 알파 출력(Alpha Processing)을 켜야 합니다.
    /// "Cocoa/Lib/Desktop/프로젝트 설정 점검" 이 확인해 줍니다. 반투명 스프라이트는 기본 블렌딩에서 알파가 a² 에 가깝게 기록되므로 문턱값을 낮게 두세요.
    /// </para>
    /// </remarks>
    [AddComponentMenu("Cocoa/Lib/Desktop/Pixel Alpha Hit Tester")]
    [DisallowMultipleComponent]
    public sealed class PixelAlphaHitTester : DesktopHitTesterBehaviour
    {
        #region Nested Types

        /// <summary>읽을 줄을 뒤집을지.</summary>
        public enum FlipMode
        {
            /// <summary>SystemInfo.graphicsUVStartsAtTop 으로 정합니다.</summary>
            Auto = 0,

            /// <summary>항상 뒤집습니다.</summary>
            Flip = 1,

            /// <summary>뒤집지 않습니다.</summary>
            NoFlip = 2,
        }

        #endregion

        #region Constants

        /// <summary>커서 둘레로 읽는 반경(픽셀). 블록 한 변은 2 × SampleRadius + 1 입니다. 에디터 오버레이는 이 범위 밖에만 그립니다.</summary>
        public const int SampleRadius = 4;

        /// <summary>도착한 결과를 쓸 수 있는 최대 나이(프레임).</summary>
        public const int ResultMaxAgeFrames = 3;

        /// <summary>읽기 요청을 버리고 다시 복사하기까지 기다리는 프레임 수.</summary>
        public const int RequestTimeoutFrames = 10;

        private const int BlockSize = SampleRadius * 2 + 1;

        #endregion

        #region Serialized Fields

        [SerializeField]
        [Range(0.004f, 1f)]
        [Tooltip("이 알파 이상이면 클릭을 받습니다. 그림자처럼 옅은 부분까지 잡으려면 낮추세요.")]
        private float _alphaThreshold = 0.1f;

        [SerializeField]
        [Tooltip("복사한 화면의 상하를 어떻게 맞출지. 보통 Auto 로 둡니다.")]
        private FlipMode _flipMode = FlipMode.Auto;

        #endregion

        #region Fields

        private RenderTexture _capture;
        private Texture2D _fallbackBlock;
        private Coroutine _loop;
        private readonly WaitForEndOfFrame _endOfFrame = new WaitForEndOfFrame();

        //== 요청된 지점(화면 픽셀, 아래가 0). 프레임 끝에 이 지점 둘레를 읽습니다.
        private bool _hasRequest;
        private Vector2Int _requestPixel;

        //== 진행 중인 읽기. 번호가 다른 콜백(시간 초과로 버린 요청, 껐다 켜기 전 요청)은 무시합니다.
        private bool _inFlight;
        private int _inFlightId;
        private int _inFlightFrame;
        private RectInt _inFlightBlock;
        private bool _inFlightFlip;
        private int _nextRequestId;

        //== 마지막 결과. 블록 안 알파를 (y - yMin) * width + (x - xMin) 순서로 담습니다.
        private bool _hasResult;
        private RectInt _resultBlock;
        private int _resultFrame;
        private readonly byte[] _resultAlpha = new byte[BlockSize * BlockSize];
        private float _lastQueriedAlpha = -1f;

        #endregion

        #region Properties

        /// <summary>클릭을 받을 최소 알파.</summary>
        public float AlphaThreshold
        {
            get { return _alphaThreshold; }
            set { _alphaThreshold = Mathf.Clamp(value, 0.004f, 1f); }
        }

        /// <summary>마지막 판정에 쓴 알파. 에디터 오버레이와 디버깅용입니다. 판정한 적이 없으면 -1 입니다.</summary>
        public float LastAlpha
        {
            get { return _lastQueriedAlpha; }
        }

        #endregion

        #region Unity Messages

        protected override void OnEnable()
        {
            base.OnEnable();
            _loop = StartCoroutine(CaptureLoop());
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            if (_loop != null)
            {
                StopCoroutine(_loop);
                _loop = null;
            }

            //== 진행 중인 읽기는 버립니다. 번호를 넘겨 두어 늦게 온 콜백이 다시 켠 뒤의 상태를 건드리지 않게 합니다.
            _hasRequest = false;
            _inFlight = false;
            _inFlightId = ++_nextRequestId;
            _hasResult = false;
        }

        private void OnDestroy()
        {
            ReleaseCapture();
            if (_fallbackBlock != null)
            {
                Destroy(_fallbackBlock);
                _fallbackBlock = null;
            }
        }

        #endregion

        #region IDesktopHitTester

        public override DesktopHitResult HitTest(Vector2 screenPoint)
        {
            int x = Mathf.FloorToInt(screenPoint.x);
            int y = Mathf.FloorToInt(screenPoint.y);
            if (x < 0 || y < 0 || x >= Screen.width || y >= Screen.height)
            {
                return DesktopHitResult.Miss;
            }

            //== 같은 지점이라도 애니메이션으로 내용이 바뀌므로 물을 때마다 새로 읽게 요청합니다.
            Vector2Int pixel = new Vector2Int(x, y);
            _hasRequest = true;
            _requestPixel = pixel;

            //== 진행 중인 읽기의 블록 밖으로 커서가 나갔으면 그 결과로는 답할 수 없으니 버리고, 다음 프레임 끝에 새로 복사합니다.
            //== 버린 요청은 번호가 달라 콜백이 무시되므로 유효한 읽기는 늘 하나뿐입니다.
            if (_inFlight && !_inFlightBlock.Contains(pixel))
            {
                _inFlight = false;
                _inFlightId = ++_nextRequestId;
            }

            if (_hasResult && _resultBlock.Contains(pixel) && Time.frameCount - _resultFrame <= ResultMaxAgeFrames)
            {
                float alpha = _resultAlpha[(pixel.y - _resultBlock.y) * _resultBlock.width + (pixel.x - _resultBlock.x)] / 255f;
                _lastQueriedAlpha = alpha;
                return alpha >= _alphaThreshold ? DesktopHitResult.Hit : DesktopHitResult.Miss;
            }

            return DesktopHitResult.Pending;
        }

        #endregion

        #region Private Methods

        private IEnumerator CaptureLoop()
        {
            while (true)
            {
                yield return _endOfFrame;

                //== 돌아오지 않는 읽기에 묶여 판정이 멈추지 않게, 오래된 요청은 버리고 새로 복사합니다.
                if (_inFlight && Time.frameCount - _inFlightFrame > RequestTimeoutFrames)
                {
                    _inFlight = false;
                    _inFlightId = ++_nextRequestId;
                }

                if (!_hasRequest || _inFlight)
                {
                    continue;
                }

                _hasRequest = false;
                Capture(_requestPixel);
            }
        }

        private void Capture(Vector2Int pixel)
        {
            int width = Screen.width;
            int height = Screen.height;
            if (width <= 0 || height <= 0 || pixel.x >= width || pixel.y >= height)
            {
                return;
            }

            //== 커서를 가운데 둔 블록을 화면 안으로 잘라 냅니다.
            int xMin = Mathf.Max(0, pixel.x - SampleRadius);
            int yMin = Mathf.Max(0, pixel.y - SampleRadius);
            int xMax = Mathf.Min(width, pixel.x + SampleRadius + 1);
            int yMax = Mathf.Min(height, pixel.y + SampleRadius + 1);
            RectInt block = new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);

            EnsureCapture(width, height);
            ScreenCapture.CaptureScreenshotIntoRenderTexture(_capture);

            if (SystemInfo.supportsAsyncGPUReadback)
            {
                bool flip = _flipMode == FlipMode.Flip || (_flipMode == FlipMode.Auto && SystemInfo.graphicsUVStartsAtTop);

                //== 뒤집힌 텍스처에서 화면 줄 sy 는 텍스처 줄 height - 1 - sy 입니다. 블록 전체로는 height - yMax 부터 같은 높이입니다.
                int textureY = flip ? height - block.yMax : block.y;
                int id = ++_nextRequestId;
                _inFlight = true;
                _inFlightId = id;
                _inFlightFrame = Time.frameCount;
                _inFlightBlock = block;
                _inFlightFlip = flip;

                //== 요청마다 번호를 붙잡는 작은 클로저를 만듭니다(판정이 필요한 프레임에만, 프레임당 최대 하나).
                AsyncGPUReadback.Request(_capture, 0, block.x, block.width, textureY, block.height, 0, 1, TextureFormat.RGBA32, request => OnReadback(request, id));
                return;
            }

            //== 비동기 읽기를 못 하는 환경(일부 구형 그래픽 드라이버)에서는 블록을 동기로 읽습니다. 그 프레임에 GPU 를 기다리는 비용이 있습니다.
            //== ReadPixels 는 활성 렌더 텍스처를 왼쪽 아래 원점으로 다루므로 화면 좌표를 그대로 씁니다.
            if (_fallbackBlock == null)
            {
                _fallbackBlock = new Texture2D(BlockSize, BlockSize, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            }

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = _capture;
            _fallbackBlock.ReadPixels(new Rect(block.x, block.y, block.width, block.height), 0, 0, false);
            RenderTexture.active = previous;

            Color32[] pixels = _fallbackBlock.GetPixels32();
            for (int row = 0; row < block.height; row++)
            {
                for (int column = 0; column < block.width; column++)
                {
                    _resultAlpha[row * block.width + column] = pixels[row * BlockSize + column].a;
                }
            }

            SetResult(block);
        }

        private void OnReadback(AsyncGPUReadbackRequest request, int id)
        {
            if (this == null || !_inFlight || id != _inFlightId)
            {
                return;
            }

            _inFlight = false;
            if (request.hasError)
            {
                return;
            }

            Unity.Collections.NativeArray<Color32> data = request.GetData<Color32>();
            RectInt block = _inFlightBlock;
            if (data.Length < block.width * block.height)
            {
                return;
            }

            //== 읽은 데이터는 텍스처 줄 순서입니다. 뒤집혔으면 첫 줄이 블록의 가장 위(화면 y 가 가장 큰) 줄입니다.
            for (int row = 0; row < block.height; row++)
            {
                int sourceRow = _inFlightFlip ? block.height - 1 - row : row;
                for (int column = 0; column < block.width; column++)
                {
                    _resultAlpha[row * block.width + column] = data[sourceRow * block.width + column].a;
                }
            }

            SetResult(block);
        }

        private void SetResult(RectInt block)
        {
            _hasResult = true;
            _resultBlock = block;
            _resultFrame = Time.frameCount;
        }

        private void EnsureCapture(int width, int height)
        {
            if (_capture != null && _capture.width == width && _capture.height == height)
            {
                return;
            }

            ReleaseCapture();

            //== CaptureScreenshotIntoRenderTexture 는 화면과 같은 크기의 8 비트 RGBA 텍스처를 요구합니다.
            _capture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
            {
                name = "DesktopPixelAlphaHitTester",
                hideFlags = HideFlags.HideAndDontSave,
            };
            _capture.Create();
            _hasResult = false;
        }

        private void ReleaseCapture()
        {
            if (_capture == null)
            {
                return;
            }

            _capture.Release();
            Destroy(_capture);
            _capture = null;
        }

        #endregion
    }
}
