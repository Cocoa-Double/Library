using System;
using System.IO;
using System.Text;
using NUnit.Framework;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>AtomicFile 의 쓰기(교체, 백업), 임시 파일 복구 읽기, 예외 없는 지우기를 임시 폴더에서 확인합니다.</summary>
    public sealed class AtomicFileTests
    {
        #region Fields

        private string _root;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "cocoalib-atomic-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        #endregion

        #region Tests

        [Test]
        public void WriteAllBytes_CreatesDirectoryAndReplacesWithoutTemp()
        {
            string path = Path.Combine(_root, "sub", "data.bin");

            AtomicFile.WriteAllBytes(path, new byte[] { 1, 2, 3 });
            AtomicFile.WriteAllBytes(path, new byte[] { 4, 5 });

            CollectionAssert.AreEqual(new byte[] { 4, 5 }, File.ReadAllBytes(path));
            Assert.IsFalse(File.Exists(path + AtomicFile.TempSuffix));
        }

        [Test]
        public void WriteAllText_IsUtf8WithoutBom()
        {
            string path = Path.Combine(_root, "text.json");

            AtomicFile.WriteAllText(path, "{\"이름\":1}");

            byte[] bytes = File.ReadAllBytes(path);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("{\"이름\":1}"), bytes);
            Assert.AreEqual("{\"이름\":1}", AtomicFile.ReadAllTextOrNull(path));
        }

        [Test]
        public void WriteAllBytes_WithBackup_MovesPreviousToBackup()
        {
            string path = Path.Combine(_root, "save.sav");
            string backup = path + ".bak";

            AtomicFile.WriteAllText(path, "one", backup);
            Assert.IsFalse(File.Exists(backup));

            AtomicFile.WriteAllText(path, "two", backup);
            AtomicFile.WriteAllText(path, "three", backup);

            Assert.AreEqual("three", File.ReadAllText(path));
            Assert.AreEqual("two", File.ReadAllText(backup));
            Assert.IsFalse(File.Exists(path + AtomicFile.TempSuffix));
        }

        [Test]
        public void WriteAllBytes_WithoutCreateDirectory_ThrowsAndLeavesNoTemp()
        {
            string path = Path.Combine(_root, "missing", "data.bin");

            Assert.Throws<DirectoryNotFoundException>(() => AtomicFile.WriteAllBytes(path, new byte[] { 1 }, null, false));
            Assert.IsFalse(AtomicFile.TryWriteAllBytes(null, new byte[] { 1 }));
        }

        [Test]
        public void ReadAllBytesOrNull_RecoversOrphanTemp()
        {
            Directory.CreateDirectory(_root);
            string path = Path.Combine(_root, "state.json");
            File.WriteAllBytes(path + AtomicFile.TempSuffix, new byte[] { 9 });

            CollectionAssert.AreEqual(new byte[] { 9 }, AtomicFile.ReadAllBytesOrNull(path));
            Assert.IsTrue(File.Exists(path));
            Assert.IsFalse(File.Exists(path + AtomicFile.TempSuffix));
        }

        [Test]
        public void ReadAllBytesOrNull_PrefersMainOverTemp()
        {
            Directory.CreateDirectory(_root);
            string path = Path.Combine(_root, "state.json");
            File.WriteAllBytes(path, new byte[] { 1 });
            File.WriteAllBytes(path + AtomicFile.TempSuffix, new byte[] { 2 });

            CollectionAssert.AreEqual(new byte[] { 1 }, AtomicFile.ReadAllBytesOrNull(path));
            Assert.IsTrue(File.Exists(path + AtomicFile.TempSuffix));
            Assert.IsNull(AtomicFile.ReadAllBytesOrNull(Path.Combine(_root, "none")));
            Assert.IsNull(AtomicFile.ReadAllTextOrNull(Path.Combine(_root, "none")));
        }

        [Test]
        public void TryDelete_AndTryDeleteDirectory()
        {
            string path = Path.Combine(_root, "dir", "a.txt");
            AtomicFile.WriteAllText(path, "a");

            Assert.IsTrue(AtomicFile.TryDelete(path));
            Assert.IsFalse(AtomicFile.TryDelete(path));
            Assert.IsTrue(AtomicFile.TryDeleteDirectory(Path.Combine(_root, "dir")));
            Assert.IsFalse(Directory.Exists(Path.Combine(_root, "dir")));
            Assert.IsTrue(AtomicFile.TryDeleteDirectory(Path.Combine(_root, "dir")));
        }

        [Test]
        public void MoveOverwrite_ReplacesDestination()
        {
            Directory.CreateDirectory(_root);
            string source = Path.Combine(_root, "s.log");
            string destination = Path.Combine(_root, "d.log");
            File.WriteAllText(source, "new");
            File.WriteAllText(destination, "old");

            AtomicFile.MoveOverwrite(source, destination);

            Assert.AreEqual("new", File.ReadAllText(destination));
            Assert.IsFalse(File.Exists(source));
        }

        #endregion
    }
}
