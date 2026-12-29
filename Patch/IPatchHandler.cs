using System;
using System.Collections.Generic;
using System.Threading.Tasks;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    /// <summary>패치 종류가 언제 효과를 내는지입니다.</summary>
    public enum PatchTiming
    {
        /// <summary>적용하는 즉시(실행 중) 바뀝니다. 원격 설정, 테이블, 카탈로그.</summary>
        Runtime = 0,

        /// <summary>다음 실행의 부팅 때 바뀝니다. Mono 는 올린 어셈블리를 내릴 수 없어 코드 핫픽스는 부팅 때 한 번만 올립니다.</summary>
        Boot
    }

    /// <summary>
    /// 패치 종류(kind) 하나를 맡는 handler 의 계약입니다. 종류마다 검증·적용·되돌리기가 독립이라, 테이블 패치가 실패해도 원격 설정은 그대로 적용됩니다.
    /// </summary>
    /// <remarks>
    /// 흐름: 확인 단계에서 항목마다 <see cref="CheckEntry"/> 로 받을지 묻고(크기 상한, 꺼진 항목), 적용 단계에서 바뀐 파일만 받아 크기·해시를 확인 → <see cref="Stage"/> 로 내용 검증(아직 아무것도 바꾸지 않음)
    /// → 슬롯을 active 로 올림 → <see cref="CommitAsync"/> 로 적용 → 실패하면 슬롯을 previous 로 되돌리고 <see cref="Revert"/>.
    /// 모든 메서드는 메인 스레드에서 불립니다. 예외는 PatchClient 가 잡아 실패로 처리합니다.
    /// </remarks>
    public interface IPatchHandler
    {
        /// <summary>맡는 종류 이름(PatchEntry.kind).</summary>
        string Kind { get; }

        /// <summary>효과가 나는 시점.</summary>
        PatchTiming Timing { get; }

        /// <summary>항목을 받을지 받기 전에 판단합니다. Ok 가 아니면(TooLarge, Disabled 등) 받지 않습니다.</summary>
        PatchStatus CheckEntry(PatchEntry entry);

        /// <summary>받은 파일을 검증합니다. 아직 게임 상태를 바꾸지 마세요. 거부하면 false 와 이유.</summary>
        bool Stage(PatchStageContext context, out string error);

        /// <summary>active 로 올라간 내용을 적용합니다. Boot 종류는 기록만 하고 true 를 돌려주면 됩니다.</summary>
        Task<bool> CommitAsync(PatchStageContext context);

        /// <summary>적용 실패 뒤 이전 상태로 되돌립니다(슬롯은 이미 previous 로 돌아간 뒤).</summary>
        void Revert(PatchStageContext context);
    }

    /// <summary>
    /// 같은 종류의 다른 항목에 딸린 항목을 거르는 선택 계약입니다. PatchClient 가 항목마다 CheckEntry 를 부른 뒤, 그 종류에서 받기로 한(Ok) 항목 목록을 넘겨 한 번 더 묻습니다.
    /// false 면 그 항목은 받지 않고(Disabled) 슬롯 기록에도 넣지 않습니다(예: 코드 패치의 AOT 메타데이터는 같은 빌드의 패치 DLL 을 받을 때만 필요).
    /// </summary>
    public interface IPatchEntryDependency
    {
        /// <summary>accepted(이 종류에서 받기로 한 항목, entry 포함)를 보고 entry 가 여전히 필요한지.</summary>
        bool IsNeeded(PatchEntry entry, IReadOnlyList<PatchEntry> accepted);
    }

    /// <summary>handler 에 넘기는 종류 하나의 적용 정보입니다.</summary>
    public sealed class PatchStageContext
    {
        #region Fields

        private readonly Dictionary<string, byte[]> _downloaded;

        #endregion

        #region Constructors

        internal PatchStageContext(string kind, PatchManifest manifest, PatchCacheSlots slots, List<PatchEntry> entries, List<PatchEntry> changed, List<string> removedIds,
                                   Dictionary<string, byte[]> downloaded)
        {
            Kind = kind;
            Manifest = manifest;
            Slots = slots;
            Entries = entries;
            ChangedEntries = changed;
            RemovedIds = removedIds;
            _downloaded = downloaded ?? new Dictionary<string, byte[]>(StringComparer.Ordinal);
        }

        #endregion

        #region Properties

        /// <summary>종류 이름.</summary>
        public string Kind { get; }

        /// <summary>서명까지 확인된 매니페스트.</summary>
        public PatchManifest Manifest { get; }

        /// <summary>캐시 슬롯.</summary>
        public PatchCacheSlots Slots { get; }

        /// <summary>이 기기에 적용할 이 종류의 모든 항목(바뀌지 않은 것 포함).</summary>
        public IReadOnlyList<PatchEntry> Entries { get; }

        /// <summary>이번에 새로 받은 항목.</summary>
        public IReadOnlyList<PatchEntry> ChangedEntries { get; }

        /// <summary>매니페스트에서 빠져 지운 항목 id(내장 데이터로 돌아가야 하는 것).</summary>
        public IReadOnlyList<string> RemovedIds { get; }

        /// <summary>handler 가 Stage 와 Commit 사이에 값을 넘길 때 씁니다.</summary>
        public object State { get; set; }

        #endregion

        #region Public API

        /// <summary>
        /// 항목 바이트. PatchClient 가 Stage 전에 이번에 받은 항목과 바뀌지 않은 항목(캐시 blob)을 모두 크기·해시로 확인해 둔 메모리 바이트를 그대로 줍니다(다시 읽지 않음).
        /// 목록에 없거나 확인된 바이트가 없으면 blob 을 읽어 크기·해시를 확인하고, 맞지 않으면 null 입니다.
        /// </summary>
        public byte[] ReadEntry(string id)
        {
            if (_downloaded.TryGetValue(id, out byte[] bytes))
            {
                return bytes;
            }

            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].id == id)
                {
                    byte[] blob = AtomicFile.ReadAllBytesOrNull(Slots.GetBlobPath(Kind, Entries[i]));
                    return PatchManifestValidator.VerifyFile(Entries[i], blob) == PatchStatus.Ok ? blob : null;
                }
            }

            return null;
        }

        /// <summary>항목 파일 경로(blob, Commit 안에서). PatchClient 가 Stage 전에 이 파일의 크기·해시를 확인했습니다. 없으면 null.</summary>
        public string GetEntryPath(string id)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].id == id)
                {
                    return Slots.GetBlobPath(Kind, Entries[i]);
                }
            }

            return null;
        }

        #endregion
    }
}
