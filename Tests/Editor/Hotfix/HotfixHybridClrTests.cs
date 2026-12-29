using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;
using UnityEditor.Build;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.Hotfix;
using Cocoa.Lib.Patch;

using MethodAttributes = Mono.Cecil.MethodAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;
using FieldAttributes = Mono.Cecil.FieldAttributes;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// IL2CPP + HybridCLR 연동: Generate/All 임시 빌드 감지, 슬롯 시그니처 기록·브리지 검사, 잘라낸 AOT DLL 보관(aot-metadata.json), 패치 빌더의 AOT 메타데이터 고르기,
    /// 서명 직전 aotmeta 검사를 확인합니다. HybridCLR 패키지 없이 도는 부분(콜백·순수 로직)만 시험합니다.
    /// </summary>
    public sealed class HotfixHybridClrTests
    {
        #region Fields

        private string _temp;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _temp = Path.Combine(Path.GetTempPath(), "cocoalib-hybridclr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_temp);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Directory.Delete(_temp, true);
            }
            catch (Exception)
            {
                //== 임시 폴더.
            }
        }

        #endregion

        #region Tests - Bridge

        [Test]
        public void GenerateTempBuild_DetectedByOutputPath()
        {
            Assert.IsTrue(HotfixHybridClr.IsGenerateTempBuild("Temp/HybridCLR/StrippedAOTDllsTempProj/Android"));
            Assert.IsTrue(HotfixHybridClr.IsGenerateTempBuild(@"C:\Game\Temp\HybridCLR\StrippedAOTDllsTempProj\StandaloneWindows64\Game.exe"), "절대 경로·역슬래시");
            Assert.IsTrue(HotfixHybridClr.IsGenerateTempBuild("/Users/me/Game/Temp/HybridCLR/StrippedAOTDllsTempProj/iOS"));
            Assert.IsFalse(HotfixHybridClr.IsGenerateTempBuild("Builds/Android/game.apk"));
            Assert.IsFalse(HotfixHybridClr.IsGenerateTempBuild(null));
            Assert.IsFalse(HotfixHybridClr.IsGenerateTempBuild(string.Empty));
        }

        [Test]
        public void SlotSignatures_FuncActionAndGeneratedDelegates()
        {
            AssemblyDefinition injected = HotfixTestSupport.BuildInjected(new HotfixInjectionOptions(), HotfixTestSupport.NewName(), "bridge-build", out HotfixInjectionResult result);
            SortedSet<string> signatures = new SortedSet<string>(StringComparer.Ordinal);
            HotfixHybridClrBuild.CollectSlotSignatures(injected.MainModule, signatures);

            //== StaticCalc.Add(int, int) → Func<int,int,int>, RefOut.Swap(ref int, ref int) → 생성 델리게이트 Sig_N(번호는 쓰지 않음).
            Assert.IsTrue(signatures.Contains("System.Int32(System.Int32,System.Int32)"), string.Join("\n", signatures));
            Assert.IsTrue(signatures.Contains("System.Void(System.Int32&,System.Int32&)"), string.Join("\n", signatures));
            foreach (string signature in signatures)
            {
                Assert.IsFalse(signature.Contains("Sig_"), signature);
            }

            //== 주입되지 않은 모듈은 아무것도 더하지 않습니다.
            SortedSet<string> none = new SortedSet<string>();
            HotfixHybridClrBuild.CollectSlotSignatures(HotfixTestSupport.ReadFixture().MainModule, none);
            Assert.AreEqual(0, none.Count);
            Assert.IsTrue(result.Map.slots.Count > 0);
        }

        [Test]
        public void DescribeInvoke_FuncAndAction()
        {
            ModuleDefinition module = ModuleDefinition.CreateModule("Sig", ModuleKind.Dll);
            GenericInstanceType func = new GenericInstanceType(module.ImportReference(typeof(Func<,>)));
            func.GenericArguments.Add(module.TypeSystem.String);
            func.GenericArguments.Add(module.TypeSystem.Boolean);
            Assert.AreEqual("System.Boolean(System.String)", HotfixHybridClrBuild.DescribeInvoke(func));
            GenericInstanceType action = new GenericInstanceType(module.ImportReference(typeof(Action<>)));
            action.GenericArguments.Add(module.TypeSystem.Int64);
            Assert.AreEqual("System.Void(System.Int64)", HotfixHybridClrBuild.DescribeInvoke(action));
            Assert.AreEqual("System.Void()", HotfixHybridClrBuild.DescribeInvoke(module.ImportReference(typeof(Action))));
            Assert.IsNull(HotfixHybridClrBuild.DescribeInvoke(module.TypeSystem.Int32));
        }

        [Test]
        public void BridgeCheck_FingerprintTargetProgressAndMethodBridge()
        {
            string record = Path.Combine(_temp, HotfixBridgeRecord.FileName);
            string bridge = Path.Combine(_temp, "MethodBridge.inc");
            DateTime recordedAt = DateTime.UtcNow.AddMinutes(-10);
            HotfixHybridClr.WriteBridgeRecord(record, "Android", "fp-1", true, false, new[] { "System.Void()", "System.Int32(System.Int32)" }, recordedAt);
            File.WriteAllText(bridge, BridgeText);
            HotfixBridgeRecord read = HotfixHybridClr.ReadBridgeRecord(record);
            Assert.AreEqual("System.Int32(System.Int32)", read.signatures[0], "정렬");

            //== 같은 지문·대상, MethodBridge.inc 가 기록 뒤이고 브리지 함수가 있으면 통과.
            Assert.AreEqual(0, HotfixHybridClr.CheckBridge(read, "Android", "fp-1", new[] { "System.Void()" }, bridge).Count);

            //== 지문이 다르면(슬롯 시그니처가 같아도 — 구조체 레이아웃·통로·AOT 코드 변경) 멈춥니다. 새 시그니처는 진단으로 보여 줍니다.
            string changed = string.Join("\n", HotfixHybridClr.CheckBridge(read, "Android", "fp-2", new[] { "System.Void()" }, bridge));
            StringAssert.Contains("플레이어 지문이 다름", changed);
            StringAssert.Contains("System.Void(System.Single)", string.Join("\n", HotfixHybridClr.CheckBridge(read, "Android", "fp-2", new[] { "System.Void(System.Single)" }, bridge)));
            StringAssert.Contains("iOS", string.Join("\n", HotfixHybridClr.CheckBridge(read, "iOS", "fp-1", new string[0], bridge)), "다른 대상(Y9)");
            StringAssert.Contains("기록이 없습니다", string.Join("\n", HotfixHybridClr.CheckBridge(null, "Android", "fp-1", new string[0], bridge)));

            //== MethodBridge.inc 없음·옛것·빈 파일(__N2M_ 없음).
            StringAssert.Contains("MethodBridge.inc 가 없습니다", string.Join("\n", HotfixHybridClr.CheckBridge(read, "Android", "fp-1", new string[0], Path.Combine(_temp, "none.inc"))));
            File.SetLastWriteTimeUtc(bridge, recordedAt.AddMinutes(-5));
            StringAssert.Contains("옛것", string.Join("\n", HotfixHybridClr.CheckBridge(read, "Android", "fp-1", new string[0], bridge)));
            File.WriteAllText(bridge, "// DEVELOPMENT=0\n");
            StringAssert.Contains("__N2M_", string.Join("\n", HotfixHybridClr.CheckBridge(read, "Android", "fp-1", new string[0], bridge)));

            //== 진행 중(임시 빌드가 끝나지 않음), 주입 없음.
            HotfixHybridClr.WriteBridgeRecord(record, "Android", null, false, true, null, recordedAt);
            StringAssert.Contains("끝나지 않았습니다", string.Join("\n", HotfixHybridClr.CheckBridge(HotfixHybridClr.ReadBridgeRecord(record), "Android", "fp-1", new string[0], bridge)));
            HotfixHybridClr.WriteBridgeRecord(record, "Android", "fp-1", false, false, null, recordedAt);
            StringAssert.Contains("주입하지 않았습니다", string.Join("\n", HotfixHybridClr.CheckBridge(HotfixHybridClr.ReadBridgeRecord(record), "Android", "fp-1", new string[0], bridge)));
        }

        [Test]
        public void AfterInjection_TempBuildRecords_ReleaseBuildNeedsSameFingerprint()
        {
            AssemblyDefinition injected = HotfixTestSupport.BuildInjected(new HotfixInjectionOptions(), HotfixTestSupport.NewName(), "after-build", out _);
            string dll = Path.Combine(_temp, injected.Name.Name + ".dll");
            File.WriteAllBytes(dll, HotfixTestSupport.ToBytes(injected));
            string record = Path.Combine(_temp, HotfixBridgeRecord.FileName);
            string bridge = Path.Combine(_temp, "MethodBridge.inc");
            const string temp = "/project/Temp/HybridCLR/StrippedAOTDllsTempProj/Android";
            const string release = "/project/Builds/game.apk";

            //== 임시 빌드 시작(빌드 전 단계): "진행 중" 기록. 출시 빌드는 이 상태를 믿지 않습니다.
            Assert.IsTrue(HotfixHybridClrBuild.MarkTempBuildStarted("Android", temp, record));
            Assert.IsFalse(HotfixHybridClrBuild.MarkTempBuildStarted("Android", release, record), "출시 빌드는 기록을 건드리지 않음");
            Assert.IsTrue(HotfixHybridClr.ReadBridgeRecord(record).inProgress);

            //== 임시 빌드의 주입 단계: 지문·시그니처 기록, true(기준 빌드로 보관하지 않음).
            Assert.IsTrue(HotfixHybridClrBuild.AfterInjection("Android", temp, "fp-1", new[] { dll }, true, record, bridge));
            HotfixBridgeRecord written = HotfixHybridClr.ReadBridgeRecord(record);
            Assert.IsFalse(written.inProgress);
            Assert.IsTrue(written.injected);
            Assert.AreEqual("fp-1", written.fingerprint);
            Assert.IsTrue(written.signatures.Count > 0);

            //== 출시 빌드: MethodBridge.inc 가 아직 없으면 멈춤, 생기면 같은 지문일 때만 통과.
            Assert.Throws<BuildFailedException>(() => HotfixHybridClrBuild.AfterInjection("Android", release, "fp-1", new[] { dll }, true, record, bridge));
            File.WriteAllText(bridge, BridgeText);
            Assert.IsFalse(HotfixHybridClrBuild.AfterInjection("Android", release, "fp-1", new[] { dll }, true, record, bridge));
            Assert.Throws<BuildFailedException>(() => HotfixHybridClrBuild.AfterInjection("Android", release, "fp-2", new[] { dll }, true, record, bridge), "Generate/All 뒤 코드가 바뀜");
            Assert.IsFalse(HotfixHybridClrBuild.AfterInjection("Android", release, "fp-2", new[] { dll }, false, record, bridge), "검사를 끄면 경고만");
            Assert.Throws<BuildFailedException>(() => HotfixHybridClrBuild.AfterInjection("iOS", release, "fp-1", new[] { dll }, true, record, bridge), "다른 대상");

            //== 임시 빌드가 주입 없이 끝나면(주입 꺼짐·대상 없음) "주입 없음" 기록 → 출시 빌드는 멈춤.
            Assert.IsTrue(HotfixHybridClrBuild.RecordTempBuildWithoutInjection("Android", temp, "fp-1", record));
            Assert.IsFalse(HotfixHybridClrBuild.RecordTempBuildWithoutInjection("Android", release, "fp-1", record));
            Assert.Throws<BuildFailedException>(() => HotfixHybridClrBuild.AfterInjection("Android", release, "fp-1", new[] { dll }, true, record, bridge));
        }

        [Test]
        public void FinishGenerate_ChecksFreshRecordAndStampsMethodBridge()
        {
            string record = Path.Combine(_temp, HotfixBridgeRecord.FileName);
            string bridge = Path.Combine(_temp, "MethodBridge.inc");
            File.WriteAllText(bridge, BridgeText);
            DateTime started = DateTime.UtcNow;
            Assert.IsFalse(HotfixHybridClr.FinishGenerate(started, record, bridge, out _), "기록 없음");
            HotfixHybridClr.WriteBridgeRecord(record, "Android", "fp-1", true, false, null, started.AddMinutes(-5));
            Assert.IsFalse(HotfixHybridClr.FinishGenerate(started, record, bridge, out string stale), "이번 실행 전의 기록");
            StringAssert.Contains("기록이 없습니다", stale);
            HotfixHybridClr.WriteBridgeRecord(record, "Android", null, false, true, null, started);
            Assert.IsFalse(HotfixHybridClr.FinishGenerate(started, record, bridge, out _), "진행 중");
            HotfixHybridClr.WriteBridgeRecord(record, "Android", "fp-1", false, false, null, started);
            Assert.IsFalse(HotfixHybridClr.FinishGenerate(started, record, bridge, out _), "주입 없음");

            HotfixHybridClr.WriteBridgeRecord(record, "Android", "fp-1", true, false, null, started);
            Assert.IsTrue(HotfixHybridClr.FinishGenerate(started, record, bridge, out _));
            HotfixBridgeRecord stamped = HotfixHybridClr.ReadBridgeRecord(record);
            Assert.IsFalse(string.IsNullOrEmpty(stamped.methodBridgeSha256));
            Assert.AreEqual(0, HotfixHybridClr.CheckBridge(stamped, "Android", "fp-1", null, bridge).Count);

            //== 그 뒤 다른 대상으로 MethodBridge 만 다시 만들면(내용이 바뀜) 출시 빌드가 멈춥니다(Y9).
            File.WriteAllText(bridge, BridgeText + "static void __N2M_other() {}\n");
            StringAssert.Contains("Generate/All 직후와 다릅니다", string.Join("\n", HotfixHybridClr.CheckBridge(stamped, "Android", "fp-1", null, bridge)));
        }

        [Test]
        public void HybridClrInjection_MarkerAndInternalMethodAccessors_OnlyWhenEnabled()
        {
            //== Mono 기준 빌드: 표시 없음, internal 메서드는 친구(패치)가 직접 부르므로 통로 없음.
            AssemblyDefinition mono = InjectWithInternalMethod(false, out HotfixInjectionResult monoResult);
            Assert.IsNull(mono.MainModule.GetType(HotfixNames.HybridClrMarkerType));
            Assert.IsFalse(monoResult.HybridClr);
            Assert.IsFalse(monoResult.Map.accessors.Exists(a => a.member.Contains("Counter::InternalBonus(")), "Mono 는 internal 메서드 통로 없음");

            //== HybridCLR 기준 빌드: 표시 타입, internal 메서드에도 통로(M_). 필드 통로 규칙은 그대로.
            AssemblyDefinition hybrid = InjectWithInternalMethod(true, out HotfixInjectionResult hybridResult);
            Assert.IsNotNull(hybrid.MainModule.GetType(HotfixNames.HybridClrMarkerType));
            Assert.IsTrue(hybridResult.HybridClr);
            Assert.IsTrue(hybridResult.Map.accessors.Exists(a => a.member.Contains("Counter::InternalBonus(") && a.accessor.StartsWith("M_")), "internal 메서드 통로");
            Assert.AreEqual(monoResult.Map.accessors.FindAll(a => a.kind.StartsWith("field")).Count, hybridResult.Map.accessors.FindAll(a => a.kind.StartsWith("field")).Count, "필드 통로는 같음");

            //== link.xml 은 HybridCLR 빌드에서만 표시 타입을 보존합니다(없는 타입을 적지 않게).
            StringAssert.Contains(HotfixNames.HybridClrMarkerType, HotfixLinkXml.Build(new List<HotfixInjectionResult> { hybridResult }, HotfixPreserveMode.GeneratedOnly));
            Assert.IsFalse(HotfixLinkXml.Build(new List<HotfixInjectionResult> { monoResult }, HotfixPreserveMode.GeneratedOnly).Contains(HotfixNames.HybridClrMarkerType));
        }

        [Test]
        public void HybridClrRewrite_InternalCallGoesThroughAccessor_InspectRejectsDirectCall()
        {
            //== HybridCLR 기준 빌드: 패치의 internal 메서드 호출(Bonus)은 통로로 바뀌고 서명 직전 검사를 통과합니다.
            AssemblyDefinition hybrid = InjectWithInternalMethod(true, out HotfixInjectionResult hybridResult);
            System.Reflection.Assembly runtime = HotfixTestSupport.Load(hybrid);
            AssemblyDefinition patch = BonusPatch(hybrid);
            HotfixMap hybridMap = new HotfixMap { buildId = hybridResult.Map.buildId, hybridClr = true };
            hybridMap.assemblies.Add(hybridResult.Map);
            HotfixPatchRewriteResult rewrite = HotfixPatchRewriter.Rewrite(patch, new[] { hybrid }, hybridMap, null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            Assert.IsFalse(CallsMethodNamed(patch, "InternalBonus"), "Bonus 를 직접 부르지 않음");
            HotfixPatchRewriteOptions strict = new HotfixPatchRewriteOptions { HybridClr = true };
            Assert.AreEqual(0, HotfixPatchRewriter.Inspect(patch, strict, new[] { hybrid }).Count, string.Join("\n", HotfixPatchRewriter.Inspect(patch, strict, new[] { hybrid })));
            Assert.AreEqual(1, HotfixRuntime.InvokeEntry(System.Reflection.Assembly.Load(HotfixTestSupport.ToBytes(patch))));
            object counter = HotfixTestSupport.Create(runtime, "Counter");
            Assert.AreEqual(107, HotfixTestSupport.Call(runtime, "Counter", "Increment", counter, 7), "패치가 통로로 Bonus(7) = 100 + 7");

            //== Mono 기준 빌드: 직접 호출로 둡니다. 같은 DLL 을 HybridCLR 규칙으로 검사하면 거부합니다.
            AssemblyDefinition mono = InjectWithInternalMethod(false, out HotfixInjectionResult monoResult);
            AssemblyDefinition monoPatch = BonusPatch(mono);
            HotfixMap monoMap = new HotfixMap { buildId = monoResult.Map.buildId };
            monoMap.assemblies.Add(monoResult.Map);
            Assert.IsTrue(HotfixPatchRewriter.Rewrite(monoPatch, new[] { mono }, monoMap, null).Success);
            Assert.IsTrue(CallsMethodNamed(monoPatch, "InternalBonus"), "Mono 는 internal 직접 호출");
            Assert.AreEqual(0, HotfixPatchRewriter.Inspect(monoPatch, null, new[] { mono }).Count);
            StringAssert.Contains("public 이 아닌 비제네릭 메서드", string.Join("\n", HotfixPatchRewriter.Inspect(monoPatch, strict, new[] { mono })));

            //== HybridCLR 기준 빌드인데 통로가 없으면(통로 범위 None) 패치 빌드 오류.
            AssemblyDefinition none = InjectWithInternalMethod(true, out HotfixInjectionResult noneResult, HotfixAccessorScope.None);
            HotfixMap noneMap = new HotfixMap { buildId = noneResult.Map.buildId, hybridClr = true };
            noneMap.assemblies.Add(noneResult.Map);
            HotfixPatchRewriteResult failed = HotfixPatchRewriter.Rewrite(BonusPatch(none), new[] { none }, noneMap, null);
            Assert.IsFalse(failed.Success);
            StringAssert.Contains("public 이 아닌 비제네릭 메서드", string.Join("\n", failed.Errors));
        }

        [Test]
        public void HybridClrRewrite_GenericInternalMethods_CalledDirectly()
        {
            //== HybridCLR 브리지 생성기는 제네릭 인스턴스를 접근 수준과 상관없이 브리지 대상으로 봅니다. 통로가 없어도 막지 않고 직접 부릅니다.
            AssemblyDefinition hybrid = InjectWithInternalMethod(true, out HotfixInjectionResult result);
            System.Reflection.Assembly runtime = HotfixTestSupport.Load(hybrid);
            AssemblyDefinition patch = GenericInternalPatch(hybrid);
            HotfixPatchRewriteResult rewrite = HotfixPatchRewriter.Rewrite(patch, new[] { hybrid }, MapOf(result, true), null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            Assert.IsTrue(CallsMethodNamed(patch, "Gen") && CallsMethodNamed(patch, "Return"), "직접 호출 그대로");
            Assert.AreEqual(0, HotfixPatchRewriter.Inspect(patch, new HotfixPatchRewriteOptions { HybridClr = true }, new[] { hybrid }).Count);
            Assert.AreEqual(1, HotfixRuntime.InvokeEntry(System.Reflection.Assembly.Load(HotfixTestSupport.ToBytes(patch))));
            object counter = HotfixTestSupport.Create(runtime, "Counter");
            Assert.AreEqual(8, HotfixTestSupport.Call(runtime, "Counter", "Increment", counter, 7), "Gen(7) + Pool<int>.Return(7) = 7 + 1");
            Assert.IsFalse(result.Map.accessors.Exists(a => a.member.Contains("::Gen") || a.member.Contains("Pool")), "제네릭은 통로를 만들지 않음");
        }

        [Test]
        public void Rewrite_BaseCallOfVirtualThroughAccessor_Rejected()
        {
            //== 통로 M_ 은 callvirt 라 base 호출(call + 가상 메서드)을 통로로 바꾸면 끝없이 재귀합니다. HybridCLR(internal virtual)·Mono(protected virtual) 모두 오류.
            AssemblyDefinition hybrid = InjectWithInternalMethod(true, out HotfixInjectionResult hybridResult);
            HotfixPatchRewriteResult hybridRewrite = HotfixPatchRewriter.Rewrite(BaseCallPatch(hybrid, "Score"), new[] { hybrid }, MapOf(hybridResult, true), null);
            Assert.IsFalse(hybridRewrite.Success);
            StringAssert.Contains("base 호출은 통로로 바꿀 수 없습니다", string.Join("\n", hybridRewrite.Errors));

            AssemblyDefinition mono = InjectWithInternalMethod(false, out HotfixInjectionResult monoResult);
            HotfixPatchRewriteResult monoRewrite = HotfixPatchRewriter.Rewrite(BaseCallPatch(mono, "Guarded"), new[] { mono }, MapOf(monoResult, false), null);
            Assert.IsFalse(monoRewrite.Success);
            StringAssert.Contains("base 호출은 통로로 바꿀 수 없습니다", string.Join("\n", monoRewrite.Errors));

            //== Mono 의 internal virtual 은 친구가 직접 부르므로(통로로 바꾸지 않음) base 호출이어도 그대로 둡니다.
            AssemblyDefinition monoAgain = InjectWithInternalMethod(false, out HotfixInjectionResult monoAgainResult);
            Assert.IsTrue(HotfixPatchRewriter.Rewrite(BaseCallPatch(monoAgain, "Score"), new[] { monoAgain }, MapOf(monoAgainResult, false), null).Success);
        }

        #endregion

        #region Tests - AOT Metadata

        [Test]
        public void Archive_WritesIndexAndStore_ValidateMatchesExactOrStripped()
        {
            string builds = Path.Combine(_temp, "HotfixBuilds");
            string folder = Path.Combine(builds, "build-a");
            string stripped = Path.Combine(_temp, "stripped");
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(stripped);
            byte[] mscorlib = FakePe(1);
            File.WriteAllBytes(Path.Combine(stripped, "mscorlib.dll"), mscorlib);
            File.WriteAllBytes(Path.Combine(stripped, "Game.dll"), FakePe(2));
            File.WriteAllText(Path.Combine(stripped, "notes.txt"), "x");

            HotfixAotMetadataIndex index = HotfixAotMetadata.Archive(folder, stripped, "Android");
            Assert.AreEqual(2, index.files.Count, "dll 만");
            Assert.AreEqual("Game", index.files[0].name, "이름순");
            HotfixAotMetadataIndex read = HotfixAotMetadata.ReadIndex(folder);
            Assert.AreEqual("Android", read.target);
            Assert.IsTrue(File.Exists(Path.Combine(builds, HotfixBuildFolders.StoreFolder, read.Find("mscorlib").sha256 + ".dll")), "store/{sha256}.dll");
            Assert.AreEqual(mscorlib.Length, read.Find("mscorlib").size);

            //== 서명 직전 검사: 보관본과 같은 바이트, 또는 보관본을 줄인 결과만 통과.
            Func<byte[], byte[]> strip = bytes => { byte[] copy = (byte[])bytes.Clone(); copy[copy.Length - 1] ^= 0x5A; return copy; };
            Assert.AreEqual(0, HotfixAotMetadata.Validate("mscorlib", mscorlib, folder, null).Count);
            Assert.AreEqual(0, HotfixAotMetadata.Validate("mscorlib", strip(mscorlib), folder, strip).Count, "줄인 결과");
            Assert.AreEqual(1, HotfixAotMetadata.Validate("mscorlib", strip(mscorlib), folder, null).Count, "줄이기를 재현할 수 없으면 거부");
            Assert.AreEqual(1, HotfixAotMetadata.Validate("mscorlib", FakePe(9), folder, strip).Count, "다른 DLL");
            Assert.AreEqual(1, HotfixAotMetadata.Validate("System.Core", mscorlib, folder, strip).Count, "목록에 없는 어셈블리");
            Assert.AreEqual(1, HotfixAotMetadata.Validate("mscorlib", new byte[] { 1, 2, 3 }, folder, null).Count, "PE 아님");
            Assert.AreEqual(1, HotfixAotMetadata.Validate("mscorlib", mscorlib, Path.Combine(builds, "mono-build"), null).Count, "보관본 없는 빌드(Mono)");
        }

        [Test]
        public void CollectRequiredAssemblies_NestedGenericsAndForwards()
        {
            //== RealB 에 제네릭 정의 Box`1·Pair`2·Util.Make<T>, FacadeA 는 Box`1·Pair`2 를 RealB 로 전달(netstandard → mscorlib 같은 형식 전달).
            string aot = Path.Combine(_temp, "aot");
            Directory.CreateDirectory(aot);
            AssemblyDefinition real = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("RealB", new Version(1, 0, 0, 0)), "RealB.dll", ModuleKind.Dll);
            GenericClass(real.MainModule, "Lib", "Box`1", "T");
            GenericClass(real.MainModule, "Lib", "Pair`2", "K", "V");
            TypeDefinition util = new TypeDefinition("Lib", "Util", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, real.MainModule.TypeSystem.Object);
            MethodDefinition make = new MethodDefinition("Make", MethodAttributes.Public | MethodAttributes.Static, real.MainModule.TypeSystem.Void);
            make.GenericParameters.Add(new GenericParameter("T", make));
            make.Body.GetILProcessor().Emit(OpCodes.Ret);
            util.Methods.Add(make);
            real.MainModule.Types.Add(util);
            real.Write(Path.Combine(aot, "RealB.dll"));

            AssemblyDefinition facade = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("FacadeA", new Version(1, 0, 0, 0)), "FacadeA.dll", ModuleKind.Dll);
            AssemblyNameReference realReference = new AssemblyNameReference("RealB", new Version(1, 0, 0, 0));
            facade.MainModule.AssemblyReferences.Add(realReference);
            facade.MainModule.ExportedTypes.Add(new ExportedType("Lib", "Box`1", facade.MainModule, realReference) { Attributes = TypeAttributes.Forwarder });
            facade.MainModule.ExportedTypes.Add(new ExportedType("Lib", "Pair`2", facade.MainModule, realReference) { Attributes = TypeAttributes.Forwarder });
            facade.Write(Path.Combine(aot, "FacadeA.dll"));
            File.WriteAllBytes(Path.Combine(aot, "Unused.dll"), FakePe(3));

            //== 패치: 필드 Box<Pair<int, Local>>(FacadeA 로 참조), 지역 변수 없음, 명령어 call Util.Make<Local>(RealB 직접), 패치 안의 제네릭 Local`1 은 제외.
            AssemblyDefinition patch = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(HotfixNames.PatchAssemblyName, new Version(1, 0, 0, 0)), PatchDllId, ModuleKind.Dll);
            ModuleDefinition module = patch.MainModule;
            AssemblyNameReference facadeReference = new AssemblyNameReference("FacadeA", new Version(1, 0, 0, 0));
            module.AssemblyReferences.Add(facadeReference);
            module.AssemblyReferences.Add(realReference);
            TypeReference boxRef = new TypeReference("Lib", "Box`1", module, facadeReference);
            boxRef.GenericParameters.Add(new GenericParameter("T", boxRef));
            TypeReference pairRef = new TypeReference("Lib", "Pair`2", module, facadeReference);
            pairRef.GenericParameters.Add(new GenericParameter("K", pairRef));
            pairRef.GenericParameters.Add(new GenericParameter("V", pairRef));
            TypeDefinition local = GenericClass(module, "Fixes", "Local`1", "T");
            TypeDefinition holder = new TypeDefinition("Fixes", "Holder", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
            module.Types.Add(holder);
            GenericInstanceType localOfInt = new GenericInstanceType(local);
            localOfInt.GenericArguments.Add(module.TypeSystem.Int32);
            GenericInstanceType innerPair = new GenericInstanceType(pairRef);
            innerPair.GenericArguments.Add(module.TypeSystem.Int32);
            innerPair.GenericArguments.Add(localOfInt);
            GenericInstanceType outerBox = new GenericInstanceType(boxRef);
            outerBox.GenericArguments.Add(innerPair);
            holder.Fields.Add(new FieldDefinition("Cache", FieldAttributes.Public | FieldAttributes.Static, outerBox));

            TypeReference utilRef = new TypeReference("Lib", "Util", module, realReference);
            MethodReference makeRef = new MethodReference("Make", module.TypeSystem.Void, utilRef) { HasThis = false };
            makeRef.GenericParameters.Add(new GenericParameter("T", makeRef));
            GenericInstanceMethod makeLocal = new GenericInstanceMethod(makeRef);
            makeLocal.GenericArguments.Add(holder);
            MethodDefinition run = new MethodDefinition("Run", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
            ILProcessor il = run.Body.GetILProcessor();
            il.Emit(OpCodes.Call, makeLocal);
            il.Emit(OpCodes.Ret);
            holder.Methods.Add(run);

            AssemblyDefinition reread = AssemblyDefinition.ReadAssembly(new MemoryStream(HotfixTestSupport.ToBytes(patch)));
            SortedSet<string> scopes = HotfixAotMetadata.CollectRequiredAssemblies(reread.MainModule, null);
            Assert.AreEqual("FacadeA,RealB", string.Join(",", scopes), "참조 이름 그대로(패치 자신 제외)");
            SortedSet<string> resolved = HotfixAotMetadata.CollectRequiredAssemblies(reread.MainModule, aot);
            Assert.AreEqual("RealB", string.Join(",", resolved), "형식 전달을 따라 실제 정의 어셈블리만, 쓰지 않는 Unused 는 빼고");
        }

        [Test]
        public void CollectRequiredAssemblies_FacadeOutsideArchive_FollowedOrReported()
        {
            //== 보관본(aot)에는 정의 어셈블리 RealC 만 있고, 패치가 참조하는 netstandard(facade)는 없습니다.
            string aot = Path.Combine(_temp, "aot");
            string facades = Path.Combine(_temp, "facades");
            Directory.CreateDirectory(aot);
            Directory.CreateDirectory(facades);
            AssemblyDefinition real = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("RealC", new Version(1, 0, 0, 0)), "RealC.dll", ModuleKind.Dll);
            GenericClass(real.MainModule, "Sys", "List`1", "T");
            real.Write(Path.Combine(aot, "RealC.dll"));

            AssemblyNameReference realReference = new AssemblyNameReference("RealC", new Version(1, 0, 0, 0));
            AssemblyDefinition facade = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("netstandard", new Version(2, 1, 0, 0)), "netstandard.dll", ModuleKind.Dll);
            facade.MainModule.AssemblyReferences.Add(realReference);
            facade.MainModule.ExportedTypes.Add(new ExportedType("Sys", "List`1", facade.MainModule, realReference) { Attributes = TypeAttributes.Forwarder });

            AssemblyDefinition patch = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(HotfixNames.PatchAssemblyName, new Version(1, 0, 0, 0)), PatchDllId, ModuleKind.Dll);
            AssemblyNameReference netstandard = new AssemblyNameReference("netstandard", new Version(2, 1, 0, 0));
            patch.MainModule.AssemblyReferences.Add(netstandard);
            TypeReference list = new TypeReference("Sys", "List`1", patch.MainModule, netstandard);
            list.GenericParameters.Add(new GenericParameter("T", list));
            GenericInstanceType listOfInt = new GenericInstanceType(list);
            listOfInt.GenericArguments.Add(patch.MainModule.TypeSystem.Int32);
            TypeDefinition fixes = new TypeDefinition("Fixes", "F", TypeAttributes.Public | TypeAttributes.Class, patch.MainModule.TypeSystem.Object);
            fixes.Fields.Add(new FieldDefinition("Items", FieldAttributes.Public | FieldAttributes.Static, listOfInt));
            patch.MainModule.Types.Add(fixes);
            ModuleDefinition module = AssemblyDefinition.ReadAssembly(new MemoryStream(HotfixTestSupport.ToBytes(patch))).MainModule;

            //== facade 를 못 찾으면 조용히 빼지 않고 unresolved 로 알립니다(패치 빌더는 오류).
            SortedSet<string> none = HotfixAotMetadata.CollectRequiredAssemblies(module, aot, null, out List<string> unresolved);
            Assert.AreEqual(0, none.Count);
            Assert.AreEqual("netstandard:Sys.List`1", string.Join(",", unresolved));

            //== HybridCLR 패키지처럼 netstandard2.1.dll 이름으로 둔 facade 를 따라가 RealC 를 찾습니다.
            facade.Write(Path.Combine(facades, "netstandard2.1.dll"));
            SortedSet<string> found = HotfixAotMetadata.CollectRequiredAssemblies(module, aot, new[] { facades }, out unresolved);
            Assert.AreEqual("RealC", string.Join(",", found));
            Assert.AreEqual(0, unresolved.Count);
        }

        [Test]
        public void AddToPatch_WritesFilesAndSpecEntries_RespectsLimit()
        {
            string builds = Path.Combine(_temp, "HotfixBuilds");
            string folder = Path.Combine(builds, "build-b");
            string stripped = Path.Combine(_temp, "stripped");
            Directory.CreateDirectory(stripped);
            Directory.CreateDirectory(Path.Combine(folder, "patch"));

            //== mscorlib 역할: List`1 을 정의한 AOT DLL. 패치는 List<int> 를 씁니다.
            AssemblyDefinition corlib = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("FakeCorlib", new Version(1, 0, 0, 0)), "FakeCorlib.dll", ModuleKind.Dll);
            GenericClass(corlib.MainModule, "Sys", "List`1", "T");
            corlib.Write(Path.Combine(stripped, "FakeCorlib.dll"));
            File.WriteAllBytes(Path.Combine(stripped, "Other.dll"), FakePe(4));
            HotfixAotMetadata.Archive(folder, stripped, "iOS");

            AssemblyDefinition patch = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(HotfixNames.PatchAssemblyName, new Version(1, 0, 0, 0)), PatchDllId, ModuleKind.Dll);
            AssemblyNameReference corlibReference = new AssemblyNameReference("FakeCorlib", new Version(1, 0, 0, 0));
            patch.MainModule.AssemblyReferences.Add(corlibReference);
            TypeReference list = new TypeReference("Sys", "List`1", patch.MainModule, corlibReference);
            list.GenericParameters.Add(new GenericParameter("T", list));
            GenericInstanceType listOfInt = new GenericInstanceType(list);
            listOfInt.GenericArguments.Add(patch.MainModule.TypeSystem.Int32);
            TypeDefinition fixes = new TypeDefinition("Fixes", "F", TypeAttributes.Public | TypeAttributes.Class, patch.MainModule.TypeSystem.Object);
            fixes.Fields.Add(new FieldDefinition("Items", FieldAttributes.Public | FieldAttributes.Static, listOfInt));
            patch.MainModule.Types.Add(fixes);
            string patchDll = Path.Combine(folder, "patch", PatchDllId);
            patch.Write(patchDll);

            Func<byte[], byte[]> strip = bytes => { byte[] copy = (byte[])bytes.Clone(); copy[copy.Length - 1] ^= 0x11; return copy; };
            List<PatchSigner.PublishSpecFile> files = HotfixAotMetadata.AddToPatch(folder, patchDll, "build-b", strip, 0, Path.Combine(_temp, "cache"), out string summary);
            Assert.AreEqual(1, files.Count, summary);
            Assert.AreEqual(HotfixNames.AotMetadataPrefix + "FakeCorlib", files[0].id);
            Assert.AreEqual(PatchKind.Code, files[0].kind);
            Assert.AreEqual("build-b", files[0].buildId);
            Assert.AreEqual("aotmeta/FakeCorlib.dll", files[0].path);
            byte[] written = File.ReadAllBytes(Path.Combine(folder, "patch", "aotmeta", "FakeCorlib.dll"));
            Assert.AreEqual(0, HotfixAotMetadata.Validate("FakeCorlib", written, folder, strip).Count, "줄인 결과는 서명 직전 검사를 통과");
            StringAssert.Contains("FakeCorlib", summary);

            //== 상한을 넘으면 예외(런타임이 받지 않을 항목을 만들지 않음).
            Assert.Throws<InvalidOperationException>(() => HotfixAotMetadata.AddToPatch(folder, patchDll, "build-b", null, 16, Path.Combine(_temp, "cache"), out _));

            //== 재작성기가 만든 진입 타입의 슬롯 델리게이트 인스턴스(AOT 에 이미 있음)만 쓰는 패치는 메타데이터가 필요 없습니다.
            AssemblyDefinition entryOnly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(HotfixNames.PatchAssemblyName, new Version(1, 0, 0, 0)), PatchDllId, ModuleKind.Dll);
            entryOnly.MainModule.AssemblyReferences.Add(corlibReference);
            TypeReference list2 = new TypeReference("Sys", "List`1", entryOnly.MainModule, corlibReference);
            list2.GenericParameters.Add(new GenericParameter("T", list2));
            GenericInstanceType slotLike = new GenericInstanceType(list2);
            slotLike.GenericArguments.Add(entryOnly.MainModule.TypeSystem.Int32);
            TypeDefinition entry = new TypeDefinition(string.Empty, HotfixNames.PatchEntryType, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class, entryOnly.MainModule.TypeSystem.Object);
            entry.Fields.Add(new FieldDefinition("Slot", FieldAttributes.Public | FieldAttributes.Static, slotLike));
            entryOnly.MainModule.Types.Add(entry);
            string entryDll = Path.Combine(folder, "patch", "EntryOnly.dll");
            entryOnly.Write(entryDll);
            Assert.AreEqual(0, HotfixAotMetadata.AddToPatch(folder, entryDll, "build-b", null, 0, Path.Combine(_temp, "cache"), out _).Count);

            //== 정의 어셈블리를 보관본에서 찾지 못하면(참조 이름이 보관본·facade 어디에도 없음) 패치를 만들지 않습니다.
            AssemblyDefinition missing = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(HotfixNames.PatchAssemblyName, new Version(1, 0, 0, 0)), PatchDllId, ModuleKind.Dll);
            AssemblyNameReference ghost = new AssemblyNameReference("GhostLib", new Version(1, 0, 0, 0));
            missing.MainModule.AssemblyReferences.Add(ghost);
            TypeReference box = new TypeReference("Ghost", "Box`1", missing.MainModule, ghost);
            box.GenericParameters.Add(new GenericParameter("T", box));
            GenericInstanceType boxOfInt = new GenericInstanceType(box);
            boxOfInt.GenericArguments.Add(missing.MainModule.TypeSystem.Int32);
            TypeDefinition holder = new TypeDefinition("Fixes", "G", TypeAttributes.Public | TypeAttributes.Class, missing.MainModule.TypeSystem.Object);
            holder.Fields.Add(new FieldDefinition("Box", FieldAttributes.Public | FieldAttributes.Static, boxOfInt));
            missing.MainModule.Types.Add(holder);
            string missingDll = Path.Combine(folder, "patch", "Missing.dll");
            missing.Write(missingDll);
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => HotfixAotMetadata.AddToPatch(folder, missingDll, "build-b", null, 0, Path.Combine(_temp, "cache"), out _));
            StringAssert.Contains("GhostLib:Ghost.Box`1", error.Message);

            //== 보관본이 없는 빌드(Mono)는 아무것도 넣지 않습니다.
            Directory.CreateDirectory(Path.Combine(builds, "mono"));
            Assert.AreEqual(0, HotfixAotMetadata.AddToPatch(Path.Combine(builds, "mono"), patchDll, "mono", null, 0, Path.Combine(_temp, "cache"), out string none).Count);
            Assert.IsNull(none);
        }

        #endregion

        #region Private Helpers

        //== 픽스처 Counter 에 internal int Bonus(int add) => 100 + add 를 더해 주입합니다(픽스처 파일을 바꾸지 않고 메모리에서).
        private static AssemblyDefinition InjectWithInternalMethod(bool hybridClr, out HotfixInjectionResult result, HotfixAccessorScope scope = HotfixAccessorScope.FieldsAndMethods)
        {
            AssemblyDefinition definition = HotfixTestSupport.ReadFixture();
            string name = HotfixTestSupport.NewName();
            definition.Name.Name = name;
            definition.MainModule.Name = name + ".dll";
            TypeDefinition counter = definition.MainModule.GetType("HotfixTestFixture.Counter");
            MethodDefinition bonus = new MethodDefinition("InternalBonus", MethodAttributes.Assembly | MethodAttributes.HideBySig, definition.MainModule.TypeSystem.Int32);
            bonus.Parameters.Add(new ParameterDefinition("add", Mono.Cecil.ParameterAttributes.None, definition.MainModule.TypeSystem.Int32));
            ILProcessor il = bonus.Body.GetILProcessor();
            il.Emit(OpCodes.Ldc_I4, 100);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);
            counter.Methods.Add(bonus);

            //== internal 제네릭 메서드 T Gen<T>(T), internal virtual int Score(), protected virtual int Guarded(), 제네릭 타입 Pool<T> 의 internal static int Return(T).
            ModuleDefinition module = definition.MainModule;
            MethodDefinition gen = new MethodDefinition("Gen", MethodAttributes.Assembly | MethodAttributes.HideBySig, module.TypeSystem.Void);
            gen.GenericParameters.Add(new GenericParameter("T", gen));
            gen.ReturnType = gen.GenericParameters[0];
            gen.Parameters.Add(new ParameterDefinition("value", Mono.Cecil.ParameterAttributes.None, gen.GenericParameters[0]));
            gen.Body.GetILProcessor().Emit(OpCodes.Ldarg_1);
            gen.Body.GetILProcessor().Emit(OpCodes.Ret);
            counter.Methods.Add(gen);
            counter.Methods.Add(ConstantMethod(module, "Score", MethodAttributes.Assembly | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, 3));
            counter.Methods.Add(ConstantMethod(module, "Guarded", MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, 4));
            TypeDefinition pool = new TypeDefinition("HotfixTestFixture", "Pool`1", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.Sealed, module.TypeSystem.Object);
            pool.GenericParameters.Add(new GenericParameter("T", pool));
            MethodDefinition back = ConstantMethod(module, "Return", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, 1);
            back.Parameters.Add(new ParameterDefinition("item", Mono.Cecil.ParameterAttributes.None, pool.GenericParameters[0]));
            pool.Methods.Add(back);
            module.Types.Add(pool);

            result = new HotfixInjector(new HotfixInjectionOptions { AccessorScope = scope, HybridClr = hybridClr }).Inject(definition);
            string buildId = (hybridClr ? "hy-" : "mo-") + Guid.NewGuid().ToString("N").Substring(0, 8);
            HotfixInjector.SetBuildId(definition, buildId);
            result.Map.buildId = buildId;
            return definition;
        }

        private static MethodDefinition ConstantMethod(ModuleDefinition module, string name, MethodAttributes attributes, int value)
        {
            MethodDefinition method = new MethodDefinition(name, attributes, module.TypeSystem.Int32);
            method.Body.GetILProcessor().Emit(OpCodes.Ldc_I4, value);
            method.Body.GetILProcessor().Emit(OpCodes.Ret);
            return method;
        }

        //== Counter.Increment 를 self.Gen<int>(by) + Pool<int>.Return(by) 로 바꾸는 패치(internal 제네릭 메서드, 제네릭 타입의 internal 메서드).
        private static AssemblyDefinition GenericInternalPatch(AssemblyDefinition baseDefinition)
        {
            AssemblyDefinition patch = NewPatch(baseDefinition, out ModuleDefinition module, out MethodDefinition method, out TypeDefinition counter);
            GenericInstanceMethod gen = new GenericInstanceMethod(module.ImportReference(counter.Methods.First(m => m.Name == "Gen")));
            gen.GenericArguments.Add(module.TypeSystem.Int32);
            GenericInstanceType pool = new GenericInstanceType(module.ImportReference(baseDefinition.MainModule.GetType("HotfixTestFixture.Pool`1")));
            pool.GenericArguments.Add(module.TypeSystem.Int32);
            MethodReference back = new MethodReference("Return", module.TypeSystem.Int32, pool) { HasThis = false };
            back.Parameters.Add(new ParameterDefinition(pool.ElementType.GenericParameters[0]));
            ILProcessor il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, gen);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, back);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);
            return patch;
        }

        //== Counter.Increment 에서 가상 메서드(name)를 call 로 부르는 패치(base 호출 모양).
        private static AssemblyDefinition BaseCallPatch(AssemblyDefinition baseDefinition, string name)
        {
            AssemblyDefinition patch = NewPatch(baseDefinition, out ModuleDefinition module, out MethodDefinition method, out TypeDefinition counter);
            ILProcessor il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, module.ImportReference(counter.Methods.First(m => m.Name == name)));
            il.Emit(OpCodes.Ret);
            return patch;
        }

        //== [HotfixPatch(Counter, Increment)] static int Increment(Counter self, int by) 빈 패치.
        private static AssemblyDefinition NewPatch(AssemblyDefinition baseDefinition, out ModuleDefinition module, out MethodDefinition method, out TypeDefinition counter)
        {
            AssemblyDefinition patch = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("PatchX", new Version(1, 0, 0, 0)), "PatchX.dll", ModuleKind.Dll);
            module = patch.MainModule;
            TypeDefinition fixes = new TypeDefinition("Fixes", "XFixes", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class, module.TypeSystem.Object);
            module.Types.Add(fixes);
            counter = baseDefinition.MainModule.GetType("HotfixTestFixture.Counter");
            method = new MethodDefinition("Increment", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Int32);
            method.Parameters.Add(new ParameterDefinition(module.ImportReference(counter)));
            method.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
            CustomAttribute attribute = new CustomAttribute(module.ImportReference(typeof(HotfixPatchAttribute).GetConstructor(new[] { typeof(Type), typeof(string) })));
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(Type)), module.ImportReference(counter)));
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "Increment"));
            method.CustomAttributes.Add(attribute);
            fixes.Methods.Add(method);
            return patch;
        }

        private static HotfixMap MapOf(HotfixInjectionResult result, bool hybridClr)
        {
            HotfixMap map = new HotfixMap { buildId = result.Map.buildId, hybridClr = hybridClr };
            map.assemblies.Add(result.Map);
            return map;
        }

        //== Counter.Increment 를 self.Bonus(by) 로 바꾸는 패치(재작성 전, internal 메서드를 직접 부름).
        private static AssemblyDefinition BonusPatch(AssemblyDefinition baseDefinition)
        {
            AssemblyDefinition patch = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("BonusPatch", new Version(1, 0, 0, 0)), "BonusPatch.dll", ModuleKind.Dll);
            ModuleDefinition module = patch.MainModule;
            TypeDefinition fixes = new TypeDefinition("Fixes", "BonusFixes", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class, module.TypeSystem.Object);
            module.Types.Add(fixes);
            TypeDefinition counter = baseDefinition.MainModule.GetType("HotfixTestFixture.Counter");
            MethodDefinition method = new MethodDefinition("Increment", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Int32);
            method.Parameters.Add(new ParameterDefinition(module.ImportReference(counter)));
            method.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
            CustomAttribute attribute = new CustomAttribute(module.ImportReference(typeof(HotfixPatchAttribute).GetConstructor(new[] { typeof(Type), typeof(string) })));
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(Type)), module.ImportReference(counter)));
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "Increment"));
            method.CustomAttributes.Add(attribute);
            ILProcessor il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, module.ImportReference(counter.Methods.First(m => m.Name == "InternalBonus")));
            il.Emit(OpCodes.Ret);
            fixes.Methods.Add(method);
            return patch;
        }

        private static bool CallsMethodNamed(AssemblyDefinition patch, string name)
        {
            foreach (TypeDefinition type in HotfixTargetSelector.AllTypes(patch.MainModule))
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    for (int i = 0; method.HasBody && i < method.Body.Instructions.Count; i++)
                    {
                        if (method.Body.Instructions[i].Operand is MethodReference called && called.Name == name)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private const string PatchDllId = HotfixNames.PatchAssemblyName + ".dll";

        private const string BridgeText = "// DEVELOPMENT=0\nstatic int32_t __N2M_i4i4(Il2CppMethodPointer m, int32_t a) { return 0; }\n";

        private static TypeDefinition GenericClass(ModuleDefinition module, string ns, string name, params string[] parameters)
        {
            TypeDefinition type = new TypeDefinition(ns, name, TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
            for (int i = 0; i < parameters.Length; i++)
            {
                type.GenericParameters.Add(new GenericParameter(parameters[i], type));
            }

            module.Types.Add(type);
            return type;
        }

        //== 서로 다른 내용의 작은 PE 바이트(MZ 머리). 해시 대조용이라 실제로 읽을 수 있는 DLL 일 필요는 없습니다.
        private static byte[] FakePe(byte seed)
        {
            byte[] bytes = new byte[64];
            bytes[0] = (byte)'M';
            bytes[1] = (byte)'Z';
            for (int i = 2; i < bytes.Length; i++)
            {
                bytes[i] = (byte)(seed * 31 + i);
            }

            return bytes;
        }

        #endregion
    }
}
