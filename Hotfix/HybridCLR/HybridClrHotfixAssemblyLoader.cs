using System;
using System.Reflection;
using UnityEngine;

using HybridCLR;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// IL2CPP 플레이어에서 HybridCLR 인터프리터로 패치 DLL 을 올리는 실행기입니다. AOT 메타데이터 보충(<see cref="IHotfixAotMetadataLoader"/>)도 합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 이 어셈블리(CocoaLib.Hotfix.HybridCLR)는 HybridCLR 패키지(com.code-philosophy.hybridclr 10.0.0 이상)가 있을 때만 컴파일됩니다(정의 기호 COCOALIB_HYBRIDCLR).
    /// IL2CPP 플레이어에서는 부팅 맨 앞(SubsystemRegistration)에 자신을 HotfixRuntime 의 플랫폼 실행기로 등록하므로 따로 설정할 것이 없습니다.
    /// 에디터와 Mono 빌드는 기존 Mono 실행기가 맡습니다(등록하지 않음). HotfixRuntime.Loader 에 직접 넣은 실행기가 있으면 그것이 먼저입니다.
    /// 패키지가 있어도 HybridCLR 설정을 끈 채 빌드하면 libil2cpp 에 인터프리터가 없어 HybridCLR 내부 호출이 동작하지 않습니다. 그래서 빌드 훅이 HybridCLR 를 켠 빌드에서만
    /// 주입한 어셈블리에 넣는 표시(__HotfixHybridClr)가 있을 때만 IsSupported 가 true 입니다(없으면 HotfixRuntime 이 Unsupported 로 원본 코드).
    /// </para>
    /// <para>
    /// 패치 DLL 은 Assembly.Load(byte[]) 로 올립니다(HybridCLR 가 IL2CPP 에서 이 호출을 인터프리터 어셈블리로 받음). PDB 는 넘기지 않습니다: 출시 빌드에서는 어차피 읽지 않고,
    /// 개발 빌드에서도 PDB 형식 문제로 패치 적용 전체가 실패하는 경우를 만들지 않으려는 선택입니다(인터프리터 코드는 줄 번호 디버깅도 지원되지 않음).
    /// </para>
    /// <para>
    /// AOT 메타데이터는 RuntimeApi.LoadMetadataForAOTAssembly(바이트, HomologousImageMode.SuperSet) 로 보충합니다. Consistent 는 그 플레이어의 잘라낸 DLL 과 바이트가 같아야 하는데,
    /// Generate/All 결과와 실제 빌드가 조금씩 달라 실패가 잦다고 HybridCLR 문서가 안내하며 기본 권장은 SuperSet 입니다. 보내는 바이트는 서명과 해시로 이미 고정되므로
    /// SuperSet 으로 잃는 것이 없습니다. 이미 보충한 어셈블리(HOMOLOGOUS_ASSEMBLY_HAS_LOADED)는 성공으로 봅니다.
    /// 보충한 메타데이터는 내릴 수 없고 파일 크기의 몇 배 메모리를 씁니다.
    /// </para>
    /// </remarks>
    public sealed class HybridClrHotfixAssemblyLoader : IHotfixAssemblyLoader, IHotfixAotMetadataLoader
    {
        #region Properties

        /// <summary>IL2CPP 플레이어이고 HybridCLR 를 켠 빌드(주입한 어셈블리의 표시)일 때만 true. 에디터는 Mono 실행기가 맡습니다.</summary>
        public bool IsSupported
        {
            get
            {
#if ENABLE_IL2CPP && !UNITY_EDITOR
                return HotfixRegistry.IsHybridClrBuild;
#else
                return false;
#endif
            }
        }

        //== 이 플레이어(IL2CPP, 에디터 아님)에서 등록할지. 표시 확인은 부팅 적용 때(IsSupported) 합니다.
        private static bool IsIl2cppPlayer
        {
            get
            {
#if ENABLE_IL2CPP && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        public string Name
        {
            get { return "HybridCLR"; }
        }

        #endregion

        #region Boot

        //== HotfixRuntime 의 부팅 적용(BeforeSceneLoad)보다 먼저 등록합니다. 사용자가 AfterAssembliesLoaded 에서 HotfixRuntime.Loader 를 바꾸면 그 값이 먼저입니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            if (IsIl2cppPlayer)
            {
                HotfixRuntime.RegisterPlatformLoader(new HybridClrHotfixAssemblyLoader());
            }
        }

        #endregion

        #region IHotfixAssemblyLoader

        public Assembly Load(byte[] dll, byte[] pdb)
        {
            if (dll == null)
            {
                throw new ArgumentNullException(nameof(dll));
            }

            if (!IsSupported)
            {
                throw new NotSupportedException("HybridCLR 실행기는 HybridCLR 를 켜고 빌드한 IL2CPP 플레이어에서만 씁니다. 에디터·Mono 빌드는 MonoHotfixAssemblyLoader 를 쓰세요.");
            }

            return Assembly.Load(dll);
        }

        #endregion

        #region IHotfixAotMetadataLoader

        public bool LoadMetadata(string assemblyName, byte[] dll, out string error)
        {
            if (dll == null || dll.Length == 0)
            {
                error = $"{assemblyName}: 메타데이터 바이트가 비었습니다.";
                return false;
            }

            if (!IsSupported)
            {
                error = $"{assemblyName}: HybridCLR 를 켜고 빌드한 IL2CPP 플레이어가 아닙니다.";
                return false;
            }

            LoadImageErrorCode code = RuntimeApi.LoadMetadataForAOTAssembly(dll, HomologousImageMode.SuperSet);
            return Interpret(assemblyName, code, out error);
        }

        //== 결과 코드를 성공·실패로 바꿉니다. 이미 보충한 어셈블리는 성공입니다.
        internal static bool Interpret(string assemblyName, LoadImageErrorCode code, out string error)
        {
            if (code == LoadImageErrorCode.OK || code == LoadImageErrorCode.HOMOLOGOUS_ASSEMBLY_HAS_LOADED)
            {
                error = null;
                return true;
            }

            error = $"{assemblyName}: LoadMetadataForAOTAssembly 가 {code} 를 돌려줬습니다.";
            return false;
        }

        #endregion
    }
}
