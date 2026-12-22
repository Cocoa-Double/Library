using System.Collections.Generic;
using Mono.Cecil;
using NUnit.Framework;

using Cocoa.Lib.Editor.Hotfix;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>Suggest Patch Targets(바뀐 주입 함수 찾기, 스텁 C# 만들기)와 Injection Report 를 확인합니다.</summary>
    public sealed class HotfixSuggestTests
    {
        #region Fields

        private HotfixMap _map;
        private AssemblyDefinition _current;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            string name = HotfixTestSupport.NewName();
            HotfixTestSupport.BuildInjected(new HotfixInjectionOptions(), name, "suggest", out HotfixInjectionResult result);
            _map = new HotfixMap { buildId = "suggest" };
            _map.assemblies.Add(result.Map);

            //== 지금 컴파일 결과 역할: 주입하지 않은 같은 소스(이름만 맞춤).
            _current = HotfixTestSupport.ReadFixture();
            _current.Name.Name = name;
        }

        #endregion

        #region Tests

        [Test]
        public void FindChanged_SameSource_NoChanges()
        {
            Assert.AreEqual(0, HotfixSuggest.FindChanged(_map, new[] { _current }).Count);
        }

        [Test]
        public void FindChanged_DifferentIl_Reported()
        {
            HotfixMapSlot slot = _map.assemblies[0].slots.Find(s => s.name == "Increment");
            slot.ilHash = "changed";
            List<HotfixSuggestion> changed = HotfixSuggest.FindChanged(_map, new[] { _current });
            Assert.AreEqual(1, changed.Count);
            Assert.AreEqual("바뀜", changed[0].Change);
            Assert.AreEqual(slot.method, changed[0].Current.FullName);
        }

        [Test]
        public void FindChanged_MissingMethod_Reported()
        {
            _map.assemblies[0].slots[0].method = "System.Int32 HotfixTestFixture.Gone::Method()";
            List<HotfixSuggestion> changed = HotfixSuggest.FindChanged(_map, new[] { _current });
            Assert.AreEqual(1, changed.Count);
            Assert.AreEqual("사라짐", changed[0].Change);
        }

        [Test]
        public void CreateStub_InstanceStructAndOut()
        {
            Dictionary<string, string> stubs = new Dictionary<string, string>();
            for (int i = 0; i < _map.assemblies[0].slots.Count; i++)
            {
                _map.assemblies[0].slots[i].ilHash = "x";
            }

            foreach (HotfixSuggestion suggestion in HotfixSuggest.FindChanged(_map, new[] { _current }))
            {
                stubs[suggestion.Slot.declaringType + "." + suggestion.Slot.name] = HotfixSuggest.CreateStub(suggestion);
            }

            string increment = stubs["HotfixTestFixture.Counter.Increment"];
            StringAssert.Contains("[HotfixPatch(typeof(global::HotfixTestFixture.Counter), \"Increment\")]", increment);
            StringAssert.Contains("private static int Increment(global::HotfixTestFixture.Counter self, int by)", increment);
            StringAssert.Contains("ref global::HotfixTestFixture.Vec self", stubs["HotfixTestFixture.Vec.Scale"]);
            StringAssert.Contains("out int value", stubs["HotfixTestFixture.RefOut.TryParse"]);
            StringAssert.Contains("global::System.Threading.Tasks.Task<int> ComputeAsync", stubs["HotfixTestFixture.AsyncHost.ComputeAsync"]);
        }

        [Test]
        public void CSharpName_HandlesNestedGenericAndArrays()
        {
            TypeDefinition hidden = _current.MainModule.GetType("HotfixTestFixture.Outer/Hidden");
            Assert.AreEqual("global::HotfixTestFixture.Outer.Hidden", HotfixSuggest.CSharpName(hidden));
            Assert.AreEqual("int[]", HotfixSuggest.CSharpName(new ArrayType(_current.MainModule.TypeSystem.Int32)));
        }

        [Test]
        public void InjectionReport_ListsCountsAndReasons()
        {
            HotfixInjectionResult result = new HotfixInjector(new HotfixInjectionOptions()).Inject(HotfixTestSupport.ReadFixture());
            string report = HotfixInjectionReport.Build(new[] { result }, "id-1", "note");
            StringAssert.Contains("buildId: id-1", report);
            StringAssert.Contains("주입 함수: " + result.Map.slots.Count, report);
            StringAssert.Contains("제네릭", report);
            Assert.AreEqual(result.Map.slots.Count, HotfixInjectionReport.CountInjected(new[] { result }));
        }

        #endregion
    }
}
