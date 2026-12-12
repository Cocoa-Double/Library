#if !COCOALIB_LOCALIZATION_PRELOAD
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine.AddressableAssets;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cocoa.Lib.Util;

using Conditional = System.Diagnostics.ConditionalAttribute;
using StringEntryResult = UnityEngine.Localization.Settings.LocalizedDatabase<UnityEngine.Localization.Tables.StringTable, UnityEngine.Localization.Tables.StringTableEntry>.TableEntryResult;

#if COCOALIB_UNITASK
using LocalizationTask = Cysharp.Threading.Tasks.UniTask;
using BoolTask = Cysharp.Threading.Tasks.UniTask<bool>;
using BoolSource = Cysharp.Threading.Tasks.UniTaskCompletionSource<bool>;
using StringTask = Cysharp.Threading.Tasks.UniTask<string>;
using CachedText = System.String;
#else
using LocalizationTask = System.Threading.Tasks.Task;
using BoolTask = System.Threading.Tasks.Task<bool>;
using BoolSource = System.Threading.Tasks.TaskCompletionSource<bool>;
using StringTask = System.Threading.Tasks.Task<string>;
using CachedText = System.Threading.Tasks.Task<string>;
#endif

namespace Cocoa.Lib.Localization
{
    //== 필요할 때 조회 모드(COCOALIB_LOCALIZATION_PRELOAD 없음). 이 파일 전체가 그 기호가 없을 때만 컴파일되므로 비동기 조회 함수는 이 모드에서만 존재합니다.
    public static partial class Localizer
    {
        #region Nested Types

        //== 캐시 항목 하나. IsMissing 이면 없는 키를 기억한 부정 캐시이며 Text 는 키 자체입니다. FormatAsync 는 이 경우 서식을 적용하지 않고 키를 돌려줍니다.
        private readonly struct CacheEntry
        {
            public readonly CachedText Text;
            public readonly bool IsMissing;

            public CacheEntry(CachedText text, bool isMissing)
            {
                Text = text;
                IsMissing = isMissing;
            }
        }

        #endregion

        #region Constants

        //== 모드별 진행률 구간. 초기화: Settings 0~0.60, Prepare 0.60~1.0. 언어 전환: Prepare 0~1.0.
        private const float InitSettingsEnd = 0.60f;
        private const float InitPrepareEnd = 1f;
        private const float InitLoadEnd = 1f;
        private const float SwitchPrepareEnd = 1f;
        private const float SwitchLoadEnd = 1f;

        #endregion

        #region Fields

        //== 현재 언어 동안 유지하는 table → key → 완성된 문자열 캐시. 스마트 문자열은 전역 변수에 따라 결과가 달라질 수 있어 넣지 않습니다.
        //== 없는 키도 키 자체를 결과로 넣어(부정 캐시) 같은 누락을 다시 찾을 때 Unity 를 거치지 않습니다.
        //== 테이블 자체를 읽지 못한 경우(일시적 실패일 수 있음)는 부정 캐시에 넣지 않습니다.
        //== 값 타입 CachedText 는 UniTask 면 string(UniTask.FromResult 가 할당 없음), 아니면 저장할 때 한 번 만든 완료된 Task<string> 입니다. 그래서 캐시 적중은 어느 쪽이든 할당이 없습니다.
        private static readonly Dictionary<string, Dictionary<string, CacheEntry>> _cache = new Dictionary<string, Dictionary<string, CacheEntry>>(StringComparer.Ordinal);

        //== 현재 언어의 CultureInfo. 캐시된 일반 문자열에 FormatAsync 인자를 바로 적용할 때 씁니다. 공통 흐름의 SetCurrent 가 채웁니다.
        private static CultureInfo _currentCulture;

        //== 언어가 바뀔 때마다 1 씩 늘립니다. 조회를 시작할 때 값을 잡아 두고, 끝났을 때 달라졌으면 이전 언어의 결과를 새 언어 캐시에 넣지 않습니다.
        private static int _cacheGeneration;

        private static readonly HashSet<(string Table, string Key)> _warnedKeys = new HashSet<(string Table, string Key)>();
        private static readonly HashSet<(string Table, string Key)> _warnedFormats = new HashSet<(string Table, string Key)>();

        #endregion

        #region Public API - Lookup

        /// <summary>
        /// 현재 언어의 문자열을 비동기로 가져옵니다. 현재 언어에 없으면 Unity 프로젝트 설정의 대체 언어 규칙을 따르고, 끝내 없으면 key 를 그대로 돌려줍니다.
        /// </summary>
        /// <remarks>
        /// <para>
        /// 스마트 문자열이 아닌 결과와 없는 키는 현재 언어 동안 캐시합니다. 캐시에 있으면 Unity 를 거치지 않고 할당 없이 바로 완료된 작업을 돌려줍니다.
        /// 스마트 문자열은 매번 Unity 에 물어 서식을 적용합니다.
        /// </para>
        /// <para>
        /// 결과는 호출한 순간의 언어 기준입니다. 기다리는 사이 언어가 바뀌어도 이전 언어의 결과를 그대로 돌려주며(캐시에는 넣지 않음), 버릴지는 호출자가 정합니다.
        /// 필요하면 await 전후의 CurrentCode 를 비교하세요.
        /// </para>
        /// <para>초기화가 진행 중이면 끝날 때까지 기다립니다. 초기화를 시작하지 않았거나 실패했으면 key 를 돌려줍니다.</para>
        /// </remarks>
        public static StringTask GetAsync(string table, string key)
        {
            CacheEntry cached;
            if (TryGetCached(table, key, out cached))
            {
                return FromCached(cached.Text);
            }

            return LookupAsync(table, key, null);
        }

        /// <summary>
        /// 인자를 넣어 서식을 적용한 문자열을 비동기로 가져옵니다. 결과는 캐시하지 않습니다. 인자가 없으면 GetAsync 와 같습니다.
        /// </summary>
        /// <remarks>
        /// 키가 일반 문자열 캐시에 있으면 Unity 를 거치지 않고 현재 언어의 CultureInfo 로 string.Format 을 적용해 바로 돌려줍니다(Locale 의 사용자 정의 Formatter 는 반영되지 않음).
        /// 이 빠른 경로는 Unity 경로와 두 가지가 다릅니다. 대체 언어에서 가져온 항목에도 현재 언어의 CultureInfo 를 쓰고(Unity 는 대체 언어의 서식 규칙을 씀),
        /// 캐시된 문자열은 의사 현지화가 이미 적용된 결과라 서식과 의사 현지화의 적용 순서가 Unity 와 반대입니다. 숫자·날짜 서식이 언어마다 중요한 문구는 스마트 문자열로 두면 항상 Unity 경로를 탑니다.
        /// 캐시에 없는 키로 기억된 경우는 서식을 적용하지 않고 키를 그대로 돌려줍니다.
        /// 서식 오류는 에디터와 개발 빌드에서 (table, key) 마다 한 번 경고하고 원문을 돌려줍니다.
        /// GetAsync 와 같은 경로(StringDatabase.GetTableEntryAsync)로 항목을 찾은 뒤 StringTableEntry.GetLocalizedString(args) 로 서식을 적용합니다.
        /// 스마트 문자열은 Smart Format 으로, 일반 문자열은 string.Format 으로 적용되는 Unity 규칙을 그대로 따릅니다. 대체 언어는 Unity 프로젝트 설정을 따르고, 끝내 없으면 key 를 돌려줍니다.
        /// GetLocalizedStringAsync 대신 이 경로를 쓰는 이유는 핸들 수명이 문서화돼 있기 때문입니다(GetTableEntryAsync 의 핸들은 다음 업데이트에 자동 해제되며, 더 쓰려면 Acquire 해야 한다고 적혀 있습니다).
        /// 언어 변경과 결과의 관계는 GetAsync 와 같습니다.
        /// </remarks>
        public static StringTask FormatAsync(string table, string key, params object[] args)
        {
            if (args == null || args.Length == 0)
            {
                return GetAsync(table, key);
            }

            CacheEntry cached;
            if (TryGetCached(table, key, out cached))
            {
                if (cached.IsMissing)
                {
                    return FromCached(cached.Text);
                }

                return FromResult(FormatCached(table, key, ToText(cached.Text), args));
            }

            return LookupAsync(table, key, args);
        }

        #endregion

        #region Private Helpers - Lookup

        //== args 가 null 이면 GetAsync(인자 없음, 일반 항목과 없는 키는 캐시), 아니면 FormatAsync(서식 적용, 캐시 안 함)입니다.
        //== 세대 번호가 바뀌면(도메인 리로드를 끈 에디터의 새 플레이) 결과를 캐시하지 않고, 이전 플레이의 핸들도 놓지 않습니다.
        private static async StringTask LookupAsync(string table, string key, object[] args)
        {
            if (string.IsNullOrEmpty(table) || string.IsNullOrEmpty(key))
            {
                return key ?? string.Empty;
            }

            int epoch = _epoch;
            if (!await EnsureReadyAsync() || epoch != _epoch)
            {
                return key;
            }

            //== 요청한 순간의 언어로 묻습니다. SelectedLocale 이 아니라 잡아 둔 Locale 을 넘겨, 결과가 어느 언어인지 분명하게 합니다.
            Locale locale = _currentLocale;
            int generation = _cacheGeneration;

            AsyncOperationHandle<StringEntryResult> handle;
            try
            {
                handle = LocalizationSettings.StringDatabase.GetTableEntryAsync(table, key, locale, FallbackBehavior.UseProjectSettings);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} '{table}/{key}' 항목 요청 실패: {e}", LogColor.Red);
                return key;
            }

            if (!handle.IsValid())
            {
                return key;
            }

            //== GetTableEntryAsync 의 핸들은 완료 뒤 다음 업데이트에 자동 해제된다고 문서화돼 있습니다.
            //== Task 로 이어지는 시점이 그보다 늦을 수 있으므로 우리 몫의 참조를 잡아 결과를 읽을 때까지 살려 두고, 읽은 뒤 놓습니다.
            //== Addressables 2.x 에는 제네릭 Acquire 오버로드도 있어, 비제네릭 핸들로 바꿔 어느 버전에서나 같은 오버로드를 고르게 합니다.
            Addressables.ResourceManager.Acquire((AsyncOperationHandle)handle);
            try
            {
                if (!handle.IsDone)
                {
                    await handle.Task;
                    if (epoch != _epoch)
                    {
                        return key;
                    }
                }

                if (handle.Status != AsyncOperationStatus.Succeeded)
                {
                    Log.Warning($"{LogTag} '{table}/{key}' 항목 가져오기 실패: {handle.OperationException}", LogColor.Yellow);
                    return key;
                }

                bool canCache = generation == _cacheGeneration;
                StringEntryResult result = handle.Result;
                StringTableEntry entry = result.Entry;
                if (entry == null)
                {
                    WarnMissingKey(table, key);

                    //== 테이블은 읽었는데 키가 없을 때만 기억합니다. 테이블을 못 읽은 경우는 다음 조회에서 다시 시도합니다.
                    if (canCache && result.Table != null)
                    {
                        StoreCache(table, key, key, true);
                    }

                    return key;
                }

                if (args != null)
                {
                    try
                    {
                        return entry.GetLocalizedString(args);
                    }
                    catch (Exception e)
                    {
                        WarnFormatFailed(table, key, e.Message);
                        return entry.Value ?? key;
                    }
                }

                string text = entry.GetLocalizedString();
                if (!entry.IsSmart && canCache)
                {
                    StoreCache(table, key, text, false);
                }

                return text;
            }
            catch (Exception e)
            {
                if (epoch == _epoch)
                {
                    Log.Error($"{LogTag} '{table}/{key}' 문자열 처리 실패: {e}", LogColor.Red);
                }

                return key;
            }
            finally
            {
                if (epoch == _epoch)
                {
                    Addressables.Release((AsyncOperationHandle)handle);
                }
            }
        }

        //== 초기화가 끝났으면 바로, 진행 중이면 끝날 때까지 기다린 뒤 IsReady 를 돌려줍니다.
        private static async BoolTask EnsureReadyAsync()
        {
            if (_isReady)
            {
                return true;
            }

            BoolSource pending = _initSource;
            if (pending == null)
            {
                Log.Warning($"{LogTag} 초기화 전에 조회했습니다. 키를 그대로 돌려줍니다. InitializeAsync 를 먼저 호출하세요.", LogColor.Yellow);
                return false;
            }

            await pending.Task;
            return _isReady;
        }

        private static bool TryGetCached(string table, string key, out CacheEntry cached)
        {
            cached = default;
            if (!_isReady || table == null || key == null)
            {
                return false;
            }

            Dictionary<string, CacheEntry> entries;
            return _cache.TryGetValue(table, out entries) && entries.TryGetValue(key, out cached);
        }

        private static void StoreCache(string table, string key, string text, bool isMissing)
        {
            Dictionary<string, CacheEntry> entries;
            if (!_cache.TryGetValue(table, out entries))
            {
                entries = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
                _cache.Add(table, entries);
            }

#if COCOALIB_UNITASK
            entries[key] = new CacheEntry(text, isMissing);
#else
            //== 완료된 Task 를 저장할 때 한 번만 만들어, 이후 적중은 같은 Task 를 그대로 돌려줍니다.
            entries[key] = new CacheEntry(System.Threading.Tasks.Task.FromResult(text), isMissing);
#endif
        }

        private static StringTask FromCached(CachedText cached)
        {
#if COCOALIB_UNITASK
            return Cysharp.Threading.Tasks.UniTask.FromResult(cached);
#else
            return cached;
#endif
        }

        private static string ToText(CachedText cached)
        {
#if COCOALIB_UNITASK
            return cached;
#else
            //== 캐시에는 완료된 Task 만 넣으므로 Result 는 기다리지 않습니다.
            return cached.Result;
#endif
        }

        private static StringTask FromResult(string value)
        {
#if COCOALIB_UNITASK
            return Cysharp.Threading.Tasks.UniTask.FromResult(value);
#else
            return System.Threading.Tasks.Task.FromResult(value);
#endif
        }

        //== 캐시된 일반 문자열에 인자를 적용합니다. 없는 키로 기억된 항목은 호출 전에 걸러져 여기로 오지 않습니다.
        private static string FormatCached(string table, string key, string text, object[] args)
        {
            CultureInfo culture = _currentCulture ?? CultureInfo.CurrentCulture;
            try
            {
                return string.Format(culture, text, args);
            }
            catch (Exception e)
            {
                WarnFormatFailed(table, key, e.Message);
                return text;
            }
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnMissingKey(string table, string key)
        {
            if (_warnedKeys.Add((table, key)))
            {
                Log.Warning($"{LogTag} '{table}' 테이블에 '{key}' 가 없습니다(대체 언어 포함). 키를 그대로 돌려줍니다.", LogColor.Yellow);
            }
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnFormatFailed(string table, string key, string message)
        {
            if (_warnedFormats.Add((table, key)))
            {
                Log.Warning($"{LogTag} '{table}/{key}' 서식 적용 실패, 원문을 돌려줍니다: {message}", LogColor.Yellow);
            }
        }

        #endregion

        #region Private Helpers - Language Data

        //== 필요할 때 조회 모드는 미리 읽을 데이터가 없습니다. 공통 흐름이 같은 이름을 부르도록 빈 구현을 둡니다.
        private static LocalizationTask LoadLanguageDataAsync(Locale locale, float from, float loadEnd, float to, int epoch)
        {
            return LocalizationTask.CompletedTask;
        }

        //== 언어가 바뀌면 이전 언어의 캐시를 버립니다. 세대 번호를 올려, 진행 중인 이전 언어 조회의 결과가 새 캐시에 들어가지 않게 합니다.
        private static void ApplyLanguageData()
        {
            _cache.Clear();
            _cacheGeneration++;
            _warnedKeys.Clear();
            _warnedFormats.Clear();
        }

        private static void DiscardPendingData()
        {
        }

        //== 필요할 때 조회 모드는 오래 잡아 두는 핸들이 없으므로 캐시만 비웁니다. 진행 중인 이전 플레이의 조회는 세대 번호로 막습니다.
        private static void ResetModeState()
        {
            _cache.Clear();
            _cacheGeneration = 0;
            _currentCulture = null;
            _warnedKeys.Clear();
            _warnedFormats.Clear();
        }

        #endregion
    }
}
#endif
