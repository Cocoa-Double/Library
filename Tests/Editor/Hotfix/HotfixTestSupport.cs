using System;
using System.IO;
using System.Reflection;
using Mono.Cecil;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 픽스처 어셈블리(HotfixTestFixture)를 읽어 주입한 사본을 올리는 도구입니다.
    /// </summary>
    /// <remarks>
    /// 사본은 어셈블리 이름을 매번 새로 바꿔 Assembly.Load(byte[]) 로 올립니다. 이미 올라가 있는 원본과 이름이 같으면 런타임이 원본을 돌려줄 수 있기 때문입니다.
    /// 사본의 타입은 원본과 다른 타입이므로 모든 호출은 사본에서 찾은 MethodInfo 로 합니다.
    /// </remarks>
    internal static class HotfixTestSupport
    {
        #region Static Fields

        private static readonly System.Collections.Generic.Dictionary<string, Assembly> Loaded = new System.Collections.Generic.Dictionary<string, Assembly>();
        private static bool _resolverInstalled;

        #endregion

        #region Properties

        /// <summary>픽스처 DLL 경로.</summary>
        public static string FixturePath
        {
            get { return typeof(HotfixTestFixture.StaticCalc).Assembly.Location; }
        }

        #endregion

        #region Public API

        /// <summary>참조를 찾을 폴더(픽스처, CocoaLib.Hotfix)를 넣은 해석기.</summary>
        public static DefaultAssemblyResolver CreateResolver()
        {
            DefaultAssemblyResolver resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(Path.GetDirectoryName(FixturePath));
            resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(HotfixableAttribute).Assembly.Location));
            resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
            resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(Uri).Assembly.Location));
            return resolver;
        }

        /// <summary>픽스처를 메모리로 읽습니다. 에디터 주입으로 이미 주입된 파일이면 테스트를 건너뜁니다.</summary>
        public static AssemblyDefinition ReadFixture()
        {
            AssemblyDefinition assembly = HotfixInjector.Read(FixturePath, CreateResolver());
            if (assembly.MainModule.GetType(HotfixNames.InjectedMarkerType) != null)
            {
                NUnit.Framework.Assert.Ignore("픽스처가 이미 주입돼 있습니다(에디터 주입 켜짐). 원본 픽스처가 필요합니다.");
            }

            return assembly;
        }

        /// <summary>주입한 픽스처 사본을 올립니다.</summary>
        public static Assembly LoadInjected(HotfixInjectionOptions options, out HotfixInjectionResult result, out AssemblyDefinition definition)
        {
            definition = BuildInjected(options, NewName(), "test-build", out result);
            return Load(definition);
        }

        /// <summary>픽스처를 읽어 이름을 바꾸고 주입한 뒤 빌드 ID 를 넣습니다(올리지는 않음). 이름은 주입 전에 바꿔 hotfix-map 의 어셈블리 이름과 맞춥니다.</summary>
        public static AssemblyDefinition BuildInjected(HotfixInjectionOptions options, string name, string buildId, out HotfixInjectionResult result)
        {
            AssemblyDefinition definition = ReadFixture();
            definition.Name.Name = name;
            definition.MainModule.Name = name + ".dll";
            result = new HotfixInjector(options).Inject(definition);
            if (!result.Skipped)
            {
                HotfixInjector.SetBuildId(definition, buildId);
                result.Map.buildId = buildId;
            }

            return definition;
        }

        /// <summary>메모리에서 올리고, 같은 이름을 찾는 다른 어셈블리(패치)가 이 사본으로 이어지게 등록합니다.</summary>
        public static Assembly Load(AssemblyDefinition definition)
        {
            Assembly assembly = Assembly.Load(ToBytes(definition));
            Register(definition.Name.Name, assembly);
            return assembly;
        }

        /// <summary>Assembly.Load(byte[]) 로 올린 어셈블리는 이름으로 찾아지지 않아, 패치가 참조할 때 돌려줄 사본을 등록합니다.</summary>
        public static void Register(string name, Assembly assembly)
        {
            lock (Loaded)
            {
                if (!_resolverInstalled)
                {
                    _resolverInstalled = true;
                    AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
                    {
                        lock (Loaded)
                        {
                            return Loaded.TryGetValue(new AssemblyName(args.Name).Name, out Assembly found) ? found : null;
                        }
                    };
                }

                Loaded[name] = assembly;
            }
        }

        /// <summary>파일에 주입할 때 참조를 찾을 폴더: 대상 폴더, CocoaLib.Hotfix, 런타임 라이브러리(mscorlib·System).</summary>
        /// <remarks>Unity 가 컴파일한 픽스처에는 System.dll 의 열거형을 인자로 받는 특성이 붙어 있어(생성 코드), 런타임 폴더가 없으면 Cecil 이 읽는 도중 멈춥니다.</remarks>
        public static System.Collections.Generic.List<string> SearchDirectories(string folder)
        {
            System.Collections.Generic.List<string> directories = new System.Collections.Generic.List<string> { folder };
            string[] more =
            {
                Path.GetDirectoryName(typeof(HotfixableAttribute).Assembly.Location),
                Path.GetDirectoryName(typeof(object).Assembly.Location),
                Path.GetDirectoryName(typeof(Uri).Assembly.Location)
            };
            for (int i = 0; i < more.Length; i++)
            {
                if (!directories.Contains(more[i]))
                {
                    directories.Add(more[i]);
                }
            }

            return directories;
        }

        /// <summary>비동기 메서드를 스레드 풀에서 시작해 끝날 때까지 기다립니다.</summary>
        /// <remarks>
        /// Unity 메인 스레드에는 UnitySynchronizationContext 가 있어, 메인 스레드에서 시작한 await 의 뒷부분은 메인 스레드로 돌아오려 합니다.
        /// 그 상태에서 메인 스레드가 GetResult 로 막고 있으면 서로 기다려 에디터가 멈춥니다. 스레드 풀에는 그 컨텍스트가 없습니다.
        /// </remarks>
        public static T RunSync<T>(Func<System.Threading.Tasks.Task<T>> start)
        {
            return System.Threading.Tasks.Task.Run(start).GetAwaiter().GetResult();
        }

        public static string NewName()
        {
            return "HotfixTestFixture.Injected" + Guid.NewGuid().ToString("N");
        }

        /// <summary>메모리 어셈블리를 바이트로.</summary>
        public static byte[] ToBytes(AssemblyDefinition definition)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                definition.Write(stream);
                return stream.ToArray();
            }
        }

        public static Type GetType(Assembly assembly, string name)
        {
            Type type = assembly.GetType("HotfixTestFixture." + name, true);
            return type;
        }

        /// <summary>슬롯 필드를 원본 메서드 이름으로 찾습니다(hotfix-map 기록 사용).</summary>
        public static FieldInfo FindSlot(Assembly assembly, HotfixInjectionResult result, string declaringType, string method)
        {
            for (int i = 0; i < result.Map.slots.Count; i++)
            {
                HotfixMapSlot slot = result.Map.slots[i];
                if (slot.declaringType == "HotfixTestFixture." + declaringType && slot.name == method)
                {
                    return assembly.GetType(HotfixNames.SlotsType, true).GetField(slot.field, BindingFlags.Public | BindingFlags.Static);
                }
            }

            throw new InvalidOperationException($"슬롯이 없습니다: {declaringType}.{method}");
        }

        /// <summary>FixturePatches 의 메서드로 슬롯 델리게이트를 만들어 대입합니다.</summary>
        public static void Patch(Assembly assembly, HotfixInjectionResult result, string declaringType, string method, string patchMethod)
        {
            FieldInfo slot = FindSlot(assembly, result, declaringType, method);
            MethodInfo patch = GetType(assembly, "FixturePatches").GetMethod(patchMethod, BindingFlags.Public | BindingFlags.Static);
            slot.SetValue(null, Delegate.CreateDelegate(slot.FieldType, patch));
        }

        public static object Call(Assembly assembly, string type, string method, object target, params object[] args)
        {
            Type declaring = GetType(assembly, type);
            MethodInfo info = declaring.GetMethod(method, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static);
            return info.Invoke(target, args);
        }

        public static object Create(Assembly assembly, string type, params object[] args)
        {
            return Activator.CreateInstance(GetType(assembly, type), args);
        }

        #endregion
    }
}
