using System.Collections.Generic;
using NUnit.Framework;

using Cocoa.Lib.Assets;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>브리지 로더 장부(AssetBridgeLedger)의 중복 거부, 로드 중 표시, ReleaseAll 세대, 비우기 순서를 확인합니다.</summary>
    public sealed class AssetBridgeLedgerTests
    {
        #region Tests - Busy / Pending

        [Test]
        public void KeyIsBusyWhilePendingAndAfterAdd()
        {
            AssetBridgeLedger<string, List<string>> ledger = new AssetBridgeLedger<string, List<string>>();

            Assert.IsFalse(ledger.IsKeyBusy("a"));

            ledger.BeginKey("a");
            Assert.IsTrue(ledger.IsKeyBusy("a"));
            Assert.IsFalse(ledger.HasKey("a"), "로드 중인 키는 아직 기록이 아닙니다.");

            ledger.EndKey("a");
            Assert.IsFalse(ledger.IsKeyBusy("a"));

            ledger.AddKey("a", "clip", 3);
            Assert.IsTrue(ledger.IsKeyBusy("a"));
            Assert.IsTrue(ledger.HasKey("a"));
            Assert.AreEqual(1, ledger.KeyCount);
        }

        [Test]
        public void LabelsAndKeysAreSeparate()
        {
            AssetBridgeLedger<string, List<string>> ledger = new AssetBridgeLedger<string, List<string>>();

            ledger.BeginLabel("x");
            Assert.IsTrue(ledger.IsLabelBusy("x"));
            Assert.IsFalse(ledger.IsKeyBusy("x"));

            ledger.EndLabel("x");
            ledger.AddLabel("x", new List<string> { "c1" }, 0);
            Assert.IsTrue(ledger.HasLabel("x"));
            Assert.IsFalse(ledger.HasKey("x"));
            Assert.AreEqual(1, ledger.LabelCount);
            Assert.AreEqual(0, ledger.KeyCount);
        }

        [Test]
        public void BatchPendingMarksAndClearsAllKeys()
        {
            AssetBridgeLedger<string, List<string>> ledger = new AssetBridgeLedger<string, List<string>>();
            List<string> keys = new List<string> { "a", "b" };

            ledger.BeginKeys(keys);
            Assert.IsTrue(ledger.IsKeyBusy("a"));
            Assert.IsTrue(ledger.IsKeyBusy("b"));

            ledger.EndKeys(keys);
            Assert.IsFalse(ledger.IsKeyBusy("a"));
            Assert.IsFalse(ledger.IsKeyBusy("b"));
        }

        #endregion

        #region Tests - Remove / Query

        [Test]
        public void TryRemoveReturnsRecordOnceAndRejectsEmpty()
        {
            AssetBridgeLedger<string, List<string>> ledger = new AssetBridgeLedger<string, List<string>>();
            ledger.AddKey("a", "clip", 7);

            Assert.IsFalse(ledger.TryRemoveKey(null, out _));
            Assert.IsFalse(ledger.TryRemoveKey("", out _));
            Assert.IsFalse(ledger.HasKey(null));

            Assert.IsTrue(ledger.TryRemoveKey("a", out AssetBridgeRecord<string> record));
            Assert.AreEqual("a", record.Key);
            Assert.AreEqual("clip", record.Data);
            Assert.AreEqual(7, record.Generation);

            Assert.IsFalse(ledger.TryRemoveKey("a", out _));
            Assert.IsFalse(ledger.IsKeyBusy("a"), "지운 키는 다시 로드할 수 있습니다.");
        }

        [Test]
        public void CopyKeysReplacesResultContents()
        {
            AssetBridgeLedger<string, List<string>> ledger = new AssetBridgeLedger<string, List<string>>();
            ledger.AddKey("a", "1", 0);
            ledger.AddKey("b", "2", 0);
            ledger.AddLabel("l", null, 0);

            List<string> result = new List<string> { "stale" };
            Assert.AreEqual(2, ledger.CopyKeys(result));
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, result);

            Assert.AreEqual(1, ledger.CopyLabels(result));
            CollectionAssert.AreEqual(new[] { "l" }, result);
        }

        #endregion

        #region Tests - Drain / Epoch

        [Test]
        public void DrainAllEmptiesRecordsAndAdvancesEpoch()
        {
            AssetBridgeLedger<string, List<string>> ledger = new AssetBridgeLedger<string, List<string>>();
            ledger.AddKey("a", "1", 1);
            ledger.AddKey("b", "2", 2);
            ledger.AddLabel("l", new List<string> { "x" }, 3);

            int epoch = ledger.Epoch;
            Assert.IsFalse(ledger.IsStale(epoch));

            ledger.DrainAll(out AssetBridgeRecord<string>[] keys, out AssetBridgeRecord<List<string>>[] labels);

            Assert.IsTrue(ledger.IsStale(epoch), "비우기 전에 시작한 로드는 등록하지 않아야 합니다.");
            Assert.AreEqual(epoch + 1, ledger.Epoch);
            Assert.AreEqual(0, ledger.KeyCount);
            Assert.AreEqual(0, ledger.LabelCount);

            Assert.AreEqual(2, keys.Length);
            Assert.AreEqual("a", keys[0].Key, "추가한 순서대로 꺼냅니다.");
            Assert.AreEqual(1, keys[0].Generation);
            Assert.AreEqual("b", keys[1].Key);
            Assert.AreEqual(1, labels.Length);
            Assert.AreEqual("l", labels[0].Key);
            Assert.AreEqual(3, labels[0].Generation);
        }

        [Test]
        public void DrainAllKeepsPendingMarks()
        {
            AssetBridgeLedger<string, List<string>> ledger = new AssetBridgeLedger<string, List<string>>();
            ledger.BeginKey("a");

            ledger.DrainAll(out _, out _);

            //== 로드 중 표시는 그 로드가 끝날 때(EndKey) 스스로 지웁니다.
            Assert.IsTrue(ledger.IsKeyBusy("a"));
            ledger.EndKey("a");
            Assert.IsFalse(ledger.IsKeyBusy("a"));
        }

        [Test]
        public void RecordsCanBeAddedAgainDuringDrainIteration()
        {
            AssetBridgeLedger<string, List<string>> ledger = new AssetBridgeLedger<string, List<string>>();
            ledger.AddKey("a", "1", 0);

            ledger.DrainAll(out AssetBridgeRecord<string>[] keys, out _);

            //== 해제 도중 구독자가 같은 키를 다시 로드하는 경우입니다. 꺼낸 복사본은 그대로입니다.
            ledger.AddKey("a", "2", 1);
            Assert.AreEqual(1, keys.Length);
            Assert.AreEqual("1", keys[0].Data);
            Assert.IsTrue(ledger.HasKey("a"));
        }

        #endregion
    }
}
