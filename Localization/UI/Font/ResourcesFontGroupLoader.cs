using System;
using UnityEngine;

#if COCOALIB_UNITASK
using FontGroupTask = Cysharp.Threading.Tasks.UniTask<Cocoa.Lib.Localization.FontGroup>;
#else
using FontGroupTask = System.Threading.Tasks.Task<Cocoa.Lib.Localization.FontGroup>;
#endif

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// Resources 폴더에서 FontGroup 을 읽습니다. 키는 Resources 기준 경로(확장자 없음)입니다. LocalizedFonts 의 기본 로더입니다.
    /// </summary>
    /// <remarks>
    /// Resources 에서 읽은 에셋은 개별로 놓을 수 없어 Release 는 아무것도 하지 않습니다. 메모리는 Resources.UnloadUnusedAssets 가 돌려받습니다.
    /// UnloadUnusedAssets 는 모든 에셋을 훑는 무거운 호출이라 기본은 전환 때 자동으로 부르지 않습니다. 로딩 화면에서 LocalizedFonts.UnloadUnusedFonts 를 부르거나,
    /// 전환마다 부르려면 UnloadUnusedAssetsAfterSwitch 를 켜세요. 이전 폰트를 정확히 바로 놓아야 하면 AddressablesFontGroupLoader 를 권합니다.
    /// </remarks>
    public sealed class ResourcesFontGroupLoader : IFontGroupLoader
    {
        #region Properties

        //== 설정 객체라 auto-property 로 둡니다.

        /// <summary>언어를 바꾼 뒤 Resources.UnloadUnusedAssets 를 부를지. 기본값은 false 입니다(로딩 화면에서 LocalizedFonts.UnloadUnusedFonts 를 부르세요).</summary>
        public bool UnloadUnusedAssetsAfterSwitch { get; set; }

        bool IFontGroupLoader.UnloadUnusedAssetsAfterRelease
        {
            get { return UnloadUnusedAssetsAfterSwitch; }
        }

        #endregion

        #region Public API

        /// <summary>Resources.LoadAsync 로 읽으며 프레임마다 진행률을 보고합니다. 없으면 null 입니다.</summary>
        public async FontGroupTask LoadAsync(string key, IProgress<float> progress)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            ResourceRequest request = Resources.LoadAsync<FontGroup>(key);
            while (!request.isDone)
            {
                if (progress != null)
                {
                    progress.Report(request.progress);
                }

#if COCOALIB_UNITASK
                await Cysharp.Threading.Tasks.UniTask.Yield();
#else
                await System.Threading.Tasks.Task.Yield();
#endif
            }

            if (progress != null)
            {
                progress.Report(1f);
            }

            return request.asset as FontGroup;
        }

        /// <summary>Resources 에셋은 개별로 놓을 수 없어 아무것도 하지 않습니다. 메모리는 UnloadUnusedAssets 가 돌려받습니다.</summary>
        public void Release(string key, FontGroup group)
        {
        }

        #endregion
    }
}
