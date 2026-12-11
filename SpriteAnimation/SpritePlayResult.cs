namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 스프라이트 애니메이션 재생이 끝난 사유입니다. Spine 모듈의 SpinePlayResult 와 같은 의미입니다.
    /// </summary>
    public enum SpritePlayResult
    {
        //== 반복하지 않는 애니메이션이 끝까지 재생됐습니다.
        Completed = 0,

        //== 같은 트랙에 다른 애니메이션을 재생했거나, 반복 재생이 큐의 다음 애니메이션으로 넘어갔거나, 트랙을 비웠거나(ClearTrack, ClearAll), 시트를 바꿨습니다.
        Interrupted = 1,

        //== 핸들에서 직접 취소했습니다. 재생 자체는 멈추지 않습니다.
        Canceled = 2,

        //== 대상이 꺼지거나 파괴되거나 owner 술어가 false 가 되었습니다.
        OwnerInactive = 3,

        //== 요청한 애니메이션이 시트에 없거나 재생할 프레임이 없습니다.
        AnimationNotFound = 4
    }
}
