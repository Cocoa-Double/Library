using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.MasterTable;
using Cocoa.Lib.Patch;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>마스터 테이블 원격 갱신: 새 인스턴스를 만들어 콜백으로 넘기고, 빈 JSON 거부, 항목이 빠지면 내장 테이블로 돌아가기, 부팅 때 다시 적용.</summary>
    public sealed class MasterTablePatchHandlerTests
    {
        #region Fields

        private string _server;
        private string _cache;
        private PatchKeyRing _keys;
        private MasterTableBase _current;
        private PatchTestTable _builtIn;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _server = PatchTestSupport.CreateTempDirectory();
            _cache = PatchTestSupport.CreateTempDirectory();
            _keys = PatchTestSupport.CreateKeyRing();
            PatchFiles.OverrideRootForTests(_cache);
            PatchTestSupport.UseBootOptions(_keys, _cache);
            PatchKillSwitch.ResetForTests();
            _builtIn = ScriptableObject.CreateInstance<PatchTestTable>();
            _current = _builtIn;
        }

        [TearDown]
        public void TearDown()
        {
            PatchFiles.OverrideRootForTests(null);
            PatchBootOptions.ResetForTests();
            PatchKillSwitch.ResetForTests();
            UnityEngine.Object.DestroyImmediate(_builtIn);
            PatchTestSupport.DeleteDirectory(_server);
            PatchTestSupport.DeleteDirectory(_cache);
        }

        #endregion

        #region Tests

        [Test]
        public void Apply_DeliversNewInstance_AndBootReapplies()
        {
            MasterTablePatchHandler handler = CreateHandler();
            Publish(1, Table("item", "{\"_datas\":[{\"id\":1,\"name\":\"sword\"},{\"id\":2,\"name\":\"shield\"}]}"));
            PatchApplyResult result = Apply(handler);
            Assert.AreEqual(PatchStatus.Ok, result.Status, result.ToString());
            Assert.AreNotSame(_builtIn, _current, "기존 에셋을 고치지 않고 새 인스턴스");
            Assert.AreEqual(2, _current.Count);
            Assert.AreEqual("shield", ((PatchTestTable)_current).Get(2).name);

            //== 다시 켠 것처럼 새 handler 로 active 슬롯을 적용합니다.
            _current = _builtIn;
            MasterTablePatchHandler rebooted = CreateHandler();
            Assert.AreEqual(1, rebooted.ApplyActive(new PatchCacheSlots(_cache)));
            Assert.AreEqual(2, _current.Count);
        }

        [Test]
        public void BootReapply_TamperedBlobOrUntrustedKey_NotApplied()
        {
            Publish(1, Table("item", "{\"_datas\":[{\"id\":1,\"name\":\"sword\"}]}"));
            Assert.AreEqual(PatchStatus.Ok, Apply(CreateHandler()).Status);

            //== 신뢰 목록에 없는 키로 보면(다른 앱의 캐시 등) 슬롯 매니페스트 서명이 맞지 않아 적용하지 않습니다.
            _current = _builtIn;
            PatchBootOptions.Keys = new PatchKeyRing();
            Assert.AreEqual(0, CreateHandler().ApplyActive(new PatchCacheSlots(_cache)));
            Assert.AreSame(_builtIn, _current);

            //== 디스크의 테이블 파일을 바꾸면 서명된 매니페스트의 해시와 달라 적용하지 않습니다.
            PatchBootOptions.Keys = _keys;
            string blob = new PatchCacheSlots(_cache).GetActivePath(PatchKind.Table, "item");
            File.WriteAllText(blob, File.ReadAllText(blob).Replace("sword", "katana"));
            Assert.AreEqual(0, CreateHandler().ApplyActive(new PatchCacheSlots(_cache)));
            Assert.AreSame(_builtIn, _current);
        }

        [Test]
        public void Apply_EmptyTable_Rejected()
        {
            Publish(1, Table("item", "{\"_datas\":[]}"));
            PatchApplyResult result = Apply(CreateHandler());
            Assert.AreEqual(PatchStatus.HandlerFailed, result.Status);
            Assert.AreSame(_builtIn, _current);
        }

        [Test]
        public void RemovedEntry_ReturnsToBuiltIn()
        {
            MasterTablePatchHandler handler = CreateHandler();
            Publish(1, Table("item", "{\"_datas\":[{\"id\":1,\"name\":\"sword\"}]}"));
            Apply(handler);
            Assert.AreNotSame(_builtIn, _current);

            Publish(2);
            Assert.AreEqual(PatchStatus.Ok, Apply(handler).Status);
            Assert.AreSame(_builtIn, _current);
        }

        [Test]
        public void UnregisteredTableId_SkippedWithoutFailingKind()
        {
            //== 등록하지 않은 테이블(quest)이 매니페스트에 있어도 table 종류 전체가 실패하지 않고, 등록한 item 은 바뀝니다.
            MasterTablePatchHandler handler = CreateHandler();
            Assert.AreEqual(PatchStatus.NoHandler, handler.CheckEntry(new PatchEntry { kind = PatchKind.Table, id = "quest", size = 10 }));
            Publish(1, Table("item", "{\"_datas\":[{\"id\":1,\"name\":\"sword\"}]}"));
            Assert.AreEqual(PatchStatus.Ok, Apply(handler).Status);

            Publish(2, Table("item", "{\"_datas\":[{\"id\":2,\"name\":\"bow\"}]}"), Table("quest", "{\"_datas\":[{\"id\":3,\"name\":\"q\"}]}"));
            PatchApplyResult result = Apply(handler);
            Assert.AreEqual(PatchStatus.Ok, result.Status, result.ToString());
            Assert.AreEqual("bow", ((PatchTestTable)_current).Get(2).name);
            Assert.IsNull(new PatchCacheSlots(_cache).ReadActiveRecord(PatchKind.Table).Find("quest"), "미등록 항목은 받지 않음");
        }

        [Test]
        public void UnregisteredTableId_AlreadyActive_KeptInSlot()
        {
            //== 전에 받은 quest 를 이번 handler 가 맡지 않으면(NoHandler) 철회로 보지 않고 active 기록을 그대로 둡니다.
            MasterTablePatchHandler both = CreateHandler();
            both.Register("quest", typeof(PatchTestTable), table => { }, () => _builtIn);
            Publish(1, Table("item", "{\"_datas\":[{\"id\":1,\"name\":\"sword\"}]}"), Table("quest", "{\"_datas\":[{\"id\":3,\"name\":\"q\"}]}"));
            Assert.AreEqual(PatchStatus.Ok, Apply(both).Status);
            PatchEntry quest = new PatchCacheSlots(_cache).ReadActiveRecord(PatchKind.Table).Find("quest");
            Assert.IsNotNull(quest);

            Publish(2, Table("item", "{\"_datas\":[{\"id\":2,\"name\":\"bow\"}]}"), Table("quest", "{\"_datas\":[{\"id\":3,\"name\":\"q\"}]}"));
            PatchApplyResult result = Apply(CreateHandler());
            Assert.AreEqual(PatchStatus.Ok, result.Status, result.ToString());
            PatchCacheSlots slots = new PatchCacheSlots(_cache);
            PatchEntry kept = slots.ReadActiveRecord(PatchKind.Table).Find("quest");
            Assert.IsNotNull(kept, "맡지 않은 항목은 지우지 않음");
            Assert.AreEqual(quest.sha256, kept.sha256);
            Assert.IsTrue(slots.HasBlob(PatchKind.Table, kept), "blob 도 남음");
            Assert.AreEqual("bow", ((PatchTestTable)_current).Get(2).name);

            //== 바뀐 것이 없는 다음 확인(같은 내용 sequence 3)도 기록을 그대로 옮깁니다.
            Publish(3, Table("item", "{\"_datas\":[{\"id\":2,\"name\":\"bow\"}]}"), Table("quest", "{\"_datas\":[{\"id\":3,\"name\":\"q\"}]}"));
            Assert.AreEqual(PatchStatus.Ok, Apply(CreateHandler()).Status);
            slots = new PatchCacheSlots(_cache);
            Assert.AreEqual(3, slots.ReadActiveRecord(PatchKind.Table).sequence, "다시 찍기(restamp)");
            Assert.IsNotNull(slots.ReadActiveRecord(PatchKind.Table).Find("quest"));
        }

        [Test]
        public void Revert_AfterStageWithoutCommit_DestroysCreatedInstances()
        {
            //== 슬롯을 올리지 못해 Commit 전에 되돌리는 경우(PatchClient 가 FinishStage·Commit 실패 때 Revert 를 부름): Stage 가 만든 인스턴스가 남지 않아야 합니다.
            MasterTablePatchHandler handler = CreateHandler();
            Publish(1, Table("item", "{\"_datas\":[{\"id\":1,\"name\":\"sword\"}]}"));
            Assert.AreEqual(PatchStatus.Ok, Apply(handler).Status);
            int created = CreatedCount(handler);

            PatchEntry entry = new PatchEntry { kind = PatchKind.Table, id = "item", sha256 = new string('0', 64), size = 1 };
            byte[] json = PatchTestSupport.Utf8("{\"_datas\":[{\"id\":5,\"name\":\"axe\"}]}");
            PatchStageContext context = CreateContext(entry, json);
            Assert.IsTrue(handler.Stage(context, out string error), error);
            Assert.AreEqual(created + 1, CreatedCount(handler));
            MasterTableBase before = _current;
            handler.Revert(context);
            Assert.AreEqual(created, CreatedCount(handler), "넘기지 못한 새 인스턴스를 파괴");
            Assert.AreSame(before, _current, "Commit 전이라 지금 테이블은 그대로");
        }

        #endregion

        #region Private Helpers

        private static int CreatedCount(MasterTablePatchHandler handler)
        {
            System.Reflection.FieldInfo field = typeof(MasterTablePatchHandler).GetField("_created", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            object set = field.GetValue(handler);
            return (int)set.GetType().GetProperty("Count").GetValue(set, null);
        }

        //== PatchStageContext 의 생성자는 internal 이라 리플렉션으로 만듭니다(받은 바이트를 그대로 넘김).
        private PatchStageContext CreateContext(PatchEntry entry, byte[] bytes)
        {
            System.Reflection.ConstructorInfo ctor = typeof(PatchStageContext).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0];
            List<PatchEntry> entries = new List<PatchEntry> { entry };
            Dictionary<string, byte[]> downloaded = new Dictionary<string, byte[]> { { entry.id, bytes } };
            return (PatchStageContext)ctor.Invoke(new object[] { PatchKind.Table, PatchTestSupport.CreateManifest(1), new PatchCacheSlots(_cache), entries, entries, new List<string>(), downloaded });
        }

        private MasterTablePatchHandler CreateHandler()
        {
            MasterTablePatchHandler handler = new MasterTablePatchHandler();
            handler.Register("item", typeof(PatchTestTable), table => _current = table, () => _builtIn);
            return handler;
        }

        private static PatchSigner.PublishFile Table(string id, string json)
        {
            return new PatchSigner.PublishFile { Kind = PatchKind.Table, Id = id, Data = PatchTestSupport.Utf8(json) };
        }

        private void Publish(long sequence, params PatchSigner.PublishFile[] files)
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(sequence);
            List<PatchSigner.PublishFile> list = new List<PatchSigner.PublishFile>(files);
            PatchSigner.AddEntries(manifest, list);
            PatchSigner.PublishToFolder(_server, manifest, list, PatchTestSupport.LiveKey.PrivateKeyXml);
        }

        private PatchApplyResult Apply(MasterTablePatchHandler handler)
        {
            PatchClient client = new PatchClient(new PatchClientOptions
            {
                BaseUrl = _server,
                Transport = new FolderPatchTransport(_server),
                Keys = _keys,
                UtcNow = () => PatchTestSupport.Now,
                AppVersion = PatchTestSupport.AppVersion,
                AppId = PatchTestSupport.AppId,
                CacheRoot = _cache
            }).AddHandler(handler);
            PatchPlan plan = client.CheckAsync().GetAwaiter().GetResult();
            Assert.AreEqual(PatchStatus.Ok, plan.Status, plan.Message);
            return client.ApplyAsync(plan).GetAwaiter().GetResult();
        }

        #endregion
    }
}
