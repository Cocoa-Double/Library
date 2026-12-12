using System;
using System.Collections.Generic;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cocoa.Lib.Util;

#if COCOALIB_UNITASK
using FontGroupTask = Cysharp.Threading.Tasks.UniTask<Cocoa.Lib.Localization.FontGroup>;
#else
using FontGroupTask = System.Threading.Tasks.Task<Cocoa.Lib.Localization.FontGroup>;
#endif

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// Addressables 에서 FontGroup 을 읽습니다. 키는 Addressables 주소(또는 키)입니다. 키마다 핸들을 들고 있다가 Release 때 놓습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 핸들을 놓으면 번들의 참조 수가 0 이 될 때 폰트가 바로 내려갑니다. 그래서 LocalizedFonts 는 이전 폰트를 쓰던 TMP 글자의 참조를 먼저 정리한 뒤 놓습니다.
    /// Resources.UnloadUnusedAssets 는 필요 없어 UnloadUnusedAssetsAfterRelease 는 false 입니다.
    /// </para>
    /// <para>
    /// 주의: Resources 폴더에 있는 폰트를 Addressables 콘텐츠(FontGroup 등)가 참조하면 그 폰트가 빌드와 번들에 두 번 들어갑니다.
    /// Addressables Analyze 의 "Check Resources to Addressable Duplicate Dependencies" 규칙으로 확인하고, 폰트와 머티리얼을 Resources 밖으로 옮기세요.
    /// </para>
    /// </remarks>
    public sealed class AddressablesFontGroupLoader : IFontGroupLoader
    {
        #region Fields

        private readonly Dictionary<string, AsyncOperationHandle<FontGroup>> _handles = new Dictionary<string, AsyncOperationHandle<FontGroup>>(StringComparer.Ordinal);

        #endregion

        #region Properties

        bool IFontGroupLoader.UnloadUnusedAssetsAfterRelease
        {
            get { return false; }
        }

        #endregion

        #region Public API

        /// <summary>Addressables.LoadAssetAsync 로 읽으며 프레임마다 진행률을 보고합니다. 실패하면 핸들을 놓고 null 입니다.</summary>
        public async FontGroupTask LoadAsync(string key, IProgress<float> progress)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            //== 이미 읽은 키면 같은 핸들의 결과를 돌려줍니다. 핸들을 두 번 열면 Release 한 번으로 내려가지 않기 때문입니다.
            AsyncOperationHandle<FontGroup> handle;
            if (!_handles.TryGetValue(key, out handle) || !handle.IsValid())
            {
                handle = Addressables.LoadAssetAsync<FontGroup>(key);
                _handles[key] = handle;
            }

            //== 핸들이 무효가 되면(기다리는 사이 Release 등) IsDone 과 Status 를 읽을 수 없으므로, 읽기 전마다 확인합니다.
            while (handle.IsValid() && !handle.IsDone)
            {
                if (progress != null)
                {
                    progress.Report(handle.PercentComplete);
                }

#if COCOALIB_UNITASK
                await Cysharp.Threading.Tasks.UniTask.Yield();
#else
                await System.Threading.Tasks.Task.Yield();
#endif
            }

            if (!handle.IsValid())
            {
                return null;
            }

            if (progress != null)
            {
                progress.Report(1f);
            }

            if (handle.Status != AsyncOperationStatus.Succeeded)
            {
                Log.Warning($"[AddressablesFontGroupLoader] '{key}' 폰트 그룹을 읽지 못했습니다: {handle.OperationException}", LogColor.Yellow);
                _handles.Remove(key);
                Addressables.Release(handle);
                return null;
            }

            return handle.Result;
        }

        /// <summary>키의 핸들을 놓습니다. 읽은 적 없는 키면 아무것도 하지 않습니다.</summary>
        public void Release(string key, FontGroup group)
        {
            AsyncOperationHandle<FontGroup> handle;
            if (key == null || !_handles.TryGetValue(key, out handle))
            {
                return;
            }

            _handles.Remove(key);
            if (handle.IsValid())
            {
                Addressables.Release(handle);
            }
        }

        #endregion
    }
}
