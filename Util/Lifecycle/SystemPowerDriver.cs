using UnityEngine;

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// 운영체제 스레드에서 받은 절전 신호를 매 프레임 메인 스레드로 넘기는 내부 컴포넌트입니다.
    /// SystemPower 가 구독을 시작할 때 직접 만들므로 씬에 배치하거나 직접 붙일 일은 없습니다.
    /// </summary>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    internal sealed class SystemPowerDriver : MonoBehaviour
    {
        #region Unity Messages

        //== 플레이 중 재컴파일하면 정적 상태는 지워지고 이 컴포넌트는 살아남습니다. 다시 붙고, 이미 다른 드라이버가 있으면 스스로 지웁니다.
        private void OnEnable()
        {
            if (!SystemPower.AttachDriver(this))
            {
                Destroy(gameObject);
            }
        }

        private void OnDisable()
        {
            SystemPower.DetachDriver(this);
        }

        private void Update()
        {
            SystemPower.Pump();
        }

        #endregion
    }
}
