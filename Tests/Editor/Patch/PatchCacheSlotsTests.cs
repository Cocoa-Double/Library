using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;

using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>캐시 슬롯(staging → active → previous)과 blob 저장소의 올리기, 되돌리기, 중단 복구, 정리를 확인합니다.</summary>
    public sealed class PatchCacheSlotsTests
    {
        #region Constants

        private const string Kind = "config";

        #endregion

        #region Fields

        private string _root;
        private PatchCacheSlots _slots;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _root = PatchTestSupport.CreateTempDirectory();
            _slots = new PatchCacheSlots(_root);
        }

        [TearDown]
        public void TearDown()
        {
            PatchTestSupport.DeleteDirectory(_root);
        }

        #endregion

        #region Tests

        [Test]
        public void StageCommit_ThenRevert_RestoresPrevious()
        {
            Commit(1, Entry("a", "one"));
            Assert.AreEqual("one", ReadActive("a"));

            Commit(2, Entry("a", "two"));
            Assert.AreEqual("two", ReadActive("a"));
            Assert.AreEqual(2L, _slots.ReadActiveRecord(Kind).sequence);
            Assert.IsTrue(_slots.HasPrevious(Kind));

            Assert.IsTrue(_slots.Revert(Kind));
            Assert.AreEqual("one", ReadActive("a"));
            Assert.AreEqual(1L, _slots.ReadActiveRecord(Kind).sequence);
        }

        [Test]
        public void UnchangedEntry_SharesBlob_NotRewritten()
        {
            KeyValuePair<PatchEntry, string> a = Entry("a", "one");
            Commit(1, a);
            string blob = _slots.GetBlobPath(Kind, a.Key);
            System.DateTime written = File.GetLastWriteTimeUtc(blob);

            //== 두 번째 슬롯은 같은 a 와 새 b 를 가리킵니다. a 는 blob 이 이미 있어 다시 쓰지 않습니다.
            Assert.IsTrue(_slots.HasBlob(Kind, a.Key));
            Commit(2, a, Entry("b", "bee"));
            Assert.AreEqual(written, File.GetLastWriteTimeUtc(blob));
            Assert.AreEqual("one", ReadActive("a"));
            Assert.AreEqual("bee", ReadActive("b"));

            string[] slotFiles = Directory.GetFiles(_slots.GetSlotDirectory(Kind, PatchCacheSlots.ActiveFolder));
            Assert.AreEqual(2, slotFiles.Length, "슬롯 폴더에는 slot.json 과 manifest.pack(매니페스트·서명 묶음)만");
        }

        [Test]
        public void Commit_CollectsBlobsNoSlotReferences()
        {
            KeyValuePair<PatchEntry, string> first = Entry("a", "one");
            Commit(1, first);
            Commit(2, Entry("a", "two"));
            Assert.IsTrue(_slots.HasBlob(Kind, first.Key), "previous 가 가리키는 blob 은 남음");

            Commit(3, Entry("a", "three"));
            Assert.IsFalse(_slots.HasBlob(Kind, first.Key), "어느 슬롯도 가리키지 않는 blob 은 지움");
        }

        [Test]
        public void AbortStage_LeavesActiveUntouched_AndDropsStagedBlob()
        {
            Commit(1, Entry("a", "one"));
            KeyValuePair<PatchEntry, string> broken = Entry("a", "broken");
            Assert.IsTrue(_slots.BeginStage(Kind));
            Assert.IsTrue(_slots.WriteBlob(Kind, broken.Key, PatchTestSupport.Utf8(broken.Value)));
            _slots.AbortStage(Kind);
            Assert.AreEqual("one", ReadActive("a"));
            Assert.IsFalse(Directory.Exists(_slots.GetSlotDirectory(Kind, PatchCacheSlots.StagingFolder)));
            Assert.IsFalse(_slots.HasBlob(Kind, broken.Key));
        }

        [Test]
        public void Commit_WithoutFinishedRecord_Refused()
        {
            Commit(1, Entry("a", "one"));
            Assert.IsTrue(_slots.BeginStage(Kind));
            Assert.IsFalse(_slots.Commit(Kind), "기록이 없는(검증 전) staging 은 올리지 않음");
            Assert.AreEqual("one", ReadActive("a"));
        }

        [Test]
        public void Recover_CrashBetweenRenames_PromotesFinishedStaging()
        {
            Commit(1, Entry("a", "one"));
            KeyValuePair<PatchEntry, string> two = Entry("a", "two");
            Assert.IsTrue(_slots.BeginStage(Kind));
            Assert.IsTrue(_slots.WriteBlob(Kind, two.Key, PatchTestSupport.Utf8(two.Value)));
            Assert.IsTrue(_slots.FinishStage(Kind, Record(2, two.Key), null, null));

            //== Commit 의 첫 이름 바꾸기(active → previous)만 하고 꺼진 상황을 만듭니다.
            string active = _slots.GetSlotDirectory(Kind, PatchCacheSlots.ActiveFolder);
            string previous = _slots.GetSlotDirectory(Kind, PatchCacheSlots.PreviousFolder);
            AtomicFile.TryDeleteDirectory(previous);
            Directory.Move(active, previous);

            PatchCacheSlots reopened = new PatchCacheSlots(_root);
            Assert.AreEqual("two", Encoding.UTF8.GetString(reopened.ReadActive(Kind, "a")));
            Assert.AreEqual(2L, reopened.ReadActiveRecord(Kind).sequence);
        }

        [Test]
        public void Recover_ActiveMissingWithoutStaging_RestoresPrevious()
        {
            Commit(1, Entry("a", "one"));
            Commit(2, Entry("a", "two"));
            AtomicFile.TryDeleteDirectory(_slots.GetSlotDirectory(Kind, PatchCacheSlots.ActiveFolder));

            PatchCacheSlots reopened = new PatchCacheSlots(_root);
            Assert.AreEqual("one", Encoding.UTF8.GetString(reopened.ReadActive(Kind, "a")));
        }

        [Test]
        public void WriteBlob_RejectsUnsafeAndReservedIds()
        {
            Assert.IsTrue(_slots.BeginStage(Kind));
            string[] ids = { "../x", "slot.json", "manifest.sig", "x.tmp", "staging" };
            for (int i = 0; i < ids.Length; i++)
            {
                PatchEntry entry = new PatchEntry { kind = Kind, id = ids[i], sha256 = HashUtil.Sha256Hex(new byte[1]) };
                Assert.IsFalse(_slots.WriteBlob(Kind, entry, new byte[1]), ids[i]);
            }
        }

        [Test]
        public void Blob_SizeAndHashChecks_BadBlobDeletedForRedownload()
        {
            KeyValuePair<PatchEntry, string> a = Entry("a", "one");
            Commit(1, a);
            string blob = _slots.GetBlobPath(Kind, a.Key);

            //== 크기가 다르면(잘린 파일) 없는 것으로 보고 다시 씁니다.
            File.WriteAllText(blob, "o");
            Assert.IsFalse(_slots.HasBlob(Kind, a.Key));
            Assert.IsTrue(_slots.WriteBlob(Kind, a.Key, PatchTestSupport.Utf8("one")));
            Assert.IsTrue(_slots.HasBlob(Kind, a.Key));

            //== 크기는 같지만 내용이 다르면 부팅 검증(ReadVerified)이 지워, 다음 확인에서 다시 받습니다.
            File.WriteAllText(blob, "two");
            Assert.IsNull(PatchSlotVerifier.ReadVerified(_slots, Kind, a.Key));
            Assert.IsFalse(File.Exists(blob));

            //== 해시 모양이 아닌 값(서명 없는 slot.json 조작)은 blob 이름으로 쓰지 않습니다.
            PatchEntry forged = new PatchEntry { kind = Kind, id = "x", sha256 = "../../state" };
            Assert.AreEqual("invalid", Path.GetFileNameWithoutExtension(_slots.GetBlobPath(Kind, forged)));
            Assert.IsFalse(_slots.WriteBlob(Kind, forged, new byte[1]));
        }

        [Test]
        public void SignedRecordedEntries_OnlyRecordIntersectSigned_InRecordOrder_SignedValues()
        {
            KeyValuePair<PatchEntry, string> a = Entry("a", "one");
            KeyValuePair<PatchEntry, string> b = Entry("b", "two");
            KeyValuePair<PatchEntry, string> c = Entry("c", "three");
            Commit(1, b, a);

            //== 서명된 매니페스트에는 a·c 만 있고, a 의 해시는 서명된 값이 이깁니다(서명 없는 slot.json 의 값은 믿지 않음).
            PatchEntry signedA = new PatchEntry { kind = Kind, id = "a", sha256 = HashUtil.Sha256Hex(PatchTestSupport.Utf8("forged")), size = 6 };
            PatchManifest signed = new PatchManifest { entries = new List<PatchEntry> { c.Key, signedA, new PatchEntry { kind = "table", id = "b" } } };

            List<PatchEntry> entries = PatchSlotVerifier.GetSignedRecordedEntries(_slots, Kind, signed);
            Assert.AreEqual(1, entries.Count, "기록에 없는 c, 다른 종류의 b 는 빠짐");
            Assert.AreSame(signedA, entries[0]);

            //== blob 은 서명된 해시로 찾으므로, slot.json 이 가리키던 blob 이 아니라 서명된 해시의 blob 이 있어야 읽힙니다.
            Assert.IsNull(PatchSlotVerifier.ReadVerified(_slots, Kind, entries[0]));
            Assert.IsNull(PatchSlotVerifier.ReadVerified(_slots, Kind, null));
            Assert.AreEqual("two", Encoding.UTF8.GetString(PatchSlotVerifier.ReadVerified(_slots, Kind, b.Key)));
        }

        [Test]
        public void Restamp_ReplacesActiveManifestOnly()
        {
            KeyValuePair<PatchEntry, string> a = Entry("a", "one");
            Commit(1, a);
            Commit(2, a);
            Assert.IsTrue(_slots.Restamp(Kind, Record(5, a.Key), PatchTestSupport.Utf8("{\"sequence\":5}"), new byte[] { 5 }));
            Assert.AreEqual(5L, _slots.ReadActiveRecord(Kind).sequence);
            Assert.IsTrue(_slots.TryReadActiveManifest(Kind, out byte[] manifest, out byte[] signature));
            Assert.AreEqual("{\"sequence\":5}", Encoding.UTF8.GetString(manifest));
            Assert.AreEqual(5, signature[0]);
            Assert.IsTrue(_slots.HasPrevious(Kind), "previous 는 그대로");
            Assert.AreEqual("one", ReadActive("a"));
        }

        #endregion

        #region Private Helpers

        private static KeyValuePair<PatchEntry, string> Entry(string id, string text)
        {
            PatchEntry entry = new PatchEntry { kind = Kind, id = id, sha256 = HashUtil.Sha256Hex(PatchTestSupport.Utf8(text)), size = PatchTestSupport.Utf8(text).Length };
            return new KeyValuePair<PatchEntry, string>(entry, text);
        }

        private static PatchSlotRecord Record(long sequence, params PatchEntry[] entries)
        {
            return new PatchSlotRecord { sequence = sequence, entries = new List<PatchEntry>(entries) };
        }

        private void Commit(long sequence, params KeyValuePair<PatchEntry, string>[] entries)
        {
            Assert.IsTrue(_slots.BeginStage(Kind));
            PatchEntry[] signed = new PatchEntry[entries.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                signed[i] = entries[i].Key;
                if (!_slots.HasBlob(Kind, entries[i].Key))
                {
                    Assert.IsTrue(_slots.WriteBlob(Kind, entries[i].Key, PatchTestSupport.Utf8(entries[i].Value)));
                }
            }

            Assert.IsTrue(_slots.FinishStage(Kind, Record(sequence, signed), PatchTestSupport.Utf8("{}"), new byte[] { 1 }));
            Assert.IsTrue(_slots.Commit(Kind));
        }

        private string ReadActive(string id)
        {
            return Encoding.UTF8.GetString(_slots.ReadActive(Kind, id));
        }

        #endregion
    }
}
