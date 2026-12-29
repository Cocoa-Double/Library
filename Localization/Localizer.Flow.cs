using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cocoa.Lib.Collection;
using Cocoa.Lib.Util;

#if COCOALIB_UNITASK
using LocalizationTask = Cysharp.Threading.Tasks.UniTask;
using BoolTask = Cysharp.Threading.Tasks.UniTask<bool>;
using BoolSource = Cysharp.Threading.Tasks.UniTaskCompletionSource<bool>;
#else
using LocalizationTask = System.Threading.Tasks.Task;
using BoolTask = System.Threading.Tasks.Task<bool>;
using BoolSource = System.Threading.Tasks.TaskCompletionSource<bool>;
#endif

namespace Cocoa.Lib.Localization
{
    public static partial class Localizer
    {
        #region Private Helpers - Flow

        //== 모든 await 뒤에서 세대 번호를 확인해, 이전 플레이의 흐름이 새 플레이의 정적 상태를 건드리지 않게 합니다.
        private static async BoolTask RunInitializeAsync(int epoch)
        {
            //== ① Unity Localization 설정 초기화
            ReportProgress(LocalizationStage.Settings, 0f, null);
            if (!LocalizationSettings.HasSettings)
            {
                Log.Error($"{LogTag} Localization Settings 에셋이 없습니다. Project Settings > Localization 에서 만들어 주세요.");
                return false;
            }

            bool settingsReady = await WaitHandleAsync(LocalizationSettings.InitializationOperation, LocalizationStage.Settings, 0f, InitSettingsEnd, null, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            if (!settingsReady)
            {
                Log.Error($"{LogTag} LocalizationSettings 초기화에 실패했습니다.");
                return false;
            }

            CollectAvailableLocales();
            if (_locales.Count == 0)
            {
                Log.Error($"{LogTag} 사용 가능한 Locale 이 없습니다. Localization Settings 의 Available Locales 를 확인하세요.");
                return false;
            }

            //== ② 시작 언어 결정
            ReportProgress(LocalizationStage.Language, InitSettingsEnd, null);
            int index = DecideInitialLocaleIndex();
            Locale locale = _locales[index];
            string code = _availableCodes[index];

            //== ③ 준비기. 초기화에서는 실패해도 계속합니다.
            await RunPreparersAsync(code, true, InitSettingsEnd, InitPrepareEnd, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            //== ④⑤ 미리 캐싱 모드의 테이블 적재와 펼치기. 필요할 때 조회 모드에서는 바로 끝납니다.
            await LoadLanguageDataAsync(locale, InitPrepareEnd, InitLoadEnd, 1f, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            //== ⑥ 적용.
            ApplyLocale(locale, code);
            _isReady = true;
            ReportProgress(LocalizationStage.Ready, 1f, null);
            Log.Info($"{LogTag} 초기화 완료: {code}", LogColor.Green);

            SafeEvent.Raise(BeforeTargetsNotified, code, LogTag, nameof(BeforeTargetsNotified));
            NotifyTargets(true);
            SafeEvent.Raise(LanguageInitialized, code, LogTag, nameof(LanguageInitialized));
            NotifyLanguageApplied(code);
            return true;
        }

        private static async BoolTask SwitchLanguageAsync(int index, int epoch)
        {
            Locale locale = _locales[index];
            string code = _availableCodes[index];

            ReportProgress(LocalizationStage.Prepare, 0f, null);
            bool prepared = await RunPreparersAsync(code, false, 0f, SwitchPrepareEnd, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            if (!prepared)
            {
                Log.Warning($"{LogTag} 준비기가 실패해 언어 전환을 취소합니다. 현재 언어({_currentCode})를 유지합니다: {code}");

                //== 실패 전에 새 언어를 준비한 준비기가 그 리소스를 풀 수 있도록, 지금 언어 기준으로 OnLanguageApplied 를 부릅니다("이 언어 말고는 모두 놓아도 됨").
                NotifyLanguageApplied(_currentCode);
                return false;
            }

            //== 새 언어의 데이터를 모두 만든 뒤에 한 번에 바꿉니다. 그 전까지의 조회는 이전 언어의 완전한 데이터를 봅니다.
            await LoadLanguageDataAsync(locale, SwitchPrepareEnd, SwitchLoadEnd, 1f, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            ApplyLocale(locale, code);

            Log.Info($"{LogTag} 언어 전환 완료: {code}", LogColor.Green);
            return await CompleteSwitchAsync(code, epoch);
        }

        //== 언어를 바꾼 뒤의 마무리입니다. 성공 경로와, 데이터를 바꾼 뒤 예외가 난 경로가 함께 씁니다.
        //== 선택 저장도 여기서 하므로 SelectedLocale 설정에서 예외가 난 경로도 똑같이 저장합니다. 저장 실패는 기록만 하고 마무리를 계속합니다.
        private static async BoolTask CompleteSwitchAsync(string code, int epoch)
        {
            if (_options.SaveSelection)
            {
                try
                {
                    PlayerPrefs.SetString(GetSelectionKey(), code);
                    PlayerPrefs.Save();
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} 언어 선택 저장 실패({code}): {e}");
                }
            }

            ReportProgress(LocalizationStage.Ready, 1f, null);
            SafeEvent.Raise(BeforeTargetsNotified, code, LogTag, nameof(BeforeTargetsNotified));
            NotifyTargets(false);
            SafeEvent.Raise(LanguageChanged, code, LogTag, nameof(LanguageChanged));

            //== 구독자가 다시 그린 화면이 한 번 렌더링된 뒤에 이전 언어 리소스를 풀도록 한 프레임 기다립니다.
            await AsyncCompat.NextFrame();
            if (epoch != _epoch)
            {
                return false;
            }

            NotifyLanguageApplied(code);
            return true;
        }

        //== catch 안에서 부르는 정리입니다. 여기서 다시 예외가 나도 바깥 정리(finally)가 막히지 않게 삼키고 남깁니다.
        private static void SafeDiscardPendingData()
        {
            try
            {
                DiscardPendingData();
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 대기 중인 언어 데이터 정리 중 예외 발생: {e}");
            }
        }

        //== 준비기를 등록 순서대로 하나씩 실행합니다. 구간 [from, to] 를 준비기 수로 똑같이 나눠 각자 0~1 로 보고하게 합니다.
        //== isInit 이면 실패를 경고로만 남기고 계속하며 항상 true 를, 아니면 첫 실패에서 false 를 돌려줍니다. 세대가 바뀌면 바로 false 입니다.
        private static async BoolTask RunPreparersAsync(string code, bool isInit, float from, float to, int epoch)
        {
            if (_preparers.Count == 0)
            {
                ReportProgress(LocalizationStage.Prepare, to, null);
                return true;
            }

            //== 실행 중에 Add/RemovePreparer 가 불려도 목록이 바뀌지 않게 복사합니다. 언어 전환 때만 만드는 배열이라 할당은 문제되지 않습니다.
            ILanguagePreparer[] snapshot = _preparers.ToArray();
            float span = (to - from) / snapshot.Length;
            for (int i = 0; i < snapshot.Length; i++)
            {
                ILanguagePreparer preparer = snapshot[i];
                string name = preparer.GetType().Name;
                float sliceFrom = from + span * i;
                SliceProgress slice = new SliceProgress(sliceFrom, sliceFrom + span, name, epoch);
                ReportProgress(LocalizationStage.Prepare, sliceFrom, name);

                bool succeeded;
                try
                {
                    succeeded = await preparer.PrepareAsync(code, slice);
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} 준비기 {name} 에서 예외 발생({code}): {e}");
                    succeeded = false;
                }
                finally
                {
                    slice.IsActive = false;
                }

                if (epoch != _epoch)
                {
                    return false;
                }

                if (!succeeded)
                {
                    if (!isInit)
                    {
                        return false;
                    }

                    //== 폰트 하나 때문에 게임이 시작되지 못하면 안 되므로 초기화에서는 계속합니다.
                    Log.Warning($"{LogTag} 준비기 {name} 가 실패했지만 초기화는 계속합니다: {code}");
                }
            }

            ReportProgress(LocalizationStage.Prepare, to, null);
            return true;
        }

        //== code 가 null 이면(초기화 전 실패) 부르지 않습니다.
        private static void NotifyLanguageApplied(string code)
        {
            if (_preparers.Count == 0 || code == null)
            {
                return;
            }

            //== 준비기마다 예외를 잡으므로 이 메서드는 catch 안에서 불러도 다시 예외를 던지지 않습니다.
            ILanguagePreparer[] snapshot = _preparers.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    snapshot[i].OnLanguageApplied(code);
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} 준비기 {snapshot[i]?.GetType().Name} 의 OnLanguageApplied 에서 예외 발생: {e}");
                }
            }
        }

        //== 데이터를 먼저 바꾼 뒤 SelectedLocale 을 바꿔, Unity 의 SelectedLocaleChanged 구독자가 Localizer 를 조회해도 새 언어를 보게 합니다.
        private static void ApplyLocale(Locale locale, string code)
        {
            ApplyLanguageData();
            SetCurrent(locale, code);
            LocalizationSettings.SelectedLocale = locale;
        }

        private static void SetCurrent(Locale locale, string code)
        {
            _currentLocale = locale;
            _currentCode = code;
#if !COCOALIB_LOCALIZATION_PRELOAD
            //== 필요할 때 조회 모드의 캐시 서식 경로만 씁니다. 미리 캐싱 모드는 언어 데이터에 CultureInfo 를 따로 둡니다.
            _currentCulture = locale.Identifier.CultureInfo;
#endif
        }

        private static void WarnIgnoredOptions(LocalizationOptions options, string reason)
        {
            if (options != null && !ReferenceEquals(options, _options))
            {
                Log.Warning($"{LogTag} {reason} 새로 넘긴 옵션은 무시합니다.");
            }
        }

        #endregion

        #region Private Helpers - Locales

        private static void CollectAvailableLocales()
        {
            _locales.Clear();
            _availableCodes.Clear();

            ILocalesProvider provider = LocalizationSettings.AvailableLocales;
            List<Locale> locales = provider != null ? provider.Locales : null;
            if (locales == null)
            {
                return;
            }

            for (int i = 0; i < locales.Count; i++)
            {
                Locale locale = locales[i];
                if (locale == null)
                {
                    continue;
                }

                string code = locale.Identifier.Code;
                if (string.IsNullOrEmpty(code))
                {
                    continue;
                }

                _locales.Add(locale);
                _availableCodes.Add(code);
            }
        }

        //== 저장된 선택 → 기기 언어 → 대체 언어 → 첫 번째 Locale 순서입니다.
        private static int DecideInitialLocaleIndex()
        {
            string chosen = null;
            if (_options.SaveSelection)
            {
                string saved = PlayerPrefs.GetString(GetSelectionKey(), string.Empty);
                if (!string.IsNullOrEmpty(saved))
                {
                    chosen = LanguageMatcher.FindBest(saved, _availableCodes);
                }
            }

            if (chosen == null)
            {
                chosen = MatchSystemLanguage();
            }

            if (chosen == null)
            {
                chosen = LanguageMatcher.FindBest(_options.FallbackCode, _availableCodes);
            }

            int index = chosen != null ? _availableCodes.IndexOf(chosen) : -1;
            return index >= 0 ? index : 0;
        }

        private static int FindLocaleIndex(string code)
        {
            string best = LanguageMatcher.FindBest(code, _availableCodes);
            return best != null ? _availableCodes.IndexOf(best) : -1;
        }

        private static int FindLocaleIndexOrWarn(string code)
        {
            int index = FindLocaleIndex(code);
            if (index < 0)
            {
                Log.Warning($"{LogTag} 사용할 수 없는 언어 코드입니다: {code}");
            }

            return index;
        }

        //== 미리 캐싱 모드에서 대체 언어 테이블을 고를 때도 씁니다. 사용할 수 없으면 null 입니다.
        private static Locale FindFallbackLocale()
        {
            string code = LanguageMatcher.FindBest(_options.FallbackCode, _availableCodes);
            if (code == null)
            {
                return null;
            }

            int index = _availableCodes.IndexOf(code);
            return index >= 0 ? _locales[index] : null;
        }

        private static string GetSelectionKey()
        {
            string key = _options != null ? _options.SelectionKey : null;
            return string.IsNullOrEmpty(key) ? LocalizationOptions.DefaultSelectionKey : key;
        }

        #endregion
    }
}
