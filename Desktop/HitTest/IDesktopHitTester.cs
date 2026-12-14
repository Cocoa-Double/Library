using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 히트 테스트 한 번의 결과.
    /// </summary>
    public enum DesktopHitResult
    {
        /// <summary>이 지점에 클릭을 받을 내용이 없습니다.</summary>
        Miss = 0,

        /// <summary>이 지점에 클릭을 받을 내용이 있습니다. 하나라도 Hit 이면 창이 클릭을 받습니다.</summary>
        Hit = 1,

        /// <summary>
        /// 아직 모릅니다(GPU 읽기 대기 등). Hit 이 하나도 없고 Pending 이 있으면 현재 상태를 유지하고 다음 프레임에 다시 묻습니다.
        /// </summary>
        Pending = 2,
    }

    /// <summary>
    /// 클릭 통과 판정에 참여하는 히트 테스터 계약.
    /// </summary>
    /// <remarks>
    /// <para>
    /// DesktopWindow 는 커서가 움직였거나 일정 시간(기본 0.15 초)이 지났을 때만 등록된 테스터에 묻습니다.
    /// 하나라도 Hit 이면 창이 클릭을 받고, 모두 Miss 면 클릭을 뒤 창으로 흘려보냅니다.
    /// </para>
    /// <para>
    /// 컴포넌트로 만들려면 DesktopHitTesterBehaviour 를 상속하세요. 켜질 때 자동으로 등록됩니다.
    /// 일반 클래스라면 DesktopHitTesters.Add 로 직접 등록합니다. 메인 스레드에서만 불립니다.
    /// </para>
    /// </remarks>
    public interface IDesktopHitTester
    {
        /// <summary>판정에 참여할지. false 면 묻지 않습니다.</summary>
        bool IsActive { get; }

        /// <summary>
        /// 화면 좌표의 한 지점을 판정합니다.
        /// </summary>
        /// <param name="screenPoint">유니티 화면 좌표(왼쪽 아래 원점, 픽셀 중심). Input.mousePosition 과 같은 기준입니다.</param>
        DesktopHitResult HitTest(Vector2 screenPoint);
    }

    /// <summary>
    /// 클릭 통과 판정에 쓰는 히트 테스터 목록.
    /// </summary>
    public static class DesktopHitTesters
    {
        private static readonly List<IDesktopHitTester> Testers = new List<IDesktopHitTester>();
        private static bool _warnedNoActiveTester;

        /// <summary>등록된 테스터 수.</summary>
        public static int Count
        {
            get { return Testers.Count; }
        }

        /// <summary>테스터를 등록합니다. 이미 있으면 무시합니다.</summary>
        public static void Add(IDesktopHitTester tester)
        {
            if (tester != null && !Testers.Contains(tester))
            {
                Testers.Add(tester);
            }
        }

        /// <summary>테스터를 뺍니다.</summary>
        public static void Remove(IDesktopHitTester tester)
        {
            Testers.Remove(tester);
        }

        /// <summary>
        /// 모든 활성 테스터의 결과를 합칩니다. Hit 이 하나라도 있으면 Hit, 없고 Pending 이 있으면 Pending, 아니면 Miss 입니다.
        /// 활성 테스터가 하나도 없으면 Hit 입니다(창이 클릭을 받음).
        /// </summary>
        /// <remarks>
        /// Hit 이 나오면 나머지는 묻지 않으므로, 가벼운 테스터를 먼저 등록하면 비싼 테스터(픽셀 읽기)가 덜 불립니다.
        /// 테스터가 없을 때 Miss 로 보면 창이 영원히 클릭 통과 상태가 되어 펫을 누를 방법이 없어지므로 Hit 으로 보고 한 번 경고합니다.
        /// </remarks>
        public static DesktopHitResult Evaluate(Vector2 screenPoint)
        {
            bool pending = false;
            int activeCount = 0;
            for (int i = 0; i < Testers.Count; i++)
            {
                IDesktopHitTester tester = Testers[i];

                //== 파괴된 컴포넌트는 OnDisable 에서 빠지지만, 일반 클래스가 유니티 오브젝트를 감싼 경우를 대비해 한 번 더 거릅니다.
                if (tester == null || (tester is UnityEngine.Object unityObject && unityObject == null) || !tester.IsActive)
                {
                    continue;
                }

                activeCount++;
                DesktopHitResult result = tester.HitTest(screenPoint);
                if (result == DesktopHitResult.Hit)
                {
                    return DesktopHitResult.Hit;
                }

                pending |= result == DesktopHitResult.Pending;
            }

            if (activeCount == 0)
            {
                if (!_warnedNoActiveTester)
                {
                    _warnedNoActiveTester = true;
                    Cocoa.Lib.Util.Log.Warning("[DesktopHitTesters] 활성 히트 테스터가 없어 창이 클릭을 받는 상태로 둡니다. PixelAlphaHitTester 같은 테스터를 켜세요.");
                }

                return DesktopHitResult.Hit;
            }

            return pending ? DesktopHitResult.Pending : DesktopHitResult.Miss;
        }

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 테스터가 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Testers.Clear();
            _warnedNoActiveTester = false;
        }
    }

    /// <summary>
    /// 컴포넌트형 히트 테스터의 기반. 켜지면 등록되고 꺼지면 빠집니다.
    /// </summary>
    public abstract class DesktopHitTesterBehaviour : MonoBehaviour, IDesktopHitTester
    {
        public virtual bool IsActive
        {
            get { return isActiveAndEnabled; }
        }

        public abstract DesktopHitResult HitTest(Vector2 screenPoint);

        protected virtual void OnEnable()
        {
            DesktopHitTesters.Add(this);
        }

        protected virtual void OnDisable()
        {
            DesktopHitTesters.Remove(this);
        }
    }
}
