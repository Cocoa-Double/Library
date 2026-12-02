namespace Cocoa.Lib.Spine
{
    /// <summary>
    /// Spine 애니메이션 재생이 끝난 사유입니다. 콜백이 왜 오지 않았는지를 명시적으로 알려줍니다.
    /// </summary>
    public enum SpinePlayResult
    {
        //== 루프가 아닌 애니메이션이 끝까지 재생됐습니다.
        Completed,

        //== 같은 트랙에 다른 애니메이션이 설정되어 중단됐습니다.
        Interrupted,

        //== 핸들에서 직접 취소했습니다.
        Canceled,

        //== 대상이 비활성화, 파괴, 풀 반납되어 더 진행되지 않습니다.
        OwnerInactive,

        //== 요청한 애니메이션이 SkeletonData 에 없거나 재생할 AnimationState 가 없습니다.
        AnimationNotFound
    }
}
