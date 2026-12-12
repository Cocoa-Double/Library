using System;

#if COCOALIB_UNITASK
using BoolTask = Cysharp.Threading.Tasks.UniTask<bool>;
#else
using BoolTask = System.Threading.Tasks.Task<bool>;
#endif

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 언어가 바뀌기 전에 그 언어에 필요한 리소스(폰트, 언어별 스프라이트, 음성 번들 등)를 준비하는 확장 지점입니다. Localizer.AddPreparer 로 등록합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 반환 타입 BoolTask 는 파일 맨 위의 using 별칭입니다. C# 9 는 열린 제네릭을 별칭으로 만들 수 없어 닫힌 타입을 그대로 적습니다.
    /// UniTask(com.cysharp.unitask 2.3.0 이상)가 설치돼 COCOALIB_UNITASK 가 정의되면 UniTask&lt;bool&gt;, 아니면 System.Threading.Tasks.Task&lt;bool&gt; 입니다.
    /// 구현하는 쪽은 자기 프로젝트에 맞는 실제 타입을 적으면 됩니다.
    /// </para>
    /// <para>
    /// 준비기는 등록한 순서대로 하나씩 실행됩니다. 실패(false 반환 또는 예외)의 의미는 시점마다 다릅니다.
    /// 초기화 중이면 경고만 남기고 계속합니다. 폰트 하나 때문에 게임이 시작되지 못하면 안 되기 때문입니다.
    /// 언어 전환 중이면 전환을 취소하고 지금 언어를 유지합니다. 글자가 깨지는 화면으로 넘어가지 않기 위해서입니다.
    /// </para>
    /// <para>
    /// OnLanguageApplied(code) 의 뜻은 "지금 적용된 언어는 code 이니, 그 밖의 언어 리소스는 모두 놓아도 된다" 입니다.
    /// 전환이 성공했을 때뿐 아니라 실패했을 때도 지금 언어 코드로 불립니다. 실패 전에 새 언어를 이미 준비한 준비기가 그 리소스를 풀 수 있게 하기 위해서입니다.
    /// </para>
    /// <para>
    /// PrepareAsync 안에서 Localizer.InitializeAsync 나 SetLanguageAsync 를 기다리지 마세요. 그 작업은 이 준비가 끝나기를 기다리므로 서로 영원히 기다립니다(교착).
    /// 취소나 시간 제한은 없습니다. 끝나지 않는 PrepareAsync 는 그 뒤의 모든 언어 전환을 막으므로, 네트워크 다운로드처럼 오래 걸릴 수 있는 준비는 직접 시간 제한을 두고 false 를 돌려주세요.
    /// </para>
    /// <code>
    /// public sealed class FontPreparer : ILanguagePreparer
    /// {
    ///     public async UniTask&lt;bool&gt; PrepareAsync(string code, IProgress&lt;float&gt; progress)
    ///     {
    ///         TMP_FontAsset font = await LoadFontAsync(code, progress);   // 0~1 로 보고하면 Localizer 가 전체 진행률의 한 조각으로 옮깁니다
    ///         return font != null;
    ///     }
    ///
    ///     public void OnLanguageApplied(string code) { ReleaseFontsExcept(code); }
    /// }
    /// </code>
    /// </remarks>
    public interface ILanguagePreparer
    {
        /// <summary>
        /// code 언어로 바꾸기 전에 필요한 리소스를 준비합니다. 성공하면 true 를 돌려주세요.
        /// </summary>
        /// <param name="code">바꿀 언어 코드. Localizer.AvailableCodes 의 값 중 하나입니다.</param>
        /// <param name="progress">이 준비기의 진행률(0~1). 보고하지 않아도 됩니다. 준비가 끝난 뒤의 보고는 무시됩니다.</param>
        BoolTask PrepareAsync(string code, IProgress<float> progress);

        /// <summary>
        /// 언어가 적용된 뒤(또는 전환이 실패해 지금 언어가 유지된 뒤) 호출됩니다. code 이외의 언어 리소스를 풀기에 알맞은 시점입니다.
        /// </summary>
        /// <remarks>
        /// 언어 전환에서는 LanguageChanged 이벤트를 보낸 다음 프레임에 호출합니다. 화면이 새 언어로 다시 그려진 뒤에 이전 폰트를 풀어야 빈 글자가 잠깐 보이지 않습니다.
        /// 전환이 실패하면 바뀌지 않은 지금 언어 코드로 호출합니다. 어느 경우든 code 이외의 언어 리소스를 정리하면 됩니다.
        /// </remarks>
        void OnLanguageApplied(string code);
    }
}
