using System;
using System.Threading.Tasks;

using Cocoa.Lib.Patch;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// kind=code 항목(패치 DLL, 선택적으로 같은 이름의 .pdb)을 캐시 슬롯에 받아 두는 handler 입니다. 효과는 다음 실행의 부팅 때 납니다(PatchTiming.Boot).
    /// </summary>
    /// <remarks>
    /// Mono 는 올린 어셈블리를 내릴 수 없어 실행 중에는 바꾸지 않습니다. 적용 결과의 RequiresRestart 를 보고 "다음 실행에서 수정됩니다" 같은 안내를 할 수 있습니다.
    /// Stage 는 빌드 ID 당 .dll 이 하나인지, PE 형식(MZ)인지, 크기 상한을 넘지 않는지만 봅니다. 내용의 진위는 매니페스트 서명과 SHA-256 이 이미 확인했고, 부팅 때 다시 확인합니다.
    /// .dll 이 걸러지고(크래시 롤백으로 꺼짐, 다른 앱 버전, 크기 초과) .pdb 만 남으면 PDB 를 버린 것과 같이 "패치 없음" 슬롯으로 받아들입니다. 그래야 이전 DLL 이 철회되고,
    /// 부팅은 슬롯 기록에 .dll 이 없어 원본 코드로 동작합니다(PDB 는 쓰이지 않고 다음 정리에서 지워짐).
    /// 빌드 ID 가 다른 code 항목은 PatchClient 가 계획 단계에서 이미 걸러 냅니다(PatchManifestValidator.CheckEntry).
    /// </remarks>
    public sealed class HotfixPatchHandler : IPatchHandler
    {
        #region Properties

        public string Kind
        {
            get { return PatchKind.Code; }
        }

        public PatchTiming Timing
        {
            get { return PatchTiming.Boot; }
        }

        /// <summary>패치 DLL 크기 상한(바이트, 기본 4MB).</summary>
        public long MaxDllBytes { get; set; } = 4 * 1024 * 1024;

        /// <summary>PDB 크기 상한(바이트, 기본 4MB).</summary>
        public long MaxPdbBytes { get; set; } = 4 * 1024 * 1024;

        #endregion

        #region Public API

        /// <summary>
        /// 받기 전에 거릅니다: .dll/.pdb 가 아니면 거부, 크기 상한, 그리고 크래시 롤백으로 꺼진 패치(같은 SHA-256)는 다시 받지 않습니다(Disabled).
        /// </summary>
        public PatchStatus CheckEntry(PatchEntry entry)
        {
            bool isDll = entry.id.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            bool isPdb = entry.id.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase);
            if (!isDll && !isPdb)
            {
                return PatchStatus.InvalidFormat;
            }

            if (entry.size > (isDll ? MaxDllBytes : MaxPdbBytes))
            {
                return PatchStatus.TooLarge;
            }

            if (isDll)
            {
                HotfixBootGuard.State guard = HotfixBootGuard.Read(HotfixRuntime.GuardPath(PatchBootOptions.ResolveRoot()));
                if (guard.Disabled != null && guard.Disabled.Contains((entry.sha256 ?? string.Empty).ToLowerInvariant()))
                {
                    return PatchStatus.Disabled;
                }
            }

            return PatchStatus.Ok;
        }

        public bool Stage(PatchStageContext context, out string error)
        {
            int dllCount = 0;
            for (int i = 0; i < context.Entries.Count; i++)
            {
                PatchEntry entry = context.Entries[i];
                bool isDll = entry.id.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                bool isPdb = entry.id.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase);
                if (!isDll && !isPdb)
                {
                    error = $"code 항목 '{entry.id}' 은 .dll 이나 .pdb 여야 합니다.";
                    return false;
                }

                if (!isDll)
                {
                    continue;
                }

                dllCount++;
                if (entry.size > MaxDllBytes)
                {
                    error = $"패치 DLL '{entry.id}' 가 상한 {MaxDllBytes} 바이트를 넘습니다.";
                    return false;
                }

                byte[] bytes = context.ReadEntry(entry.id);
                if (bytes == null || bytes.Length < 2 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
                {
                    error = $"패치 DLL '{entry.id}' 가 PE 형식이 아닙니다.";
                    return false;
                }
            }

            if (dllCount > 1)
            {
                error = "한 빌드에는 패치 DLL 이 하나만 있어야 합니다(패치 빌더가 모든 패치를 한 DLL 로 묶습니다).";
                return false;
            }

            //== dllCount == 0 이면(PDB 만 남음) 거부하지 않습니다. 거부하면 이전 DLL 슬롯이 그대로 남아 철회되지 않고, 확인할 때마다 같은 실패가 되풀이됩니다.

            error = null;
            return true;
        }

        public Task<bool> CommitAsync(PatchStageContext context)
        {
            return Task.FromResult(true);
        }

        public void Revert(PatchStageContext context)
        {
        }

        #endregion
    }
}
