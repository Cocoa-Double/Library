using NUnit.Framework;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// AsyncCompat 의 끝난 작업 도우미가 UniTask·Task 어느 쪽으로 컴파일돼도 같은 결과를 내는지 확인합니다.
    /// </summary>
    /// <remarks>테스트 어셈블리에는 COCOALIB_UNITASK 가 없어, 두 백엔드에서 똑같이 컴파일되는 호출만 씁니다(var 없이 결과를 바로 비교).</remarks>
    public sealed class AsyncCompatTests
    {
        #region Tests

        [Test]
        public void FromResult_IsCompletedAndPreserved()
        {
            Assert.IsTrue(AsyncCompat.IsCompleted(AsyncCompat.FromResult(5)));
            Assert.IsTrue(AsyncCompat.IsCompleted(AsyncCompat.Preserve(AsyncCompat.FromResult(5))));
            Assert.IsTrue(AsyncCompat.IsCompleted(AsyncCompat.FromResult("text")));
            Assert.IsTrue(AsyncCompat.IsCompleted(AsyncCompat.FromResult((string)null)));
            Assert.IsTrue(AsyncCompat.IsCompleted(AsyncCompat.FromResult(string.Empty)));
        }

        [Test]
        public void FromResult_ReturnsValue()
        {
            Assert.AreEqual(5, AsyncCompat.FromResult(5).GetAwaiter().GetResult());
            Assert.AreEqual("text", AsyncCompat.FromResult("text").GetAwaiter().GetResult());
            Assert.IsNull(AsyncCompat.FromResult((string)null).GetAwaiter().GetResult());
            Assert.AreEqual(string.Empty, AsyncCompat.FromResult(string.Empty).GetAwaiter().GetResult());
        }

        #endregion
    }
}
