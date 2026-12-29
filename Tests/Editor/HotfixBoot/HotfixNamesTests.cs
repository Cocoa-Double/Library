using NUnit.Framework;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>code 항목 id 분류와 PE 머리 검사가 handler·부팅·에디터에서 같은 규칙인지 확인합니다.</summary>
    public sealed class HotfixNamesTests
    {
        #region Tests

        [Test]
        public void ClassifyEntryId_MetadataPrefixFirst_ThenExtension()
        {
            Assert.AreEqual(HotfixEntryKind.Dll, HotfixNames.ClassifyEntryId("CocoaHotfixPatch.dll"));
            Assert.AreEqual(HotfixEntryKind.Dll, HotfixNames.ClassifyEntryId("Patch.DLL"));
            Assert.AreEqual(HotfixEntryKind.Pdb, HotfixNames.ClassifyEntryId("CocoaHotfixPatch.pdb"));
            Assert.AreEqual(HotfixEntryKind.AotMetadata, HotfixNames.ClassifyEntryId(HotfixNames.AotMetadataPrefix + "mscorlib"));
            Assert.AreEqual(HotfixEntryKind.AotMetadata, HotfixNames.ClassifyEntryId(HotfixNames.AotMetadataPrefix + "mscorlib.dll"), "aotmeta 접두사가 확장자보다 먼저");
            Assert.AreEqual(HotfixEntryKind.Invalid, HotfixNames.ClassifyEntryId(HotfixNames.AotMetadataPrefix), "접두사만 있으면 어셈블리 이름이 없음");
            Assert.AreEqual(HotfixEntryKind.Invalid, HotfixNames.ClassifyEntryId("readme.txt"));
            Assert.AreEqual(HotfixEntryKind.Invalid, HotfixNames.ClassifyEntryId(null));
        }

        [Test]
        public void LooksLikePe_RequiresMzHeader()
        {
            Assert.IsTrue(HotfixNames.LooksLikePe(new[] { (byte)'M', (byte)'Z', (byte)0 }));
            Assert.IsFalse(HotfixNames.LooksLikePe(new[] { (byte)'M' }));
            Assert.IsFalse(HotfixNames.LooksLikePe(new[] { (byte)'Z', (byte)'M' }));
            Assert.IsFalse(HotfixNames.LooksLikePe(null));
        }

        #endregion
    }
}
