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
            Log.Warning($"{LogTag} 초기화 전에 조회했습니다. 키를 그대로 돌려줍니다. InitializeAsync 가 끝난 뒤(IsReady) 조회하세요.", LogColor.Yellow);
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnMissingTable(string table)
        {
            string name = table ?? "null";
            if (_warnedTables.Add(name))
            {
                Log.Warning($"{LogTag} 미리 읽지 않은 테이블입니다: '{name}'. LocalizationOptions.PreloadTables 에 추가하세요. 키를 그대로 돌려줍니다.", LogColor.Yellow);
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
            Log.Warning($"{LogTag} '{table}' 테이블에 '{key}' 가 {location} 없습니다. 키를 그대로 돌려줍니다.", LogColor.Yellow);
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnMissingTableGuid(Guid guid)
        {
            if (_warnedTableGuids.Add(guid))
            {
                Log.Warning($"{LogTag} 미리 읽지 않은 테이블입니다(GUID {guid}). LocalizationOptions.PreloadTables 에 추가하세요.", LogColor.Yellow);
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
                Log.Warning($"{LogTag} '{data.Name}' 테이블에 키 ID {entry.KeyId} 항목이 없습니다.", LogColor.Yellow);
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

        //== 새 언어(와 대체 언어)의 대상 테이블을 읽어 _pending 에 펼쳐 둡니다. 실제로 바꾸는 것은 ApplyLanguageData 입니다.
        //== 테이블 하나가 실패해도 나머지는 계속 읽습니다. 실패한 테이블을 조회하면 미리 읽지 않은 테이블로 경고합니다.
        //== 진행률은 적재가 [from, loadEnd], 펼치기가 [loadEnd, to] 입니다. 세대가 바뀌면 정적 상태를 건드리지 않고 바로 끝냅니다.
        private static async LocalizationTask LoadLanguageDataAsync(Locale locale, float from, float loadEnd, float to, int epoch)
        {
            DiscardPendingData();

            Locale fallback = _options.PreloadFallback ? FindFallbackLocale() : null;
            if (ReferenceEquals(fallback, locale))
            {
                fallback = null;
            }

            LanguageSnapshot snapshot = new LanguageSnapshot(locale.Identifier.CultureInfo, fallback != null);
            _pending = snapshot;

            //== GetAllTables 핸들. 테이블 적재가 끝날 때까지 잡아 두어, 이름만 읽고 놓았다가 곧바로 같은 테이블을 다시 읽는(내렸다 다시 올리는) 일을 피합니다.
            List<AsyncOperationHandle> listHandles = new List<AsyncOperationHandle>();
            try
            {
                ReportProgress(LocalizationStage.Tables, from, null);
                List<string> names = new List<string>();
                await CollectTableNamesAsync(names, listHandles, locale, fallback, from, epoch);
                if (epoch != _epoch)
                {
                    return;
                }

                //== 1. 모든 테이블(대체 언어 포함)을 한꺼번에 요청합니다. 하나씩 기다리면 테이블마다 최소 한 프레임씩 늘어나기 때문입니다.
                int localeCount = fallback != null ? 2 : 1;
                AsyncOperationHandle<StringTable>[] handles = new AsyncOperationHandle<StringTable>[names.Count * localeCount];
                int[] slots = new int[handles.Length];
                for (int i = 0; i < names.Count; i++)
                {
                    for (int l = 0; l < localeCount; l++)
                    {
                        int index = i * localeCount + l;
                        handles[index] = RequestTable(names[i], l == 0 ? locale : fallback);
                        slots[index] = -1;
                        if (handles[index].IsValid())
                        {
                            //== 우리 몫의 참조를 잡습니다. snapshot 에 넣어 두므로 도중에 실패해도 DiscardPendingData 가 놓습니다.
                            Addressables.ResourceManager.Acquire((AsyncOperationHandle)handles[index]);
                            slots[index] = snapshot.Handles.Count;
                            snapshot.Handles.Add(handles[index]);
                        }
                    }
                }

                //== 2. 한 루프에서 모두 기다리며 PercentComplete 평균을 보고합니다.
                await WaitTablesAsync(handles, names, localeCount, from, loadEnd, epoch);
                if (epoch != _epoch)
                {
                    return;
                }

                ReleaseHandles(listHandles);

                //== 3. 펼치기. 한 프레임에 약 4ms 를 넘기면 다음 프레임으로 나눕니다. 결과는 _pending 에만 쌓으므로 도중의 조회는 이전 언어를 봅니다.
                Stopwatch watch = Stopwatch.StartNew();
                for (int i = 0; i < names.Count; i++)
                {
                    float tableFrom = Mathf.Lerp(loadEnd, to, (float)i / names.Count);
                    float tableTo = Mathf.Lerp(loadEnd, to, (float)(i + 1) / names.Count);
                    int primaryIndex = i * localeCount;
                    StringTable primary = GetLoadedTable(handles[primaryIndex], names[i], locale);
                    StringTable secondary = fallback != null ? GetLoadedTable(handles[primaryIndex + 1], names[i], fallback) : null;
                    if (primary == null && secondary == null)
                    {
                        Log.Warning($"{LogTag} '{names[i]}' 테이블을 현재 언어({locale.Identifier.Code})에서도 대체 언어에서도 읽지 못했습니다.", LogColor.Yellow);
                        continue;
                    }

                    //== 사전 키는 요청한 문자열이 아니라 실제 Table Collection 이름입니다. PreloadTables 에 GUID 로 적어도 Get 은 이름으로 찾습니다.
                    string tableName = primary != null ? primary.TableCollectionName : secondary.TableCollectionName;
                    if (string.IsNullOrEmpty(tableName))
                    {
                        tableName = names[i];
                    }

                    ReportProgress(LocalizationStage.Tables, tableFrom, tableName);
                    int capacity = Math.Max(GetEntryCount(primary), GetEntryCount(secondary));
                    SharedTableData shared = primary != null ? primary.SharedData : secondary.SharedData;
                    TableData entries = new TableData(tableName, shared, capacity);
                    float split = secondary != null && primary != null ? Mathf.Lerp(tableFrom, tableTo, 0.5f) : tableTo;

                    if (primary != null)
                    {
                        await FlattenAsync(entries, primary, true, watch, tableFrom, split, tableName, epoch);
                        if (epoch != _epoch)
                        {
                            return;
                        }
                    }

                    //== 현재 언어에서 채우지 못한(없거나 빈) 키만 대체 언어 값으로 채웁니다.
                    if (secondary != null)
                    {
                        bool tookSmart = await FlattenAsync(entries, secondary, false, watch, split, tableTo, tableName, epoch);
                        if (epoch != _epoch)
                        {
                            return;
                        }

                        //== 대체 언어 테이블에서 스마트 항목을 하나도 가져오지 않았으면 문자열은 이미 복사됐으므로 우리 몫의 참조를 바로 놓습니다.
                        if (!tookSmart)
                        {
                            ReleaseSlot(snapshot, slots[primaryIndex + 1]);
                        }
                    }

                    snapshot.Tables[tableName] = entries;
                    if (shared != null)
                    {
                        snapshot.TablesByGuid[shared.TableCollectionNameGuid] = entries;
                    }

                    //== 테이블 사이에서도 예산을 확인합니다. 작은 테이블이 많을 때 64 개 단위 확인에 걸리지 않기 때문입니다.
                    if (watch.ElapsedTicks > _flattenBudgetTicks)
                    {
                        await NextFrame();
                        if (epoch != _epoch)
                        {
                            return;
                        }

                        watch.Restart();
                    }
                }

                ReportProgress(LocalizationStage.Tables, to, null);
            }
            finally
            {
                //== 이전 플레이로 넘어간 작업이면 그 핸들은 무효일 수 있어 놓지 않습니다. 이미 놓았으면 목록이 비어 있습니다.
                if (epoch == _epoch)
                {
                    ReleaseHandles(listHandles);
                }
            }
        }

        //== 대기 중인 데이터를 현재 데이터로 바꾸고, 이전 데이터가 잡고 있던 테이블 참조를 놓습니다.
        //== SelectedLocale 을 바꾸기 전에 불리므로 StringDatabase 가 아직 이전 테이블을 잡고 있어, 여기서 놓아도 바로 내려가지 않습니다.
        private static void ApplyLanguageData()
        {
            if (_pending == null)
            {
                return;
            }

            LanguageSnapshot previous = _active;
            _active = _pending;
            _pending = null;
            _warnedTables.Clear();
            _warnedKeys.Clear();
            _warnedFormats.Clear();
            _warnedTableGuids.Clear();
            _warnedIds.Clear();
            _warnedNotReady = false;
            ReleaseSnapshot(previous);
        }

        private static void DiscardPendingData()
        {
            LanguageSnapshot pending = _pending;
            _pending = null;
            ReleaseSnapshot(pending);
        }

        //== 도메인 리로드를 끈 에디터에서 새 플레이를 시작할 때만 불립니다. 이전 플레이의 핸들은 무효일 수 있으므로 Release 하지 않고 참조만 버립니다.
        private static void ResetModeState()
        {
            DiscardSnapshot(_active);
            DiscardSnapshot(_pending);
            _active = null;
            _pending = null;
            _warnedTables.Clear();
            _warnedKeys.Clear();
            _warnedFormats.Clear();
            _warnedTableGuids.Clear();
            _warnedIds.Clear();
            _warnedNotReady = false;
        }

        //== PreloadTables 가 있으면 그 목록, 없으면 현재 언어와 대체 언어의 모든 문자열 테이블 이름을 순서대로 중복 없이 모읍니다.
        //== PreloadTables 는 Table Collection 이름을 기대합니다. "GUID:..." 도 GetTableAsync 가 받아 주지만, 조회 사전의 키는 읽은 테이블의 이름입니다.
        private static async LocalizationTask CollectTableNamesAsync(List<string> names, List<AsyncOperationHandle> listHandles, Locale locale, Locale fallback, float progressAt, int epoch)
        {
            string[] requested = _options.PreloadTables;
            if (requested != null && requested.Length > 0)
            {
                for (int i = 0; i < requested.Length; i++)
                {
                    AddTableName(names, requested[i]);
                }

                return;
            }

            await CollectAllTableNamesAsync(names, listHandles, locale, progressAt, epoch);
            if (fallback != null && epoch == _epoch)
            {
                await CollectAllTableNamesAsync(names, listHandles, fallback, progressAt, epoch);
            }
        }

        private static async LocalizationTask CollectAllTableNamesAsync(List<string> names, List<AsyncOperationHandle> listHandles, Locale locale, float progressAt, int epoch)
        {
            AsyncOperationHandle<IList<StringTable>> handle;
            try
            {
                handle = LocalizationSettings.StringDatabase.GetAllTables(locale);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 문자열 테이블 목록 요청 실패({locale.Identifier.Code}): {e}", LogColor.Red);
                return;
            }

            if (!handle.IsValid())
            {
                return;
            }

            //== GetAllTables 는 이름(TableCollectionName)을 알아내는 데만 씁니다. 실제 조회 데이터는 GetTableAsync 경로로 다시 받아 그 핸들로 수명을 관리합니다.
            //== Localization 1.5 문서는 GetAllTables 가 돌려준 핸들을 누가 해제하는지(자동 해제인지, 호출자 몫인지) 적어 두지 않았습니다.
            //== 그래서 원래 참조는 건드리지 않고 우리 몫의 참조를 하나 잡아 listHandles 에 넣고, 테이블 적재가 끝나면 그만큼만 놓습니다. 어느 쪽이든 균형이 맞습니다.
            //== Addressables 2.x 에는 제네릭 Acquire 오버로드도 있어, 비제네릭 핸들로 바꿔 어느 버전에서나 같은 오버로드를 고르게 합니다.
            Addressables.ResourceManager.Acquire((AsyncOperationHandle)handle);
            listHandles.Add(handle);

            bool loaded = await WaitHandleAsync(handle, LocalizationStage.Tables, progressAt, progressAt, AllTablesDetail, epoch);
            if (epoch != _epoch)
            {
                return;
            }

            IList<StringTable> tables = loaded ? handle.Result : null;
            if (tables == null)
            {
                return;
            }

            for (int i = 0; i < tables.Count; i++)
            {
                StringTable table = tables[i];
                if (table != null)
                {
                    AddTableName(names, table.TableCollectionName);
                }
            }
        }

        private static void AddTableName(List<string> names, string name)
        {
            if (!string.IsNullOrEmpty(name) && !names.Contains(name))
            {
                names.Add(name);
            }
        }

        //== 테이블 하나를 요청합니다. 실패하면 default(유효하지 않은 핸들)입니다.
        //== 핸들은 StringDatabase 가 캐시하며 소유하므로 그 참조는 건드리지 않습니다. 1.5 문서는 GetTableAsync 핸들의 해제 책임도 적어 두지 않았지만,
        //== 호출자가 우리 몫의 참조를 하나 더 잡고 그만큼만 놓으므로 데이터베이스가 따로 해제하든 아니든 균형이 맞습니다.
        private static AsyncOperationHandle<StringTable> RequestTable(string tableName, Locale locale)
        {
            try
            {
                return LocalizationSettings.StringDatabase.GetTableAsync(tableName, locale);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} '{tableName}' 테이블 요청 실패({locale.Identifier.Code}): {e}", LogColor.Red);
                return default;
            }
        }

        //== 모든 테이블 핸들을 한 루프에서 기다리며 PercentComplete 평균을 [from, to] 로 보고합니다. Detail 은 아직 끝나지 않은 첫 테이블 이름입니다.
        private static async LocalizationTask WaitTablesAsync(AsyncOperationHandle<StringTable>[] handles, List<string> names, int localeCount, float from, float to, int epoch)
        {
            while (true)
            {
                float sum = 0f;
                string pendingName = null;
                for (int i = 0; i < handles.Length; i++)
                {
                    AsyncOperationHandle<StringTable> handle = handles[i];
                    if (!handle.IsValid() || handle.IsDone)
                    {
                        sum += 1f;
                        continue;
                    }

                    sum += handle.PercentComplete;
                    if (pendingName == null)
                    {
                        pendingName = names[i / localeCount];
                    }
                }

                float ratio = handles.Length > 0 ? sum / handles.Length : 1f;
                ReportProgress(LocalizationStage.Tables, Mathf.Lerp(from, to, ratio), pendingName);
                if (pendingName == null)
                {
                    return;
                }

                await NextFrame();
                if (epoch != _epoch)
                {
                    return;
                }
            }
        }

        //== 끝난 핸들의 결과를 돌려줍니다. 요청하지 못했거나 실패했으면 null 입니다.
        private static StringTable GetLoadedTable(AsyncOperationHandle<StringTable> handle, string tableName, Locale locale)
        {
            if (!handle.IsValid())
            {
                return null;
            }

            if (handle.Status != AsyncOperationStatus.Succeeded)
            {
                Log.Warning($"{LogTag} '{tableName}' 테이블 적재 실패({locale.Identifier.Code}): {handle.OperationException}", LogColor.Yellow);
                return null;
            }

            return handle.Result;
        }

        //== StringTable 은 IDictionary<long, StringTableEntry> 입니다. Count 가 공개 멤버인지와 무관하게 컴파일되도록 인터페이스로 읽습니다.
        private static int GetEntryCount(StringTable table)
        {
            return table != null ? ((ICollection<KeyValuePair<long, StringTableEntry>>)table).Count : 0;
        }

        //== 테이블의 항목을 펼치고, 스마트 항목을 하나라도 가져왔으면 true 를 돌려줍니다.
        //== 현재 언어 패스(isPrimary)는 사전이 비어 있고 한 테이블 안의 키 ID 는 겹치지 않으므로 ContainsKey 없이 인덱서로 넣습니다.
        //== 대체 언어 패스는 키 이름 대신 키 ID 로(ContainsKey) 현재 언어가 채운 항목을 건너뜁니다. 값이 비어 있는 항목은 대체 언어가 채우도록 넣지 않습니다.
        //== 일반 항목은 여기서 GetLocalizedString 을 한 번 불러 완성된 문자열을 저장하므로 조회 때는 문자열만 돌려주면 됩니다.
        //== 프레임을 넘기는 동안 테이블 열거자를 들고 있으면, 에디터에서 테이블을 고칠 때 InvalidOperationException 이 날 수 있습니다.
        //== 그래서 프레임을 넘기기 전에 항목을 배열로 한 번에 복사해 두고 그 배열을 돕니다. 배열은 테이블마다 한 번, 언어 전환 때만 만듭니다.
        private static async BoolTask FlattenAsync(TableData entries, StringTable table, bool isPrimary, Stopwatch watch, float from, float to, string detail, int epoch)
        {
            StringTableEntry[] items = CopyEntries(table);
            bool tookSmart = false;
            int total = items.Length;
            for (int i = 0; i < total; i++)
            {
                int processed = i + 1;
                if (processed % FlattenCheckInterval == 0 && watch.ElapsedTicks > _flattenBudgetTicks)
                {
                    ReportProgress(LocalizationStage.Tables, Mathf.Lerp(from, to, (float)processed / total), detail);
                    await NextFrame();
                    if (epoch != _epoch)
                    {
                        return tookSmart;
                    }

                    watch.Restart();
                }

                StringTableEntry entry = items[i];
                if (entry == null)
                {
                    continue;
                }

                long id = entry.KeyId;
                if (!isPrimary && entries.Entries.ContainsKey(id))
                {
                    continue;
                }

                string raw = entry.Value;
                if (string.IsNullOrEmpty(raw))
                {
                    continue;
                }

                PreloadedEntry preloaded;
                if (entry.IsSmart)
                {
                    preloaded = new PreloadedEntry(raw, entry);
                    tookSmart = true;
                }
                else
                {
                    preloaded = new PreloadedEntry(entry.GetLocalizedString(), null);
                }

                entries.Entries[id] = preloaded;
            }

            return tookSmart;
        }

        //== 열거는 프레임을 넘기지 않는 이 메서드 안에서만 합니다.
        private static StringTableEntry[] CopyEntries(StringTable table)
        {
            int count = GetEntryCount(table);
            if (count == 0)
            {
                return Array.Empty<StringTableEntry>();
            }

            StringTableEntry[] items = new StringTableEntry[count];
            int index = 0;
            foreach (KeyValuePair<long, StringTableEntry> pair in table)
            {
                if (index >= items.Length)
                {
                    break;
                }

                items[index] = pair.Value;
                index++;
            }

            if (index < items.Length)
            {
                Array.Resize(ref items, index);
            }

            return items;
        }

        private static void ReleaseHandles(List<AsyncOperationHandle> handles)
        {
            for (int i = 0; i < handles.Count; i++)
            {
                if (handles[i].IsValid())
                {
                    Addressables.Release(handles[i]);
                }
            }

            handles.Clear();
        }

        //== snapshot 의 한 칸만 일찍 놓고 default 로 비웁니다.
        private static void ReleaseSlot(LanguageSnapshot snapshot, int slot)
        {
            if (slot < 0 || slot >= snapshot.Handles.Count)
            {
                return;
            }

            AsyncOperationHandle<StringTable> handle = snapshot.Handles[slot];
            snapshot.Handles[slot] = default;
            if (handle.IsValid())
            {
                Addressables.Release(handle);
            }
        }

        //== 실행 중에 쓰는 해제입니다. 우리가 잡은 참조를 모두 놓고 데이터를 비웁니다.
        private static void ReleaseSnapshot(LanguageSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            for (int i = 0; i < snapshot.Handles.Count; i++)
            {
                AsyncOperationHandle<StringTable> handle = snapshot.Handles[i];
                if (handle.IsValid())
                {
                    Addressables.Release(handle);
                }
            }

            snapshot.Handles.Clear();
            snapshot.Tables.Clear();
            snapshot.TablesByGuid.Clear();
        }

        //== 플레이 세션을 넘길 때 쓰는 버리기입니다. 핸들을 놓지 않고 목록만 비워 참조를 끊습니다.
        private static void DiscardSnapshot(LanguageSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            snapshot.Handles.Clear();
            snapshot.Tables.Clear();
            snapshot.TablesByGuid.Clear();
        }

        #endregion
    }
}
#endif
