using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.Hotfix;

using FieldAttributes = Mono.Cecil.FieldAttributes;
using MethodAttributes = Mono.Cecil.MethodAttributes;
using ParameterAttributes = Mono.Cecil.ParameterAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 패치 재작성기: private 접근을 통로로 바꾸기, Apply 생성과 빌드 ID 대조, 시그니처 변경·금지 호출·필드 추가·통로 없는 멤버·상한 거부를 확인합니다.
    /// </summary>
    /// <remarks>
    /// 패치 DLL 은 C# 컴파일러 없이 Cecil 로 직접 만듭니다(publicize 한 참조로 컴파일한 결과와 같은 IL: private 멤버를 그대로 가리킴). 그래서 Unity 와 상관없이 같은 테스트가 돕니다.
    /// </remarks>
    public sealed class HotfixPatchRewriterTests
    {
        #region Nested Types

        private sealed class PatchBuilder
        {
            private readonly AssemblyDefinition _base;
            public readonly AssemblyDefinition Assembly;
            public readonly ModuleDefinition Module;
            public readonly TypeDefinition Fixes;

            public PatchBuilder(AssemblyDefinition baseDefinition)
            {
                _base = baseDefinition;
                Assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("TestPatch", new Version(1, 0, 0, 0)), "TestPatch.dll", ModuleKind.Dll);
                Module = Assembly.MainModule;
                Fixes = new TypeDefinition("Fixes", "Patches", TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class, Module.TypeSystem.Object);
                Module.Types.Add(Fixes);
            }

            public TypeDefinition BaseType(string name)
            {
                return _base.MainModule.GetType("HotfixTestFixture." + name);
            }

            public TypeReference Type(string name)
            {
                return Module.ImportReference(BaseType(name));
            }

            public FieldReference Field(string type, string name)
            {
                TypeDefinition definition = BaseType(type);
                foreach (FieldDefinition field in definition.Fields)
                {
                    if (field.Name == name)
                    {
                        return Module.ImportReference(field);
                    }
                }

                throw new InvalidOperationException(name);
            }

            public MethodReference Method(string type, string name)
            {
                TypeDefinition definition = BaseType(type);
                foreach (MethodDefinition method in definition.Methods)
                {
                    if (method.Name == name)
                    {
                        return Module.ImportReference(method);
                    }
                }

                throw new InvalidOperationException(name);
            }

            public MethodDefinition AddPatch(string targetType, string targetMethod, TypeReference returnType, params TypeReference[] parameters)
            {
                MethodDefinition method = new MethodDefinition(targetMethod + "Patch", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, returnType);
                for (int i = 0; i < parameters.Length; i++)
                {
                    method.Parameters.Add(new ParameterDefinition("p" + i, ParameterAttributes.None, parameters[i]));
                }

                MethodReference ctor = Module.ImportReference(typeof(HotfixPatchAttribute).GetConstructor(new[] { typeof(Type), typeof(string) }));
                CustomAttribute attribute = new CustomAttribute(ctor);
                attribute.ConstructorArguments.Add(new CustomAttributeArgument(Module.ImportReference(typeof(Type)), Type(targetType)));
                attribute.ConstructorArguments.Add(new CustomAttributeArgument(Module.TypeSystem.String, targetMethod));
                method.CustomAttributes.Add(attribute);
                Fixes.Methods.Add(method);
                return method;
            }
        }

        #endregion

        #region Fields

        private string _name;
        private AssemblyDefinition _base;
        private HotfixInjectionResult _result;
        private Assembly _runtime;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _name = HotfixTestSupport.NewName();
            _base = HotfixTestSupport.BuildInjected(new HotfixInjectionOptions { AccessorScope = HotfixAccessorScope.FieldsAndMethods }, _name, "test-build", out _result);
            _runtime = HotfixTestSupport.Load(_base);
        }

        #endregion

        #region Tests - Success

        [Test]
        public void Rewrite_PrivateFieldsAndMethod_GoThroughAccessors()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            TypeSystem types = builder.Module.TypeSystem;

            //== Increment(Counter self, int by) { self._count = self._count + by * 10; s_total += 1; return self.Secret(by); }
            MethodDefinition patch = builder.AddPatch("Counter", "Increment", types.Int32, builder.Type("Counter"), types.Int32);
            ILProcessor il = patch.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, builder.Field("Counter", "_count"));
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)10);
            il.Emit(OpCodes.Mul);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stfld, builder.Field("Counter", "_count"));
            il.Emit(OpCodes.Ldsfld, builder.Field("Counter", "s_total"));
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stsfld, builder.Field("Counter", "s_total"));
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, builder.Method("Counter", "Secret"));
            il.Emit(OpCodes.Ret);

            //== VecSum(ref Vec self) => self._y * 100
            MethodDefinition vec = builder.AddPatch("Vec", "Sum", types.Int32, new ByReferenceType(builder.Type("Vec")));
            il = vec.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, builder.Field("Vec", "_y"));
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)100);
            il.Emit(OpCodes.Mul);
            il.Emit(OpCodes.Ret);

            //== UseHidden(Outer self) => new Hidden().Get() + 1   (private 중첩 타입의 생성자와 public 메서드)
            TypeDefinition hidden = FindNested(builder.BaseType("Outer"), "Hidden");
            MethodDefinition outer = builder.AddPatch("Outer", "UseHidden", types.Int32, builder.Type("Outer"));
            il = outer.Body.GetILProcessor();
            il.Emit(OpCodes.Newobj, builder.Module.ImportReference(FindMethod(hidden, ".ctor")));
            il.Emit(OpCodes.Callvirt, builder.Module.ImportReference(FindMethod(hidden, "Get")));
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);

            HotfixPatchRewriteResult rewrite = Rewrite(builder, null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            Assert.AreEqual(3, rewrite.Patched.Count);
            Assert.AreEqual(HotfixNames.PatchAssemblyName, builder.Assembly.Name.Name);

            Assembly patchAssembly = Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly));
            Assert.AreEqual(3, HotfixRuntime.InvokeEntry(patchAssembly));

            object counter = HotfixTestSupport.Create(_runtime, "Counter");
            int totalBefore = (int)HotfixTestSupport.GetType(_runtime, "Counter").GetProperty("Total").GetValue(null);
            Assert.AreEqual(42, HotfixTestSupport.Call(_runtime, "Counter", "Increment", counter, 2), "private 메서드 Secret(2)");
            Assert.AreEqual(20, HotfixTestSupport.GetType(_runtime, "Counter").GetProperty("Count").GetValue(counter), "private 필드 읽기·쓰기");
            Assert.AreEqual(totalBefore + 1, HotfixTestSupport.GetType(_runtime, "Counter").GetProperty("Total").GetValue(null), "private 정적 필드");

            Assert.AreEqual(300, HotfixTestSupport.Call(_runtime, "Vec", "Sum", HotfixTestSupport.Create(_runtime, "Vec", 2, 3)), "구조체 ref self 의 private 필드");
            Assert.AreEqual(6, HotfixTestSupport.Call(_runtime, "Outer", "UseHidden", HotfixTestSupport.Create(_runtime, "Outer")), "private 중첩 타입");
        }

        [Test]
        public void Rewrite_OtherBuild_ApplyReturnsMinusOne_AndAssignsNothing()
        {
            //== 같은 이름이지만 빌드 ID 가 다른 사본을 실행 중 어셈블리로 둡니다.
            string name = HotfixTestSupport.NewName();
            AssemblyDefinition expected = HotfixTestSupport.BuildInjected(new HotfixInjectionOptions(), name, "build-a", out HotfixInjectionResult result);
            AssemblyDefinition actual = HotfixTestSupport.BuildInjected(new HotfixInjectionOptions(), name, "build-b", out _);
            Assembly runtime = HotfixTestSupport.Load(actual);

            PatchBuilder builder = new PatchBuilder(expected);
            MethodDefinition add = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            ILProcessor il = add.Body.GetILProcessor();
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);

            HotfixPatchRewriteResult rewrite = HotfixPatchRewriter.Rewrite(builder.Assembly, new[] { expected }, MapOf(result), null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            Assert.AreEqual(-1, HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly))));
            Assert.AreEqual(5, HotfixTestSupport.Call(runtime, "StaticCalc", "Add", null, 2, 3), "대입하지 않음");
        }

        [Test]
        public void Rewrite_PrivateWritesInsideShortBranch_StayCorrect()
        {
            //== Increment(Counter self, int by) { if (by != 0) { self._count++ ×8 } return self._count; } 를 짧은 분기(brfalse.s)로 만듭니다.
            //== 쓰기마다 통로 호출·임시 변수가 끼어 본문이 127 바이트를 넘게 늘어나므로, 짧은 분기를 넓히지 않으면 잘못된 곳으로 뜁니다.
            PatchBuilder builder = new PatchBuilder(_base);
            TypeSystem types = builder.Module.TypeSystem;
            MethodDefinition patch = builder.AddPatch("Counter", "Increment", types.Int32, builder.Type("Counter"), types.Int32);
            ILProcessor il = patch.Body.GetILProcessor();
            FieldReference count = builder.Field("Counter", "_count");
            Instruction end = il.Create(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Brfalse_S, end);
            for (int i = 0; i < 8; i++)
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, count);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stfld, count);
            }

            il.Append(end);
            il.Emit(OpCodes.Ldfld, count);
            il.Emit(OpCodes.Ret);

            HotfixPatchRewriteResult rewrite = Rewrite(builder, null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            Assert.AreEqual(Code.Brfalse, patch.Body.Instructions[1].OpCode.Code, "범위를 넘는 분기는 긴 형식으로 남음");
            Assert.AreEqual(1, HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly))), "슬롯 1 개 대입");

            object counter = HotfixTestSupport.Create(_runtime, "Counter");
            Assert.AreEqual(0, HotfixTestSupport.Call(_runtime, "Counter", "Increment", counter, 0), "분기를 건너뜀");
            Assert.AreEqual(8, HotfixTestSupport.Call(_runtime, "Counter", "Increment", counter, 1), "쓰기 8 번");
            Assert.AreEqual(16, HotfixTestSupport.Call(_runtime, "Counter", "Increment", counter, 5));
        }

        [Test]
        public void Rewrite_Typeof_Allowed()
        {
            //== typeof(Counter) 는 ldtoken + Type.GetTypeFromHandle 입니다. 리플렉션 금지(GetType 접두사)에 걸리면 안 됩니다.
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition add = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            ILProcessor il = add.Body.GetILProcessor();
            il.Emit(OpCodes.Ldtoken, builder.Type("Counter"));
            il.Emit(OpCodes.Call, builder.Module.ImportReference(typeof(Type).GetMethod("GetTypeFromHandle")));
            il.Emit(OpCodes.Callvirt, builder.Module.ImportReference(typeof(Type).GetProperty("Name").GetGetMethod()));
            il.Emit(OpCodes.Callvirt, builder.Module.ImportReference(typeof(string).GetProperty("Length").GetGetMethod()));
            il.Emit(OpCodes.Ret);
            HotfixPatchRewriteResult rewrite = Rewrite(builder, null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly)));
            Assert.AreEqual(7, HotfixTestSupport.Call(_runtime, "StaticCalc", "Add", null, 2, 3), "\"Counter\".Length");
        }

        [Test]
        public void Rewrite_PrivateStructConstructorIntoLocalAndSelf_StoresResult()
        {
            //== Sum(ref Vec self) { Vec tmp = new Vec(3, true); self = new Vec(5, false); return tmp.X + self.X; }
            //== 컴파일러는 지역 변수·ref self 에 바로 만드는 private 생성자를 "주소; 인자; call .ctor" 로 냅니다. 통로(N_)는 새 값을 돌려주므로 stobj 로 그 주소에 써야 합니다.
            PatchBuilder builder = new PatchBuilder(_base);
            TypeSystem types = builder.Module.TypeSystem;
            MethodDefinition patch = builder.AddPatch("Vec", "Sum", types.Int32, new ByReferenceType(builder.Type("Vec")));
            VariableDefinition tmp = new VariableDefinition(builder.Type("Vec"));
            patch.Body.Variables.Add(tmp);
            MethodReference privateCtor = PrivateVecCtor(builder);
            ILProcessor il = patch.Body.GetILProcessor();
            il.Emit(OpCodes.Ldloca, tmp);
            il.Emit(OpCodes.Ldc_I4_3);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Call, privateCtor);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_5);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, privateCtor);
            il.Emit(OpCodes.Ldloca, tmp);
            il.Emit(OpCodes.Ldfld, builder.Field("Vec", "X"));
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, builder.Field("Vec", "X"));
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);

            HotfixPatchRewriteResult rewrite = Rewrite(builder, null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            Assert.AreEqual(0, HotfixPatchRewriter.Inspect(builder.Assembly, null, new[] { _base }).Count);
            Assert.AreEqual(1, HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly))));
            object vec = HotfixTestSupport.Create(_runtime, "Vec", 2, 3);
            Assert.AreEqual(11, HotfixTestSupport.Call(_runtime, "Vec", "Sum", vec), "tmp.X(6) + self.X(5) — 잘못된 IL 이면 InvalidProgramException");
            Assert.AreEqual(5, HotfixTestSupport.GetType(_runtime, "Vec").GetProperty("Y").GetValue(vec), "self 에 쓴 새 값");
        }

        [Test]
        public void Rewrite_StructFieldWriteOfComputedValue_AndDupIncrement()
        {
            //== Scale(ref Vec self, int k) { self._y = k * 10; self._y += 1; } — stfld 앞 명령어는 값 계산(mul)이고, += 는 ldarg; dup; ldfld 입니다.
            PatchBuilder builder = new PatchBuilder(_base);
            TypeSystem types = builder.Module.TypeSystem;
            MethodDefinition patch = builder.AddPatch("Vec", "Scale", types.Void, new ByReferenceType(builder.Type("Vec")), types.Int32);
            FieldReference y = builder.Field("Vec", "_y");
            ILProcessor il = patch.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)10);
            il.Emit(OpCodes.Mul);
            il.Emit(OpCodes.Stfld, y);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldfld, y);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stfld, y);
            il.Emit(OpCodes.Ret);

            HotfixPatchRewriteResult rewrite = Rewrite(builder, null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly)));
            object vec = HotfixTestSupport.Create(_runtime, "Vec", 2, 3);
            HotfixTestSupport.Call(_runtime, "Vec", "Scale", vec, 4);
            Assert.AreEqual(41, HotfixTestSupport.GetType(_runtime, "Vec").GetProperty("Y").GetValue(vec));
        }

        [Test]
        public void Rewrite_PrivateInstanceCallOnNull_KeepsNullCheck()
        {
            //== Increment(Counter self, int by) => ((Counter)null).Secret(by) — C# 는 callvirt 로 컴파일해 null 이면 NullReferenceException. 통로로 바꿔도 같아야 합니다.
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition patch = builder.AddPatch("Counter", "Increment", builder.Module.TypeSystem.Int32, builder.Type("Counter"), builder.Module.TypeSystem.Int32);
            ILProcessor il = patch.Body.GetILProcessor();
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, builder.Method("Counter", "Secret"));
            il.Emit(OpCodes.Ret);
            Assert.IsTrue(Rewrite(builder, null).Success);
            HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly)));
            TargetInvocationException error = Assert.Throws<TargetInvocationException>(() => HotfixTestSupport.Call(_runtime, "Counter", "Increment", HotfixTestSupport.Create(_runtime, "Counter"), 1));
            Assert.IsTrue(error.InnerException is NullReferenceException, error.InnerException?.ToString());
        }

        [Test]
        public void Rewrite_ReadonlyPrimitiveFieldAddress_UsesGetterCopy()
        {
            //== Twice(WholeClass self) => self._seed.GetHashCode() + 100 — readonly 필드의 멤버 호출은 ldflda 로 컴파일됩니다(기본 타입·readonly struct 는 방어 복사 없음).
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition twice = builder.AddPatch("WholeClass", "Twice", builder.Module.TypeSystem.Int32, builder.Type("WholeClass"));
            ILProcessor il = twice.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldflda, builder.Field("WholeClass", "_seed"));
            il.Emit(OpCodes.Call, builder.Module.ImportReference(typeof(int).GetMethod("GetHashCode", Type.EmptyTypes)));
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)100);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);
            HotfixPatchRewriteResult rewrite = Rewrite(builder, null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly)));
            Assert.AreEqual(104, HotfixTestSupport.Call(_runtime, "WholeClass", "Twice", HotfixTestSupport.Create(_runtime, "WholeClass", 4)));
        }

        [Test]
        public void Rewrite_OriginalCopyCall_GoesThroughAccessor()
        {
            //== 원본 복사본(Foo__orig)은 통로 범위가 None 이어도 통로가 생기고, 패치의 self.Increment__orig(by) 가 그 통로로 바뀝니다.
            string name = HotfixTestSupport.NewName();
            AssemblyDefinition baseDefinition = HotfixTestSupport.BuildInjected(new HotfixInjectionOptions { GenerateOriginalCopy = true, AccessorScope = HotfixAccessorScope.None }, name, "orig-build", out HotfixInjectionResult result);
            Assert.IsTrue(result.Map.accessors.Exists(a => a.member.Contains("Increment" + HotfixNames.OriginalSuffix)), "원본 복사본 통로");
            Assembly runtime = HotfixTestSupport.Load(baseDefinition);

            PatchBuilder builder = new PatchBuilder(baseDefinition);
            MethodDefinition patch = builder.AddPatch("Counter", "Increment", builder.Module.TypeSystem.Int32, builder.Type("Counter"), builder.Module.TypeSystem.Int32);
            ILProcessor il = patch.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, builder.Method("Counter", "Increment" + HotfixNames.OriginalSuffix));
            il.Emit(OpCodes.Ldc_I4, 1000);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);

            HotfixPatchRewriteResult rewrite = HotfixPatchRewriter.Rewrite(builder.Assembly, new[] { baseDefinition }, MapOf(result), null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            Assert.AreEqual(1, HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly))));
            object counter = HotfixTestSupport.Create(runtime, "Counter");
            Assert.AreEqual(1003, HotfixTestSupport.Call(runtime, "Counter", "Increment", counter, 3), "원래 동작(3) + 1000");
            Assert.AreEqual(3, HotfixTestSupport.GetType(runtime, "Counter").GetProperty("Count").GetValue(counter));
        }

        [Test]
        public void Rewrite_GenericTypeMembersWithT_FoundInBase()
        {
            //== 컴파일러가 낸 참조는 T 를 위치(!0, 메서드 것은 !!0)로 적고, 기준 빌드의 정의는 이름(T)으로 적습니다. 둘을 같은 메서드로 찾아야 합니다.
            PatchBuilder builder = new PatchBuilder(_base);
            TypeSystem types = builder.Module.TypeSystem;
            GenericInstanceType holder = new GenericInstanceType(builder.Type("Holder`1"));
            holder.GenericArguments.Add(types.Int32);
            GenericParameter typeT = holder.ElementType.GenericParameters[0];

            MethodReference set = new MethodReference("Set", types.Void, holder) { HasThis = false };
            set.Parameters.Add(new ParameterDefinition(typeT));
            MethodReference instance = new MethodReference("get_Instance", typeT, holder) { HasThis = false };
            MethodReference echo = new MethodReference("Echo", types.Void, holder) { HasThis = false };
            echo.GenericParameters.Add(new GenericParameter("U", echo));
            echo.ReturnType = echo.GenericParameters[0];
            echo.Parameters.Add(new ParameterDefinition(typeT));
            echo.Parameters.Add(new ParameterDefinition(echo.GenericParameters[0]));
            GenericInstanceMethod echoInt = new GenericInstanceMethod(echo);
            echoInt.GenericArguments.Add(types.Int32);

            MethodDefinition patch = builder.AddPatch("Counter", "Increment", types.Int32, builder.Type("Counter"), types.Int32);
            ILProcessor il = patch.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, set);
            il.Emit(OpCodes.Call, instance);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, echoInt);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 1000);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);

            //== 디스크에 쓰고 다시 읽어 컴파일러 출력과 같은 MemberRef 서명(!0, !!0)으로 만듭니다.
            AssemblyDefinition reread = AssemblyDefinition.ReadAssembly(new MemoryStream(HotfixTestSupport.ToBytes(builder.Assembly)));
            MethodDefinition rereadPatch = reread.MainModule.GetType(builder.Fixes.FullName).Methods[0];
            Assert.AreEqual("!0", ((MethodReference)rereadPatch.Body.Instructions[2].Operand).ReturnType.FullName, "참조 서명은 위치 표기");

            HotfixPatchRewriteResult result = HotfixPatchRewriter.Rewrite(reread, new[] { _base }, MapOf(_result), null);
            Assert.IsTrue(result.Success, result.ToString());
            Assert.AreEqual(0, HotfixPatchRewriter.Inspect(reread, null, new[] { _base }).Count, "Inspect 도 통과");
            Assert.AreEqual(1, HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(reread))));
            object counter = HotfixTestSupport.Create(_runtime, "Counter");
            Assert.AreEqual(1010, HotfixTestSupport.Call(_runtime, "Counter", "Increment", counter, 5), "Instance(5) + Echo(5) + 1000");
        }

        [Test]
        public void SignatureName_NormalizesGenericParameters()
        {
            ModuleDefinition module = ModuleDefinition.CreateModule("Sig", ModuleKind.Dll);
            TypeDefinition owner = new TypeDefinition("N", "Box`2", TypeAttributes.Public, module.TypeSystem.Object);
            owner.GenericParameters.Add(new GenericParameter("K", owner));
            owner.GenericParameters.Add(new GenericParameter("T", owner));
            MethodDefinition method = new MethodDefinition("M", MethodAttributes.Public, module.TypeSystem.Void);
            method.GenericParameters.Add(new GenericParameter("A", method));
            method.GenericParameters.Add(new GenericParameter("B", method));
            owner.Methods.Add(method);
            Assert.AreEqual("!1", HotfixPatchRewriter.SignatureName(owner.GenericParameters[1]));
            Assert.AreEqual("!1[]", HotfixPatchRewriter.SignatureName(new ArrayType(owner.GenericParameters[1])));
            Assert.AreEqual("!0[,]", HotfixPatchRewriter.SignatureName(new ArrayType(owner.GenericParameters[0], 2)));
            Assert.AreEqual("!!0&", HotfixPatchRewriter.SignatureName(new ByReferenceType(method.GenericParameters[0])));
            GenericInstanceType list = new GenericInstanceType(module.ImportReference(typeof(List<>)));
            list.GenericArguments.Add(method.GenericParameters[1]);
            Assert.AreEqual("System.Collections.Generic.List`1<!!1>", HotfixPatchRewriter.SignatureName(list));
            Assert.AreEqual("System.Int32", HotfixPatchRewriter.SignatureName(module.TypeSystem.Int32));
        }

        [Test]
        public void Inspect_EntrySlotSignatureMismatch_Rejected()
        {
            //== 진입 메서드가 슬롯에 시그니처가 다른 패치 메서드를 대입하면(손으로 바꾼 DLL) 서명 직전 검사에서 거부합니다.
            PatchBuilder builder = new PatchBuilder(_base);
            TypeSystem types = builder.Module.TypeSystem;
            Return0(builder.AddPatch("StaticCalc", "Add", types.Int32, types.Int32, types.Int32));
            Return0(builder.AddPatch("WholeClass", "Twice", types.Int32, builder.Type("WholeClass")));
            Assert.IsTrue(Rewrite(builder, null).Success);
            Assert.AreEqual(0, HotfixPatchRewriter.Inspect(builder.Assembly, null, new[] { _base }).Count);

            MethodDefinition apply = builder.Module.GetType(HotfixNames.PatchEntryType).Methods[0];
            List<Instruction> ldftns = new List<Instruction>();
            foreach (Instruction instruction in apply.Body.Instructions)
            {
                if (instruction.OpCode.Code == Code.Ldftn)
                {
                    ldftns.Add(instruction);
                }
            }

            Assert.AreEqual(2, ldftns.Count);
            object first = ldftns[0].Operand;
            ldftns[0].Operand = ldftns[1].Operand;
            ldftns[1].Operand = first;
            StringAssert.Contains("슬롯 델리게이트", string.Join("\n", HotfixPatchRewriter.Inspect(builder.Assembly, null, new[] { _base })));
        }

        #endregion

        #region Tests - Rejections

        [Test]
        public void Rewrite_SignatureChange_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition add = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int64);
            Return0(add);
            AssertFails(Rewrite(builder, null), "시그니처");
        }

        [Test]
        public void Rewrite_MissingSelf_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition increment = builder.AddPatch("Counter", "Increment", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            Return0(increment);
            AssertFails(Rewrite(builder, null), "시그니처");
        }

        [Test]
        public void Rewrite_ForbiddenCall_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition add = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            ILProcessor il = add.Body.GetILProcessor();
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Call, builder.Module.ImportReference(typeof(Assembly).GetMethod("Load", new[] { typeof(byte[]) })));
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            AssertFails(Rewrite(builder, null), "금지 호출");
        }

        [Test]
        public void Rewrite_PatchTypeFields_Allowed()
        {
            //== 패치 타입의 정적 필드와, 패치 안에서 정의한 보조 구조체의 필드는 허용합니다(List<패치 안 구조체> 같은 코드를 쓸 수 있게).
            PatchBuilder builder = new PatchBuilder(_base);
            Return0(builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32));
            builder.Fixes.Fields.Add(new FieldDefinition("state", FieldAttributes.Private | FieldAttributes.Static, builder.Module.TypeSystem.Int32));
            TypeDefinition record = new TypeDefinition("Fixes", "HitRecord", TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.SequentialLayout,
                builder.Module.ImportReference(typeof(ValueType)));
            record.Fields.Add(new FieldDefinition("Damage", FieldAttributes.Public, builder.Module.TypeSystem.Int32));
            builder.Module.Types.Add(record);
            HotfixPatchRewriteResult result = Rewrite(builder, null);
            Assert.IsTrue(result.Success, result.ToString());
        }

        [Test]
        public void Rewrite_NotInjectedTarget_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition patch = builder.AddPatch("StaticCalc", "NotMarked", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            Return0(patch);
            AssertFails(Rewrite(builder, null), "주입되지 않았습니다");
        }

        [Test]
        public void Rewrite_PrivateMemberWithoutAccessor_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition add = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            ILProcessor il = add.Body.GetILProcessor();
            il.Emit(OpCodes.Newobj, builder.Method("Plain", ".ctor"));
            il.Emit(OpCodes.Ldfld, builder.Field("Plain", "_hidden"));
            il.Emit(OpCodes.Ret);
            AssertFails(Rewrite(builder, null), "통로가 없습니다");
        }

        [Test]
        public void Rewrite_TooManyPatches_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            Return0(builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32));
            Return0(builder.AddPatch("Flow", "TryFinally", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32));
            AssertFails(Rewrite(builder, new HotfixPatchRewriteOptions { MaxPatchMethods = 1 }), "상한");
        }

        [Test]
        public void Rewrite_DuplicateTarget_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            Return0(builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32));
            MethodDefinition second = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            second.Name = "AddAgain";
            Return0(second);
            AssertFails(Rewrite(builder, null), "둘 이상");
        }

        [Test]
        public void Rewrite_ReflectionBypasses_Rejected()
        {
            //== Expression 트리, typeof(X).Assembly, Delegate.Method, MethodBase 를 돌려주는 호출(Exception.TargetSite)은 모두 리플렉션 우회입니다.
            AssertForbidden(typeof(System.Linq.Expressions.Expression).GetMethod("Constant", new[] { typeof(object) }), "System.Linq.Expressions.");
            AssertForbidden(typeof(Type).GetProperty("Assembly").GetGetMethod(), "System.Type::get_Assembly");
            AssertForbidden(typeof(Delegate).GetProperty("Method").GetGetMethod(), "System.Delegate::get_Method");
            AssertForbidden(typeof(Type).GetMethod("GetType", new[] { typeof(string) }), "System.Type::GetType");
            AssertForbidden(typeof(Exception).GetProperty("TargetSite").GetGetMethod(), "System.Reflection");
        }

        [Test]
        public void Rewrite_VolatilePrivateField_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition patch = builder.AddPatch("Counter", "Increment", builder.Module.TypeSystem.Int32, builder.Type("Counter"), builder.Module.TypeSystem.Int32);
            ILProcessor il = patch.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Volatile);
            il.Emit(OpCodes.Ldfld, builder.Field("Counter", "_flag"));
            il.Emit(OpCodes.Ret);
            AssertFails(Rewrite(builder, null), "volatile");
        }

        [Test]
        public void Rewrite_ReadonlyField_ReadThroughGetter_WriteRejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition twice = builder.AddPatch("WholeClass", "Twice", builder.Module.TypeSystem.Int32, builder.Type("WholeClass"));
            ILProcessor il = twice.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, builder.Field("WholeClass", "_seed"));
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)100);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);
            HotfixPatchRewriteResult rewrite = Rewrite(builder, null);
            Assert.IsTrue(rewrite.Success, rewrite.ToString());
            HotfixRuntime.InvokeEntry(Assembly.Load(HotfixTestSupport.ToBytes(builder.Assembly)));
            Assert.AreEqual(104, HotfixTestSupport.Call(_runtime, "WholeClass", "Twice", HotfixTestSupport.Create(_runtime, "WholeClass", 4)));

            PatchBuilder writer = new PatchBuilder(_base);
            MethodDefinition write = writer.AddPatch("WholeClass", "Twice", writer.Module.TypeSystem.Int32, writer.Type("WholeClass"));
            il = write.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Stfld, writer.Field("WholeClass", "_seed"));
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            AssertFails(Rewrite(writer, null), "readonly");
        }

        [Test]
        public void Rewrite_WriteToSlotField_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition add = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            TypeDefinition slots = _base.MainModule.GetType(HotfixNames.SlotsType);
            ILProcessor il = add.Body.GetILProcessor();
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Stsfld, builder.Module.ImportReference(slots.Fields[0]));
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            AssertFails(Rewrite(builder, null), "슬롯·통로 필드");
        }

        [Test]
        public void Rewrite_DeniedNameCallTarget_Rejected()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition add = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            ILProcessor il = add.Body.GetILProcessor();
            il.Emit(OpCodes.Newobj, builder.Method("PaymentService", ".ctor"));
            il.Emit(OpCodes.Call, builder.Method("PaymentService", "Charge"));
            il.Emit(OpCodes.Ret);
            HotfixPatchRewriteOptions options = new HotfixPatchRewriteOptions();
            options.DeniedNamePatterns.Add("Payment");
            AssertFails(Rewrite(builder, options), "금지 이름");
        }

        [Test]
        public void CheckInstruction_NativeTargets_ByAssembly()
        {
            ModuleDefinition patch = ModuleDefinition.CreateModule("P", ModuleKind.Dll);
            ModuleDefinition vendorModule = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Vendor", new Version(1, 0)), "Vendor", ModuleKind.Dll).MainModule;
            ModuleDefinition engineModule = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("UnityEngine.CoreModule", new Version(1, 0)), "UnityEngine.CoreModule", ModuleKind.Dll).MainModule;

            TypeDefinition vendor = new TypeDefinition("Vendor.Native", "Bridge", TypeAttributes.Public | TypeAttributes.Class, vendorModule.TypeSystem.Object);
            TypeDefinition spoof = new TypeDefinition("UnityEngine", "Mathf", TypeAttributes.Public | TypeAttributes.Class, vendorModule.TypeSystem.Object);
            TypeDefinition engine = new TypeDefinition("UnityEngine", "Mathf", TypeAttributes.Public | TypeAttributes.Class, engineModule.TypeSystem.Object);
            vendorModule.Types.Add(vendor);
            vendorModule.Types.Add(spoof);
            engineModule.Types.Add(engine);

            MethodDefinition pinvoke = new MethodDefinition("Call", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.PInvokeImpl, vendorModule.TypeSystem.Void);
            MethodDefinition vendorCall = new MethodDefinition("Fast", MethodAttributes.Public | MethodAttributes.Static, vendorModule.TypeSystem.Void) { ImplAttributes = Mono.Cecil.MethodImplAttributes.InternalCall };
            MethodDefinition spoofCall = new MethodDefinition("Sqrt", MethodAttributes.Public | MethodAttributes.Static, vendorModule.TypeSystem.Void) { ImplAttributes = Mono.Cecil.MethodImplAttributes.InternalCall };
            MethodDefinition engineCall = new MethodDefinition("Sqrt", MethodAttributes.Public | MethodAttributes.Static, engineModule.TypeSystem.Void) { ImplAttributes = Mono.Cecil.MethodImplAttributes.InternalCall };
            vendor.Methods.Add(pinvoke);
            vendor.Methods.Add(vendorCall);
            spoof.Methods.Add(spoofCall);
            engine.Methods.Add(engineCall);

            HotfixPatchRewriteOptions options = new HotfixPatchRewriteOptions();
            StringAssert.Contains("P/Invoke", HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Call, pinvoke), patch, options));
            StringAssert.Contains("InternalCall", HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Call, vendorCall), patch, options));
            StringAssert.Contains("InternalCall", HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Call, spoofCall), patch, options), "네임스페이스만 UnityEngine 인 위장");
            Assert.IsNull(HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Call, engineCall), patch, options), "엔진 어셈블리의 InternalCall 은 일반 API");
            StringAssert.Contains("calli", HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Calli, new CallSite(vendorModule.TypeSystem.Void)), patch, options));
            StringAssert.Contains("localloc", HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Localloc), patch, options));

            //== 찾을 수 없는 대상(참조 어셈블리 없음)은 닫힌 쪽으로 거부합니다.
            TypeReference missingType = new TypeReference("Ghost", "Type", patch, new AssemblyNameReference("GhostAssembly", new Version(1, 0)));
            MethodReference missing = new MethodReference("Run", patch.TypeSystem.Void, missingType);
            StringAssert.Contains("찾지 못했습니다", HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Call, missing), patch, options));
        }

        [Test]
        public void CheckInstruction_SerializationUnityStringCallsAndRelaxedRules()
        {
            ModuleDefinition patch = ModuleDefinition.CreateModule("P", ModuleKind.Dll);
            HotfixPatchRewriteOptions options = new HotfixPatchRewriteOptions();
            options.DeniedNamePatterns.Add("Payment");

            //== 직렬화로 델리게이트를 되살리는 우회(BinaryFormatter)와 객체 생성 우회(FormatterServices).
            AssertRejected(patch, options, typeof(System.Runtime.Serialization.Formatters.Binary.BinaryFormatter).GetMethod("Deserialize", new[] { typeof(Stream) }), "System.Runtime.Serialization.");
            AssertRejected(patch, options, typeof(System.Runtime.Serialization.FormatterServices).GetMethod("GetUninitializedObject"), "System.Runtime.Serialization.");
            AssertRejected(patch, options, typeof(System.ComponentModel.TypeDescriptor).GetMethod("GetProperties", new[] { typeof(object) }), "TypeDescriptor");
            AssertRejected(patch, options, typeof(System.Threading.Thread).GetMethod("Start", Type.EmptyTypes), "System.Threading.Thread::Start");

            //== 이름 문자열로 메서드를 부르는 Unity API.
            TypeReference component = new TypeReference("UnityEngine", "Component", patch, new AssemblyNameReference("UnityEngine.CoreModule", new Version(0, 0)));
            TypeReference behaviour = new TypeReference("UnityEngine", "MonoBehaviour", patch, new AssemblyNameReference("UnityEngine.CoreModule", new Version(0, 0)));
            StringAssert.Contains("SendMessage", Check(patch, options, Method(component, "SendMessage", patch.TypeSystem.String)));
            StringAssert.Contains("InvokeRepeating", Check(patch, options, Method(behaviour, "InvokeRepeating", patch.TypeSystem.String)));
            StringAssert.Contains("코루틴", Check(patch, options, Method(behaviour, "StartCoroutine", patch.TypeSystem.String)));
            TypeReference unsafeUtility = new TypeReference("Unity.Collections.LowLevel.Unsafe", "UnsafeUtility", patch, new AssemblyNameReference("UnityEngine.CoreModule", new Version(0, 0)));
            StringAssert.Contains("Unity.Collections.LowLevel.Unsafe.", Check(patch, options, Method(unsafeUtility, "Malloc")));

            //== 완화: 스레드 조회·대기, 속성 읽기, GCHandle.Alloc 은 허용(MemoryMarshal·CollectionsMarshal 은 임의 메모리를 열어 금지 — CheckInstruction_DynamicMemoryAndSdkCalls).
            Assert.IsNull(Check(patch, options, patch.ImportReference(typeof(System.Threading.Thread).GetMethod("Sleep", new[] { typeof(int) }))));
            Assert.IsNull(Check(patch, options, patch.ImportReference(typeof(Attribute).GetMethod("GetCustomAttribute", new[] { typeof(System.Reflection.MemberInfo), typeof(Type) }))));
            Assert.IsNull(Check(patch, options, patch.ImportReference(typeof(System.Runtime.InteropServices.GCHandle).GetMethod("Alloc", new[] { typeof(object) }))));

            //== 금지 이름은 타입 이름·메서드 이름 단위(네임스페이스 이름만으로는 막지 않음).
            TypeReference shop = new TypeReference("Game.PaymentUi", "ShopView", patch, patch.TypeSystem.CoreLibrary);
            TypeReference payment = new TypeReference("Game", "PaymentService", patch, patch.TypeSystem.CoreLibrary);
            Assert.IsFalse((Check(patch, options, Method(shop, "Refresh")) ?? string.Empty).Contains("금지 이름"), "네임스페이스에만 든 이름");
            StringAssert.Contains("금지 이름", Check(patch, options, Method(payment, "Refresh")));
        }

        [Test]
        public void CheckInstruction_DynamicMemoryAndSdkCalls()
        {
            ModuleDefinition patch = ModuleDefinition.CreateModule("P", ModuleKind.Dll);
            HotfixPatchRewriteOptions options = new HotfixPatchRewriteOptions();

            //== dynamic(런타임 바인더)은 이름 문자열로 멤버를 찾아 금지 규칙을 우회합니다.
            StringAssert.Contains("Microsoft.CSharp.", Check(patch, options, StaticMethod(TypeRef(patch, "Microsoft.CSharp.RuntimeBinder", "Binder", "Microsoft.CSharp"), "GetMember")));
            StringAssert.Contains("CallSite", Check(patch, options, StaticMethod(TypeRef(patch, "System.Runtime.CompilerServices", "CallSite`1", "System.Core"), "Create")));
            StringAssert.Contains("System.Dynamic.", Check(patch, options, Method(TypeRef(patch, "System.Dynamic", "ExpandoObject", "System.Core"), ".ctor")));

            //== 임의 메모리를 여는 API, 생성자 없이 객체 만들기.
            StringAssert.Contains("MemoryMarshal", Check(patch, options, StaticMethod(TypeRef(patch, "System.Runtime.InteropServices", "MemoryMarshal", "netstandard"), "CreateSpan")));
            StringAssert.Contains("CollectionsMarshal", Check(patch, options, StaticMethod(TypeRef(patch, "System.Runtime.InteropServices", "CollectionsMarshal", "netstandard"), "AsSpan")));
            StringAssert.Contains("GetUninitializedObject", Check(patch, options, StaticMethod(TypeRef(patch, "System.Runtime.CompilerServices", "RuntimeHelpers", "netstandard"), "GetUninitializedObject")));

            //== 서드파티 광고·결제·인증 SDK, UnityEngine.WWW(네트워크).
            StringAssert.Contains("MaxSdk", Check(patch, options, StaticMethod(TypeRef(patch, string.Empty, "MaxSdk", "MaxSdk.Scripts"), "ShowInterstitial")));
            StringAssert.Contains("GoogleMobileAds.", Check(patch, options, Method(TypeRef(patch, "GoogleMobileAds.Api", "InterstitialAd", "GoogleMobileAds"), "Show")));
            StringAssert.Contains("IronSource", Check(patch, options, StaticMethod(TypeRef(patch, string.Empty, "IronSource", "IronSource"), "get_Agent")));
            StringAssert.Contains("Facebook.Unity", Check(patch, options, StaticMethod(TypeRef(patch, "Facebook.Unity", "FB", "Facebook.Unity"), "Init")));
            StringAssert.Contains("Google.Play.Billing", Check(patch, options, StaticMethod(TypeRef(patch, "Google.Play.Billing", "GooglePlayStoreImpl", "Google.Play.Billing"), "Purchase")));
            StringAssert.Contains("UnityEngine.WWW", Check(patch, options, Method(TypeRef(patch, "UnityEngine", "WWW", "UnityEngine.UnityWebRequestWWWModule"), ".ctor", patch.TypeSystem.String)));
        }

        [Test]
        public void CheckInstruction_TypeArgumentsFieldsNestedNamesAndNameFactories()
        {
            ModuleDefinition patch = ModuleDefinition.CreateModule("P", ModuleKind.Dll);
            HotfixPatchRewriteOptions options = new HotfixPatchRewriteOptions();
            options.DeniedNamePatterns.Add("Purchase");
            options.DeniedNamePatterns.Add("Payment");

            //== 금지 타입을 타입 인자로만 쓰는 우회: new Lazy<Guard>() 는 Lazy 안에서 Guard 를 만들고 부릅니다.
            TypeReference guard = TypeRef(patch, "Cocoa.Lib.Security", "Guard", "CocoaLib");
            GenericInstanceType lazy = new GenericInstanceType(patch.ImportReference(typeof(Lazy<>)));
            lazy.GenericArguments.Add(guard);
            StringAssert.Contains("Cocoa.Lib.Security.", Check(patch, options, Method(lazy, ".ctor")));
            GenericInstanceType list = new GenericInstanceType(patch.ImportReference(typeof(List<>)));
            list.GenericArguments.Add(new ArrayType(guard));
            StringAssert.Contains("Cocoa.Lib.Security.", Check(patch, options, Method(list, ".ctor")), "배열 안쪽까지");
            StringAssert.Contains("Cocoa.Lib.Security.", HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Castclass, guard), patch, options), "형 변환 피연산자");

            //== 금지 이름은 필드 참조와 바깥 타입 사슬에도 적용합니다(Shop.PaymentHook 필드, PurchaseManager.Flow.Charge).
            FieldReference hook = new FieldReference("PaymentHook", patch.ImportReference(typeof(Action)), TypeRef(patch, "Game", "Shop", "Game"));
            StringAssert.Contains("금지 이름", HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Ldsfld, hook), patch, options));
            TypeReference manager = TypeRef(patch, "Game", "PurchaseManager", "Game");
            TypeReference flow = new TypeReference(string.Empty, "Flow", patch, manager.Scope) { DeclaringType = manager };
            StringAssert.Contains("금지 이름", Check(patch, options, StaticMethod(flow, "Charge")));

            //== 이름 문자열로 타입을 만드는 API.
            TypeReference scriptable = TypeRef(patch, "UnityEngine", "ScriptableObject", "UnityEngine.CoreModule");
            StringAssert.Contains("이름 문자열", Check(patch, options, StaticMethod(scriptable, "CreateInstance", patch.TypeSystem.String)));
            TypeReference gameObject = TypeRef(patch, "UnityEngine", "GameObject", "UnityEngine.CoreModule");
            StringAssert.Contains("이름 문자열", Check(patch, options, Method(gameObject, "AddComponent", patch.TypeSystem.String)));
        }

        [Test]
        public void CheckInstruction_TooDeepGenericNesting_Rejected()
        {
            //== 16 단계를 넘는 제네릭 중첩은 안쪽 타입(금지 타입이 숨어 있을 수 있음)을 끝까지 보지 않으므로 통과시키지 않습니다.
            ModuleDefinition patch = ModuleDefinition.CreateModule("P", ModuleKind.Dll);
            HotfixPatchRewriteOptions options = new HotfixPatchRewriteOptions();
            TypeReference nested = patch.TypeSystem.Int32;
            for (int i = 0; i < 20; i++)
            {
                GenericInstanceType list = new GenericInstanceType(patch.ImportReference(typeof(List<>)));
                list.GenericArguments.Add(nested);
                nested = list;
            }

            StringAssert.Contains("너무 깊게", Check(patch, options, Method(nested, ".ctor")));

            TypeReference shallow = patch.TypeSystem.Int32;
            for (int i = 0; i < 3; i++)
            {
                GenericInstanceType list = new GenericInstanceType(patch.ImportReference(typeof(List<>)));
                list.GenericArguments.Add(shallow);
                shallow = list;
            }

            Assert.IsNull(Check(patch, options, Method(shallow, ".ctor")), "얕은 중첩은 통과");
        }

        [Test]
        public void Rewrite_ForbiddenLocalVariableType_Rejected()
        {
            //== 명령어에 나오지 않아도 지역 변수 타입으로 금지 타입을 쓰면 거부합니다.
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition add = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            add.Body.Variables.Add(new VariableDefinition(TypeRef(builder.Module, "UnityEngine.Networking", "UnityWebRequest", "UnityEngine.UnityWebRequestModule")));
            Return0(add);
            AssertFails(Rewrite(builder, null), "금지 타입");
        }

        [Test]
        public void ModuleInitializer_And_PointerCode_Rejected()
        {
            //== <Module>.cctor 는 어셈블리를 올리는 순간 돌아 Apply 전 검사를 건너뜁니다.
            PatchBuilder builder = new PatchBuilder(_base);
            Return0(builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32));
            AddModuleInitializer(builder.Module);
            AssertFails(Rewrite(builder, null), "<Module>");

            PatchBuilder clean = new PatchBuilder(_base);
            Return0(clean.AddPatch("StaticCalc", "Add", clean.Module.TypeSystem.Int32, clean.Module.TypeSystem.Int32, clean.Module.TypeSystem.Int32));
            Assert.IsTrue(Rewrite(clean, null).Success);
            AddModuleInitializer(clean.Module);
            StringAssert.Contains("<Module>", string.Join("\n", HotfixPatchRewriter.Inspect(clean.Assembly, null, new[] { _base })));

            //== 포인터 지역 변수(unsafe 코드).
            PatchBuilder pointer = new PatchBuilder(_base);
            MethodDefinition add = pointer.AddPatch("StaticCalc", "Add", pointer.Module.TypeSystem.Int32, pointer.Module.TypeSystem.Int32, pointer.Module.TypeSystem.Int32);
            add.Body.Variables.Add(new VariableDefinition(new PointerType(pointer.Module.TypeSystem.Int32)));
            Return0(add);
            AssertFails(Rewrite(pointer, null), "포인터");
        }

        [Test]
        public void Inspect_EntryNewobjMustBeDelegate()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            Return0(builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32));
            Assert.IsTrue(Rewrite(builder, null).Success);
            MethodDefinition apply = builder.Module.GetType(HotfixNames.PatchEntryType).Methods[0];
            ILProcessor il = apply.Body.GetILProcessor();
            Instruction first = apply.Body.Instructions[0];

            //== (object, native int) 생성자지만 델리게이트가 아닌 타입.
            MethodReference ctor = builder.Module.ImportReference(typeof(KeyValuePair<object, IntPtr>).GetConstructor(new[] { typeof(object), typeof(IntPtr) }));
            il.InsertBefore(first, il.Create(OpCodes.Ldnull));
            il.InsertBefore(first, il.Create(OpCodes.Ldc_I4_0));
            il.InsertBefore(first, il.Create(OpCodes.Newobj, ctor));
            StringAssert.Contains("델리게이트가 아닌", string.Join("\n", HotfixPatchRewriter.Inspect(builder.Assembly, null, new[] { _base })));
        }

        [Test]
        public void Inspect_EntryShape_TamperedLdstrOrLdc_Rejected()
        {
            //== 명령어 종류는 허용 목록 안이지만 자리가 다른 변조(ldnull → ldstr, ldftn → ldc.i4, 끝의 개수 바꾸기)는 모양 검사에서 거부합니다.
            string[] modes = { "ldstr", "ldc", "count", "extra" };
            for (int m = 0; m < modes.Length; m++)
            {
                PatchBuilder builder = new PatchBuilder(_base);
                Return0(builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32));
                Assert.IsTrue(Rewrite(builder, null).Success);
                Assert.AreEqual(0, HotfixPatchRewriter.Inspect(builder.Assembly, null, new[] { _base }).Count, "변조 전");

                MethodDefinition apply = builder.Module.GetType(HotfixNames.PatchEntryType).Methods[0];
                ILProcessor il = apply.Body.GetILProcessor();
                Instruction ldftn = null;
                foreach (Instruction instruction in apply.Body.Instructions)
                {
                    if (instruction.OpCode.Code == Code.Ldftn)
                    {
                        ldftn = instruction;
                    }
                }

                Instruction last = apply.Body.Instructions[apply.Body.Instructions.Count - 2];
                switch (modes[m])
                {
                    case "ldstr":
                        il.Replace(ldftn.Previous, il.Create(OpCodes.Ldstr, "evil"));
                        break;
                    case "ldc":
                        il.Replace(ldftn, il.Create(OpCodes.Ldc_I4, 0x1234));
                        break;
                    case "count":
                        il.Replace(last, il.Create(OpCodes.Ldc_I4, 5));
                        break;
                    default:
                        il.InsertBefore(last, il.Create(OpCodes.Nop));
                        break;
                }

                List<string> problems = HotfixPatchRewriter.Inspect(builder.Assembly, null, new[] { _base });
                Assert.IsTrue(problems.Count > 0, modes[m]);
                StringAssert.Contains("생성기 모양", string.Join("\n", problems), modes[m]);
            }
        }

        [Test]
        public void Inspect_RewrittenPatchPasses_HandmadeFails()
        {
            PatchBuilder builder = new PatchBuilder(_base);
            Return0(builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32));
            Assert.IsTrue(Rewrite(builder, null).Success);
            Assert.AreEqual(0, HotfixPatchRewriter.Inspect(builder.Assembly, null, new[] { _base }).Count, string.Join("\n", HotfixPatchRewriter.Inspect(builder.Assembly, null, new[] { _base })));
            Assert.AreEqual(0, HotfixCodeEntryCheck.Validate(HotfixTestSupport.ToBytes(builder.Assembly), null).Count);

            //== 재작성기를 거치지 않은 DLL(진입 타입 없음)은 서명 단계에서 거부합니다.
            PatchBuilder handmade = new PatchBuilder(_base);
            Return0(handmade.AddPatch("StaticCalc", "Add", handmade.Module.TypeSystem.Int32, handmade.Module.TypeSystem.Int32, handmade.Module.TypeSystem.Int32));
            StringAssert.Contains(HotfixNames.PatchEntryType, string.Join("\n", HotfixPatchRewriter.Inspect(handmade.Assembly, null)));

            //== 진입 메서드에 다른 동작을 끼워 넣은 경우도 거부합니다.
            TypeDefinition entry = builder.Module.GetType(HotfixNames.PatchEntryType);
            MethodDefinition apply = entry.Methods[0];
            ILProcessor il = apply.Body.GetILProcessor();
            il.InsertBefore(apply.Body.Instructions[0], il.Create(OpCodes.Ldc_I4_0));
            il.InsertBefore(apply.Body.Instructions[1], il.Create(OpCodes.Pop));
            StringAssert.Contains("진입 메서드", string.Join("\n", HotfixPatchRewriter.Inspect(builder.Assembly, null)));
        }

        #endregion

        #region Private Helpers

        private HotfixPatchRewriteResult Rewrite(PatchBuilder builder, HotfixPatchRewriteOptions options)
        {
            return HotfixPatchRewriter.Rewrite(builder.Assembly, new[] { _base }, MapOf(_result), options);
        }

        private static HotfixMap MapOf(HotfixInjectionResult result)
        {
            HotfixMap map = new HotfixMap { buildId = result.Map.buildId };
            map.assemblies.Add(result.Map);
            return map;
        }

        private static void Return0(MethodDefinition method)
        {
            ILProcessor il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
        }

        private static void AssertFails(HotfixPatchRewriteResult result, string fragment)
        {
            Assert.IsFalse(result.Success, "실패해야 함");
            StringAssert.Contains(fragment, string.Join("\n", result.Errors));
        }

        private static string Check(ModuleDefinition patch, HotfixPatchRewriteOptions options, MethodReference method)
        {
            return HotfixPatchRewriter.CheckInstruction(Instruction.Create(OpCodes.Call, method), patch, options);
        }

        private static void AssertRejected(ModuleDefinition patch, HotfixPatchRewriteOptions options, MethodBase target, string fragment)
        {
            StringAssert.Contains(fragment, Check(patch, options, patch.ImportReference(target)));
        }

        private static TypeReference TypeRef(ModuleDefinition module, string ns, string name, string assembly)
        {
            return new TypeReference(ns, name, module, new AssemblyNameReference(assembly, new Version(0, 0)));
        }

        private static MethodReference StaticMethod(TypeReference declaring, string name, params TypeReference[] parameters)
        {
            MethodReference method = Method(declaring, name, parameters);
            method.HasThis = false;
            return method;
        }

        private static MethodReference PrivateVecCtor(PatchBuilder builder)
        {
            foreach (MethodDefinition method in builder.BaseType("Vec").Methods)
            {
                if (method.IsConstructor && method.IsPrivate && method.Parameters.Count == 2)
                {
                    return builder.Module.ImportReference(method);
                }
            }

            throw new InvalidOperationException("Vec(int, bool)");
        }

        private static MethodReference Method(TypeReference declaring, string name, params TypeReference[] parameters)
        {
            MethodReference method = new MethodReference(name, declaring.Module.TypeSystem.Void, declaring) { HasThis = true };
            for (int i = 0; i < parameters.Length; i++)
            {
                method.Parameters.Add(new ParameterDefinition(parameters[i]));
            }

            return method;
        }

        private static void AddModuleInitializer(ModuleDefinition module)
        {
            MethodDefinition cctor = new MethodDefinition(".cctor", MethodAttributes.Static | MethodAttributes.Private | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName | MethodAttributes.HideBySig, module.TypeSystem.Void);
            cctor.Body.GetILProcessor().Emit(OpCodes.Ret);
            module.Types[0].Methods.Add(cctor);
        }

        private void AssertForbidden(MethodBase target, string fragment)
        {
            PatchBuilder builder = new PatchBuilder(_base);
            MethodDefinition add = builder.AddPatch("StaticCalc", "Add", builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32, builder.Module.TypeSystem.Int32);
            ILProcessor il = add.Body.GetILProcessor();
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Call, builder.Module.ImportReference(target));
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            AssertFails(Rewrite(builder, null), fragment);
        }

        private static TypeDefinition FindNested(TypeDefinition type, string name)
        {
            foreach (TypeDefinition nested in type.NestedTypes)
            {
                if (nested.Name == name)
                {
                    return nested;
                }
            }

            throw new InvalidOperationException(name);
        }

        private static MethodDefinition FindMethod(TypeDefinition type, string name)
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (method.Name == name)
                {
                    return method;
                }
            }

            throw new InvalidOperationException(name);
        }

        #endregion
    }
}
