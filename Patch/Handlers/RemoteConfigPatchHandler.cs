using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// kind=config 항목(설정 파일)을 RemoteConfig 에 반영하는 handler 입니다. 실행 중에 바로 바뀝니다.
    /// </summary>
    /// <remarks>
    /// 파일 형식: {"items":[{"key":"gacha_banner","value":"winter"}]}. 항목 id 마다 RemoteConfig 의 "file:id" 층 하나가 되고, 매니페스트 인라인 config 보다 먼저 조회됩니다.
    /// Stage 에서 모든 파일을 파싱해 하나라도 깨졌으면 전체를 거부하고, Commit 에서 층을 한꺼번에 바꿉니다. 적용 전 사본을 남겨 Revert 때 그대로 되돌립니다.
    /// 앱을 다시 켰을 때는 RemoteConfig 가 config 슬롯의 서명된 매니페스트와 파일을 다시 확인해 층을 만들므로 이 handler 가 따로 할 일이 없습니다.
    /// </remarks>
    public sealed class RemoteConfigPatchHandler : IPatchHandler
    {
        #region Nested Types

        private sealed class StagedConfig
        {
            public readonly Dictionary<string, List<PatchConfigItem>> Files = new Dictionary<string, List<PatchConfigItem>>(StringComparer.Ordinal);
            public RemoteConfig.Snapshot Before;
        }

        #endregion

        #region Properties

        public string Kind
        {
            get { return PatchKind.Config; }
        }

        public PatchTiming Timing
        {
            get { return PatchTiming.Runtime; }
        }

        /// <summary>설정 파일 하나의 크기 상한(바이트, 기본 1MB).</summary>
        public long MaxEntryBytes { get; set; } = 1024 * 1024;

        #endregion

        #region Public API

        public PatchStatus CheckEntry(PatchEntry entry)
        {
            return entry.size > MaxEntryBytes ? PatchStatus.TooLarge : PatchStatus.Ok;
        }

        public bool Stage(PatchStageContext context, out string error)
        {
            StagedConfig staged = new StagedConfig();
            for (int i = 0; i < context.Entries.Count; i++)
            {
                string id = context.Entries[i].id;
                byte[] bytes = context.ReadEntry(id);
                PatchConfigFile file = bytes != null ? PatchManifestValidator.TryParse<PatchConfigFile>(PatchManifestValidator.DecodeUtf8(bytes)) : null;
                if (file == null || file.items == null)
                {
                    error = $"설정 파일 '{id}' 를 읽지 못했습니다.";
                    return false;
                }

                staged.Files[id] = file.items;
            }

            context.State = staged;
            error = null;
            return true;
        }

        public Task<bool> CommitAsync(PatchStageContext context)
        {
            StagedConfig staged = (StagedConfig)context.State;
            staged.Before = RemoteConfig.TakeSnapshot();
            foreach (KeyValuePair<string, List<PatchConfigItem>> pair in staged.Files)
            {
                RemoteConfig.ApplyVerified(RemoteConfig.FileSourcePrefix + pair.Key, pair.Value);
            }

            for (int i = 0; i < context.RemovedIds.Count; i++)
            {
                RemoteConfig.ApplyVerified(RemoteConfig.FileSourcePrefix + context.RemovedIds[i], null);
            }

            return Task.FromResult(true);
        }

        public void Revert(PatchStageContext context)
        {
            StagedConfig staged = context.State as StagedConfig;
            if (staged?.Before != null)
            {
                RemoteConfig.RestoreSnapshot(staged.Before);
            }
        }

        #endregion
    }
}
