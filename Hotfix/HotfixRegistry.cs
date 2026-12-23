using System;
using System.Collections.Generic;
using System.Reflection;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// 주입된 어셈블리를 찾고 빌드 ID 를 읽습니다. 부팅 때 한 번 리플렉션으로 훑고 결과를 둡니다.
    /// </summary>
    /// <remarks>
    /// 주입기는 대상 어셈블리마다 표시 타입 __HotfixInjected 와 슬롯 클래스 __HotfixSlots(상수 BuildId)를 넣습니다.
    /// 플레이어 빌드에서는 한 빌드의 모든 대상 어셈블리에 같은 빌드 ID(모든 대상의 주입 후 IL 해시를 합친 값)가 들어가므로 ID 가 하나입니다.
    /// 에디터 주입(설정 InjectInEditor)은 어셈블리마다 따로 컴파일돼 ID 가 여럿일 수 있으며, 이때 CodeBuildId 는 정렬해 '+' 로 이은 값입니다.
    /// </remarks>
    public static class HotfixRegistry
    {
        #region Static Fields

        private static readonly List<Assembly> InjectedList = new List<Assembly>();
        private static bool _scanned;
        private static string _buildId = string.Empty;

        #endregion

        #region Properties

        /// <summary>주입된 어셈블리 목록.</summary>
        public static IReadOnlyList<Assembly> InjectedAssemblies
        {
            get
            {
                EnsureScanned();
                return InjectedList;
            }
        }

        /// <summary>이 빌드의 코드 빌드 ID. 주입되지 않았으면 빈 문자열.</summary>
        public static string BuildId
        {
            get
            {
                EnsureScanned();
                return _buildId;
            }
        }

        /// <summary>주입된 어셈블리 중 하나라도 HybridCLR 빌드 표시(<see cref="HotfixNames.HybridClrMarkerType"/>)가 있는지.</summary>
        public static bool IsHybridClrBuild
        {
            get
            {
                IReadOnlyList<Assembly> assemblies = InjectedAssemblies;
                for (int i = 0; i < assemblies.Count; i++)
                {
                    if (assemblies[i].GetType(HotfixNames.HybridClrMarkerType, false) != null)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        #endregion

        #region Public API

        /// <summary>어셈블리의 슬롯 클래스에 적힌 빌드 ID. 주입되지 않았으면 null.</summary>
        public static string GetBuildId(Assembly assembly)
        {
            Type slots = assembly?.GetType(HotfixNames.SlotsType, false);
            FieldInfo field = slots?.GetField(HotfixNames.BuildIdField, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (field == null || !field.IsLiteral)
            {
                return null;
            }

            return field.GetRawConstantValue() as string;
        }

        /// <summary>어셈블리의 모든 슬롯을 비웁니다(원본 동작으로). 에디터에서 도메인 리로드 없이 Play 할 때와 테스트에서 씁니다.</summary>
        public static int ClearSlots(Assembly assembly)
        {
            Type slots = assembly?.GetType(HotfixNames.SlotsType, false);
            if (slots == null)
            {
                return 0;
            }

            int count = 0;
            FieldInfo[] fields = slots.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            for (int i = 0; i < fields.Length; i++)
            {
                if (!fields[i].IsLiteral && !fields[i].IsInitOnly && typeof(Delegate).IsAssignableFrom(fields[i].FieldType) && fields[i].GetValue(null) != null)
                {
                    fields[i].SetValue(null, null);
                    count++;
                }
            }

            return count;
        }

        #endregion

        #region Internal API

        internal static void Rescan()
        {
            _scanned = false;
            EnsureScanned();
        }

        #endregion

        #region Private Helpers

        private static void EnsureScanned()
        {
            if (_scanned)
            {
                return;
            }

            _scanned = true;
            InjectedList.Clear();
            SortedSet<string> ids = new SortedSet<string>(StringComparer.Ordinal);
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Assembly assembly = assemblies[i];
                if (assembly.IsDynamic || assembly.GetName().Name == HotfixNames.PatchAssemblyName)
                {
                    continue;
                }

                try
                {
                    if (assembly.GetType(HotfixNames.InjectedMarkerType, false) == null)
                    {
                        continue;
                    }
                }
                catch (Exception)
                {
                    continue;
                }

                InjectedList.Add(assembly);
                string id = GetBuildId(assembly);
                if (!string.IsNullOrEmpty(id))
                {
                    ids.Add(id);
                }
            }

            _buildId = string.Join("+", ids);
        }

        #endregion
    }
}
