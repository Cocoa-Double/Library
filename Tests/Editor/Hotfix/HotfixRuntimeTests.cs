using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.Hotfix;
using Cocoa.Lib.Patch;

using MethodAttributes = Mono.Cecil.MethodAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 코드 핫픽스의 전체 흐름: 주입 → 패치 재작성 → 서명·게시 → PatchClient 로 code 슬롯에 받기 → 부팅 적용(서명 재확인, 해시 대조, 로드, Apply)
    /// 과 실패 경로(디스크 변조, 킬 스위치, 실행기 없음, 반복된 비정상 종료 롤백)를 확인합니다.
    /// </summary>
    public sealed class HotfixRuntimeTests
    {
        #region Nested Types

        //== 받은 바이트 대신 정해 둔 어셈블리를 돌려주는 실행기(Apply 중간 예외 시험).
        private sealed class FixedLoader : IHotfixAssemblyLoader
        {
            private readonly Assembly _assembly;

            public FixedLoader(Assembly assembly)
            {
                _assembly = assembly;
            }

            public bool IsSupported
            {
                get { return true; }
            }

            public string Name
            {
                get { return "fixed"; }
            }

            public Assembly Load(byte[] dll, byte[] pdb)
            {
                return _assembly;
            }
        }

        #endregion

        #region Static Fields

        private static PatchSigner.KeyPair _key;

        //== 매니페스트 appId 와 클라이언트·부팅 옵션의 AppId(Unity 에디터의 Application.identifier 와 상관없이 고정).
        private const string AppId = "com.cocoa.hotfix.test";

        #endregion

        #region Fields

        private string _server;
        private string _cache;
        private PatchKeyRing _keys;
        private Assembly _runtime;
        private string _buildId;
        private IHotfixAssemblyLoader _savedLoader;
        private AssemblyDefinition _baseDefinition;
        private HotfixInjectionResult _baseResult;
        private Func<byte[], string, IList<string>> _savedValidator;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _key = _key ?? PatchSigner.GenerateKey("live-hotfix-test");
            _keys = new PatchKeyRing();
            Assert.IsTrue(_keys.TryRegister(_key.PublicKey));
            _server = Path.Combine(Path.GetTempPath(), "cocoalib-hotfix-server-" + Guid.NewGuid().ToString("N"));
            _cache = Path.Combine(Path.GetTempPath(), "cocoalib-hotfix-cache-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_server);
            Directory.CreateDirectory(_cache);
            PatchFiles.OverrideRootForTests(_cache);
            PatchKillSwitch.ResetForTests();
            _savedLoader = HotfixRuntime.Loader;
            PatchBootOptions.Keys = _keys;
            PatchBootOptions.CacheRoot = _cache;
            PatchBootOptions.AppId = AppId;
            PatchBootOptions.AppVersion = "1.0.0";

            //== 서명 도구가 code 항목을 서명하기 직전에 부르는 검사기(에디터에서는 HotfixCodeEntryCheck 가 등록)를 실제 규칙으로 둡니다. 끝나면 원래 값으로 되돌립니다.
            _savedValidator = PatchSigner.CodeEntryValidator;
            PatchSigner.CodeEntryValidator = (data, buildId) => HotfixCodeEntryCheck.Validate(data, new HotfixPatchRewriteOptions(), new[] { _baseDefinition }, null);
            HotfixRuntime.CrashThreshold = 2;
            HotfixRuntime.AutoApplyOnBoot = true;

            _buildId = "rt-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            AssemblyDefinition baseDefinition = HotfixTestSupport.BuildInjected(new HotfixInjectionOptions(), HotfixTestSupport.NewName(), _buildId, out HotfixInjectionResult result);
            _runtime = HotfixTestSupport.Load(baseDefinition);
            _baseDefinition = baseDefinition;
            _baseResult = result;
            PublishAndDownload(1, BuildAddPatch(baseDefinition, result, OpCodes.Mul));
        }

        [TearDown]
        public void TearDown()
        {
            HotfixRuntime.Loader = _savedLoader;
            PatchBootOptions.ResetForTests();
            PatchSigner.CodeEntryValidator = _savedValidator;
            HotfixRuntime.CrashThreshold = 3;
            PatchFiles.OverrideRootForTests(null);
            PatchKillSwitch.ResetForTests();
            TryDelete(_server);
            TryDelete(_cache);
        }

        #endregion

        #region Tests

        [Test]
        public void Boot_AppliesSignedPatchFromCache()
        {
            Assert.AreEqual(5, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3));
            HotfixBootStatus status = HotfixRuntime.ApplyFromCache(_cache, _buildId, out string key, out int count);
            Assert.AreEqual(HotfixBootStatus.Applied, status);
            Assert.AreEqual(1, count);
            Assert.IsNotNull(key);
            Assert.AreEqual(6, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3));
        }

        [Test]
        public void Boot_OtherBuildId_NoPatch()
        {
            Assert.AreEqual(HotfixBootStatus.NoPatch, HotfixRuntime.ApplyFromCache(_cache, "other-build", out _, out _));
        }

        [Test]
        public void Boot_TamperedDllOnDisk_VerifyFailed()
        {
            string path = new PatchCacheSlots(_cache).GetActivePath(PatchKind.Code, "CocoaHotfixPatch.dll");
            byte[] bytes = File.ReadAllBytes(path);
            bytes[bytes.Length - 1] ^= 0xFF;
            File.WriteAllBytes(path, bytes);
            LogAssert.Expect(LogType.Error, new Regex("서명된 매니페스트와 다릅니다"));
            Assert.AreEqual(HotfixBootStatus.VerifyFailed, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            Assert.AreEqual(5, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3));
        }

        [Test]
        public void Boot_UnknownSigningKey_VerifyFailed()
        {
            PatchBootOptions.Keys = new PatchKeyRing();
            LogAssert.Expect(LogType.Error, new Regex("UnknownKey"));
            Assert.AreEqual(HotfixBootStatus.VerifyFailed, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
        }

        [Test]
        public void Boot_ExpiredBeyondGraceOrOtherChannel_VerifyFailed()
        {
            //== 매니페스트는 하루 뒤 만료. 유예(30일) 안은 적용, 넘으면 거부합니다.
            PatchBootOptions.UtcNow = () => DateTime.UtcNow.AddDays(10);
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            HotfixRegistry.ClearSlots(_runtime);
            HotfixBootGuard.SetRunning(HotfixRuntime.GuardPath(_cache), false, true);

            PatchBootOptions.UtcNow = () => DateTime.UtcNow.AddDays(40);
            LogAssert.Expect(LogType.Error, new Regex("Expired"));
            Assert.AreEqual(HotfixBootStatus.VerifyFailed, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));

            PatchBootOptions.UtcNow = null;
            PatchBootOptions.Channel = "beta";
            LogAssert.Expect(LogType.Error, new Regex("ChannelMismatch"));
            Assert.AreEqual(HotfixBootStatus.VerifyFailed, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _), "다른 채널의 슬롯");
            Assert.AreEqual(5, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3));
        }

        [Test]
        public void Boot_CrashRollback_ClearsCodeSlot_AndKeepsDisabledList()
        {
            //== 두 번째 패치(a - b)를 받은 뒤 반복 크래시: 이전 슬롯(sequence 1)은 부팅 하한(2)보다 옛것이라 올릴 수 없으므로 코드 슬롯을 비우고 원본 코드로 돌아갑니다.
            PublishAndDownload(2, BuildAddPatch(_baseDefinition, _baseResult, OpCodes.Sub));
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out string key, out _));
            Assert.AreEqual(-1, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3));
            HotfixRegistry.ClearSlots(_runtime);
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            HotfixRegistry.ClearSlots(_runtime);
            LogAssert.Expect(LogType.Error, new Regex("원본 코드로 돌아갑니다"));
            Assert.AreEqual(HotfixBootStatus.RolledBack, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            Assert.AreEqual(5, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3));
            Assert.AreEqual(0, new PatchCacheSlots(_cache).ReadActiveRecord(PatchKind.Code).entries.Count, "코드 슬롯을 비움");
            Assert.IsFalse(new PatchCacheSlots(_cache).HasPrevious(PatchKind.Code));

            //== 다음 부팅은 패치 없음, 꺼진 패치 목록은 남아 같은 패치를 다시 받지 않습니다.
            Assert.AreEqual(HotfixBootStatus.NoPatch, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            CollectionAssert.Contains(HotfixBootGuard.Read(HotfixRuntime.GuardPath(_cache)).Disabled, key);
        }

        [Test]
        public void Boot_CheckWithoutApply_KeepsCurrentPatch()
        {
            //== 새 매니페스트(sequence 2)를 확인만 하고 적용하지 못한 채 앱이 꺼져도, 코드 슬롯(sequence 1)은 부팅 하한을 통과해 그대로 적용됩니다.
            PatchClient client = PublishOnly(2, BuildAddPatch(_baseDefinition, _baseResult, OpCodes.Sub), false);
            Assert.AreEqual(PatchStatus.Ok, client.CheckAsync().GetAwaiter().GetResult().Status);
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            Assert.AreEqual(6, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3), "기존 패치(a * b)");
        }

        [Test]
        public void Boot_DownloadFailure_KeepsCurrentPatch()
        {
            //== 새 패치 파일을 받지 못해 Apply 가 실패해도 기존 패치가 계속 적용됩니다.
            PatchClient client = PublishOnly(2, BuildAddPatch(_baseDefinition, _baseResult, OpCodes.Sub), true);
            PatchPlan plan = client.CheckAsync().GetAwaiter().GetResult();
            PatchApplyResult result = client.ApplyAsync(plan).GetAwaiter().GetResult();
            Assert.AreNotEqual(PatchStatus.Ok, result.Status);
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            Assert.AreEqual(6, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3));

            //== 다시 받아 적용하면 하한이 올라가 새 패치가 적용됩니다.
            HotfixRegistry.ClearSlots(_runtime);
            HotfixBootGuard.SetRunning(HotfixRuntime.GuardPath(_cache), false, true);
            PublishAndDownload(3, BuildAddPatch(_baseDefinition, _baseResult, OpCodes.Sub));
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            Assert.AreEqual(-1, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3));
        }

        [Test]
        public void Signer_RejectsCodeEntryWithForbiddenCall()
        {
            byte[] patch = BuildAddPatch(_baseDefinition, _baseResult, OpCodes.Mul);
            using (AssemblyDefinition tampered = AssemblyDefinition.ReadAssembly(new MemoryStream(patch)))
            {
                //== 재작성 뒤 손으로 금지 호출을 끼워 넣은 DLL: 서명 직전 검사에서 걸립니다.
                MethodDefinition add = null;
                foreach (TypeDefinition type in tampered.MainModule.Types)
                {
                    foreach (MethodDefinition method in type.Methods)
                    {
                        if (method.Name == "Add")
                        {
                            add = method;
                        }
                    }
                }

                ILProcessor il = add.Body.GetILProcessor();
                Instruction first = add.Body.Instructions[0];
                il.InsertBefore(first, il.Create(OpCodes.Ldnull));
                il.InsertBefore(first, il.Create(OpCodes.Call, tampered.MainModule.ImportReference(typeof(System.Diagnostics.Process).GetMethod("Start", new[] { typeof(string) }))));
                il.InsertBefore(first, il.Create(OpCodes.Pop));
                byte[] bytes = HotfixTestSupport.ToBytes(tampered);
                PatchManifest manifest = new PatchManifest { channel = "live", appId = AppId, sequence = 9, keyId = _key.KeyId };
                PatchSigner.PublishFile file = new PatchSigner.PublishFile { Kind = PatchKind.Code, Id = "CocoaHotfixPatch.dll", Data = bytes, BuildId = _buildId };
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => PatchSigner.AddEntries(manifest, new List<PatchSigner.PublishFile> { file }));
                StringAssert.Contains("System.Diagnostics.Process", error.Message);
            }

            Assert.IsTrue(HotfixCodeEntryCheck.Validate(new byte[] { 1, 2, 3 }, null).Count > 0, ".NET 어셈블리가 아니면 거부");
        }

        [Test]
        public void Boot_KillSwitch_Disabled()
        {
            PatchKillSwitch.SetLocalCodeHotfix(false);
            Assert.AreEqual(HotfixBootStatus.Disabled, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
        }

        [Test]
        public void Boot_NoLoader_Unsupported()
        {
            HotfixRuntime.Loader = new NullHotfixAssemblyLoader();
            Assert.AreEqual(HotfixBootStatus.Unsupported, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
        }

        [Test]
        public void Boot_RepeatedCrashes_RollsBackAndStaysOff()
        {
            //== 부팅마다 running=1 을 남기고 안정 표시 없이 끝난 실행을 흉내 냅니다(가드 드라이버를 돌리지 않음).
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _), "실패 1 번은 문턱(2) 아래");
            LogAssert.Expect(LogType.Error, new Regex("원본 코드로 돌아갑니다"));
            Assert.AreEqual(HotfixBootStatus.RolledBack, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _), "실패 2 번째에 끔");
            Assert.IsNull(new PatchCacheSlots(_cache).ReadActive(PatchKind.Code, "CocoaHotfixPatch.dll"), "이전 패치가 없어 슬롯을 비움");
        }

        [Test]
        public void Boot_RolledBackDll_PdbOnlySlot_NoPatchAndNoRestartLoop()
        {
            //== DLL + PDB 패치가 반복 크래시로 꺼진 뒤 같은 매니페스트를 다시 확인하면 DLL 은 Disabled, PDB 만 받습니다.
            //== 부팅은 슬롯 기록에 DLL 이 없으므로 서명된 매니페스트에 DLL 이 있어도 올리지 않고(NoPatch), 다음 확인은 받을 것이 없어 다시 시작을 요구하지 않습니다.
            byte[] patch = BuildAddPatch(_baseDefinition, _baseResult, OpCodes.Sub);
            PatchClient client = Publish(2, CodeFile("CocoaHotfixPatch.dll", patch, string.Empty), CodeFile("CocoaHotfixPatch.pdb", new byte[] { 9, 9, 9 }, string.Empty));
            Assert.AreEqual(PatchStatus.Ok, client.ApplyAsync(client.CheckAsync().GetAwaiter().GetResult()).GetAwaiter().GetResult().Status);
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            HotfixRegistry.ClearSlots(_runtime);
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            HotfixRegistry.ClearSlots(_runtime);
            LogAssert.Expect(LogType.Error, new Regex("원본 코드로 돌아갑니다"));
            Assert.AreEqual(HotfixBootStatus.RolledBack, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));

            PatchPlan plan = client.CheckAsync().GetAwaiter().GetResult();
            Assert.AreEqual(PatchStatus.Disabled, Item(plan, "CocoaHotfixPatch.dll").Status, "꺼진 DLL 은 다시 받지 않음");
            Assert.AreEqual(PatchStatus.Ok, client.ApplyAsync(plan).GetAwaiter().GetResult().Status, "PDB 만 남은 슬롯도 받아들임(패치 없음)");
            Assert.AreEqual(HotfixBootStatus.NoPatch, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _), "슬롯 기록에 없는 DLL 은 올리지 않음");
            Assert.AreEqual(5, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3));

            PatchApplyResult again = client.ApplyAsync(client.CheckAsync().GetAwaiter().GetResult()).GetAwaiter().GetResult();
            Assert.IsFalse(again.RequiresRestart, "다시 시작 요구가 되풀이되지 않음");
            Assert.AreEqual(HotfixBootStatus.NoPatch, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
        }

        [Test]
        public void Boot_DllFilteredByAppVersion_WithdrawnEvenIfBlobRemains()
        {
            //== 새 매니페스트가 같은 DLL 을 이 앱 버전에서 철회하면(minAppVersion 9.0) PDB 만 든 슬롯이 되고, 이전 슬롯의 같은 해시 blob 이 있어도 부팅은 올리지 않습니다.
            byte[] patch = BuildAddPatch(_baseDefinition, _baseResult, OpCodes.Mul);
            PatchClient client = Publish(2, CodeFile("CocoaHotfixPatch.dll", patch, "9.0"), CodeFile("CocoaHotfixPatch.pdb", new byte[] { 7, 7 }, string.Empty));
            PatchPlan plan = client.CheckAsync().GetAwaiter().GetResult();
            Assert.AreEqual(PatchStatus.AppVersionMismatch, Item(plan, "CocoaHotfixPatch.dll").Status);
            Assert.AreEqual(PatchStatus.Ok, client.ApplyAsync(plan).GetAwaiter().GetResult().Status);
            Assert.AreEqual(HotfixBootStatus.NoPatch, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            Assert.AreEqual(5, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3), "철회된 패치는 올리지 않음");
        }

        [Test]
        public void Boot_ApplyThrowsMidway_SlotsCleared()
        {
            //== Apply 가 슬롯을 대입한 뒤 예외로 끝나면 반쯤 적용된 상태를 남기지 않고 원본 코드로 돌아갑니다.
            HotfixRuntime.Loader = new FixedLoader(BuildThrowingEntry());
            LogAssert.Expect(LogType.Error, new Regex("원본 코드로 돌아갑니다"));
            Assert.AreEqual(HotfixBootStatus.LoadFailed, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            Assert.AreEqual(5, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3), "대입된 슬롯을 비움");
        }

        [Test]
        public void Boot_StableRunResetsFailures()
        {
            string guard = HotfixRuntime.GuardPath(_cache);
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            HotfixBootGuard.SetRunning(guard, false, true);
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _));
            HotfixBootGuard.SetRunning(guard, false, true);
            Assert.AreEqual(HotfixBootStatus.Applied, HotfixRuntime.ApplyFromCache(_cache, _buildId, out _, out _), "안정 표시가 있으면 끄지 않음");
        }

        #endregion

        #region Private Helpers

        private PatchSigner.PublishFile CodeFile(string id, byte[] data, string minAppVersion)
        {
            return new PatchSigner.PublishFile { Kind = PatchKind.Code, Id = id, Data = data, BuildId = _buildId, MinAppVersion = minAppVersion };
        }

        //== 항목 여럿을 게시하고, 아직 확인하지 않은 클라이언트를 돌려줍니다.
        private PatchClient Publish(long sequence, params PatchSigner.PublishFile[] files)
        {
            PatchManifest manifest = new PatchManifest
            {
                channel = "live",
                appId = AppId,
                sequence = sequence,
                issuedAt = PatchVersion.FormatUtc(DateTime.UtcNow),
                expiresAt = PatchVersion.FormatUtc(DateTime.UtcNow.AddDays(1)),
                keyId = _key.KeyId
            };
            List<PatchSigner.PublishFile> list = new List<PatchSigner.PublishFile>(files);
            PatchSigner.AddEntries(manifest, list);
            PatchSigner.PublishToFolder(_server, manifest, list, _key.PrivateKeyXml);
            return new PatchClient(new PatchClientOptions
            {
                BaseUrl = _server,
                Transport = new FolderPatchTransport(_server),
                Keys = _keys,
                LocalBuildId = _buildId,
                AppVersion = "1.0.0",
                AppId = AppId,
                CacheRoot = _cache
            }).AddHandler(new HotfixPatchHandler());
        }

        private static PatchPlanItem Item(PatchPlan plan, string id)
        {
            for (int i = 0; i < plan.Items.Count; i++)
            {
                if (plan.Items[i].Entry.id == id)
                {
                    return plan.Items[i];
                }
            }

            throw new InvalidOperationException(id);
        }

        //== Add 슬롯에 a * b 를 대입한 뒤 예외를 던지는 진입 메서드를 가진 어셈블리.
        private Assembly BuildThrowingEntry()
        {
            AssemblyDefinition patch = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ThrowingPatch" + Guid.NewGuid().ToString("N"), new Version(1, 0, 0, 0)), "ThrowingPatch.dll", ModuleKind.Dll);
            ModuleDefinition module = patch.MainModule;
            TypeDefinition entry = new TypeDefinition(string.Empty, HotfixNames.PatchEntryType, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class, module.TypeSystem.Object);
            module.Types.Add(entry);
            MethodDefinition mul = new MethodDefinition("Mul", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Int32);
            mul.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
            mul.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
            ILProcessor body = mul.Body.GetILProcessor();
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Ldarg_1);
            body.Emit(OpCodes.Mul);
            body.Emit(OpCodes.Ret);
            entry.Methods.Add(mul);

            HotfixMapSlot slot = _baseResult.Map.slots.Find(x => x.declaringType == "HotfixTestFixture.StaticCalc" && x.name == "Add");
            FieldDefinition slotField = null;
            foreach (FieldDefinition field in _baseDefinition.MainModule.GetType(HotfixNames.SlotsType).Fields)
            {
                if (field.Name == slot.field)
                {
                    slotField = field;
                }
            }

            MethodDefinition apply = new MethodDefinition(HotfixNames.PatchEntryMethod, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Int32);
            ILProcessor il = apply.Body.GetILProcessor();
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ldftn, mul);
            il.Emit(OpCodes.Newobj, module.ImportReference(typeof(Func<int, int, int>).GetConstructors()[0]));
            il.Emit(OpCodes.Stsfld, module.ImportReference(slotField));
            il.Emit(OpCodes.Ldstr, "Apply 도중 실패");
            il.Emit(OpCodes.Newobj, module.ImportReference(typeof(InvalidOperationException).GetConstructor(new[] { typeof(string) })));
            il.Emit(OpCodes.Throw);
            entry.Methods.Add(apply);
            return Assembly.Load(HotfixTestSupport.ToBytes(patch));
        }

        //== StaticCalc.Add 를 a (op) b 로 바꾸는 패치를 Cecil 로 만들고 재작성합니다.
        private static byte[] BuildAddPatch(AssemblyDefinition baseDefinition, HotfixInjectionResult result, OpCode operation)
        {
            AssemblyDefinition patch = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("RuntimePatch", new Version(1, 0, 0, 0)), "RuntimePatch.dll", ModuleKind.Dll);
            ModuleDefinition module = patch.MainModule;
            TypeDefinition fixes = new TypeDefinition("Fixes", "RuntimeFixes", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class, module.TypeSystem.Object);
            module.Types.Add(fixes);
            MethodDefinition add = new MethodDefinition("Add", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Int32);
            add.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
            add.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
            CustomAttribute attribute = new CustomAttribute(module.ImportReference(typeof(HotfixPatchAttribute).GetConstructor(new[] { typeof(Type), typeof(string) })));
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(Type)), module.ImportReference(baseDefinition.MainModule.GetType("HotfixTestFixture.StaticCalc"))));
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "Add"));
            add.CustomAttributes.Add(attribute);
            ILProcessor il = add.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(operation);
            il.Emit(OpCodes.Ret);
            fixes.Methods.Add(add);

            HotfixMap map = new HotfixMap { buildId = result.Map.buildId };
            map.assemblies.Add(result.Map);
            HotfixPatchRewriteResult rewrite = HotfixPatchRewriter.Rewrite(patch, new[] { baseDefinition }, map, null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            return HotfixTestSupport.ToBytes(patch);
        }

        private void PublishAndDownload(long sequence, byte[] patch)
        {
            PatchManifest manifest = new PatchManifest
            {
                channel = "live",
                appId = AppId,
                sequence = sequence,
                issuedAt = PatchVersion.FormatUtc(DateTime.UtcNow),
                expiresAt = PatchVersion.FormatUtc(DateTime.UtcNow.AddDays(1)),
                keyId = _key.KeyId
            };
            List<PatchSigner.PublishFile> files = new List<PatchSigner.PublishFile>
            {
                new PatchSigner.PublishFile { Kind = PatchKind.Code, Id = "CocoaHotfixPatch.dll", Data = patch, BuildId = _buildId }
            };
            PatchSigner.AddEntries(manifest, files);
            PatchSigner.PublishToFolder(_server, manifest, files, _key.PrivateKeyXml);

            PatchClient client = new PatchClient(new PatchClientOptions
            {
                BaseUrl = _server,
                Transport = new FolderPatchTransport(_server),
                Keys = _keys,
                LocalBuildId = _buildId,
                AppVersion = "1.0.0",
                AppId = AppId,
                CacheRoot = _cache
            }).AddHandler(new HotfixPatchHandler());

            PatchPlan plan = client.CheckAsync().GetAwaiter().GetResult();
            Assert.AreEqual(PatchStatus.Ok, plan.Status, plan.Message);
            PatchApplyResult applied = client.ApplyAsync(plan).GetAwaiter().GetResult();
            Assert.AreEqual(PatchStatus.Ok, applied.Status, applied.ToString());
            Assert.IsTrue(applied.RequiresRestart, "코드 패치는 다음 실행부터");
        }

        //== 게시만 하고 받지는 않은 클라이언트를 돌려줍니다. deleteFile 이면 서버에서 항목 파일을 지워 다운로드 실패를 만듭니다.
        private PatchClient PublishOnly(long sequence, byte[] patch, bool deleteFile)
        {
            PatchManifest manifest = new PatchManifest
            {
                channel = "live",
                appId = AppId,
                sequence = sequence,
                issuedAt = PatchVersion.FormatUtc(DateTime.UtcNow),
                expiresAt = PatchVersion.FormatUtc(DateTime.UtcNow.AddDays(1)),
                keyId = _key.KeyId
            };
            List<PatchSigner.PublishFile> files = new List<PatchSigner.PublishFile>
            {
                new PatchSigner.PublishFile { Kind = PatchKind.Code, Id = "CocoaHotfixPatch.dll", Data = patch, BuildId = _buildId }
            };
            PatchSigner.AddEntries(manifest, files);
            PatchSigner.PublishToFolder(_server, manifest, files, _key.PrivateKeyXml);
            if (deleteFile)
            {
                File.Delete(Path.Combine(_server, manifest.entries[0].url.Replace('/', Path.DirectorySeparatorChar)));
            }

            return new PatchClient(new PatchClientOptions
            {
                BaseUrl = _server,
                Transport = new FolderPatchTransport(_server),
                Keys = _keys,
                LocalBuildId = _buildId,
                AppVersion = "1.0.0",
                AppId = AppId,
                CacheRoot = _cache
            }).AddHandler(new HotfixPatchHandler());
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch (Exception)
            {
                //== 임시 폴더.
            }
        }

        #endregion
    }
}
