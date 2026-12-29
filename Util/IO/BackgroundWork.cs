using System;
using System.Threading.Tasks;

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// 무거운 작업(큰 파일 해시, 파일 쓰기)을 스레드 풀에서 돌리는 도우미입니다.
    /// WebGL 은 스레드가 없어 Task.Run 이 메인 스레드를 막거나 실패하므로 그 자리에서 실행하고 완료된 Task 를 돌려줍니다.
    /// </summary>
    public static class BackgroundWork
    {
        /// <summary>work 를 스레드 풀(WebGL 에서는 그 자리)에서 실행합니다. 작업 안에서 유니티 API 를 쓰지 마세요.</summary>
        public static Task<T> Run<T>(Func<T> work)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return Task.FromResult(work());
#else
            return Task.Run(work);
#endif
        }
    }
}
