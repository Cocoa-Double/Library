using System;
using System.Reflection;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// 패치 DLL 바이트를 실행 가능한 어셈블리로 올리는 계약입니다. 런타임마다 구현이 다릅니다.
    /// </summary>
    /// <remarks>
    /// Mono(에디터, Mono 백엔드 빌드)는 <see cref="MonoHotfixAssemblyLoader"/> 가 Assembly.Load(byte[]) 로 올립니다.
    /// IL2CPP 는 실행 중에 IL 을 돌릴 수 없어, HybridCLR 같은 인터프리터가 없으면 <see cref="NullHotfixAssemblyLoader"/>(IsSupported = false)입니다.
    /// HybridCLR 어댑터는 이 계약을 구현해 <see cref="HotfixRuntime.Loader"/> 에 넣으면 됩니다(이번 범위 밖, 정의 기호 COCOALIB_HYBRIDCLR 예정).
    /// Mono 는 올린 어셈블리를 내릴 수 없으므로 부팅 때 한 번만 올립니다.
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
                throw new NotSupportedException("이 런타임(IL2CPP)은 Assembly.Load 로 IL 을 실행할 수 없습니다.");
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
            get { return "None (IL2CPP without interpreter)"; }
        }

        public Assembly Load(byte[] dll, byte[] pdb)
        {
            throw new NotSupportedException("이 빌드에는 패치 실행기가 없습니다. IL2CPP 는 HybridCLR 같은 인터프리터가 필요합니다.");
        }
    }
}
