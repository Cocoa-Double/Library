using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;

using MethodAttributes = Mono.Cecil.MethodAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;
using NUnit.Framework;

using Cocoa.Lib.Editor.Hotfix;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>주입 대상 선정 규칙(Explicit, AssemblyWide, 하드 거부, 기본 제외, 자동 제외)을 확인합니다.</summary>
    public sealed class HotfixTargetSelectorTests
    {
        #region Tests

        [Test]
        public void Explicit_IgnoresAssemblyAttribute()
        {
            List<string> selected = Selected(new HotfixInjectionOptions());
            Assert.IsTrue(selected.Exists(m => m.Contains("StaticCalc::Add(")));
            Assert.IsFalse(selected.Exists(m => m.Contains("StaticCalc::NotMarked(")));
        }

        [Test]
        public void AssemblyWide_SelectsUnmarked_ButHonorsNoHotfix()
        {
            List<string> selected = Selected(new HotfixInjectionOptions { Mode = HotfixInjectionMode.AssemblyWide, MinMethodIlBytes = 0 });
            Assert.IsTrue(selected.Exists(m => m.Contains("StaticCalc::NotMarked(")));
            Assert.IsTrue(selected.Exists(m => m.Contains("Counter::CallSecret(")));
            Assert.IsFalse(selected.Exists(m => m.Contains("FixturePatches::")), "[NoHotfix] 타입");
            Assert.IsFalse(selected.Exists(m => m.Contains("::.ctor(")), "생성자");
            Assert.IsFalse(selected.Exists(m => m.Contains("::<") || m.Contains("/<")), "컴파일러 생성(람다, 상태 기계)");
        }

        [Test]
        public void ExtraAssemblies_ActsAsAssemblyWide()
        {
            HotfixInjectionOptions options = new HotfixInjectionOptions { MinMethodIlBytes = 0 };
            options.ExtraAssemblies.Add("HotfixTestFixture");
            Assert.IsTrue(Selected(options).Exists(m => m.Contains("StaticCalc::NotMarked(")));
        }

        [Test]
        public void HardDeniedNamespace_CannotBeEnabledByAttribute()
        {
            HotfixInjectionOptions options = new HotfixInjectionOptions();
            options.HardDeniedNamespaces.Add("HotfixTestFixture");
            List<HotfixCandidate> candidates = HotfixTargetSelector.Select(HotfixTestSupport.ReadFixture(), options);
            Assert.IsTrue(candidates.Count > 0);
            for (int i = 0; i < candidates.Count; i++)
            {
                Assert.IsFalse(candidates[i].Selected, candidates[i].Method.FullName);
                StringAssert.Contains("금지", candidates[i].Reason);
            }
        }

        [Test]
        public void DefaultExcluded_UnlessOptIn()
        {
            HotfixInjectionOptions options = new HotfixInjectionOptions();
            options.DefaultExcludedNamespaces.Add("HotfixTestFixture");
            Assert.AreEqual(0, Selected(options).Count);

            options.OptIn.Add("HotfixTestFixture");
            Assert.IsTrue(Selected(options).Count > 0);
        }

        [Test]
        public void HardDeniedAssemblies_IncludeCocoaLibInfrastructure()
        {
            HotfixInjectionOptions options = new HotfixInjectionOptions();
            Assert.IsTrue(HotfixTargetSelector.IsAssemblyDenied("CocoaLib.Ads.AppLovin", options));
            Assert.IsTrue(HotfixTargetSelector.IsAssemblyDenied("CocoaLib.Patch", options));
            Assert.IsTrue(HotfixTargetSelector.IsAssemblyDenied("CocoaLib.Hotfix", options));
            Assert.IsTrue(HotfixTargetSelector.IsAssemblyDenied("UnityEngine.CoreModule", options));
            Assert.IsFalse(HotfixTargetSelector.IsAssemblyDenied("Assembly-CSharp", options));
            Assert.IsFalse(HotfixTargetSelector.IsAssemblyDenied("CocoaLib", options), "코어는 네임스페이스 단위로 거름(Security)");
        }

        [Test]
        public void NamePatterns_MatchPaymentAndAuth()
        {
            HotfixInjectionOptions options = new HotfixInjectionOptions();
            Assert.IsTrue(HotfixInjectionOptions.ContainsPattern("Game.Shop.PurchaseFlow", options.DeniedNamePatterns, out _));
            Assert.IsTrue(HotfixInjectionOptions.ContainsPattern("RefreshAuthorization", options.DeniedNamePatterns, out _));
            Assert.IsFalse(HotfixInjectionOptions.ContainsPattern("Game.Battle.Damage", options.DeniedNamePatterns, out _));
            Assert.IsTrue(HotfixInjectionOptions.MatchesNamespace("Cocoa.Lib.Security.Internal", options.HardDeniedNamespaces));
            Assert.IsFalse(HotfixInjectionOptions.MatchesNamespace("Cocoa.Lib.SecurityExtras", options.HardDeniedNamespaces), "점 경계로만 일치");
        }

        [Test]
        public void AssemblyWide_ExcludesMethodsCalledFromBurst_Transitively()
        {
            //== [BurstCompile] 잡이 부르는 일반 메서드(BurstMath.Twice)와 그것이 부르는 메서드(Inner)는 자동 주입에서 뺍니다. Burst 가 함께 컴파일하다 주입한 분기에서 실패하기 때문입니다.
            List<HotfixCandidate> candidates = HotfixTargetSelector.Select(HotfixTestSupport.ReadFixture(), new HotfixInjectionOptions { Mode = HotfixInjectionMode.AssemblyWide, MinMethodIlBytes = 0 });
            StringAssert.Contains("Burst", Reason(candidates, "BurstMath::Twice("));
            StringAssert.Contains("Burst", Reason(candidates, "BurstMath::Inner("), "전이적으로");
            Assert.IsNull(Reason(candidates, "BurstMath::NotFromBurst("), "Burst 가 부르지 않는 메서드는 그대로");
            StringAssert.Contains("BurstCompile", Reason(candidates, "BurstJob::Run("), "Burst 타입 자체");
        }

        [Test]
        public void Burst_GenericArgumentStructs_ExcludedInAllModes()
        {
            //== 잡이 제네릭 인자·생성으로 쓰는 같은 어셈블리 구조체(BurstCmp 의 명시적 구현, BurstOp.Do)도 Burst 가 컴파일하므로 자동 주입에서 뺍니다.
            List<HotfixCandidate> candidates = HotfixTargetSelector.Select(HotfixTestSupport.ReadFixture(), new HotfixInjectionOptions { Mode = HotfixInjectionMode.AssemblyWide, MinMethodIlBytes = 0 });
            StringAssert.Contains("Burst", Reason(candidates, "BurstCmp::System.Collections.Generic.IComparer<"));
            StringAssert.Contains("Burst", Reason(candidates, "BurstOp::Do("));
            StringAssert.Contains("Burst", Reason(candidates, "BurstUnitData::Damage("), "잡이 실제로 부름");

            //== 제네릭 인자로 쓰인 구조체라도 Burst 가 닿을 수 없는 메서드(관리 클래스를 받는 ApplyTo 와 그 뒤, ToString)는 빼지 않습니다.
            Assert.IsNull(Reason(candidates, "BurstUnitData::ApplyTo("), "ApplyTo");
            Assert.IsNull(Reason(candidates, "BurstUnitData::ToString("), "ToString");
            Assert.IsNull(Reason(candidates, "BurstUnit::TakeDamage("), "관리 클래스");
            Assert.IsNull(Reason(candidates, "BurstHud::Refresh("), "관리 클래스가 부르는 것");

            //== 타입에 붙인 [Hotfixable](직접 표시 모드)도 빼고, 메서드에 직접 붙인 것은 주입하되 경고 내용을 남깁니다.
            AssemblyDefinition fixture = HotfixTestSupport.ReadFixture();
            MethodReference hotfixable = fixture.MainModule.ImportReference(typeof(Cocoa.Lib.Hotfix.HotfixableAttribute).GetConstructor(System.Type.EmptyTypes));
            fixture.MainModule.GetType("HotfixTestFixture.BurstOp").CustomAttributes.Add(new CustomAttribute(hotfixable));
            TypeDefinition math = fixture.MainModule.GetType("HotfixTestFixture.BurstMath");
            math.Methods.First(m => m.Name == "Inner").CustomAttributes.Add(new CustomAttribute(hotfixable));
            fixture.MainModule.GetType("HotfixTestFixture.BurstUnit").CustomAttributes.Add(new CustomAttribute(hotfixable));
            candidates = HotfixTargetSelector.Select(fixture, new HotfixInjectionOptions());
            HotfixCandidate unit = candidates.Find(c => c.Method.FullName.Contains("BurstUnit::TakeDamage("));
            Assert.IsTrue(unit.Selected && unit.Reason == null, "Burst 와 무관한 타입 표시 클래스는 그대로 주입");
            HotfixCandidate typeMarked = candidates.Find(c => c.Method.FullName.Contains("BurstOp::Do("));
            Assert.IsFalse(typeMarked.Selected, "타입 표시는 Burst 가 부르면 뺌");
            StringAssert.Contains("타입 표시", typeMarked.Reason);
            HotfixCandidate direct = candidates.Find(c => c.Method.FullName.Contains("BurstMath::Inner("));
            Assert.IsTrue(direct.Selected, "직접 표시는 주입");
            StringAssert.Contains("Burst", direct.Reason, "경고 내용");

            //== 주입기는 두 경우 모두 경고합니다.
            HotfixInjectionResult result = new HotfixInjector(new HotfixInjectionOptions()).Inject(fixture);
            string warnings = string.Join("\n", result.Warnings);
            StringAssert.Contains("BurstMath::Inner(", warnings);
            StringAssert.Contains("BurstOp::Do(", warnings);
        }

        [Test]
        public void RefReadonlyReturnWithModifier_Excluded()
        {
            //== virtual·인터페이스 메서드의 ref readonly 반환은 modreq(InAttribute) 로 감싸여 있어 IsByReference 가 false 로 보입니다. 수식자를 떼고 ref 반환으로 거릅니다.
            ModuleDefinition module = ModuleDefinition.CreateModule("RefReturn", ModuleKind.Dll);
            TypeDefinition type = new TypeDefinition("N", "T", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
            module.Types.Add(type);
            TypeReference inAttribute = module.ImportReference(typeof(System.Runtime.InteropServices.InAttribute));
            TypeReference returnType = new RequiredModifierType(inAttribute, new ByReferenceType(module.TypeSystem.Int32));
            MethodDefinition method = new MethodDefinition("Get", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, returnType);
            method.Body.GetILProcessor().Emit(Mono.Cecil.Cil.OpCodes.Ldnull);
            method.Body.GetILProcessor().Emit(Mono.Cecil.Cil.OpCodes.Ret);
            type.Methods.Add(method);
            Assert.IsFalse(returnType.IsByReference, "수식자에 가려 ref 로 보이지 않음");
            Assert.AreEqual("ref 반환", HotfixTargetSelector.TechnicalExclusion(method));
        }

        #endregion

        #region Private Helpers

        private static List<string> Selected(HotfixInjectionOptions options)
        {
            List<string> result = new List<string>();
            List<HotfixCandidate> candidates = HotfixTargetSelector.Select(HotfixTestSupport.ReadFixture(), options);
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Selected)
                {
                    result.Add(candidates[i].Method.FullName);
                }
            }

            return result;
        }

        private static string Reason(List<HotfixCandidate> candidates, string fragment)
        {
            HotfixCandidate candidate = candidates.Find(c => c.Method.FullName.Contains(fragment));
            Assert.IsNotNull(candidate, fragment);
            return candidate.Reason;
        }

        #endregion
    }
}
