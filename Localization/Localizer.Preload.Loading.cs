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
    public static partial class Localizer
    {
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
                        Log.Warning($"{LogTag} '{names[i]}' 테이블을 현재 언어({locale.Identifier.Code})에서도 대체 언어에서도 읽지 못했습니다.");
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
                        await AsyncCompat.NextFrame();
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
                Log.Error($"{LogTag} 문자열 테이블 목록 요청 실패({locale.Identifier.Code}): {e}");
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
                Log.Error($"{LogTag} '{tableName}' 테이블 요청 실패({locale.Identifier.Code}): {e}");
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

                await AsyncCompat.NextFrame();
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
                Log.Warning($"{LogTag} '{tableName}' 테이블 적재 실패({locale.Identifier.Code}): {handle.OperationException}");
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
                    await AsyncCompat.NextFrame();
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
