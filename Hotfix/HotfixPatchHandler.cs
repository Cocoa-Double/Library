using System;
using System.Collections.Generic;
using System.Threading.Tasks;

using Cocoa.Lib.Patch;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// kind=code 항목(패치 DLL, 선택적으로 같은 이름의 .pdb, IL2CPP + HybridCLR 용 AOT 메타데이터 "aotmeta.{어셈블리}")을 캐시 슬롯에 받아 두는 handler 입니다.
    /// 효과는 다음 실행의 부팅 때 납니다(PatchTiming.Boot).
    /// </summary>
    /// <remarks>
    /// 올린 어셈블리는 내릴 수 없어(Mono, HybridCLR 모두) 실행 중에는 바꾸지 않습니다. 적용 결과의 RequiresRestart 를 보고 "다음 실행에서 수정됩니다" 같은 안내를 할 수 있습니다.
    /// Stage 는 빌드 ID 당 .dll 이 하나인지, .dll·aotmeta 가 PE 형식(MZ)인지, 크기 상한을 넘지 않는지만 봅니다.
    /// aotmeta 항목은 Mono 실행기에서는 받아 두기만 하고 쓰지 않습니다(부팅이 건너뜀). 받지 않게 하려면 서버에서 IL2CPP 빌드 ID 의 명세에만 넣으면 됩니다(패치 빌더가 그렇게 만듦). 내용의 진위는 매니페스트 서명과 SHA-256 이 이미 확인했고, 부팅 때 다시 확인합니다.
    /// .dll 이 걸러지고(크래시 롤백으로 꺼짐, 다른 앱 버전, 크기 초과) .pdb 만 남으면 PDB 를 버린 것과 같이 "패치 없음" 슬롯으로 받아들입니다. 그래야 이전 DLL 이 철회되고,
    /// 부팅은 슬롯 기록에 .dll 이 없어 원본 코드로 동작합니다(PDB 는 쓰이지 않고 다음 정리에서 지워짐).
    /// 빌드 ID 가 다른 code 항목은 PatchClient 가 계획 단계에서 이미 걸러 냅니다(PatchManifestValidator.CheckEntry).
    /// </remarks>
    public sealed class HotfixPatchHandler : IPatchHandler, IPatchEntryDependency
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

        /// <summary>AOT 메타데이터 항목 하나의 크기 상한(바이트, 기본 16MB). 보충한 메타데이터는 내릴 수 없고 메모리를 파일 크기의 수 배 씁니다.</summary>
        public long MaxAotMetadataBytes { get; set; } = 16 * 1024 * 1024;

        #endregion

        #region Public API

        /// <summary>
        /// 받기 전에 거릅니다: .dll/.pdb/aotmeta 가 아니면 거부, 크기 상한, 그리고 크래시 롤백으로 꺼진 패치(같은 SHA-256)는 다시 받지 않습니다(Disabled).
        /// </summary>
        public PatchStatus CheckEntry(PatchEntry entry)
        {
            bool isMetadata = HotfixRuntime.IsAotMetadataId(entry.id);
            bool isDll = !isMetadata && entry.id.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            bool isPdb = !isMetadata && entry.id.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase);
            if (!isDll && !isPdb && !isMetadata)
            {
                return PatchStatus.InvalidFormat;
            }

            if (entry.size > (isMetadata ? MaxAotMetadataBytes : isDll ? MaxDllBytes : MaxPdbBytes))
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

        /// <summary>
        /// AOT 메타데이터는 같은 빌드 ID 의 패치 DLL 을 받을 때만 필요합니다. DLL 이 걸러지면(크래시 롤백으로 꺼짐, 크기 초과, 다른 앱 버전) aotmeta 도 받지 않고 기록에서 뺍니다.
        /// </summary>
        public bool IsNeeded(PatchEntry entry, IReadOnlyList<PatchEntry> accepted)
        {
            if (!HotfixRuntime.IsAotMetadataId(entry.id))
            {
                return true;
            }

            for (int i = 0; i < accepted.Count; i++)
            {
                PatchEntry other = accepted[i];
                if (other != null && !HotfixRuntime.IsAotMetadataId(other.id) && other.id.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(other.buildId, entry.buildId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public bool Stage(PatchStageContext context, out string error)
        {
            int dllCount = 0;
            for (int i = 0; i < context.Entries.Count; i++)
            {
                PatchEntry entry = context.Entries[i];
                bool isMetadata = HotfixRuntime.IsAotMetadataId(entry.id);
                bool isDll = !isMetadata && entry.id.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                bool isPdb = !isMetadata && entry.id.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase);
                if (!isDll && !isPdb && !isMetadata)
                {
                    error = $"code 항목 '{entry.id}' 은 .dll, .pdb, {HotfixNames.AotMetadataPrefix}{{어셈블리}} 중 하나여야 합니다.";
                    return false;
                }

                if (isMetadata)
                {
                    if (entry.size > MaxAotMetadataBytes)
                    {
                        error = $"AOT 메타데이터 '{entry.id}' 가 상한 {MaxAotMetadataBytes} 바이트를 넘습니다.";
                        return false;
                    }

                    byte[] metadata = context.ReadEntry(entry.id);
                    if (metadata == null || metadata.Length < 2 || metadata[0] != (byte)'M' || metadata[1] != (byte)'Z')
                    {
                        error = $"AOT 메타데이터 '{entry.id}' 가 PE 형식이 아닙니다.";
                        return false;
                    }

                    continue;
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
