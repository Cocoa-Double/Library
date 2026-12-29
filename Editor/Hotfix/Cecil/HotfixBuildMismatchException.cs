using System;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 이미 주입된 어셈블리가 지금 빌드와 맞지 않을 때(Bee 증분 빌드가 옛 DLL 을 넘김 등) 던집니다. 빌드 훅은 BuildFailedException 으로 바꿔 빌드를 멈춥니다.
    /// </summary>
    public sealed class HotfixBuildMismatchException : Exception
    {
        public HotfixBuildMismatchException(string message) : base(message)
        {
        }
    }
}
