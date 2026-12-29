using System;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 굽기를 멈추는 예상된 오류입니다. 메시지가 그대로 보고서의 실패 사유가 되며, 예상하지 못한 예외와 달리 로그에 스택을 남기지 않습니다.
    /// </summary>
    internal sealed class SpriteBakeException : Exception
    {
        public SpriteBakeException(string message) : base(message)
        {
        }
    }
}
