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

        //== 테이블 참조 + 항목 참조를 캐시 키 하나로 묶습니다. 문자열을 이어 붙이지 않아 조회마다 할당이 없습니다.
        //== Unity 참조 타입의 Equals/GetHashCode 구현에 기대지 않고, 참조 종류에 맞는 값(이름, GUID, 키 이름, 키 ID)만 직접 비교합니다.
        //== 같은 테이블을 이름과 GUID 로 따로 가리키면 캐시 칸이 둘이 될 뿐 결과는 같습니다.
        private readonly struct ReferenceKey : IEquatable<ReferenceKey>
        {
            public readonly string TableName;
            public readonly Guid TableGuid;
            public readonly string EntryName;
            public readonly long EntryId;
            public readonly bool IsTableGuid;
            public readonly bool IsEntryId;

            private ReferenceKey(string tableName, Guid tableGuid, bool isTableGuid, string entryName, long entryId, bool isEntryId)
            {
                TableName = tableName;
                TableGuid = tableGuid;
                IsTableGuid = isTableGuid;
                EntryName = entryName;
                EntryId = entryId;
                IsEntryId = isEntryId;
            }

            //== 비어 있는 참조면 false 입니다. 참조 종류에 맞는 속성만 읽습니다.
            public static bool TryCreate(TableReference table, TableEntryReference entry, out ReferenceKey key)
            {
                key = default;
                string tableName = null;
                Guid tableGuid = Guid.Empty;
                bool isTableGuid;
                switch (table.ReferenceType)
                {
                    case TableReference.Type.Name:
                        {
                            tableName = table.TableCollectionName;
                            if (string.IsNullOrEmpty(tableName))
                            {
                                return false;
                            }

                            isTableGuid = false;
                            break;
                        }
                    case TableReference.Type.Guid:
                        {
                            tableGuid = table.TableCollectionNameGuid;
                            isTableGuid = true;
                            break;
                        }
                    default:
                        {
                            return false;
                        }
                }

                switch (entry.ReferenceType)
                {
                    case TableEntryReference.Type.Name:
                        {
                            string entryName = entry.Key;
                            if (string.IsNullOrEmpty(entryName))
                            {
                                return false;
                            }

                            key = new ReferenceKey(tableName, tableGuid, isTableGuid, entryName, 0L, false);
                            return true;
                        }
                    case TableEntryReference.Type.Id:
                        {
                            key = new ReferenceKey(tableName, tableGuid, isTableGuid, null, entry.KeyId, true);
                            return true;
                        }
                    default:
                        {
                            return false;
                        }
                }
            }

            public bool Equals(ReferenceKey other)
            {
                return IsTableGuid == other.IsTableGuid
                    && IsEntryId == other.IsEntryId
                    && TableGuid == other.TableGuid
                    && EntryId == other.EntryId
                    && string.Equals(TableName, other.TableName, StringComparison.Ordinal)
                    && string.Equals(EntryName, other.EntryName, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is ReferenceKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = IsTableGuid ? TableGuid.GetHashCode() : (TableName != null ? TableName.GetHashCode() : 0);
                    hash = hash * 31 + (IsEntryId ? EntryId.GetHashCode() : (EntryName != null ? EntryName.GetHashCode() : 0));
                    return hash;
                }
            }

            //== 로그에만 씁니다.
            public override string ToString()
            {
                string table = IsTableGuid ? TableGuid.ToString() : TableName;
                string entry = IsEntryId ? "#" + EntryId : EntryName;
                return table + "/" + entry;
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

        //== 참조(TableReference, TableEntryReference)로 조회한 결과의 캐시. 규칙은 _cache 와 같습니다.
        private static readonly Dictionary<ReferenceKey, CacheEntry> _referenceCache = new Dictionary<ReferenceKey, CacheEntry>();

        //== 현재 언어의 CultureInfo. 캐시된 일반 문자열에 FormatAsync 인자를 바로 적용할 때 씁니다. 공통 흐름의 SetCurrent 가 채웁니다.
        private static CultureInfo _currentCulture;

        //== 언어가 바뀔 때마다 1 씩 늘립니다. 조회를 시작할 때 값을 잡아 두고, 끝났을 때 달라졌으면 이전 언어의 결과를 새 언어 캐시에 넣지 않습니다.
        private static int _cacheGeneration;

        private static readonly HashSet<(string Table, string Key)> _warnedKeys = new HashSet<(string Table, string Key)>();
        private static readonly HashSet<(string Table, string Key)> _warnedFormats = new HashSet<(string Table, string Key)>();
        private static readonly HashSet<ReferenceKey> _warnedReferences = new HashSet<ReferenceKey>();
        private static readonly HashSet<ReferenceKey> _warnedReferenceFormats = new HashSet<ReferenceKey>();

        //== 진행 중인 인자 없는 조회. 같은 키를 동시에 찾는 호출자는 이 작업을 함께 기다려 Unity 조회가 한 번만 일어납니다. 언어가 바뀌면 비웁니다.
        private static readonly Dictionary<(string Table, string Key), StringTask> _inflight = new Dictionary<(string Table, string Key), StringTask>();
        private static readonly Dictionary<ReferenceKey, StringTask> _referenceInflight = new Dictionary<ReferenceKey, StringTask>();

#if !COCOALIB_UNITASK
        //== 빈 문자열과 null 결과에 쓰는 완료된 Task. Task.FromResult 는 부를 때마다 할당하므로 미리 하나씩 만들어 둡니다.
        private static readonly System.Threading.Tasks.Task<string> _emptyTask = System.Threading.Tasks.Task.FromResult(string.Empty);
        private static readonly System.Threading.Tasks.Task<string> _nullTask = System.Threading.Tasks.Task.FromResult<string>(null);
#endif

        #endregion

        #region Public API - Lookup

        /// <summary>
        /// 현재 언어의 문자열을 비동기로 가져옵니다. 현재 언어에 없으면 Unity 프로젝트 설정의 대체 언어 규칙을 따르고, 끝내 없으면 key 를 그대로 돌려줍니다.
        /// </summary>
        /// <remarks>
        /// <para>
        /// 스마트 문자열이 아닌 결과와 없는 키는 현재 언어 동안 캐시합니다. 캐시에 있으면 Unity 를 거치지 않고 할당 없이 바로 완료된 작업을 돌려줍니다.
        /// 스마트 문자열은 매번 Unity 에 물어 서식을 적용합니다.
        /// 같은 키를 동시에 여러 곳에서 찾으면(언어 전환 직후 같은 문구를 쓰는 컴포넌트 여럿) 진행 중인 조회 하나를 함께 기다려 Unity 조회는 한 번만 합니다.
        /// </para>
        /// <para>
        /// 결과는 호출한 순간의 언어 기준입니다. 기다리는 사이 언어가 바뀌어도 이전 언어의 결과를 그대로 돌려주며(캐시에는 넣지 않음), 버릴지는 호출자가 정합니다.
        /// 필요하면 await 전후의 CurrentCode 를 비교하세요.
        /// </para>
        /// <para>초기화가 진행 중이면 끝날 때까지 기다립니다. 초기화를 시작하지 않았거나 실패했으면 key 를 돌려줍니다.</para>
        /// </remarks>
        public static StringTask GetAsync(string table, string key)
        {
            if (string.IsNullOrEmpty(table) || string.IsNullOrEmpty(key))
            {
                return FromResult(key ?? string.Empty);
            }

            CacheEntry cached;
            if (TryGetCached(table, key, out cached))
            {
                return FromCached(cached.Text);
            }

            StringTask running;
            if (_inflight.TryGetValue((table, key), out running))
            {
                return running;
            }

            StringTask task = LookupCoreAsync(table, key, null, table, key, false, default, true);
            return ShareInflight(task, table, key);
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
        /// 캐시에 없으면 GetAsync 와 같은 경로(StringDatabase.GetTableEntryAsync)로 항목을 찾은 뒤 StringTableEntry.GetLocalizedString(args) 로 서식을 적용합니다.
        /// GetLocalizedStringAsync 대신 이 경로를 쓰는 이유는 핸들 수명이 문서화돼 있기 때문입니다(GetTableEntryAsync 의 핸들은 다음 업데이트에 자동 해제되며, 더 쓰려면 Acquire 해야 한다고 적혀 있습니다).
        /// 언어 변경과 결과의 관계는 GetAsync 와 같습니다.
        /// </remarks>
        public static StringTask FormatAsync(string table, string key, params object[] args)
        {
            if (args == null || args.Length == 0)
            {
                return GetAsync(table, key);
            }

            if (string.IsNullOrEmpty(table) || string.IsNullOrEmpty(key))
            {
                return FromResult(key ?? string.Empty);
            }

            CacheEntry cached;
            if (TryGetCached(table, key, out cached))
            {
                if (cached.IsMissing)
                {
                    return FromCached(cached.Text);
                }

                string text = ToText(cached.Text);
                string formatted;
                string error;
                if (!TryApplyFormat(text, args, out formatted, out error))
                {
                    WarnFormatFailed(table, key, error);
                    return FromCached(cached.Text);
                }

                return FromResult(formatted);
            }

            return LookupCoreAsync(table, key, args, table, key, false, default, false);
        }

        #endregion

        #region Public API - Lookup (Reference)

        /// <summary>
        /// LocalizedString 등에 저장된 테이블·항목 참조로 현재 언어의 문자열을 비동기로 가져옵니다. 규칙, 캐시, 동시 조회 공유는 GetAsync(string, string) 과 같습니다.
        /// </summary>
        /// <remarks>
        /// <para>
        /// 테이블은 Table Collection 이름 또는 GUID, 항목은 키 이름 또는 키 ID 로 가리킬 수 있으며 StringDatabase.GetTableEntryAsync 에 그대로 넘깁니다.
        /// 캐시 키는 참조의 값(이름, GUID, 키 ID)으로 만들어 문자열을 이어 붙이지 않습니다. 비어 있는 참조는 빈 문자열입니다.
        /// </para>
        /// <para>
        /// 없으면 키 이름을 돌려줍니다. 키 이름을 알 수 없는 ID 참조는 진단용 "{테이블}/#{ID}" 를 돌려줍니다.
        /// </para>
        /// <para>
        /// (string, string) 오버로드와 이름이 같습니다. 문자열 두 개로 부르면 사용자 정의 변환이 필요 없는 그 오버로드가 골라집니다.
        /// 참조와 문자열을 섞거나(GetAsync(tableRef, "key")) GetAsync(null, null) 처럼 부르면 컴파일러가 하나를 고르지 못할 수 있으니, (TableEntryReference)"key" 처럼 명시적으로 바꿔 넘기세요.
        /// </para>
        /// </remarks>
        public static StringTask GetAsync(TableReference table, TableEntryReference entry)
        {
            ReferenceKey referenceKey;
            if (!ReferenceKey.TryCreate(table, entry, out referenceKey))
            {
                return FromResult(string.Empty);
            }

            //== 없는 항목으로 기억된 캐시에는 진단 문자열이 들어 있으므로 그대로 돌려줍니다.
            CacheEntry cached;
            if (_isReady && _referenceCache.TryGetValue(referenceKey, out cached))
            {
                return FromCached(cached.Text);
            }

            return WithMissingTextAsync(LookupReference(table, entry, referenceKey), referenceKey);
        }

        /// <summary>참조로 찾은 문자열에 인자를 넣어 서식을 적용합니다. 규칙은 FormatAsync(string, string, object[]) 와, 없을 때의 반환값은 GetAsync(TableReference, TableEntryReference) 와 같습니다.</summary>
        public static StringTask FormatAsync(TableReference table, TableEntryReference entry, params object[] args)
        {
            if (args == null || args.Length == 0)
            {
                return GetAsync(table, entry);
            }

            ReferenceKey referenceKey;
            if (!ReferenceKey.TryCreate(table, entry, out referenceKey))
            {
                return FromResult(string.Empty);
            }

            CacheEntry cached;
            if (_isReady && _referenceCache.TryGetValue(referenceKey, out cached))
            {
                return cached.IsMissing ? FromCached(cached.Text) : FromResult(FormatCachedReference(referenceKey, ToText(cached.Text), args));
            }

            return WithMissingTextAsync(LookupCoreAsync(table, entry, args, null, null, true, referenceKey, false), referenceKey);
        }

        #endregion

        #region Internal API - Components

        //== UI 컴포넌트 전용. 찾으면 글자(args 가 있으면 서식 적용), 없거나 실패하면 null 입니다.
        //== 공개 GetAsync 는 없을 때 키 이름이나 진단 문자열을 돌려주지만, 컴포넌트는 그 문자열로 디자이너가 넣어 둔 글자를 덮지 않도록 실패를 구분해야 합니다.
        //== 캐시와 동시 조회 공유는 공개 경로와 같이 씁니다(본체는 참조 조회에서 없으면 null 을 돌려줍니다).
        internal static StringTask GetOrNullAsync(TableReference table, TableEntryReference entry, object[] args)
        {
            ReferenceKey referenceKey;
            if (!ReferenceKey.TryCreate(table, entry, out referenceKey))
            {
                return FromResult(null);
            }

            bool hasArgs = args != null && args.Length > 0;
            CacheEntry cached;
            if (_isReady && _referenceCache.TryGetValue(referenceKey, out cached))
            {
                if (cached.IsMissing)
                {
                    return FromResult(null);
                }

                return hasArgs ? FromResult(FormatCachedReference(referenceKey, ToText(cached.Text), args)) : FromCached(cached.Text);
            }

            return hasArgs ? LookupCoreAsync(table, entry, args, null, null, true, referenceKey, false) : LookupReference(table, entry, referenceKey);
        }

        #endregion

        #region Private Helpers - Lookup

        //== 인자 없는 참조 조회. 진행 중인 같은 조회가 있으면 그것을 함께 기다립니다. 결과는 없으면 null 입니다.
        private static StringTask LookupReference(TableReference table, TableEntryReference entry, ReferenceKey referenceKey)
        {
            StringTask running;
            if (_referenceInflight.TryGetValue(referenceKey, out running))
            {
                return running;
            }

            StringTask task = LookupCoreAsync(table, entry, null, null, null, true, referenceKey, true);
            return ShareReferenceInflight(task, referenceKey);
        }

        //== 진행 중인 조회를 공유 목록에 올립니다. 이미 끝났으면(캐시 적중이나 동기 완료) 올리지 않습니다.
        //== 본체가 동기로 끝나면 본체의 finally 가 목록에서 빼는 시점이 올리기보다 앞서므로, 끝난 작업을 올리면 영원히 남기 때문입니다.
        //== UniTask 는 한 번만 기다릴 수 있으므로 Preserve 로 여러 번 기다릴 수 있게 바꿔 올립니다. Task 는 그대로 공유합니다.
        private static StringTask ShareInflight(StringTask task, string table, string key)
        {
            if (IsCompleted(task))
            {
                return task;
            }

#if COCOALIB_UNITASK
            task = task.Preserve();
#endif
            _inflight[(table, key)] = task;
            return task;
        }

        private static StringTask ShareReferenceInflight(StringTask task, ReferenceKey referenceKey)
        {
            if (IsCompleted(task))
            {
                return task;
            }

#if COCOALIB_UNITASK
            task = task.Preserve();
#endif
            _referenceInflight[referenceKey] = task;
            return task;
        }

        private static bool IsCompleted(StringTask task)
        {
#if COCOALIB_UNITASK
            return task.Status != Cysharp.Threading.Tasks.UniTaskStatus.Pending;
#else
            return task.IsCompleted;
#endif
        }

        //== 공개 참조 조회용. 본체가 없다고(null) 돌려주면 키 이름이나 진단 문자열로 바꿉니다. 캐시에 없을 때만 지나가는 경로라 상태 기계 할당은 문제되지 않습니다.
        private static async StringTask WithMissingTextAsync(StringTask task, ReferenceKey referenceKey)
        {
            string text = await task;
            return text ?? (referenceKey.EntryName ?? referenceKey.ToString());
        }

        //== 문자열 조회와 참조 조회가 함께 쓰는 본체입니다. byReference 면 캐시와 경고를 referenceKey 기준으로, 아니면 (table, key) 기준으로 합니다.
        //== 찾지 못했거나 실패했을 때의 반환값은 문자열 조회면 key, 참조 조회면 null 입니다(공개 참조 API 가 키 이름이나 진단 문자열로 바꿉니다).
        //== shared 면 이 조회가 동시 조회 공유 목록에 올라가 있으므로, 끝날 때 같은 세대일 때만 목록에서 뺍니다(언어가 바뀌면 목록은 통째로 비워집니다).
        private static async StringTask LookupCoreAsync(TableReference tableReference, TableEntryReference entryReference, object[] args, string table, string key, bool byReference, ReferenceKey referenceKey, bool shared)
        {
            string missingText = byReference ? null : key;
            int epoch = _epoch;
            int startGeneration = _cacheGeneration;
            try
            {
                if (!await EnsureReadyAsync() || epoch != _epoch)
                {
                    return missingText;
                }

                //== 요청한 순간의 언어로 묻습니다. SelectedLocale 이 아니라 잡아 둔 Locale 을 넘겨, 결과가 어느 언어인지 분명하게 합니다.
                Locale locale = _currentLocale;
                int generation = _cacheGeneration;

                AsyncOperationHandle<StringEntryResult> handle;
                try
                {
                    handle = LocalizationSettings.StringDatabase.GetTableEntryAsync(tableReference, entryReference, locale, FallbackBehavior.UseProjectSettings);
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} '{Describe(table, key, byReference, referenceKey)}' 항목 요청 실패: {e}", LogColor.Red);
                    return missingText;
                }

                if (!handle.IsValid())
                {
                    return missingText;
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
                            return missingText;
                        }
                    }

                    if (handle.Status != AsyncOperationStatus.Succeeded)
                    {
                        Log.Warning($"{LogTag} '{Describe(table, key, byReference, referenceKey)}' 항목 가져오기 실패: {handle.OperationException}", LogColor.Yellow);
                        return missingText;
                    }

                    bool canCache = generation == _cacheGeneration;
                    StringEntryResult result = handle.Result;
                    StringTableEntry entry = result.Entry;
                    if (entry == null)
                    {
                        string cachedMissing = missingText;
                        if (byReference)
                        {
                            //== 캐시에는 공개 API 가 돌려줄 키 이름(ID 참조면 공유 데이터에서 찾은 이름)이나 진단 문자열을 넣습니다. 컴포넌트 경로는 IsMissing 을 보고 null 로 바꿉니다.
                            cachedMissing = GetMissingText(result.Table, entryReference, referenceKey);
                            WarnMissingReference(referenceKey);
                        }
                        else
                        {
                            WarnMissingKey(table, key);
                        }

                        //== 테이블은 읽었는데 키가 없을 때만 기억합니다. 테이블을 못 읽은 경우는 다음 조회에서 다시 시도합니다.
                        if (canCache && result.Table != null)
                        {
                            Store(table, key, byReference, referenceKey, cachedMissing, true);
                        }

                        return missingText;
                    }

                    if (args != null)
                    {
                        try
                        {
                            return entry.GetLocalizedString(args);
                        }
                        catch (Exception e)
                        {
                            if (byReference)
                            {
                                WarnReferenceFormatFailed(referenceKey, e.Message);
                            }
                            else
                            {
                                WarnFormatFailed(table, key, e.Message);
                            }

                            return entry.Value ?? missingText;
                        }
                    }

                    string text = entry.GetLocalizedString();
                    if (!entry.IsSmart && canCache)
                    {
                        Store(table, key, byReference, referenceKey, text, false);
                    }

                    return text;
                }
                catch (Exception e)
                {
                    if (epoch == _epoch)
                    {
                        Log.Error($"{LogTag} '{Describe(table, key, byReference, referenceKey)}' 문자열 처리 실패: {e}", LogColor.Red);
                    }

                    return missingText;
                }
                finally
                {
                    if (epoch == _epoch)
                    {
                        Addressables.Release((AsyncOperationHandle)handle);
                    }
                }
            }
            finally
            {
                //== 공유 목록에서 뺍니다. 세대가 바뀌었으면 목록은 이미 비워졌고, 같은 키의 새 조회가 올라가 있을 수 있으므로 건드리지 않습니다.
                if (shared && epoch == _epoch && startGeneration == _cacheGeneration)
                {
                    if (byReference)
                    {
                        _referenceInflight.Remove(referenceKey);
                    }
                    else
                    {
                        _inflight.Remove((table, key));
                    }
                }
            }
        }

        //== 결과를 조회 방식에 맞는 캐시에 넣습니다.
        private static void Store(string table, string key, bool byReference, ReferenceKey referenceKey, string text, bool isMissing)
        {
            if (byReference)
            {
                _referenceCache[referenceKey] = new CacheEntry(ToCached(text), isMissing);
                return;
            }

            StoreCache(table, key, text, isMissing);
        }

        //== 참조 조회에서 항목을 찾지 못했을 때 공개 API 가 돌려줄 글자. 이름 참조면 그 이름, ID 참조면 테이블 공유 데이터의 키 이름, 그것도 모르면 진단용 "{테이블}/#{ID}" 입니다.
        private static string GetMissingText(StringTable table, TableEntryReference entry, ReferenceKey referenceKey)
        {
            if (referenceKey.EntryName != null)
            {
                return referenceKey.EntryName;
            }

            if (entry.ReferenceType == TableEntryReference.Type.Id && table != null && table.SharedData != null)
            {
                SharedTableData.SharedTableEntry shared = table.SharedData.GetEntry(entry.KeyId);
                if (shared != null && shared.Key != null)
                {
                    return shared.Key;
                }
            }

            return referenceKey.ToString();
        }

        //== 로그 문구용입니다. 오류 경로에서만 불려 문자열을 만듭니다.
        private static string Describe(string table, string key, bool byReference, ReferenceKey referenceKey)
        {
            return byReference ? referenceKey.ToString() : table + "/" + key;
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

            entries[key] = new CacheEntry(ToCached(text), isMissing);
        }

        //== UniTask 는 문자열 그대로, Task 는 저장할 때 완료된 Task 를 한 번만 만들어 이후 적중이 같은 Task 를 돌려주게 합니다.
        private static CachedText ToCached(string text)
        {
#if COCOALIB_UNITASK
            return text;
#else
            return FromResult(text);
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

        //== Task 빌드는 null 과 빈 문자열 결과에 미리 만든 완료 Task 를 돌려줘, 빈 참조나 컴포넌트의 "없음" 결과가 매번 할당하지 않게 합니다.
        private static StringTask FromResult(string value)
        {
#if COCOALIB_UNITASK
            return Cysharp.Threading.Tasks.UniTask.FromResult(value);
#else
            if (value == null)
            {
                return _nullTask;
            }

            if (value.Length == 0)
            {
                return _emptyTask;
            }

            return System.Threading.Tasks.Task.FromResult(value);
#endif
        }

        //== 서식을 적용합니다. 실패하면 false 와 오류 문구를 돌려주고, 경고는 호출자가 자기 키 기준으로 남깁니다.
        private static bool TryApplyFormat(string text, object[] args, out string result, out string error)
        {
            CultureInfo culture = _currentCulture ?? CultureInfo.CurrentCulture;
            try
            {
                result = string.Format(culture, text, args);
                error = null;
                return true;
            }
            catch (Exception e)
            {
                result = text;
                error = e.Message;
                return false;
            }
        }

        private static string FormatCachedReference(ReferenceKey referenceKey, string text, object[] args)
        {
            string formatted;
            string error;
            if (!TryApplyFormat(text, args, out formatted, out error))
            {
                WarnReferenceFormatFailed(referenceKey, error);
            }

            return formatted;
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
        private static void WarnMissingReference(ReferenceKey referenceKey)
        {
            if (_warnedReferences.Add(referenceKey))
            {
                Log.Warning($"{LogTag} '{referenceKey}' 항목이 없습니다(대체 언어 포함).", LogColor.Yellow);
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

        //== GUID 테이블이나 ID 항목 참조는 이름이 없어 (table, key) 로 묶으면 모두 (null, null) 하나로 합쳐지므로 참조 값 자체로 한 번씩 경고합니다.
        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnReferenceFormatFailed(ReferenceKey referenceKey, string message)
        {
            if (_warnedReferenceFormats.Add(referenceKey))
            {
                Log.Warning($"{LogTag} '{referenceKey}' 서식 적용 실패, 원문을 돌려줍니다: {message}", LogColor.Yellow);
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
            _referenceCache.Clear();
            _inflight.Clear();
            _referenceInflight.Clear();
            _cacheGeneration++;
            _warnedKeys.Clear();
            _warnedFormats.Clear();
            _warnedReferences.Clear();
            _warnedReferenceFormats.Clear();
        }

        private static void DiscardPendingData()
        {
        }

        //== 필요할 때 조회 모드는 오래 잡아 두는 핸들이 없으므로 캐시만 비웁니다. 진행 중인 이전 플레이의 조회는 세대 번호로 막습니다.
        private static void ResetModeState()
        {
            _cache.Clear();
            _referenceCache.Clear();
            _inflight.Clear();
            _referenceInflight.Clear();
            _cacheGeneration = 0;
            _currentCulture = null;
            _warnedKeys.Clear();
            _warnedFormats.Clear();
            _warnedReferences.Clear();
            _warnedReferenceFormats.Clear();
        }

        #endregion
    }
}
#endif
