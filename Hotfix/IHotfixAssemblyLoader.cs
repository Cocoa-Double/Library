using System;
using System.Reflection;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// 패치 DLL 바이트를 실행 가능한 어셈블리로 올리는 계약입니다. 런타임마다 구현이 다릅니다.
    /// </summary>
    /// <remarks>
    /// Mono(에디터, Mono 백엔드 빌드)는 <see cref="MonoHotfixAssemblyLoader"/> 가 Assembly.Load(byte[]) 로 올립니다.
    /// IL2CPP 는 실행 중에 IL 을 돌릴 수 없어 인터프리터가 필요합니다. HybridCLR 패키지가 있으면(정의 기호 COCOALIB_HYBRIDCLR) 선택 어셈블리 CocoaLib.Hotfix.HybridCLR 의
    /// HybridClrHotfixAssemblyLoader 가 IL2CPP 플레이어 부팅 때(SubsystemRegistration) 기본 실행기로 등록됩니다. 없으면 <see cref="NullHotfixAssemblyLoader"/>(IsSupported = false)입니다.
    /// 올린 어셈블리는 내릴 수 없으므로(Mono, HybridCLR 모두) 부팅 때 한 번만 올립니다.
    /// </remarks>
    public interface IHotfixAssemblyLoader
    {
        /// <summary>이 런타임에서 패치를 올릴 수 있는지.</summary>
        bool IsSupported { get; }

        /// <summary>로그용 이름.</summary>
        string Name { get; }

        /// <summary>DLL(과 있으면 PDB)을 올립니다. 실패하면 예외.</summary>
        Assembly Load(byte[] dll, byte[] pdb);
    }

    /// <summary>
    /// AOT 메타데이터를 보충할 수 있는 실행기의 선택 계약입니다(IL2CPP + HybridCLR). <see cref="IHotfixAssemblyLoader"/> 와 함께 구현합니다.
    /// </summary>
    /// <remarks>
    /// 패치(인터프리터 코드)가 AOT 빌드에 인스턴스화되지 않은 제네릭 조합(예: List&lt;패치의 구조체&gt;)을 쓰면, 그 제네릭 정의가 든 AOT 어셈블리의 메타데이터를 먼저 보충해야 합니다.
    /// HotfixRuntime 은 서명과 해시를 확인한 code 항목 "aotmeta.{어셈블리 이름}" 을 패치 DLL 보다 먼저 이 계약으로 넘기고, 하나라도 실패하면 패치를 올리지 않습니다.
    /// Mono 실행기는 이 계약을 구현하지 않으므로 aotmeta 항목은 읽지도 않고 건너뜁니다(Mono 는 보충이 필요 없음).
    /// </remarks>
    public interface IHotfixAotMetadataLoader
    {
        /// <summary>
        /// AOT 어셈블리 하나의 메타데이터를 보충합니다. 이미 보충한 어셈블리면 성공으로 봅니다. 실패하면 false 와 이유.
        /// </summary>
        bool LoadMetadata(string assemblyName, byte[] dll, out string error);
    }

    /// <summary>
    /// Assembly.Load(byte[], byte[]) 로 올리는 Mono 실행기입니다. 에디터와 Mono 백엔드 빌드에서만 동작합니다.
    /// </summary>
    public sealed class MonoHotfixAssemblyLoader : IHotfixAssemblyLoader
    {
        public bool IsSupported
        {
            get
            {
#if ENABLE_MONO || UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        public string Name
        {
            get { return "Mono"; }
        }

        public Assembly Load(byte[] dll, byte[] pdb)
        {
            if (dll == null)
            {
                throw new ArgumentNullException(nameof(dll));
            }

            if (!IsSupported)
            {
                throw new NotSupportedException("이 런타임(IL2CPP)은 Assembly.Load 로 IL 을 실행할 수 없습니다. HybridCLR 실행기(CocoaLib.Hotfix.HybridCLR)를 쓰세요.");
            }

            //== PDB 를 같이 주면 패치 안에서 난 예외의 스택에 줄 번호가 나옵니다.
            return pdb != null && pdb.Length > 0 ? Assembly.Load(dll, pdb) : Assembly.Load(dll);
        }
    }

    /// <summary>패치를 올릴 수 없는 런타임용 실행기입니다. 부팅 때 한 번 이유를 로그로 남기고 아무것도 하지 않습니다.</summary>
    public sealed class NullHotfixAssemblyLoader : IHotfixAssemblyLoader
    {
        public bool IsSupported
        {
            get { return false; }
        }

        public string Name
        {
            get { return "None (IL2CPP without HybridCLR)"; }
        }

        public Assembly Load(byte[] dll, byte[] pdb)
        {
            throw new NotSupportedException("이 빌드에는 패치 실행기가 없습니다. IL2CPP 는 HybridCLR 패키지(CocoaLib.Hotfix.HybridCLR)가 필요합니다.");
        }
    }
}
