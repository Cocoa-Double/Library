using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 픽스처 DLL 에 실제로 주입하고 Assembly.Load(byte[]) 로 올려, 패치가 없을 때 원래 동작과 같고 슬롯에 대입하면 바뀌는지 확인합니다.
    /// 정적, 인스턴스, 구조체 인스턴스, ref/out/in, try/finally 안 return, 처음으로 돌아가는 분기, async 스텁, IEnumerator 스텁, virtual override, 인자 17 개, 프로퍼티, 클래스 단위 표시.
    /// </summary>
    public sealed class HotfixInjectorTests
    {
        #region Fields

        private static Assembly _assembly;
        private static HotfixInjectionResult _result;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            if (_assembly == null)
            {
                _assembly = HotfixTestSupport.LoadInjected(new HotfixInjectionOptions { AccessorScope = HotfixAccessorScope.FieldsAndMethods }, out _result, out _);
            }

            HotfixRegistry.ClearSlots(_assembly);
        }

        #endregion

        #region Tests - Without Patch

        [Test]
        public void Inject_Explicit_InjectsExpectedMethods()
        {
            Assert.IsFalse(_result.Skipped, _result.SkipReason);
            List<string> names = new List<string>();
            for (int i = 0; i < _result.Map.slots.Count; i++)
            {
                names.Add(_result.Map.slots[i].declaringType.Replace("HotfixTestFixture.", string.Empty) + "." + _result.Map.slots[i].name);
            }

            string[] expected =
            {
                "StaticCalc.Add", "Counter.Increment", "Counter.Describe", "FancyCounter.Describe", "Vec.Sum", "Vec.Scale",
                "RefOut.TryParse", "RefOut.Swap", "RefOut.ReadIn", "Flow.TryFinally", "Flow.LoopFromStart", "AsyncHost.ComputeAsync", "AsyncHost.Steps",
                "ManyArgs.Sum17", "PropHost.get_Hp", "PropHost.set_Hp", "Outer.UseHidden", "WholeClass.Twice", "WholeClass.Bonus"
            };
            for (int i = 0; i < expected.Length; i++)
            {
                CollectionAssert.Contains(names, expected[i]);
            }

            CollectionAssert.DoesNotContain(names, "StaticCalc.NotMarked");
            CollectionAssert.DoesNotContain(names, "WholeClass.Thrice");

            //== 제네릭 인터페이스의 명시적 구현은 이름 가운데 '<' 가 있어도 컴파일러 생성이 아닙니다(이름 표기는 컴파일러마다 다름: IComparer<int>.Compare, IComparer<System.Int32>.Compare).
            Assert.IsTrue(names.Exists(n => n.StartsWith("Sorter.", StringComparison.Ordinal) && n.EndsWith(".Compare", StringComparison.Ordinal)), "명시적 구현 주입");
            Assert.AreEqual(expected.Length + 1, names.Count, string.Join(", ", names));
        }

        [Test]
        public void Inject_RecordsExclusionReasons()
        {
            Dictionary<string, string> reasons = new Dictionary<string, string>();
            for (int i = 0; i < _result.Map.excluded.Count; i++)
            {
                reasons[_result.Map.excluded[i].method] = _result.Map.excluded[i].reason;
            }

            Assert.AreEqual("제네릭", Find(reasons, "Excluded::Generic"));
            Assert.AreEqual("제네릭", Find(reasons, "Gen`1::Identity"));
            Assert.AreEqual("[NoHotfix]", Find(reasons, "Excluded::OptedOut"));
            Assert.AreEqual("[NoHotfix]", Find(reasons, "WholeClass::Thrice"));
            Assert.AreEqual("생성자", Find(reasons, "WholeClass::.ctor"));
            StringAssert.Contains("금지 이름", Find(reasons, "PaymentService::Charge"));
        }

        [Test]
        public void NoPatch_BehavesLikeOriginal()
        {
            Assert.AreEqual(5, HotfixTestSupport.Call(_assembly, "StaticCalc", "Add", null, 2, 3));

            object counter = HotfixTestSupport.Create(_assembly, "Counter");
            Assert.AreEqual(4, HotfixTestSupport.Call(_assembly, "Counter", "Increment", counter, 4));
            Assert.AreEqual("Counter", HotfixTestSupport.Call(_assembly, "Counter", "Describe", counter));

            object vec = HotfixTestSupport.Create(_assembly, "Vec", 2, 3);
            Assert.AreEqual(5, HotfixTestSupport.Call(_assembly, "Vec", "Sum", vec));
            HotfixTestSupport.Call(_assembly, "Vec", "Scale", vec, 2);
            Assert.AreEqual(4, vec.GetType().GetField("X").GetValue(vec));

            object[] parseArgs = { "12", 0 };
            Assert.AreEqual(true, HotfixTestSupport.Call(_assembly, "RefOut", "TryParse", null, parseArgs));
            Assert.AreEqual(12, parseArgs[1]);

            object[] swapArgs = { 1, 2 };
            HotfixTestSupport.Call(_assembly, "RefOut", "Swap", null, swapArgs);
            Assert.AreEqual(2, swapArgs[0]);
            Assert.AreEqual(1, swapArgs[1]);

            Assert.AreEqual(2, HotfixTestSupport.Call(_assembly, "RefOut", "ReadIn", null, HotfixTestSupport.Create(_assembly, "Vec", 2, 9)));
            Assert.AreEqual(6, HotfixTestSupport.Call(_assembly, "Flow", "LoopFromStart", null, 3));
            Assert.AreEqual(153, HotfixTestSupport.Call(_assembly, "ManyArgs", "Sum17", null, Range17()));
            Assert.AreEqual(10, HotfixTestSupport.GetType(_assembly, "PropHost").GetProperty("Hp").GetValue(HotfixTestSupport.Create(_assembly, "PropHost")));
            Assert.AreEqual(5, HotfixTestSupport.Call(_assembly, "Outer", "UseHidden", HotfixTestSupport.Create(_assembly, "Outer")));
            Assert.AreEqual(8, HotfixTestSupport.Call(_assembly, "WholeClass", "Twice", HotfixTestSupport.Create(_assembly, "WholeClass", 4)));
        }

        [Test]
        public void NoPatch_TryFinally_RunsFinally()
        {
            FieldInfo finallyCount = HotfixTestSupport.GetType(_assembly, "Flow").GetField("FinallyCount");
            int before = (int)finallyCount.GetValue(null);
            Assert.AreEqual(6, HotfixTestSupport.Call(_assembly, "Flow", "TryFinally", null, 3));
            Assert.AreEqual(-1, HotfixTestSupport.Call(_assembly, "Flow", "TryFinally", null, 0));
            Assert.AreEqual(before + 2, (int)finallyCount.GetValue(null));
        }

        [Test]
        public void NoPatch_AsyncAndIterator()
        {
            object host = HotfixTestSupport.Create(_assembly, "AsyncHost");
            Task<int> task = (Task<int>)HotfixTestSupport.Call(_assembly, "AsyncHost", "ComputeAsync", host, 1);
            Assert.AreEqual(2, task.GetAwaiter().GetResult());

            IEnumerator steps = (IEnumerator)HotfixTestSupport.Call(_assembly, "AsyncHost", "Steps", host, 3);
            List<object> values = new List<object>();
            while (steps.MoveNext())
            {
                values.Add(steps.Current);
            }

            Assert.AreEqual(3, values.Count);
            Assert.AreEqual(2, values[2]);
        }

        [Test]
        public void NoPatch_DoesNotAllocate()
        {
            MethodInfo allocated = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", BindingFlags.Public | BindingFlags.Static);
            if (allocated == null)
            {
                Assert.Ignore("이 런타임에는 GC.GetAllocatedBytesForCurrentThread 가 없습니다.");
            }

            Func<int, int, int> add = (Func<int, int, int>)Delegate.CreateDelegate(typeof(Func<int, int, int>),
                HotfixTestSupport.GetType(_assembly, "StaticCalc").GetMethod("Add"));
            int sum = add(1, 1);
            long before = (long)allocated.Invoke(null, null);
            for (int i = 0; i < 10000; i++)
            {
                sum += add(i, 1);
            }

            long after = (long)allocated.Invoke(null, null);

            //== Invoke 자체의 박싱(long 반환값)만큼의 여유를 둡니다. 호출 1 만 번에 할당이 없어야 합니다.
            Assert.IsTrue(after - before <= 64, $"패치가 없을 때 {after - before} 바이트를 할당했습니다(sum={sum}).");
        }

        [Test]
        public void ReadEditorMap_UnreadableRecord_SkippedNotDeleted()
        {
            //== 에디터 주입 기록을 읽지 못하면(다른 프로세스가 잡고 있음) 지우지 않고 건너뜁니다. 읽을 수 있게 되면 평소대로 판단합니다(DLL 이 없는 기록은 지움).
            string folder = System.IO.Path.GetFullPath(HotfixEditorInjection.MapFolder);
            System.IO.Directory.CreateDirectory(folder);
            string path = System.IO.Path.Combine(folder, "ZzLockedTest" + HotfixTestSupport.NewName() + ".hotfix-map.json");
            System.IO.File.WriteAllText(path, "{\"name\":\"ZzNoSuchAssembly\",\"buildId\":\"x\"}");
            try
            {
                bool lockBlocksRead;
                using (new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                {
                    try
                    {
                        System.IO.File.ReadAllText(path);
                        lockBlocksRead = false;
                    }
                    catch (System.IO.IOException)
                    {
                        lockBlocksRead = true;
                    }

                    HotfixEditorInjection.ReadEditorMap();
                }

                if (lockBlocksRead)
                {
                    Assert.IsTrue(System.IO.File.Exists(path), "읽지 못한 기록은 남김");
                }

                HotfixEditorInjection.ReadEditorMap();
                Assert.IsFalse(System.IO.File.Exists(path), "읽을 수 있는 옛 기록(DLL 없음)은 지움");
            }
            finally
            {
                if (System.IO.File.Exists(path))
                {
                    System.IO.File.Delete(path);
                }
            }
        }

        #endregion

        #region Tests - With Patch

        [Test]
        public void Patch_Static()
        {
            HotfixTestSupport.Patch(_assembly, _result, "StaticCalc", "Add", "Add");
            Assert.AreEqual(6, HotfixTestSupport.Call(_assembly, "StaticCalc", "Add", null, 2, 3));
        }

        [Test]
        public void Patch_Instance_ReceivesSelf()
        {
            HotfixTestSupport.Patch(_assembly, _result, "Counter", "Increment", "Increment");
            object counter = HotfixTestSupport.Create(_assembly, "Counter");
            Assert.AreEqual(-4, HotfixTestSupport.Call(_assembly, "Counter", "Increment", counter, 4));
            Assert.AreEqual(0, HotfixTestSupport.GetType(_assembly, "Counter").GetProperty("Count").GetValue(counter), "원본 본문은 돌지 않음");
        }

        [Test]
        public void Patch_StructInstance_ByRefThis()
        {
            HotfixTestSupport.Patch(_assembly, _result, "Vec", "Sum", "VecSum");
            HotfixTestSupport.Patch(_assembly, _result, "Vec", "Scale", "VecScale");
            object vec = HotfixTestSupport.Create(_assembly, "Vec", 2, 3);
            Assert.AreEqual(1002, HotfixTestSupport.Call(_assembly, "Vec", "Sum", vec));
            HotfixTestSupport.Call(_assembly, "Vec", "Scale", vec, 5);
            Assert.AreEqual(-5, vec.GetType().GetField("X").GetValue(vec), "패치가 ref this 로 원본 구조체를 고침");
            Assert.AreEqual(3, vec.GetType().GetProperty("Y").GetValue(vec));
        }

        [Test]
        public void Patch_RefOutIn()
        {
            HotfixTestSupport.Patch(_assembly, _result, "RefOut", "TryParse", "TryParse");
            HotfixTestSupport.Patch(_assembly, _result, "RefOut", "Swap", "Swap");
            bool inByRef = HotfixTestSupport.GetType(_assembly, "RefOut").GetMethod("ReadIn").GetParameters()[0].ParameterType.IsByRef;
            HotfixTestSupport.Patch(_assembly, _result, "RefOut", "ReadIn", inByRef ? "ReadIn" : "ReadInByValue");

            object[] parseArgs = { "not a number", 0 };
            Assert.AreEqual(true, HotfixTestSupport.Call(_assembly, "RefOut", "TryParse", null, parseArgs));
            Assert.AreEqual(7, parseArgs[1]);

            object[] swapArgs = { 1, 2 };
            HotfixTestSupport.Call(_assembly, "RefOut", "Swap", null, swapArgs);
            Assert.AreEqual(100, swapArgs[0]);
            Assert.AreEqual(200, swapArgs[1]);

            Assert.AreEqual(-2, HotfixTestSupport.Call(_assembly, "RefOut", "ReadIn", null, HotfixTestSupport.Create(_assembly, "Vec", 2, 9)));
        }

        [Test]
        public void Patch_ReturnInsideTryFinally_SkipsOriginal()
        {
            FieldInfo finallyCount = HotfixTestSupport.GetType(_assembly, "Flow").GetField("FinallyCount");
            int before = (int)finallyCount.GetValue(null);
            HotfixTestSupport.Patch(_assembly, _result, "Flow", "TryFinally", "TryFinally");
            Assert.AreEqual(555, HotfixTestSupport.Call(_assembly, "Flow", "TryFinally", null, 3));
            Assert.AreEqual(before, (int)finallyCount.GetValue(null), "패치가 있으면 원래 try/finally 에 들어가지 않음");
        }

        [Test]
        public void Patch_MethodWithBranchToFirstInstruction()
        {
            HotfixTestSupport.Patch(_assembly, _result, "Flow", "LoopFromStart", "LoopFromStart");
            Assert.AreEqual(-3, HotfixTestSupport.Call(_assembly, "Flow", "LoopFromStart", null, 3));
        }

        [Test]
        public void Patch_AsyncAndIteratorStubs()
        {
            HotfixTestSupport.Patch(_assembly, _result, "AsyncHost", "ComputeAsync", "ComputeAsync");
            HotfixTestSupport.Patch(_assembly, _result, "AsyncHost", "Steps", "Steps");
            object host = HotfixTestSupport.Create(_assembly, "AsyncHost");
            Assert.AreEqual(-1, ((Task<int>)HotfixTestSupport.Call(_assembly, "AsyncHost", "ComputeAsync", host, 1)).GetAwaiter().GetResult());

            IEnumerator steps = (IEnumerator)HotfixTestSupport.Call(_assembly, "AsyncHost", "Steps", host, 3);
            Assert.IsTrue(steps.MoveNext());
            Assert.AreEqual("patched", steps.Current);
            Assert.IsFalse(steps.MoveNext());
        }

        [Test]
        public void Patch_VirtualOverride_OnlyThatOverride()
        {
            HotfixTestSupport.Patch(_assembly, _result, "FancyCounter", "Describe", "DescribeFancy");
            object fancy = HotfixTestSupport.Create(_assembly, "FancyCounter");
            object plain = HotfixTestSupport.Create(_assembly, "Counter");

            //== 기반 타입의 MethodInfo 로 불러도 가상 호출이라 FancyCounter 의 (주입된) 재정의로 갑니다.
            Assert.AreEqual("patched:0", HotfixTestSupport.Call(_assembly, "Counter", "Describe", fancy));
            Assert.AreEqual("Counter", HotfixTestSupport.Call(_assembly, "Counter", "Describe", plain));
        }

        [Test]
        public void Patch_SeventeenArguments_UsesGeneratedDelegate()
        {
            FieldInfo slot = HotfixTestSupport.FindSlot(_assembly, _result, "ManyArgs", "Sum17");
            StringAssert.Contains("Sig_", slot.FieldType.Name);
            HotfixTestSupport.Patch(_assembly, _result, "ManyArgs", "Sum17", "Sum17");
            Assert.AreEqual(-17, HotfixTestSupport.Call(_assembly, "ManyArgs", "Sum17", null, Range17()));
        }

        [Test]
        public void Patch_PropertyAccessorAndClassLevelMark()
        {
            HotfixTestSupport.Patch(_assembly, _result, "PropHost", "get_Hp", "GetHp");
            HotfixTestSupport.Patch(_assembly, _result, "WholeClass", "Twice", "Twice");
            Assert.AreEqual(99, HotfixTestSupport.GetType(_assembly, "PropHost").GetProperty("Hp").GetValue(HotfixTestSupport.Create(_assembly, "PropHost")));
            Assert.AreEqual(0, HotfixTestSupport.Call(_assembly, "WholeClass", "Twice", HotfixTestSupport.Create(_assembly, "WholeClass", 4)));
            Assert.AreEqual(12, HotfixTestSupport.Call(_assembly, "WholeClass", "Thrice", HotfixTestSupport.Create(_assembly, "WholeClass", 4)));
        }

        [Test]
        public void ClearSlots_RestoresOriginal()
        {
            HotfixTestSupport.Patch(_assembly, _result, "StaticCalc", "Add", "Add");
            Assert.AreEqual(1, HotfixRegistry.ClearSlots(_assembly));
            Assert.AreEqual(5, HotfixTestSupport.Call(_assembly, "StaticCalc", "Add", null, 2, 3));
        }

        #endregion

        #region Tests - Generated Types

        [Test]
        public void DelegateTypes_ReuseFuncAndGenerateSignatures()
        {
            Assert.AreEqual(typeof(Func<int, int, int>), HotfixTestSupport.FindSlot(_assembly, _result, "StaticCalc", "Add").FieldType);
            StringAssert.Contains("Sig_", HotfixTestSupport.FindSlot(_assembly, _result, "Vec", "Scale").FieldType.Name, "구조체 ref this 는 생성 델리게이트");
            StringAssert.Contains("Sig_", HotfixTestSupport.FindSlot(_assembly, _result, "RefOut", "Swap").FieldType.Name);
            StringAssert.Contains("Func`", HotfixTestSupport.FindSlot(_assembly, _result, "Counter", "Increment").FieldType.Name);
        }

        [Test]
        public void Generated_BuildIdMarkerAndInternalsVisibleTo()
        {
            Assert.AreEqual("test-build", HotfixRegistry.GetBuildId(_assembly));
            Assert.IsNotNull(_assembly.GetType(HotfixNames.InjectedMarkerType));
            Type slots = _assembly.GetType(HotfixNames.SlotsType);
            Assert.AreEqual("test-build", slots.GetMethod(HotfixNames.BuildIdMethod).Invoke(null, null));
            Assert.IsFalse(slots.IsPublic, "슬롯 클래스는 internal");
            Assert.IsNull(slots.TypeInitializer, "정적 생성자 없음");

            bool found = false;
            foreach (object attribute in _assembly.GetCustomAttributes(typeof(System.Runtime.CompilerServices.InternalsVisibleToAttribute), false))
            {
                found |= ((System.Runtime.CompilerServices.InternalsVisibleToAttribute)attribute).AssemblyName == HotfixNames.PatchAssemblyName;
            }

            Assert.IsTrue(found);
        }

        [Test]
        public void Accessors_CoverPrivateMembersOfInjectedTypes()
        {
            List<string> members = new List<string>();
            for (int i = 0; i < _result.Map.accessors.Count; i++)
            {
                members.Add(_result.Map.accessors[i].member);
            }

            Assert.IsTrue(members.Exists(m => m.Contains("Counter::_count")));
            Assert.IsTrue(members.Exists(m => m.Contains("Counter::s_total")));
            Assert.IsTrue(members.Exists(m => m.Contains("Counter::Secret(")));
            Assert.IsTrue(members.Exists(m => m.Contains("Vec::_y")));
            Assert.IsFalse(members.Exists(m => m.Contains("Vec::X")), "public 필드는 통로가 필요 없음");
            Assert.IsNotNull(_assembly.GetType("HotfixTestFixture.Counter+" + HotfixNames.AccessType), "통로는 대상 타입 안의 중첩 클래스");
            Assert.IsTrue(_result.Map.accessors.Exists(a => a.member.Contains("Outer/Hidden::_value") && a.host.EndsWith("Outer/" + HotfixNames.AccessType)), "private 중첩 타입은 바깥 타입이 전달");
        }

        [Test]
        public void Inject_AlreadyInjected_Throws()
        {
            AssemblyDefinition definition = HotfixTestSupport.ReadFixture();
            HotfixInjector injector = new HotfixInjector(new HotfixInjectionOptions());
            Assert.IsFalse(injector.Inject(definition).Skipped);
            Assert.Throws<InvalidOperationException>(() => injector.Inject(definition), "이미 주입된 어셈블리는 InjectFiles 의 기록 확인 경로로만");
        }

        [Test]
        public void ContentHash_IsDeterministic_AndExcludesBuildId()
        {
            AssemblyDefinition first = HotfixTestSupport.ReadFixture();
            HotfixInjectionResult a = new HotfixInjector(new HotfixInjectionOptions()).Inject(first);
            HotfixInjectionResult b = new HotfixInjector(new HotfixInjectionOptions()).Inject(HotfixTestSupport.ReadFixture());
            Assert.AreEqual(a.ContentHash, b.ContentHash);

            HotfixInjector.SetBuildId(first, "anything");
            Assert.AreEqual(a.ContentHash, HotfixInjector.ComputeContentHash(first), "BuildId 상수와 GetBuildId() 는 내용 해시에서 빠짐");

            string id = HotfixInjector.ComputeAssemblyBuildId("X", a.ContentHash, "fp");
            Assert.AreEqual(32, id.Length);
            Assert.AreNotEqual(id, HotfixInjector.ComputeAssemblyBuildId("X", a.ContentHash, "fp2"), "지문이 다르면 다른 ID");
            Assert.AreEqual("a+b", HotfixInjector.CombineBuildIds(new[] { "b", "a", "a" }), "런타임 HotfixRegistry 와 같은 규칙(정렬·중복 제거·'+')");
        }

        [Test]
        public void IlHash_OriginalSurvivesInjection()
        {
            AssemblyDefinition original = HotfixTestSupport.ReadFixture();
            AssemblyDefinition injected = HotfixTestSupport.ReadFixture();
            HotfixInjectionResult result = new HotfixInjector(new HotfixInjectionOptions()).Inject(injected);
            for (int i = 0; i < result.Map.slots.Count; i++)
            {
                HotfixMapSlot slot = result.Map.slots[i];
                MethodDefinition before = FindMethod(original, slot.method);
                MethodDefinition after = FindMethod(injected, slot.method);
                Assert.AreEqual(HotfixIlHash.Compute(before), slot.ilHash, slot.method);
                Assert.AreNotEqual(HotfixIlHash.Compute(before), HotfixIlHash.Compute(after), "주입 후 전체 해시는 달라짐");
                Assert.AreEqual(HotfixIlHash.Compute(before), HotfixIlHash.ComputeOriginal(after), "분기를 떼면 원래 해시");
            }
        }

        [Test]
        public void OriginalCopy_KeepsOriginalBody()
        {
            Assembly assembly = HotfixTestSupport.LoadInjected(new HotfixInjectionOptions { GenerateOriginalCopy = true }, out HotfixInjectionResult result, out _);
            HotfixTestSupport.Patch(assembly, result, "StaticCalc", "Add", "Add");
            MethodInfo original = HotfixTestSupport.GetType(assembly, "StaticCalc").GetMethod("Add" + HotfixNames.OriginalSuffix, BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(original);
            Assert.AreEqual(5, original.Invoke(null, new object[] { 2, 3 }));
            Assert.AreEqual(6, HotfixTestSupport.Call(assembly, "StaticCalc", "Add", null, 2, 3));

            object[] swap = { 1, 2 };
            MethodInfo swapOriginal = HotfixTestSupport.GetType(assembly, "RefOut").GetMethod("Swap" + HotfixNames.OriginalSuffix, BindingFlags.NonPublic | BindingFlags.Static);
            swapOriginal.Invoke(null, swap);
            Assert.AreEqual(2, swap[0]);

            FieldInfo finallyCount = HotfixTestSupport.GetType(assembly, "Flow").GetField("FinallyCount");
            int before = (int)finallyCount.GetValue(null);
            MethodInfo tryOriginal = HotfixTestSupport.GetType(assembly, "Flow").GetMethod("TryFinally" + HotfixNames.OriginalSuffix, BindingFlags.NonPublic | BindingFlags.Static);
            Assert.AreEqual(6, tryOriginal.Invoke(null, new object[] { 3 }));
            Assert.AreEqual(before + 1, (int)finallyCount.GetValue(null), "예외 블록까지 복사");
        }

        #endregion

        #region Tests - Prologue / Accessors

        [Test]
        public void Prologue_DupAndShortForms()
        {
            AssemblyDefinition definition = HotfixTestSupport.ReadFixture();
            MethodDefinition add = FindMethod(definition, "System.Int32 HotfixTestFixture.StaticCalc::Add(System.Int32,System.Int32)");
            int before = HotfixIl.CodeSize(add.Body);
            new HotfixInjector(new HotfixInjectionOptions()).Inject(definition);

            Mono.Collections.Generic.Collection<Mono.Cecil.Cil.Instruction> code = add.Body.Instructions;
            Assert.AreEqual(Mono.Cecil.Cil.Code.Ldsfld, code[0].OpCode.Code);
            Assert.AreEqual(Mono.Cecil.Cil.Code.Dup, code[1].OpCode.Code, "슬롯을 두 번 읽지 않고 dup");
            Assert.AreEqual(Mono.Cecil.Cil.Code.Brfalse_S, code[2].OpCode.Code);
            Assert.AreEqual(Mono.Cecil.Cil.Code.Ldarg_0, code[3].OpCode.Code, "ldarg 짧은 형식");
            Assert.AreEqual(Mono.Cecil.Cil.Code.Ldarg_1, code[4].OpCode.Code);
            Assert.AreEqual(Mono.Cecil.Cil.Code.Pop, code[7].OpCode.Code);
            Assert.AreEqual(8, HotfixIlHash.CountPrologue(add.Body));
            Assert.AreEqual(before + 17, HotfixIl.CodeSize(add.Body), "ldsfld 5 + dup 1 + brfalse.s 2 + ldarg 2 + callvirt 5 + ret 1 + pop 1 (이전 형식은 25)");
        }

        [Test]
        public void AccessorScope_ControlsGeneratedAccessors()
        {
            Assert.AreEqual(0, Accessors(HotfixAccessorScope.None).Count);

            List<HotfixMapAccessor> fields = Accessors(HotfixAccessorScope.Fields);
            Assert.IsTrue(fields.Exists(a => a.member.Contains("Counter::_count")));
            Assert.IsFalse(fields.Exists(a => a.kind == "method" || a.kind == "ctor"), "Fields 는 필드만");

            //== Auto: 필드는 주입한 타입마다, 메서드는 [Hotfixable] 이 붙은 타입(WholeClass)만.
            List<HotfixMapAccessor> auto = Accessors(HotfixAccessorScope.Auto);
            Assert.IsTrue(auto.Exists(a => a.member.Contains("Counter::_count")));
            Assert.IsFalse(auto.Exists(a => a.member.Contains("Counter::Secret(")), "표시 없는 타입의 메서드 통로는 없음");
            Assert.IsTrue(auto.Exists(a => a.member.Contains("WholeClass::Bonus(")), "타입 단위 [Hotfixable] 이면 메서드 통로");

            List<HotfixMapAccessor> all = Accessors(HotfixAccessorScope.FieldsAndMethods);
            Assert.IsTrue(all.Exists(a => a.member.Contains("Counter::Secret(")));
            Assert.IsTrue(all.Count > auto.Count);
        }

        [Test]
        public void Accessors_ReadonlyGetter_ExclusionsAndInlining()
        {
            HotfixMapAccessor seed = _result.Map.accessors.Find(a => a.member.Contains("WholeClass::_seed"));
            Assert.IsNotNull(seed);
            Assert.AreEqual("field-readonly", seed.kind);
            Assert.IsTrue(seed.accessor.StartsWith("R_", StringComparison.Ordinal), "readonly 필드는 값을 돌려주는 getter");

            Assert.IsFalse(_result.Map.accessors.Exists(a => a.member.Contains("Counter::_guarded")), "[NoHotfix] 필드는 통로 없음");
            Assert.IsFalse(_result.Map.accessors.Exists(a => a.member.Contains("Counter::_password")), "금지 이름 필드는 통로 없음");
            Assert.IsFalse(_result.Map.accessors.Exists(a => a.member.Contains("__orig")), "원본 사본은 통로 대상이 아님");

            Type host = _assembly.GetType("HotfixTestFixture.WholeClass+" + HotfixNames.AccessType);
            MethodInfo getter = host.GetMethod(seed.accessor, BindingFlags.Public | BindingFlags.Static);
            Assert.AreEqual(typeof(int), getter.ReturnType, "ref 가 아니라 값");
            Assert.AreEqual(4, getter.Invoke(null, new[] { HotfixTestSupport.Create(_assembly, "WholeClass", 4) }));
            Assert.IsTrue((getter.MethodImplementationFlags & System.Reflection.MethodImplAttributes.AggressiveInlining) != 0, "통로는 AggressiveInlining");
        }

        [Test]
        public void AssemblyWide_AutoExcludesTrivialMethods_ButKeepsExplicit()
        {
            HotfixInjectionResult result = new HotfixInjector(new HotfixInjectionOptions { Mode = HotfixInjectionMode.AssemblyWide }).Inject(HotfixTestSupport.ReadFixture());
            Dictionary<string, string> reasons = new Dictionary<string, string>();
            for (int i = 0; i < result.Map.excluded.Count; i++)
            {
                reasons[result.Map.excluded[i].method] = result.Map.excluded[i].reason;
            }

            StringAssert.Contains("자동 프로퍼티", Find(reasons, "Plain::get_AutoProp"));
            StringAssert.Contains("단순 메서드", Find(reasons, "StaticCalc::NotMarked"));
            Assert.IsTrue(result.Map.slots.Exists(s => s.name == "Add"), "직접 [Hotfixable] 은 작아도 주입");
            Assert.IsTrue(result.Stats.AutoExcluded >= 2);

            HotfixInjectionResult keepAll = new HotfixInjector(new HotfixInjectionOptions { Mode = HotfixInjectionMode.AssemblyWide, MinMethodIlBytes = 0 }).Inject(HotfixTestSupport.ReadFixture());
            Assert.IsTrue(keepAll.Map.slots.Exists(s => s.name == "NotMarked"), "0 이면 크기로 빼지 않음");
        }

        [Test]
        public void Accessors_SkipNestedEnumAndDelegate()
        {
            //== private 중첩 열거형·델리게이트에는 통로 클래스를 만들지 않습니다(열거형 안에 중첩 타입을 넣으면 잘못된 메타데이터).
            AssemblyDefinition definition = HotfixTestSupport.BuildInjected(new HotfixInjectionOptions { AccessorScope = HotfixAccessorScope.FieldsAndMethods }, HotfixTestSupport.NewName(), "enum-build", out HotfixInjectionResult result);
            TypeDefinition outer = definition.MainModule.GetType("HotfixTestFixture.Outer");
            foreach (TypeDefinition nested in outer.NestedTypes)
            {
                if (nested.IsEnum || (nested.BaseType != null && nested.BaseType.FullName == "System.MulticastDelegate"))
                {
                    Assert.AreEqual(0, nested.NestedTypes.Count, nested.FullName);
                }
            }

            Assert.IsFalse(result.Map.accessors.Exists(a => a.member.Contains("Outer/Mode") || a.member.Contains("Outer/Op")));
            Assembly assembly = HotfixTestSupport.Load(definition);
            Assert.AreEqual(5, HotfixTestSupport.Call(assembly, "Outer", "UseHidden", HotfixTestSupport.Create(assembly, "Outer")));
        }

        [Test]
        public void ExplicitMarkButExcluded_Warns()
        {
            //== [Hotfixable] 을 직접 붙였는데 주입하지 못한 메서드(제네릭)는 경고와 보고서에 남깁니다.
            Assert.IsTrue(_result.Warnings.Exists(w => w.Contains("Excluded::Generic")), string.Join("\n", _result.Warnings));
            StringAssert.Contains("경고", HotfixInjectionReport.Build(new List<HotfixInjectionResult> { _result }, "b", null));
        }

        [Test]
        public void IlHash_FloatBitsAndStringBoundaries()
        {
            //== 실수는 비트 값으로(0.0 과 -0.0 은 다른 본문), 문자열은 길이 접두사로 적어 서로 다른 본문이 같은 해시가 되지 않게 합니다.
            ModuleDefinition module = ModuleDefinition.CreateModule("Hash", ModuleKind.Dll);
            Assert.AreNotEqual(HotfixIlHash.Compute(Body(module, OpCodes.Ldc_R4, 0f)), HotfixIlHash.Compute(Body(module, OpCodes.Ldc_R4, -0f)));
            Assert.AreNotEqual(HotfixIlHash.Compute(Body(module, OpCodes.Ldc_R8, 0.1)), HotfixIlHash.Compute(Body(module, OpCodes.Ldc_R8, 0.1 + 1e-17)));
            Assert.AreEqual(HotfixIlHash.Compute(Body(module, OpCodes.Ldc_R8, 0.5)), HotfixIlHash.Compute(Body(module, OpCodes.Ldc_R8, 0.5)));

            MethodDefinition joined = Body(module, OpCodes.Ldstr, "a\nldstr b");
            MethodDefinition split = Body(module, OpCodes.Ldstr, "a");
            split.Body.Instructions.Insert(1, Mono.Cecil.Cil.Instruction.Create(OpCodes.Ldstr, "b"));
            Assert.AreNotEqual(HotfixIlHash.Compute(joined), HotfixIlHash.Compute(split));
        }

        #endregion

        #region Tests - Build ID / Files

        [Test]
        public void InjectFiles_BuildIdEmbeddedMap_ReuseAndMismatch()
        {
            string folder = CopyFixture(out string path);
            try
            {
                List<string> directories = new List<string> { folder, System.IO.Path.GetDirectoryName(typeof(HotfixableAttribute).Assembly.Location) };
                HotfixInjector injector = new HotfixInjector(new HotfixInjectionOptions());
                List<HotfixInjectionResult> first = injector.InjectFiles(new[] { path }, directories, "fp-1", out string buildId);
                Assert.AreEqual(1, first.Count);
                Assert.IsFalse(first[0].Reused);
                Assert.AreEqual(32, buildId.Length, "어셈블리 하나면 그 ID");
                Assert.AreEqual(HotfixInjector.ComputeAssemblyBuildId("HotfixTestFixture", first[0].ContentHash, "fp-1"), buildId);
                Assert.AreEqual("fp-1", first[0].Map.fingerprint);
                Assert.IsTrue(HotfixInjector.IsInjectedFile(path));

                //== Bee 증분 빌드가 같은 DLL 을 다시 넘긴 경우: 다시 주입하지 않고 넣어 둔 기록을 씁니다.
                List<HotfixInjectionResult> again = injector.InjectFiles(new[] { path }, directories, "fp-1", out string againId);
                Assert.IsTrue(again[0].Reused);
                Assert.AreEqual(buildId, againId);
                Assert.AreEqual(first[0].Map.slots.Count, again[0].Map.slots.Count);

                //== 다른 조건(지문)의 빌드에 옛 주입 DLL 이 섞이면 멈춥니다.
                HotfixBuildMismatchException mismatch = Assert.Throws<HotfixBuildMismatchException>(() => injector.InjectFiles(new[] { path }, directories, "fp-2", out _));
                StringAssert.Contains("Clean Build", mismatch.Message);
            }
            finally
            {
                Cocoa.Lib.Patch.PatchFiles.TryDeleteDirectory(folder);
            }
        }

        [Test]
        public void InjectFiles_PristineStore_ReinjectsWhenFingerprintChanges()
        {
            string folder = CopyFixture(out string path);
            string pristine = System.IO.Path.Combine(folder, "pristine");
            try
            {
                List<string> directories = new List<string> { folder, System.IO.Path.GetDirectoryName(typeof(HotfixableAttribute).Assembly.Location) };
                HotfixInjector injector = new HotfixInjector(new HotfixInjectionOptions());
                byte[] original = System.IO.File.ReadAllBytes(path);
                injector.InjectFiles(new[] { path }, directories, "fp-1", out string first, pristine);

                //== Bee 가 지난 빌드의 주입된 DLL 을 다른 지문의 빌드에 넘긴 경우: 보관한 원본으로 되돌려 이번 지문으로 다시 주입합니다(Clean Build 불필요).
                List<HotfixInjectionResult> second = injector.InjectFiles(new[] { path }, directories, "fp-2", out string secondId, pristine);
                Assert.IsFalse(second[0].Reused);
                Assert.AreNotEqual(first, secondId);
                Assert.AreEqual(HotfixInjector.ComputeAssemblyBuildId("HotfixTestFixture", second[0].ContentHash, "fp-2"), secondId);

                //== 같은 지문으로 다시 넘기면 기록이 맞아 그대로 씁니다.
                Assert.IsTrue(injector.InjectFiles(new[] { path }, directories, "fp-2", out string third, pristine)[0].Reused);
                Assert.AreEqual(secondId, third);
                Assert.IsTrue(System.IO.Directory.GetFiles(pristine, "*.dll").Length >= 1);
                Assert.AreNotEqual(Convert.ToBase64String(original), Convert.ToBase64String(System.IO.File.ReadAllBytes(path)));
            }
            finally
            {
                Cocoa.Lib.Patch.PatchFiles.TryDeleteDirectory(folder);
            }
        }

        [Test]
        public void Fingerprint_UsesEnvironmentAndMvid_StableAfterInjection()
        {
            string folder = CopyFixture(out string path);
            try
            {
                string before = HotfixInjector.ComputeFingerprint("unity=6000.3;backend=Mono2x", new[] { path });
                Assert.AreNotEqual(before, HotfixInjector.ComputeFingerprint("unity=6000.3;backend=IL2CPP", new[] { path }), "빌드 조건이 다르면 다른 지문");

                new HotfixInjector(new HotfixInjectionOptions()).InjectFiles(new[] { path }, new[] { folder }, before, out _);
                Assert.AreEqual(before, HotfixInjector.ComputeFingerprint("unity=6000.3;backend=Mono2x", new[] { path }), "Cecil 이 MVID 를 보존해 주입 뒤에도 같은 지문");
            }
            finally
            {
                Cocoa.Lib.Patch.PatchFiles.TryDeleteDirectory(folder);
            }
        }

        [Test]
        public void LinkXml_PreserveModes()
        {
            List<HotfixInjectionResult> results = new List<HotfixInjectionResult> { _result };
            string generated = HotfixLinkXml.Build(results, HotfixPreserveMode.GeneratedOnly);
            StringAssert.Contains("fullname=\"" + HotfixNames.SlotsType + "\"", generated);
            StringAssert.Contains("HotfixTestFixture.Counter/" + HotfixNames.AccessType, generated);
            Assert.IsFalse(generated.Contains("fullname=\"HotfixTestFixture.Counter\""), "생성물만");
            StringAssert.Contains("fullname=\"" + HotfixNames.SlotsType + "/Sig_", generated, "생성 델리게이트도 이름으로 보존(HybridCLR 브리지)");

            string owners = HotfixLinkXml.Build(results, HotfixPreserveMode.OwnerTypes);
            StringAssert.Contains("fullname=\"HotfixTestFixture.Counter\"", owners);
            StringAssert.Contains("fullname=\"HotfixTestFixture.StaticCalc\"", owners);

            string all = HotfixLinkXml.Build(results, HotfixPreserveMode.All);
            StringAssert.Contains("preserve=\"all\"/>", all);
            Assert.AreEqual(1, HotfixLinkXml.CountPreservedEntries(all));
            Assert.IsTrue(HotfixLinkXml.CountPreservedEntries(owners) > HotfixLinkXml.CountPreservedEntries(generated));
            Assert.AreEqual("<linker>\n</linker>\n", HotfixLinkXml.Build(null, HotfixPreserveMode.All), "주입 없음도 빈 파일");
        }

        [Test]
        public void Report_ListsGeneratedCounts()
        {
            HotfixInjectionStats stats = _result.Stats;
            Assert.AreEqual(_result.Map.slots.Count, stats.Slots);
            Assert.IsTrue(stats.FuncActionTypes > 0 && stats.ValueTypeFuncActionTypes > 0 && stats.ValueTypeFuncActionTypes <= stats.FuncActionTypes);
            Assert.IsTrue(stats.SignatureTypes > 0, "인자 17 개·ref this 는 Sig_N");
            Assert.AreEqual(_result.Map.accessors.Count, stats.Accessors);
            Assert.IsTrue(stats.Forwarders > 0, "private 중첩 타입 Hidden 의 전달 메서드");
            Assert.IsTrue(stats.PreservedMembers > stats.Accessors);
            Assert.IsTrue(stats.AccessorsSkipped >= 2, "[NoHotfix]·금지 이름 필드");

            string report = HotfixInjectionReport.Build(new List<HotfixInjectionResult> { _result }, "id", "note");
            StringAssert.Contains("Func/Action " + stats.FuncActionTypes, report);
            StringAssert.Contains("Sig_N " + stats.SignatureTypes, report);
            StringAssert.Contains("전달 메서드 " + stats.Forwarders, report);
        }

        [Test]
        public void Archive_DeduplicatesStore_AndRestores()
        {
            string folder = CopyFixture(out string path);
            string builds = System.IO.Path.Combine(folder, "builds");
            string cache = System.IO.Path.Combine(folder, "cache");
            try
            {
                List<HotfixInjectionResult> results = new HotfixInjector(new HotfixInjectionOptions()).InjectFiles(new[] { path }, new[] { folder }, "fp", out string buildId);
                string first = HotfixBuildFolders.Archive(builds, new HotfixMap { buildId = buildId, fingerprint = "fp", development = true }, folder, results, true);
                int stored = System.IO.Directory.GetFiles(System.IO.Path.Combine(builds, HotfixBuildFolders.StoreFolder)).Length;
                Assert.IsTrue(stored >= 1);

                //== 같은 파일을 다른 빌드 ID 로 다시 보관해도 저장소 파일은 늘지 않습니다.
                string second = HotfixBuildFolders.Archive(builds, new HotfixMap { buildId = "a+b" }, folder, results, true);
                Assert.IsTrue(System.IO.Path.GetFileName(second).StartsWith("b-", StringComparison.Ordinal), "결합 ID 는 해시 폴더 이름");
                Assert.AreEqual(stored, System.IO.Directory.GetFiles(System.IO.Path.Combine(builds, HotfixBuildFolders.StoreFolder)).Length);

                string restored = HotfixBuildFolders.GetAssembliesDirectory(first, System.IO.Path.Combine(builds, HotfixBuildFolders.StoreFolder), cache);
                string copy = System.IO.Path.Combine(restored, "HotfixTestFixture.dll");
                Assert.AreEqual(Convert.ToBase64String(System.IO.File.ReadAllBytes(path)), Convert.ToBase64String(System.IO.File.ReadAllBytes(copy)), "저장소에서 같은 바이트로 복원");
                Assert.IsTrue(HotfixBuildFolders.ReadMap(first).development);
                Assert.AreEqual(buildId, HotfixBuildFolders.ReadMap(first).buildId);
            }
            finally
            {
                Cocoa.Lib.Patch.PatchFiles.TryDeleteDirectory(folder);
            }
        }

        #endregion

        #region Private Helpers

        private static MethodDefinition Body(ModuleDefinition module, OpCode code, object operand)
        {
            MethodDefinition method = new MethodDefinition("M", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
            Mono.Cecil.Cil.ILProcessor il = method.Body.GetILProcessor();
            if (operand is float single)
            {
                il.Emit(code, single);
            }
            else if (operand is double real)
            {
                il.Emit(code, real);
            }
            else
            {
                il.Emit(code, (string)operand);
            }

            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ret);
            return method;
        }

        private static List<HotfixMapAccessor> Accessors(HotfixAccessorScope scope)
        {
            return new HotfixInjector(new HotfixInjectionOptions { AccessorScope = scope }).Inject(HotfixTestSupport.ReadFixture()).Map.accessors;
        }

        //== 픽스처를 임시 폴더에 복사합니다(파일에 직접 주입하는 테스트용).
        private static string CopyFixture(out string path)
        {
            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cocoalib-hotfix-files-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(folder);
            path = System.IO.Path.Combine(folder, "HotfixTestFixture.dll");
            System.IO.File.Copy(HotfixTestSupport.FixturePath, path);
            return folder;
        }

        private static object[] Range17()
        {
            object[] args = new object[17];
            for (int i = 0; i < 17; i++)
            {
                args[i] = i + 1;
            }

            return args;
        }

        private static string Find(Dictionary<string, string> reasons, string fragment)
        {
            foreach (KeyValuePair<string, string> pair in reasons)
            {
                if (pair.Key.Contains(fragment))
                {
                    return pair.Value;
                }
            }

            return null;
        }

        private static MethodDefinition FindMethod(AssemblyDefinition assembly, string fullName)
        {
            foreach (TypeDefinition type in HotfixTargetSelector.AllTypes(assembly.MainModule))
            {
                for (int i = 0; i < type.Methods.Count; i++)
                {
                    if (type.Methods[i].FullName == fullName)
                    {
                        return type.Methods[i];
                    }
                }
            }

            throw new InvalidOperationException(fullName);
        }

        #endregion
    }
}
