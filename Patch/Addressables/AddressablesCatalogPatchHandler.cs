using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// kind=catalog 항목으로 받은 Addressables 콘텐츠 카탈로그를 실행 중에 더하는 handler 입니다(com.unity.addressables 1.19 이상).
    /// </summary>
    /// <remarks>
    /// <para>
    /// 카탈로그 파일만 서명된 매니페스트로 받고, 카탈로그가 가리키는 번들은 Addressables 가 평소처럼 받습니다(번들의 CRC 확인은 Addressables 그룹 설정).
    /// 받은 파일을 슬롯에 둔 뒤 Addressables.LoadContentCatalogAsync(로컬 경로)로 올리고, 앞서 이 handler 가 올린 카탈로그는 새 것이 성공한 뒤에 뺍니다.
    /// 그래서 새 카탈로그가 실패하면 이전 카탈로그가 그대로 남습니다.
    /// </para>
    /// <para>
    /// 항목 id 는 확장자를 포함해야 합니다(catalog_12.json 또는 Addressables 2.x 의 이진 카탈로그 catalog_12.bin). Addressables 가 확장자로 읽는 방법을 고르기 때문입니다.
    /// 앱을 다시 켜면 Addressables 초기화 뒤에 <see cref="LoadActiveAsync"/> 를 불러 지난번 카탈로그를 다시 올리세요.
    /// </para>
    /// <para>
    /// Addressables 는 키를 위치 목록(locator)에 더해진 순서대로 찾으므로, 이 handler 로 더한 카탈로그는 새 키를 더하는 데 맞습니다.
    /// 내장 카탈로그와 같은 키를 덮어쓰는 기능은 넣지 않았습니다. 기존 locator 를 뺐다가 다시 더하면 그 locator 의 카탈로그 해시·원격 위치(콘텐츠 갱신 확인 정보)가 사라질 수 있어서입니다.
    /// 같은 키를 바꾸려면 Addressables 의 콘텐츠 갱신(CheckForCatalogUpdates/UpdateCatalogs) 흐름을 쓰세요.
    /// </para>
    /// <para>부팅 경로(<see cref="LoadActiveAsync"/>)는 슬롯의 매니페스트 서명을 PatchBootOptions 기준으로 다시 확인하고, 서명된 해시로 파일을 대조한 뒤에만 올립니다.</para>
    /// </remarks>
    public sealed class AddressablesCatalogPatchHandler : IPatchHandler
    {
        #region Fields

        private readonly List<IResourceLocator> _loaded = new List<IResourceLocator>();

        #endregion

        #region Properties

        public string Kind
        {
            get { return PatchKind.Catalog; }
        }

        public PatchTiming Timing
        {
            get { return PatchTiming.Runtime; }
        }

        /// <summary>카탈로그 파일 하나의 크기 상한(바이트, 기본 32MB).</summary>
        public long MaxEntryBytes { get; set; } = 32L * 1024 * 1024;

        #endregion

        #region Public API

        public PatchStatus CheckEntry(PatchEntry entry)
        {
            return entry.size > MaxEntryBytes ? PatchStatus.TooLarge : PatchStatus.Ok;
        }

        public bool Stage(PatchStageContext context, out string error)
        {
            for (int i = 0; i < context.Entries.Count; i++)
            {
                string id = context.Entries[i].id;
                if (!id.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !id.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                {
                    error = $"카탈로그 항목 id '{id}' 에 .json 또는 .bin 확장자가 없습니다.";
                    return false;
                }
            }

            error = null;
            return true;
        }

        public async Task<bool> CommitAsync(PatchStageContext context)
        {
            List<IResourceLocator> loaded = new List<IResourceLocator>();
            for (int i = 0; i < context.Entries.Count; i++)
            {
                IResourceLocator locator = await LoadAsync(context.GetEntryPath(context.Entries[i].id));
                if (locator == null)
                {
                    //== 이번에 올린 것만 빼고 이전 카탈로그는 그대로 둡니다.
                    RemoveAll(loaded);
                    return false;
                }

                loaded.Add(locator);
            }

            RemoveAll(_loaded);
            _loaded.AddRange(loaded);
            return true;
        }

        public void Revert(PatchStageContext context)
        {
            //== CommitAsync 가 실패하면 이미 이번에 올린 것을 뺐고, 이전 카탈로그는 빼지 않았으므로 할 일이 없습니다.
        }

        /// <summary>active 슬롯의 카탈로그를 서명·해시를 다시 확인한 뒤 올립니다. Addressables 초기화 뒤 부팅 때 부르세요.</summary>
        public async Task<int> LoadActiveAsync(PatchCacheSlots slots)
        {
            if (slots == null || !PatchKillSwitch.IsDataPatchEnabled)
            {
                return 0;
            }

            PatchValidationResult signed = PatchSlotVerifier.VerifyActiveForBoot(slots, Kind, null);
            if (!signed.IsOk)
            {
                return 0;
            }

            int count = 0;
            PatchSlotRecord record = slots.ReadActiveRecord(Kind);
            for (int i = 0; i < record.entries.Count; i++)
            {
                PatchEntry entry = PatchSlotVerifier.FindSigned(signed.Manifest, Kind, record.entries[i]?.id);
                if (entry == null)
                {
                    continue;
                }

                //== 카탈로그는 클 수 있어 해시 대조를 스레드 풀에서 합니다.
                byte[] bytes = await PatchFiles.RunBackground(() => PatchSlotVerifier.ReadVerified(slots, Kind, entry));
                if (bytes == null)
                {
                    Log.Warning($"[Patch] 카탈로그 '{entry.id}' 캐시가 서명된 매니페스트와 다릅니다. 건너뜁니다.");
                    continue;
                }

                IResourceLocator locator = await LoadAsync(slots.GetBlobPath(Kind, entry));
                if (locator != null)
                {
                    _loaded.Add(locator);
                    count++;
                }
            }

            return count;
        }

        #endregion

        #region Private Helpers

        private async Task<IResourceLocator> LoadAsync(string path)
        {
            AsyncOperationHandle<IResourceLocator> handle = Addressables.LoadContentCatalogAsync(path, false);
            try
            {
                await handle.Task;
                if (handle.Status != AsyncOperationStatus.Succeeded || handle.Result == null)
                {
                    Log.Warning($"[Patch] 카탈로그를 올리지 못했습니다: {path} ({handle.OperationException?.Message})");
                    return null;
                }

                return handle.Result;
            }
            finally
            {
                //== 핸들을 놓아도 등록된 locator 는 남습니다.
                Addressables.Release(handle);
            }
        }

        private static void RemoveAll(List<IResourceLocator> locators)
        {
            for (int i = 0; i < locators.Count; i++)
            {
                Addressables.RemoveResourceLocator(locators[i]);
            }

            locators.Clear();
        }

        #endregion
    }
}
