#if COCOALIB_LOCALIZATION_PRELOAD
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cocoa.Lib.Util;

using Conditional = System.Diagnostics.ConditionalAttribute;
using Stopwatch = System.Diagnostics.Stopwatch;

#if COCOALIB_UNITASK
using LocalizationTask = Cysharp.Threading.Tasks.UniTask;
using BoolTask = Cysharp.Threading.Tasks.UniTask<bool>;
#else
using LocalizationTask = System.Threading.Tasks.Task;
using BoolTask = System.Threading.Tasks.Task<bool>;
#endif

namespace Cocoa.Lib.Localization
{
    //== 미리 캐싱 모드(COCOALIB_LOCALIZATION_PRELOAD). 이 파일 전체가 그 기호가 있을 때만 컴파일되므로 동기 조회 함수는 이 모드에서만 존재합니다.
    //== 알려진 한계: 일반 항목은 펼칠 때 StringTableEntry.GetLocalizedString() 으로 완성하는데, 이 시점은 SelectedLocale 을 바꾸기 전입니다.
    //== Unity 가 의사 현지화(Pseudo-Locale)를 이 메서드 안에서 '현재 선택된' Locale 기준으로 적용한다면, 의사 현지화 Locale 로 바꾸거나 거기서 나올 때 한 번 어긋나게 적용될 수 있습니다(1.5 문서로는 확인하지 못함).
    //== 또 일반 항목의 Format 은 Locale.Identifier.CultureInfo 로 string.Format 을 하므로, Locale 에 지정한 사용자 정의 Formatter 는 반영되지 않습니다. 스마트 항목은 Unity 경로를 그대로 탑니다.
    public static partial class Localizer
    {
        #region Nested Types

        //== 펼쳐 둔 항목 하나. 일반 항목은 완성된 문자열만, 스마트 항목은 원본 서식과 함께 항목 자체를 들고 있다가 조회 때 서식을 적용합니다.
        private readonly struct PreloadedEntry
        {
            public readonly string Text;
            public readonly StringTableEntry SmartEntry;

            public PreloadedEntry(string text, StringTableEntry smartEntry)
            {
                Text = text;
                SmartEntry = smartEntry;
            }
        }

        //== 테이블 하나의 펼친 데이터. 항목은 키 ID 사전 하나에만 넣습니다.
        //== LocalizedString 은 키를 ID 로 저장하므로(키 이름을 바꿔도 연결 유지) 컴포넌트 경로는 바로 이 사전을 탑니다.
        //== 키 이름 조회는 테이블의 공유 데이터(Shared.GetId)로 ID 를 얻은 뒤 같은 사전을 봅니다. 키 이름 사전을 따로 두지 않아 메모리가 절반입니다.
        private sealed class TableData
        {
            public readonly string Name;
            public readonly SharedTableData Shared;
            public readonly Dictionary<long, PreloadedEntry> Entries;

            public TableData(string name, SharedTableData shared, int capacity)
            {
                Name = name;
                Shared = shared;
                Entries = new Dictionary<long, PreloadedEntry>(capacity);
            }
        }

        //== 한 언어의 조회 데이터 전체. 전환 때 새 인스턴스를 끝까지 만든 뒤 _active 참조 하나만 바꿉니다.
        //== 스마트 항목이 가리키는 StringTable 이 StringDatabase 의 해제(언어 변경 시)로 내려가지 않도록, 읽은 테이블 핸들마다 참조를 하나씩 더 잡고 이 데이터를 버릴 때 놓습니다.
        //== Handles 의 칸은 일찍 놓은 핸들 자리에 default 를 넣어 비웁니다. default 핸들은 IsValid 가 false 라 ReleaseSnapshot 이 건너뜁니다.
        private sealed class LanguageSnapshot
        {
            public readonly Dictionary<string, TableData> Tables = new Dictionary<string, TableData>(StringComparer.Ordinal);
            public readonly Dictionary<Guid, TableData> TablesByGuid = new Dictionary<Guid, TableData>();
            public readonly List<AsyncOperationHandle<StringTable>> Handles = new List<AsyncOperationHandle<StringTable>>();
            public readonly CultureInfo Culture;
            public readonly bool HasFallback;

            public LanguageSnapshot(CultureInfo culture, bool hasFallback)
            {
                Culture = culture;
                HasFallback = hasFallback;
            }
        }

        #endregion

        #region Constants

        //== 모드별 진행률 구간. 초기화: Settings 0~0.20, Prepare 0.20~0.35, Tables 적재 0.35~0.90, 펼치기 0.90~1.0.
        //== 언어 전환: Prepare 0~0.30, Tables 0.30~1.0(그 안에서 적재 0.30~0.90, 펼치기 0.90~1.0).
        private const float InitSettingsEnd = 0.20f;
        private const float InitPrepareEnd = 0.35f;
        private const float InitLoadEnd = 0.90f;
        private const float SwitchPrepareEnd = 0.30f;
        private const float SwitchLoadEnd = 0.90f;

        //== GetAllTables 로 테이블 목록을 찾을 때 진행률에 넣을 Detail.
        private const string AllTablesDetail = "*";

        //== 펼치기가 한 프레임에 쓸 시간. 넘으면 다음 프레임으로 나눕니다. 시계 확인 자체의 비용을 줄이려고 항목 64 개마다 확인합니다.
        private const int FlattenBudgetMilliseconds = 4;
        private const int FlattenCheckInterval = 64;

        #endregion

        #region Fields

        private static readonly long _flattenBudgetTicks = Stopwatch.Frequency * FlattenBudgetMilliseconds / 1000;

        private static LanguageSnapshot _active;
        private static LanguageSnapshot _pending;

        //== 같은 누락을 매 프레임 경고하지 않도록 한 번만 알립니다. 언어가 바뀌면 다시 알립니다.
        private static readonly HashSet<string> _warnedTables = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<(string Table, string Key)> _warnedKeys = new HashSet<(string Table, string Key)>();
        private static readonly HashSet<(string Table, string Key)> _warnedFormats = new HashSet<(string Table, string Key)>();
        private static readonly HashSet<Guid> _warnedTableGuids = new HashSet<Guid>();
        private static readonly HashSet<(string Table, long Id)> _warnedIds = new HashSet<(string Table, long Id)>();
        private static bool _warnedNotReady;

        #endregion

        #region Public API - Lookup

        /// <summary>
        /// 현재 언어의 문자열을 돌려줍니다. 현재 언어에 없거나 비어 있으면 대체 언어 값, 둘 다 없으면 key 를 그대로 돌려줍니다.
        /// </summary>
        /// <remarks>
        /// 일반 항목은 Unity API 를 부르지 않고 할당도 없는 조회입니다(키 이름 → 키 ID 는 테이블의 SharedTableData.GetId, 그다음 ID 사전).
        /// 스마트 항목은 인자 없이 서식을 적용하므로(전역 변수 반영) 부를 때마다 문자열을 만듭니다.
        /// 누락된 키와 미리 읽지 않은 테이블은 에디터와 개발 빌드에서 (table, key) 마다 한 번 경고합니다.
        /// table 은 Table Collection 이름입니다. PreloadTables 에 GUID("GUID:...")로 적었어도 이름으로 찾습니다.
        /// 의사 현지화(Pseudo-Locale)는 펼칠 때 한 번 적용되므로, 의사 현지화 Locale 로 바꾸거나 거기서 나올 때 어긋나게 적용될 수 있습니다.
        /// </remarks>
        public static string Get(string table, string key)
        {
            PreloadedEntry entry;
            if (!TryFindEntry(table, key, true, out entry))
            {
                return key ?? string.Empty;
            }

            return entry.SmartEntry != null ? FormatSmart(table, key, entry, null) : entry.Text;
        }

        /// <summary>
        /// 문자열이 있으면 text 에 넣고 true 를 돌려줍니다. 없으면 text 는 null 이며 경고를 남기지 않습니다.
        /// </summary>
        /// <remarks>있을 수도 없을 수도 있는 키(예: "item_desc_" + id)를 확인할 때 씁니다.</remarks>
        public static bool TryGet(string table, string key, out string text)
        {
            PreloadedEntry entry;
            if (!TryFindEntry(table, key, false, out entry))
            {
                text = null;
                return false;
            }

            text = entry.SmartEntry != null ? FormatSmart(table, key, entry, null) : entry.Text;
            return true;
        }

        /// <summary>
        /// 인자를 넣어 서식을 적용한 문자열을 돌려줍니다. 없으면 key 를 그대로 돌려줍니다.
        /// </summary>
        /// <remarks>
        /// 스마트 항목은 Unity 의 Smart Format 으로({0}, {name}, 복수형 등), 일반 항목은 현재 언어의 CultureInfo 로 string.Format 을 적용합니다.
        /// Unity 의 StringTableEntry 와 같은 규칙이지만, 일반 항목은 Locale 에 지정한 사용자 정의 Formatter 대신 Identifier.CultureInfo 를 씁니다.
        /// 서식 오류는 에디터와 개발 빌드에서 (table, key) 마다 한 번 경고하고, 서식을 적용하지 않은 원문을 돌려줍니다.
        /// </remarks>
        public static string Format(string table, string key, params object[] args)
        {
            PreloadedEntry entry;
            if (!TryFindEntry(table, key, true, out entry))
            {
                return key ?? string.Empty;
            }

            return FormatFound(table, key, null, default, entry, args);
        }

        /// <summary>현재 언어 또는 대체 언어에 그 키가 있는지. 경고를 남기지 않습니다.</summary>
        public static bool Contains(string table, string key)
        {
            PreloadedEntry entry;
            return TryFindEntry(table, key, false, out entry);
        }

        #endregion

        #region Public API - Lookup (Reference)

        /// <summary>
        /// LocalizedString 등에 저장된 테이블·항목 참조로 현재 언어의 문자열을 돌려줍니다. 규칙은 Get(string, string) 과 같습니다.
        /// </summary>
        /// <remarks>
        /// <para>
        /// 테이블은 Table Collection 이름 또는 GUID, 항목은 키 이름 또는 키 ID 로 찾으며 어느 쪽이든 할당 없는 사전 조회입니다.
        /// LocalizedString 은 항목을 키 ID 로 저장하므로 테이블에서 키 이름을 바꿔도 연결이 끊기지 않습니다.
        /// </para>
        /// <para>
        /// 없으면 키 이름을 돌려줍니다. 키 이름을 알 수 없는 ID 참조(테이블을 읽지 않았거나 공유 데이터에 없는 ID)는 진단용 "{테이블}/#{ID}" 를 돌려줍니다.
        /// 비어 있는 참조는 빈 문자열입니다.
        /// </para>
        /// <para>
        /// (string, string) 오버로드와 이름이 같습니다. 문자열 두 개로 부르면 사용자 정의 변환이 필요 없는 그 오버로드가 골라집니다.
        /// 참조와 문자열을 섞거나(Get(tableRef, "key")) Get(null, null) 처럼 부르면 컴파일러가 하나를 고르지 못할 수 있으니, (TableEntryReference)"key" 처럼 명시적으로 바꿔 넘기세요.
        /// </para>
        /// </remarks>
        public static string Get(TableReference table, TableEntryReference entry)
        {
            TableData data;
            PreloadedEntry found;
            if (!TryFindEntry(table, entry, true, out data, out found))
            {
                return GetMissingText(data, table, entry);
            }

            return found.SmartEntry != null ? FormatSmart(data.Name, null, found, null) : found.Text;
        }

        /// <summary>참조로 찾은 문자열이 있으면 text 에 넣고 true 를 돌려줍니다. 없으면 text 는 null 이며 경고를 남기지 않습니다.</summary>
        public static bool TryGet(TableReference table, TableEntryReference entry, out string text)
        {
            TableData data;
            PreloadedEntry found;
            if (!TryFindEntry(table, entry, false, out data, out found))
            {
                text = null;
                return false;
            }

            text = found.SmartEntry != null ? FormatSmart(data.Name, null, found, null) : found.Text;
            return true;
        }

        /// <summary>참조로 찾은 문자열에 인자를 넣어 서식을 적용합니다. 규칙은 Format(string, string, object[]) 과, 없을 때의 반환값은 Get(TableReference, TableEntryReference) 와 같습니다.</summary>
        public static string Format(TableReference table, TableEntryReference entry, params object[] args)
        {
            TableData data;
            PreloadedEntry found;
            if (!TryFindEntry(table, entry, true, out data, out found))
            {
                return GetMissingText(data, table, entry);
            }

            return FormatFound(data.Name, null, data, entry, found, args);
        }

        /// <summary>참조가 가리키는 항목이 현재 언어 또는 대체 언어에 있는지. 경고를 남기지 않습니다.</summary>
        public static bool Contains(TableReference table, TableEntryReference entry)
        {
            TableData data;
            PreloadedEntry found;
            return TryFindEntry(table, entry, false, out data, out found);
        }

        #endregion

        #region Internal API - Components

        //== UI 컴포넌트 전용. 찾으면 글자(args 가 있으면 서식 적용)를 넣고 true, 없으면 false 입니다(경고는 남김).
        //== 공개 Get 은 없을 때 키 이름이나 진단 문자열을 돌려주지만, 컴포넌트는 그 문자열로 디자이너가 넣어 둔 글자를 덮지 않도록 실패를 구분해야 합니다.
        internal static bool TryResolve(TableReference table, TableEntryReference entry, object[] args, out string text)
        {
            TableData data;
            PreloadedEntry found;
            if (!TryFindEntry(table, entry, true, out data, out found))
            {
                text = null;
                return false;
            }

            text = FormatFound(data.Name, null, data, entry, found, args);
            return true;
        }

        #endregion

        #region Private Helpers - Lookup

        private static bool TryFindEntry(string table, string key, bool warn, out PreloadedEntry entry)
        {
            entry = default;
            if (key == null)
            {
                return false;
            }

            LanguageSnapshot snapshot = _active;
            if (snapshot == null)
            {
                if (warn)
                {
                    WarnNotReady();
                }

                return false;
            }

            TableData data;
            if (table == null || !snapshot.Tables.TryGetValue(table, out data))
            {
                if (warn)
                {
                    WarnMissingTable(table);
                }

                return false;
            }

            if (TryGetByKey(data, key, out entry))
            {
                return true;
            }

            if (warn)
            {
                WarnMissingKey(table, key);
            }

            return false;
        }

        //== 참조로 테이블과 항목을 찾습니다. 테이블을 찾았으면 항목이 없어도 data 를 채워, 호출자가 없는 키의 이름을 알아낼 수 있게 합니다.
        //== 참조 종류에 맞는 속성만 읽습니다(이름 참조의 GUID 를 읽는 식의 변환을 하지 않아 할당과 에디터 전용 조회가 없습니다).
        private static bool TryFindEntry(TableReference table, TableEntryReference entry, bool warn, out TableData data, out PreloadedEntry found)
        {
            data = null;
            found = default;

            LanguageSnapshot snapshot = _active;
            if (snapshot == null)
            {
                if (warn)
                {
                    WarnNotReady();
                }

                return false;
            }

            bool hasTable = false;
            switch (table.ReferenceType)
            {
                case TableReference.Type.Name:
                    {
                        string name = table.TableCollectionName;
                        hasTable = name != null && snapshot.Tables.TryGetValue(name, out data);
                        if (!hasTable && warn)
                        {
                            WarnMissingTable(name);
                        }

                        break;
                    }
                case TableReference.Type.Guid:
                    {
                        Guid guid = table.TableCollectionNameGuid;
                        hasTable = snapshot.TablesByGuid.TryGetValue(guid, out data);
                        if (!hasTable && warn)
                        {
                            WarnMissingTableGuid(guid);
                        }

                        break;
                    }
            }

            if (!hasTable)
            {
                data = null;
                return false;
            }

            bool hasEntry = false;
            switch (entry.ReferenceType)
            {
                case TableEntryReference.Type.Id:
                    {
                        hasEntry = data.Entries.TryGetValue(entry.KeyId, out found);
                        break;
                    }
                case TableEntryReference.Type.Name:
                    {
                        hasEntry = TryGetByKey(data, entry.Key, out found);
                        break;
                    }
            }

            if (!hasEntry && warn)
            {
                WarnMissingEntry(data, entry);
            }

            return hasEntry;
        }

        //== 키 이름 → 키 ID 는 테이블의 공유 데이터(SharedTableData.GetId)가 맡습니다. 없는 키면 EmptyId 를 돌려줍니다(1.5 문서).
        //== 키 이름 사전을 따로 두지 않아 언어마다 테이블 하나당 사전 하나만 듭니다.
        private static bool TryGetByKey(TableData data, string key, out PreloadedEntry found)
        {
            found = default;
            if (key == null || data.Shared == null)
            {
                return false;
            }

            long id = data.Shared.GetId(key);
            return id != SharedTableData.EmptyId && data.Entries.TryGetValue(id, out found);
        }

        //== 찾은 항목에 인자를 적용합니다. key 가 null 이면(참조 조회) 오류가 났을 때만 data 와 entryReference 로 키 이름을 찾습니다.
        private static string FormatFound(string table, string key, TableData data, TableEntryReference entryReference, PreloadedEntry found, object[] args)
        {
            if (found.SmartEntry != null)
            {
                return FormatSmart(table, key, found, args);
            }

            if (args == null || args.Length == 0)
            {
                return found.Text;
            }

            LanguageSnapshot snapshot = _active;
            CultureInfo culture = snapshot != null && snapshot.Culture != null ? snapshot.Culture : CultureInfo.CurrentCulture;
            try
            {
                return string.Format(culture, found.Text, args);
            }
            catch (Exception e)
            {
                //== FormatException 외에도 인자의 ToString/IFormattable 구현이 던지는 예외까지 막습니다.
                WarnFormatFailed(table, key ?? GetEntryName(data, entryReference), e.Message);
                return found.Text;
            }
        }

        //== 항목 참조의 키 이름. 이름 참조면 그대로, ID 참조면 테이블의 공유 데이터에서 찾습니다. 모르면 null 입니다. 새 문자열을 만들지 않습니다.
        private static string GetEntryName(TableData data, TableEntryReference entry)
        {
            if (entry.ReferenceType == TableEntryReference.Type.Name)
            {
                return entry.Key;
            }

            if (entry.ReferenceType == TableEntryReference.Type.Id && data != null && data.Shared != null)
            {
                SharedTableData.SharedTableEntry shared = data.Shared.GetEntry(entry.KeyId);
                return shared != null ? shared.Key : null;
            }

            return null;
        }

        //== 참조로 찾지 못했을 때 돌려줄 글자. 키 이름을 알면 그 이름, ID 만 알면 진단용 "{테이블}/#{ID}", 빈 참조면 빈 문자열입니다.
        //== 진단 문자열은 찾지 못한 조회마다 만들지만, 그 자체가 고쳐야 할 데이터 오류라 할당은 문제되지 않습니다.
        private static string GetMissingText(TableData data, TableReference table, TableEntryReference entry)
        {
            string name = GetEntryName(data, entry);
            if (name != null)
            {
                return name;
            }

            if (entry.ReferenceType != TableEntryReference.Type.Id)
            {
                return string.Empty;
            }

            string tableName;
            if (data != null)
            {
                tableName = data.Name;
            }
            else if (table.ReferenceType == TableReference.Type.Name)
            {
                tableName = table.TableCollectionName;
            }
            else if (table.ReferenceType == TableReference.Type.Guid)
            {
                tableName = table.TableCollectionNameGuid.ToString();
            }
            else
            {
                tableName = string.Empty;
            }

            return tableName + "/#" + entry.KeyId;
        }

        //== args 가 null 이면 인자 없이 서식을 적용합니다. 서식 오류는 원본 서식 문자열로 대신합니다.
        //== key 가 null 이면(참조 조회) 경고에 쓸 키 이름을 오류가 났을 때만 항목에서 읽습니다.
        private static string FormatSmart(string table, string key, PreloadedEntry entry, object[] args)
        {
            try
            {
                return args == null || args.Length == 0 ? entry.SmartEntry.GetLocalizedString() : entry.SmartEntry.GetLocalizedString(args);
            }
            catch (Exception e)
            {
                WarnFormatFailed(table, key ?? entry.SmartEntry.Key, e.Message);
                return entry.Text;
            }
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnNotReady()
        {
            if (_warnedNotReady)
            {
                return;
            }

            _warnedNotReady = true;
            Log.Warning($"{LogTag} 초기화 전에 조회했습니다. 키를 그대로 돌려줍니다. InitializeAsync 가 끝난 뒤(IsReady) 조회하세요.");
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnMissingTable(string table)
        {
            string name = table ?? "null";
            if (_warnedTables.Add(name))
            {
                Log.Warning($"{LogTag} 미리 읽지 않은 테이블입니다: '{name}'. LocalizationOptions.PreloadTables 에 추가하세요. 키를 그대로 돌려줍니다.");
            }
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnMissingKey(string table, string key)
        {
            if (!_warnedKeys.Add((table, key)))
            {
                return;
            }

            LanguageSnapshot snapshot = _active;
            string location = snapshot != null && snapshot.HasFallback ? $"현재 언어({_currentCode})와 대체 언어 모두에" : $"현재 언어({_currentCode})에";
            Log.Warning($"{LogTag} '{table}' 테이블에 '{key}' 가 {location} 없습니다. 키를 그대로 돌려줍니다.");
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnMissingTableGuid(Guid guid)
        {
            if (_warnedTableGuids.Add(guid))
            {
                Log.Warning($"{LogTag} 미리 읽지 않은 테이블입니다(GUID {guid}). LocalizationOptions.PreloadTables 에 추가하세요.");
            }
        }

        //== 키 이름을 알면 문자열 조회와 같은 경고를, ID 만 알면 (테이블, ID) 기준으로 한 번 경고합니다.
        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnMissingEntry(TableData data, TableEntryReference entry)
        {
            string name = GetEntryName(data, entry);
            if (name != null)
            {
                WarnMissingKey(data.Name, name);
                return;
            }

            if (entry.ReferenceType == TableEntryReference.Type.Id && _warnedIds.Add((data.Name, entry.KeyId)))
            {
                Log.Warning($"{LogTag} '{data.Name}' 테이블에 키 ID {entry.KeyId} 항목이 없습니다.");
            }
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnFormatFailed(string table, string key, string message)
        {
            if (_warnedFormats.Add((table, key)))
            {
                Log.Warning($"{LogTag} '{table}/{key}' 서식 적용 실패, 원문을 돌려줍니다: {message}");
            }
        }

        #endregion

    }
}
#endif
