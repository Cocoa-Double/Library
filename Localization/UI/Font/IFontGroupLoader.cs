using System;

#if COCOALIB_UNITASK
using FontGroupTask = Cysharp.Threading.Tasks.UniTask<Cocoa.Lib.Localization.FontGroup>;
#else
using FontGroupTask = System.Threading.Tasks.Task<Cocoa.Lib.Localization.FontGroup>;
#endif

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// LocalizedFontSettings 의 키로 FontGroup 을 읽고 놓는 방법입니다. 기본 구현은 ResourcesFontGroupLoader 와 AddressablesFontGroupLoader 입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 반환 타입 FontGroupTask 는 파일 맨 위의 using 별칭입니다. UniTask 가 설치돼 COCOALIB_UNITASK 가 정의되면 UniTask&lt;FontGroup&gt;, 아니면 Task&lt;FontGroup&gt; 입니다.
    /// 직접 구현할 때는 자기 프로젝트에 맞는 실제 타입을 적으면 됩니다.
    /// </para>
    /// <para>
    /// LocalizedFonts 는 같은 키를 Release 하기 전에 다시 LoadAsync 하지 않습니다. 언어가 바뀌어도 키가 같으면 읽지도 놓지도 않습니다.
    /// 메인 스레드에서만 불립니다.
    /// </para>
    /// </remarks>
    public interface IFontGroupLoader
    {
        /// <summary>
        /// 이전 폰트를 놓은 뒤 Resources.UnloadUnusedAssets 를 불러야 하는지. Resources 처럼 놓기만으로 메모리가 풀리지 않는 방식이면 true 입니다.
        /// </summary>
        bool UnloadUnusedAssetsAfterRelease { get; }

        /// <summary>키의 FontGroup 을 읽습니다. 없거나 실패하면 null 을 돌려주세요. progress 는 0~1 이며 null 일 수 있습니다.</summary>
        FontGroupTask LoadAsync(string key, IProgress<float> progress);

        /// <summary>LoadAsync 로 읽은 그룹을 놓습니다. 이 뒤로 LocalizedFonts 는 그 그룹을 쓰지 않습니다.</summary>
        void Release(string key, FontGroup group);
    }
}
