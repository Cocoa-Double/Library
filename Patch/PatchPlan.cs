using System.Collections.Generic;

namespace Cocoa.Lib.Patch
{
    /// <summary>매니페스트 항목 하나에 대한 판단입니다.</summary>
    public sealed class PatchPlanItem
    {
        internal PatchPlanItem(PatchEntry entry, PatchStatus status, bool needsDownload)
        {
            Entry = entry;
            Status = status;
            NeedsDownload = needsDownload;
        }

        /// <summary>매니페스트 항목.</summary>
        public PatchEntry Entry { get; }

        /// <summary>Ok 면 적용 대상, 그 밖은 건너뛰는 이유(AppVersionMismatch, BuildIdMismatch, NoHandler, Disabled).</summary>
        public PatchStatus Status { get; }

        /// <summary>새로 받아야 하는지(이미 active 슬롯에 같은 해시가 있으면 false).</summary>
        public bool NeedsDownload { get; }
    }

    /// <summary>
    /// CheckAsync 의 결과입니다. 검증된 매니페스트와 항목별 판단을 담고, ApplyAsync 에 그대로 넘깁니다.
    /// </summary>
    public sealed class PatchPlan
    {
        #region Fields

        internal readonly List<PatchPlanItem> ItemList = new List<PatchPlanItem>();
        internal readonly Dictionary<string, List<string>> RemovedByKind = new Dictionary<string, List<string>>();

        //== handler 가 맡지 않는다고 한(NoHandler) id 중 active 에 이미 있던 항목. 받지도 철회하지도 않고 active 의 기록(옛 해시)을 새 슬롯에 그대로 옮깁니다.
        internal readonly Dictionary<string, List<PatchEntry>> PreservedByKind = new Dictionary<string, List<PatchEntry>>();

        #endregion

        #region Constructors

        internal PatchPlan(PatchStatus status, string message, PatchManifest manifest, byte[] manifestBytes, byte[] signature)
        {
            Status = status;
            Message = message;
            Manifest = manifest;
            ManifestBytes = manifestBytes;
            Signature = signature;
        }

        #endregion

        #region Properties

        /// <summary>매니페스트 검증 결과. Ok 가 아니면 아무것도 적용하지 않습니다.</summary>
        public PatchStatus Status { get; }

        /// <summary>실패 이유.</summary>
        public string Message { get; }

        /// <summary>검증된 매니페스트(Ok 일 때).</summary>
        public PatchManifest Manifest { get; }

        /// <summary>항목별 판단.</summary>
        public IReadOnlyList<PatchPlanItem> Items
        {
            get { return ItemList; }
        }

        /// <summary>새로 받을 항목이나 지울 항목이 있는지.</summary>
        public bool HasUpdates
        {
            get
            {
                if (Status != PatchStatus.Ok)
                {
                    return false;
                }

                for (int i = 0; i < ItemList.Count; i++)
                {
                    if (ItemList[i].Status == PatchStatus.Ok && ItemList[i].NeedsDownload)
                    {
                        return true;
                    }
                }

                foreach (KeyValuePair<string, List<string>> pair in RemovedByKind)
                {
                    if (pair.Value.Count > 0)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        internal byte[] ManifestBytes { get; }
        internal byte[] Signature { get; }

        #endregion

        public override string ToString()
        {
            return $"PatchPlan({Status}, items={ItemList.Count}, updates={HasUpdates}{(string.IsNullOrEmpty(Message) ? string.Empty : ", " + Message)})";
        }
    }

    /// <summary>종류 하나의 적용 결과입니다.</summary>
    public readonly struct PatchKindResult
    {
        public PatchKindResult(string kind, PatchStatus status, PatchTiming timing, string message)
        {
            Kind = kind;
            Status = status;
            Timing = timing;
            Message = message;
        }

        public string Kind { get; }
        public PatchStatus Status { get; }
        public PatchTiming Timing { get; }
        public string Message { get; }

        public override string ToString()
        {
            return $"{Kind}: {Status}{(string.IsNullOrEmpty(Message) ? string.Empty : " (" + Message + ")")}";
        }
    }

    /// <summary>ApplyAsync 의 결과입니다.</summary>
    public sealed class PatchApplyResult
    {
        internal readonly List<PatchKindResult> KindList = new List<PatchKindResult>();

        internal PatchApplyResult()
        {
        }

        /// <summary>모든 종류가 성공(또는 바꿀 것 없음)이면 Ok, 아니면 처음 실패한 종류의 상태.</summary>
        public PatchStatus Status
        {
            get
            {
                for (int i = 0; i < KindList.Count; i++)
                {
                    if (KindList[i].Status != PatchStatus.Ok && KindList[i].Status != PatchStatus.UpToDate)
                    {
                        return KindList[i].Status;
                    }
                }

                return PatchStatus.Ok;
            }
        }

        /// <summary>종류별 결과.</summary>
        public IReadOnlyList<PatchKindResult> Kinds
        {
            get { return KindList; }
        }

        /// <summary>Boot 종류(코드 핫픽스)가 새로 올라가 다음 실행에서 효과가 나는지.</summary>
        public bool RequiresRestart { get; internal set; }

        public override string ToString()
        {
            return $"PatchApplyResult({Status}, restart={RequiresRestart}, [{string.Join(", ", KindList)}])";
        }
    }
}
