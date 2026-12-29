using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;

using Cocoa.Lib.Editor.MasterTable;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 코드 생성 공용 도구(CodeGenUtility)와 경로 도구(EditorAssetPaths)의 순수 규칙을 확인합니다.
    /// </summary>
    public sealed class CodeGenUtilityTests
    {
        #region Fields

        private string _folder;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "CocoaLibCodeGen_" + Path.GetRandomFileName());
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, true);
            }
        }

        #endregion

        #region Tests - Identifiers

        [Test]
        public void ToIdentifier_ReplacesInvalidAndPrefixesDigit()
        {
            Assert.AreEqual("New_Item", CodeGenUtility.ToIdentifier("New Item"));
            Assert.AreEqual("_1st", CodeGenUtility.ToIdentifier("1st"));
            Assert.AreEqual("_", CodeGenUtility.ToIdentifier(""));
            Assert.AreEqual("_", CodeGenUtility.ToIdentifier(null));
            Assert.AreEqual("가_나", CodeGenUtility.ToIdentifier("가-나"));
            Assert.AreEqual("class", CodeGenUtility.ToIdentifier("class"));
        }

        [Test]
        public void ToPascalIdentifier_JoinsWords()
        {
            Assert.AreEqual("RunFast", CodeGenUtility.ToPascalIdentifier("run_fast"));
            Assert.AreEqual("Hit2", CodeGenUtility.ToPascalIdentifier("hit-2"));
            Assert.AreEqual("_3d", CodeGenUtility.ToPascalIdentifier("3d"));
            Assert.AreEqual("_", CodeGenUtility.ToPascalIdentifier("--"));
        }

        [Test]
        public void Keywords()
        {
            Assert.IsTrue(CodeGenUtility.IsKeyword("class"));
            Assert.IsFalse(CodeGenUtility.IsKeyword("Class"));
            Assert.IsFalse(CodeGenUtility.IsKeyword(null));
            Assert.AreEqual("@event", CodeGenUtility.EscapeKeyword("event"));
            Assert.AreEqual("Event", CodeGenUtility.EscapeKeyword("Event"));

            //== MasterTable 은 예약어에 '@' 대신 '_' 를 붙입니다(셀 값 파싱과 같은 규칙).
            Assert.AreEqual("_class", TableIdentifier.Sanitize("class"));
            Assert.AreEqual("_1", TableIdentifier.Sanitize("1"));
            Assert.AreEqual("_", TableIdentifier.Sanitize(null));
        }

        [Test]
        public void MakeUnique_AppendsNumber()
        {
            HashSet<string> used = new HashSet<string> { "A" };
            Assert.AreEqual("A2", CodeGenUtility.MakeUnique("A", used));
            Assert.AreEqual("A3", CodeGenUtility.MakeUnique("A", used));
            Assert.AreEqual("B", CodeGenUtility.MakeUnique("B", used));
        }

        #endregion

        #region Tests - Escaping

        [Test]
        public void EscapeStringLiteral()
        {
            Assert.AreEqual("a\\\\b\\\"c\\r\\n\\t", CodeGenUtility.EscapeStringLiteral("a\\b\"c\r\n\t"));
            Assert.AreEqual(string.Empty, CodeGenUtility.EscapeStringLiteral(null));
        }

        [Test]
        public void EscapeXmlDoc()
        {
            Assert.AreEqual("a &lt;b&gt; &amp;  c", CodeGenUtility.EscapeXmlDoc("a <b> &\r\nc"));
        }

        #endregion

        #region Tests - Files

        [Test]
        public void WriteIfChanged_SkipsSameContent()
        {
            string path = Path.Combine(_folder, "Sub", "Gen.cs");
            List<string> written = new List<string>();

            Assert.IsTrue(CodeGenUtility.WriteIfChanged(path, "class A {}\n", written));
            Assert.AreEqual(1, written.Count);
            Assert.IsFalse(written[0].Contains("\\"));

            //== BOM 없이 써야 합니다.
            byte[] bytes = File.ReadAllBytes(path);
            Assert.AreEqual((byte)'c', bytes[0]);

            Assert.IsFalse(CodeGenUtility.WriteIfChanged(path, "class A {}\n", written));
            Assert.AreEqual(1, written.Count);

            Assert.IsTrue(CodeGenUtility.WriteIfChanged(path, "class B {}\n", written));
            Assert.AreEqual("class B {}\n", File.ReadAllText(path, Encoding.UTF8));
        }

        #endregion

        #region Tests - Paths

        [Test]
        public void Paths()
        {
            Assert.AreEqual("Assets/A", EditorAssetPaths.Normalize("Assets\\A\\"));
            Assert.AreEqual(string.Empty, EditorAssetPaths.Normalize(null));
            Assert.AreEqual("Assets/B/c.png", EditorAssetPaths.Resolve("Assets/A/../B/./c.png"));
            Assert.AreEqual("x", EditorAssetPaths.Resolve("../../x"));
            Assert.AreEqual("Assets/A", EditorAssetPaths.GetParent("Assets\\A\\b.asset"));
            Assert.AreEqual("Assets", EditorAssetPaths.GetParent("Assets"));
            Assert.IsTrue(EditorAssetPaths.IsUnderAssets("Assets"));
            Assert.IsTrue(EditorAssetPaths.IsUnderAssets("Assets\\X"));
            Assert.IsFalse(EditorAssetPaths.IsUnderAssets("AssetsX/Y"));
            Assert.IsFalse(EditorAssetPaths.IsUnderAssets("Packages/X"));
            Assert.IsNull(EditorAssetPaths.EnsureFolder("Packages/X"));
            Assert.IsNull(EditorAssetPaths.EnsureFolder(null));
        }

        #endregion
    }
}
