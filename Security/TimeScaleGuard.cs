using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 게임이 정한 timeScale 을 기억해 두고, SpeedHackDetector 가 그보다 빠른 배속만 조작으로 보게 합니다.
    /// 배속 기능, 일시정지, 슬로 모션처럼 개발자가 timeScale 을 바꿀 때는 Time.timeScale 대신 Set 을 쓰세요.
    /// </summary>
    /// <remarks>
    /// 허용 배속은 ProtectedFloat 로 들고 있습니다. 치트 도구가 Time.timeScale 과 허용 배속을 함께 올리려 해도, 허용 배속을 메모리에서 고치는 순간 TamperDetector 가 잡습니다.
    /// Time.timeScale 을 허용 배속보다 낮게 직접 바꾸는 것(예: 일시정지 0)은 감지하지 않습니다. 느려지는 쪽은 치트 이득이 없기 때문입니다.
    /// 반대로 Set 을 거치지 않고 Time.timeScale 을 허용 배속보다 높이면 SpeedHackDetector 가 감지합니다.
    /// 메인 스레드에서만 다루세요.
    /// </remarks>
    public static class TimeScaleGuard
    {
        #region Static Fields

        private static ProtectedFloat _allowed = new ProtectedFloat(1f);

        #endregion

        #region Properties

        /// <summary>게임이 마지막으로 정한 timeScale. 기본값 1.</summary>
        public static float Allowed
        {
            get { return _allowed.Value; }
        }

        #endregion

        #region Public API

        /// <summary>Time.timeScale 을 바꾸고 그 값을 허용 배속으로 기억합니다.</summary>
        /// <param name="timeScale">0 이상의 배속. 음수나 NaN, 무한대는 무시합니다.</param>
        public static void Set(float timeScale)
        {
            if (float.IsNaN(timeScale) || float.IsInfinity(timeScale) || timeScale < 0f)
            {
                Log.Error($"[TimeScaleGuard] 잘못된 timeScale: {timeScale}", LogColor.Red);
                return;
            }

            //== 허용 배속을 먼저 올려야, 바꾸는 사이에 검사가 끼어도 오탐하지 않습니다.
            _allowed.Value = timeScale;
            Time.timeScale = timeScale;
        }

        #endregion

        #region Private Helpers

#if UNITY_EDITOR
        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 배속이 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _allowed = new ProtectedFloat(1f);
        }
#endif

        #endregion
    }
}
