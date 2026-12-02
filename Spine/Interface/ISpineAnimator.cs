using SpineData = Spine.SkeletonData;
using SpineState = Spine.AnimationState;

namespace Cocoa.Lib.Spine
{
    /// <summary>
    /// SkeletonAnimation 과 SkeletonGraphic 을 같은 모양으로 다루기 위한 계약입니다.
    /// SpineAnimator 는 이 계약만 알고, 실제 컴포넌트는 SpineAdapter 가 감쌉니다.
    /// </summary>
    /// <remarks>
    /// 구현은 값을 캐시하지 않고 호출마다 컴포넌트의 최신 상태를 돌려줘야 합니다. SkeletonData 는 런타임에 교체될 수 있습니다.
    /// </remarks>
    public interface ISpineAnimator
    {
        /// <summary>재생 상태 머신. 재생, 큐잉, 이벤트 구독에 씁니다. 재생할 수 없으면 null.</summary>
        SpineState AnimationState { get; }

        /// <summary>스켈레톤 데이터. 애니메이션과 이벤트 목록을 조회할 때 씁니다. 없으면 null.</summary>
        SpineData SkeletonData { get; }

        /// <summary>로그에 쓸 대상 이름.</summary>
        string Name { get; }

        /// <summary>대상 컴포넌트가 살아 있고 활성 상태인지.</summary>
        bool IsActive { get; }
    }
}
