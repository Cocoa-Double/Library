using System;
using System.Collections.Generic;
using System.Security;
using System.Text;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 주입 결과로 UnityLinker 용 link.xml 을 만듭니다. 보존 범위는 <see cref="HotfixPreserveMode"/> 를 따릅니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 생성물 중 게임 코드가 부르지 않는 것(통로, 원본 사본, GetBuildId, 표식)은 주입기가 [Preserve] 를 붙여 두므로 어떤 범위에서도 남습니다. link.xml 은 그 위에 더 남길 범위를 정합니다.
    /// 범위가 넓을수록 패치가 "게임 코드가 부르지 않던 public 메서드" 를 부를 수 있는 대신 빌드가 커집니다(IL2CPP 는 남은 메서드마다 C++ 코드).
    /// </para>
    /// <list type="bullet">
    /// <item>GeneratedOnly(기본): __HotfixSlots, __HotfixInjected, 통로 클래스, PreserveAttribute.</item>
    /// <item>OwnerTypes: 위에 더해 주입한 메서드가 있는 타입과 통로를 연 타입 전체.</item>
    /// <item>All: 주입한 어셈블리 전체.</item>
    /// </list>
    /// </remarks>
    public static class HotfixLinkXml
    {
        #region Constants

        private const string PreserveAttributeType = "Cocoa.Hotfix.Generated.PreserveAttribute";

        #endregion

        #region Public API

        /// <summary>link.xml 내용. 주입·재사용한 어셈블리가 없으면 빈 &lt;linker/&gt;.</summary>
        public static string Build(IList<HotfixInjectionResult> results, HotfixPreserveMode mode)
        {
            StringBuilder xml = new StringBuilder("<linker>\n");
            for (int i = 0; results != null && i < results.Count; i++)
            {
                HotfixInjectionResult result = results[i];
                if (result.Skipped)
                {
                    continue;
                }

                string assembly = SecurityElement.Escape(result.AssemblyName);
                if (mode == HotfixPreserveMode.All)
                {
                    xml.Append("  <assembly fullname=\"").Append(assembly).Append("\" preserve=\"all\"/>\n");
                    continue;
                }

                SortedSet<string> types = new SortedSet<string>(StringComparer.Ordinal);
                if (result.HybridClr)
                {
                    types.Add(HotfixNames.HybridClrMarkerType);
                }

                foreach (string generated in new[]
                {
                    HotfixNames.SlotsType,
                    HotfixNames.InjectedMarkerType,
                    PreserveAttributeType
                })
                {
                    types.Add(generated);
                }

                //== 생성 델리게이트(__HotfixSlots/Sig_N)도 이름으로 남깁니다. 슬롯 필드가 참조해 남지만, IL2CPP + HybridCLR 의 브리지 생성은 잘라낸 DLL 의
                //== 델리게이트 Invoke 를 보므로 링커 판단에 기대지 않습니다.
                for (int k = 0; k < result.Map.slots.Count; k++)
                {
                    string delegateType = result.Map.slots[k].delegateType;
                    if (!string.IsNullOrEmpty(delegateType) && delegateType.StartsWith(HotfixNames.SlotsType + "/", StringComparison.Ordinal))
                    {
                        types.Add(delegateType);
                    }
                }

                for (int k = 0; k < result.Map.accessors.Count; k++)
                {
                    string host = result.Map.accessors[k].host;
                    types.Add(host);
                    if (mode == HotfixPreserveMode.OwnerTypes)
                    {
                        //== 통로 클래스 T/__HotfixAccess 의 바깥 타입 T.
                        int slash = host.LastIndexOf('/');
                        if (slash > 0)
                        {
                            types.Add(host.Substring(0, slash));
                        }
                    }
                }

                if (mode == HotfixPreserveMode.OwnerTypes)
                {
                    for (int k = 0; k < result.Map.slots.Count; k++)
                    {
                        types.Add(result.Map.slots[k].declaringType);
                    }
                }

                xml.Append("  <assembly fullname=\"").Append(assembly).Append("\">\n");
                foreach (string type in types)
                {
                    xml.Append("    <type fullname=\"").Append(SecurityElement.Escape(type)).Append("\" preserve=\"all\"/>\n");
                }

                xml.Append("  </assembly>\n");
            }

            return xml.Append("</linker>\n").ToString();
        }

        //== link.xml 이 보존하는 타입 수(어셈블리 전체 보존은 1 로 셈). 테스트가 보존 모드별 범위를 비교할 때 씁니다.
        internal static int CountPreservedEntries(string linkXml)
        {
            int count = 0;
            for (int index = linkXml.IndexOf("preserve=\"all\"", StringComparison.Ordinal); index >= 0; index = linkXml.IndexOf("preserve=\"all\"", index + 1, StringComparison.Ordinal))
            {
                count++;
            }

            return count;
        }

        #endregion
    }
}
