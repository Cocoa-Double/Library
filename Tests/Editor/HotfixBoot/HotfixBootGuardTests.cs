using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>크래시 롤백 판단(같은 패치로 안정되기 전에 끝난 실행 수 세기, 문턱, 꺼진 목록)과 파일 왕복을 확인합니다.</summary>
    public sealed class HotfixBootGuardTests
    {
        #region Tests

        [Test]
        public void Decide_FirstRun_Applies()
        {
            HotfixBootGuard.Decision decision = HotfixBootGuard.Decide(new HotfixBootGuard.State(), "a", 3, out HotfixBootGuard.State next);
            Assert.AreEqual(HotfixBootGuard.Decision.Apply, decision);
            Assert.IsTrue(next.IsRunning);
            Assert.AreEqual(0, next.Failures);
        }

        [Test]
        public void Decide_UnfinishedRunsOfSamePatch_DisableAtThreshold()
        {
            //== 문턱 3: 적용한 실행이 안정 전에 3 번 끝나면(첫 적용 + 실패 3 번) 네 번째 부팅에서 끕니다.
            HotfixBootGuard.State state = new HotfixBootGuard.State();
            for (int i = 0; i < 3; i++)
            {
                Assert.AreEqual(HotfixBootGuard.Decision.Apply, HotfixBootGuard.Decide(state, "a", 3, out state));
            }

            Assert.AreEqual(2, state.Failures);
            Assert.AreEqual(HotfixBootGuard.Decision.DisableNow, HotfixBootGuard.Decide(state, "a", 3, out state));
            CollectionAssert.Contains(state.Disabled, "a");
            Assert.IsFalse(state.IsRunning);
            Assert.AreEqual(HotfixBootGuard.Decision.AlreadyDisabled, HotfixBootGuard.Decide(state, "a", 3, out state));
        }

        [Test]
        public void Decide_StableRun_ResetsCount()
        {
            HotfixBootGuard.State state = new HotfixBootGuard.State();
            HotfixBootGuard.Decide(state, "a", 3, out state);
            HotfixBootGuard.Decide(state, "a", 3, out state);
            Assert.AreEqual(1, state.Failures);

            //== 안정 표시(running=0, 실패 0) 뒤의 실행은 처음부터 셉니다.
            state.IsRunning = false;
            state.Failures = 0;
            HotfixBootGuard.Decide(state, "a", 3, out state);
            Assert.AreEqual(0, state.Failures);
        }

        [Test]
        public void Decide_NormalExitKeepingFailures_CountsOnlyConsecutive()
        {
            //== 지난 실행이 running=0 으로 끝났으면(정상 종료·백그라운드 전환 — 실패 수를 지우지 않는 경로 포함) 쌓인 수가 남아 있어도 0 부터 다시 셉니다.
            HotfixBootGuard.State state = new HotfixBootGuard.State { PatchKey = "a", IsRunning = false, Failures = 2 };
            Assert.AreEqual(HotfixBootGuard.Decision.Apply, HotfixBootGuard.Decide(state, "a", 3, out HotfixBootGuard.State next));
            Assert.AreEqual(0, next.Failures, "연속 실패가 아니면 문턱에 닿지 않음");

            //== 안정 전에 끝난 실행(running=1)만 이어서 셉니다.
            next.IsRunning = true;
            next.Failures = 2;
            Assert.AreEqual(HotfixBootGuard.Decision.DisableNow, HotfixBootGuard.Decide(next, "a", 3, out _));
        }

        [Test]
        public void Decide_NewPatch_StartsFresh_ButDisabledListKept()
        {
            HotfixBootGuard.State state = new HotfixBootGuard.State { PatchKey = "a", IsRunning = true, Failures = 5, Disabled = new List<string> { "old" } };
            Assert.AreEqual(HotfixBootGuard.Decision.Apply, HotfixBootGuard.Decide(state, "b", 3, out HotfixBootGuard.State next));
            Assert.AreEqual(0, next.Failures);
            CollectionAssert.Contains(next.Disabled, "old");
        }

        [Test]
        public void Decide_ZeroThreshold_NeverDisables()
        {
            HotfixBootGuard.State state = new HotfixBootGuard.State { PatchKey = "a", IsRunning = true, Failures = 100 };
            Assert.AreEqual(HotfixBootGuard.Decision.Apply, HotfixBootGuard.Decide(state, "a", 0, out _));
        }

        [Test]
        public void File_RoundTrip_AndSetRunning()
        {
            string path = Path.Combine(Path.GetTempPath(), "cocoalib-guard-" + System.Guid.NewGuid().ToString("N"), HotfixBootGuard.FileName);
            try
            {
                HotfixBootGuard.Write(path, new HotfixBootGuard.State { PatchKey = "k", IsRunning = true, Failures = 2, Disabled = new List<string> { "x", "y" } });
                HotfixBootGuard.State read = HotfixBootGuard.Read(path);
                Assert.AreEqual("k", read.PatchKey);
                Assert.IsTrue(read.IsRunning);
                Assert.AreEqual(2, read.Failures);
                Assert.AreEqual(2, read.Disabled.Count);

                HotfixBootGuard.SetRunning(path, false, true);
                read = HotfixBootGuard.Read(path);
                Assert.IsFalse(read.IsRunning);
                Assert.AreEqual(0, read.Failures);
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(path), true);
            }
        }

        [Test]
        public void Read_OnlyTempFileLeft_RecoversState()
        {
            //== 지우고 옮기는 대체 경로에서 끊겨 임시 파일만 남아도 실패 수와 꺼진 목록을 잃지 않아야 합니다(크래시 롤백 안전망).
            string folder = Path.Combine(Path.GetTempPath(), "cocoalib-guard-" + System.Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, HotfixBootGuard.FileName);
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(path + ".tmp", "k\n1\n2\nx,y");
                HotfixBootGuard.State read = HotfixBootGuard.Read(path);
                Assert.AreEqual("k", read.PatchKey);
                Assert.AreEqual(2, read.Failures);
                CollectionAssert.AreEqual(new[] { "x", "y" }, read.Disabled);
                Assert.IsTrue(File.Exists(path));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Test]
        public void Read_CorruptFile_EmptyState()
        {
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "garbage");
                HotfixBootGuard.State state = HotfixBootGuard.Read(path);
                Assert.IsNull(state.PatchKey);
                Assert.AreEqual(HotfixBootGuard.Decision.Apply, HotfixBootGuard.Decide(state, "a", 3, out _));
            }
            finally
            {
                File.Delete(path);
            }
        }

        #endregion
    }
}
