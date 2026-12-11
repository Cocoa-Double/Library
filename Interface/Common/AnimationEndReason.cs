namespace Cocoa.Lib.Common
{
    /// <summary>
    /// 애니메이션 재생이 끝난 사유입니다. Spine(SpinePlayResult)과 스프라이트 시트(SpritePlayResult)의 결과를 같은 값으로 다룹니다.
    /// </summary>
    /// <remarks>값의 순서는 SpinePlayResult, SpritePlayResult 와 같아야 합니다. 두 결과를 이 형식으로 그대로 바꿔 씁니다.</remarks>
    public enum AnimationEndReason
    {
        //== 반복하지 않는 애니메이션이 끝까지 재생됐습니다.
        Completed = 0,

        //== 다른 애니메이션이 재생되어 중단됐습니다.
        Interrupted = 1,

        //== 핸들에서 직접 취소했습니다.
        Canceled = 2,

        //== 대상이 꺼지거나 파괴되거나 owner 술어가 false 가 되었습니다.
        OwnerInactive = 3,

        //== 요청한 애니메이션이 없습니다.
        AnimationNotFound = 4
    }
}
