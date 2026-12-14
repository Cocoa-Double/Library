using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 클릭 통과 여부를 정하는 판정기. 창 모드와 상관없이 같은 코드가 돕니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 판정 시점(wpc 의 조절 방식): 커서가 움직였을 때, 또는 커서가 멈춰 있어도 IdleRecheckInterval 이 지났을 때(애니메이션으로 캐릭터 모양이 바뀌는 경우)만 테스터에 묻습니다.
    /// MinInterval 을 주면 커서가 계속 움직여도 그 간격보다 자주 묻지 않습니다.
    /// </para>
    /// <para>
    /// 판정을 멈추는 경우: 끌기 중(창이 커서를 놓치면 안 됨), 앱이 일시 정지됐거나 최소화됐을 때. 이때는 클릭을 받는 상태로 두고, 풀리면 바로 다시 판정합니다.
    /// 포커스를 잃은 것만으로는 멈추지 않습니다. 데스크톱 펫은 대부분의 시간을 포커스 없이 보냅니다.
    /// </para>
    /// <para>
    /// 주 버튼이 눌린 동안에는 어느 방향으로도 상태를 바꾸지 않습니다. 다른 창에서 파일이나 글자를 끄는 중에 펫 위에서 갑자기 막히거나, 펫을 누른 채 투명한 곳으로 나갔을 때 버튼 놓기를 잃는 것을 막습니다.
    /// </para>
    /// </remarks>
    internal sealed class DesktopClickThrough
    {
        #region Fields

        private bool _isSolid = true;
        private DesktopHitResult _lastResult = DesktopHitResult.Pending;
        private Vector2Int _lastCursor = new Vector2Int(int.MinValue, int.MinValue);
        private float _lastEvaluateTime = float.NegativeInfinity;
        private bool _forceNext = true;

        #endregion

        #region Properties

        /// <summary>커서가 멈춰 있어도 다시 판정하는 간격(초).</summary>
        public float IdleRecheckInterval { get; set; } = 0.15f;

        /// <summary>판정 사이 최소 간격(초). 0 이면 커서가 움직인 프레임마다 판정합니다.</summary>
        public float MinInterval { get; set; }

        /// <summary>창이 클릭을 받는 상태인지. false 면 클릭 통과 중입니다.</summary>
        public bool IsSolid
        {
            get { return _isSolid; }
        }

        /// <summary>마지막 테스터 판정 결과.</summary>
        public DesktopHitResult LastResult
        {
            get { return _lastResult; }
        }

        /// <summary>마지막으로 판정한 커서의 유니티 화면 좌표. 창 밖이면 화면 범위를 벗어난 값입니다.</summary>
        public Vector2 LastScreenPoint { get; private set; }

        #endregion

        #region Public Methods

        /// <summary>클릭을 받는 상태로 되돌리고 다음 Evaluate 가 다시 판정하게 합니다. 바뀌었으면 true.</summary>
        public bool ForceSolid()
        {
            _forceNext = true;
            return SetSolid(true);
        }

        /// <summary>다음 Evaluate 가 조건과 상관없이 판정하게 합니다.</summary>
        public void Invalidate()
        {
            _forceNext = true;
        }

        /// <summary>
        /// 판정합니다. 상태가 바뀌었으면 true 를 돌려줍니다.
        /// </summary>
        /// <param name="enabled">설정에서 클릭 통과를 켰는지. 끄면 항상 클릭을 받습니다.</param>
        /// <param name="suspended">끌기 중이거나 정지·최소화 상태인지.</param>
        public bool Evaluate(IDesktopWindowHost host, float now, bool enabled, bool suspended)
        {
            if (!enabled || suspended)
            {
                _forceNext = true;
                return SetSolid(true);
            }

            if (!host.TryGetCursor(out Vector2Int cursor))
            {
                return false;
            }

            bool moved = cursor != _lastCursor;
            float elapsed = now - _lastEvaluateTime;
            if (!_forceNext)
            {
                if (!moved && elapsed < IdleRecheckInterval)
                {
                    return false;
                }

                if (MinInterval > 0f && elapsed < MinInterval)
                {
                    return false;
                }
            }

            //== 주 버튼이 눌린 동안은 어느 쪽으로도 상태를 바꾸지 않습니다. 다른 창에서 끄는 중이면 펫 위에서 갑자기 막히지 않고,
            //== 펫을 누른 채(끌기 문턱 전) 커서가 투명한 곳으로 나가도 놓는 순간까지 이 창이 버튼 놓기를 받습니다. 버튼을 놓으면 바로 다시 판정합니다.
            if (host.IsPrimaryButtonDown)
            {
                _forceNext = true;
                return false;
            }

            _lastCursor = cursor;
            _lastEvaluateTime = now;
            _forceNext = false;

            if (!host.TryGetClientOrigin(out Vector2Int origin))
            {
                return false;
            }

            //== 데스크톱(위가 0) → 클라이언트 → 유니티 화면(아래가 0, 픽셀 중심).
            Vector2Int client = cursor - origin;
            Vector2 screenPoint = new Vector2(client.x + 0.5f, Screen.height - client.y - 0.5f);
            LastScreenPoint = screenPoint;

            DesktopHitResult result = client.x < 0 || client.y < 0 || client.x >= Screen.width || client.y >= Screen.height ? DesktopHitResult.Miss : DesktopHitTesters.Evaluate(screenPoint);
            _lastResult = result;

            if (result == DesktopHitResult.Pending)
            {
                //== 결과가 오는 대로(보통 1~2 프레임) 다시 묻습니다.
                _forceNext = true;
                return false;
            }

            return SetSolid(result == DesktopHitResult.Hit);
        }

        #endregion

        #region Private Methods

        private bool SetSolid(bool solid)
        {
            if (_isSolid == solid)
            {
                return false;
            }

            _isSolid = solid;
            return true;
        }

        #endregion
    }
}
