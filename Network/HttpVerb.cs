namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 요청에 쓰는 HTTP 메서드입니다.
    /// </summary>
    /// <remarks>
    /// System.Net.Http.HttpMethod 와 이름이 겹치지 않도록 HttpVerb 로 둡니다. 두 네임스페이스를 함께 써도 모호한 참조가 생기지 않습니다.
    /// </remarks>
    public enum HttpVerb
    {
        //== 조회.
        Get,

        //== 생성 또는 처리 요청.
        Post,

        //== 전체 교체.
        Put,

        //== 삭제.
        Delete
    }
}
