using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.Localization;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Tables;

using Cocoa.Lib.MasterTable;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Localization
{
    public static partial class LocalizationTableSync
    {
        #region Private Helpers - Sync

        //== 요청한 테이블과, 그 테이블과 같은 컬렉션을 쓰는 다른 테이블을 컬렉션별로 묶어 동기화합니다. 바뀐 컬렉션 수를 돌려줍니다.
        private static int SyncPaths(List<string> requestedPaths, bool interactive)
        {
            if (_isSyncing)
            {
                return 0;
            }

            _isSyncing = true;
            int changedCollections = 0;
            int tableCount = 0;
            try
            {
                Dictionary<string, List<TargetRef>> groups = GroupByCollection(requestedPaths);
                Dictionary<string, StringTableCollection> collections = BuildCollectionMap();
                List<Locale> locales = new List<Locale>(LocalizationEditorSettings.GetLocales());

                int total = 0;
                foreach (KeyValuePair<string, List<TargetRef>> group in groups)
                {
                    total += group.Value.Count;
                }

                int done = 0;
                foreach (KeyValuePair<string, List<TargetRef>> group in groups)
                {
                    try
                    {
                        if (SyncCollection(group.Key, group.Value, collections, locales, interactive, ref done, total))
                        {
                            changedCollections++;
                        }
                    }
                    catch (Exception e)
                    {
                        Log.Error($"{LogTag} '{group.Key}' 동기화 중 예외 발생: {e}");
                    }

                    tableCount += group.Value.Count;
                }
            }
            finally
            {
                _isSyncing = false;
                EditorUtility.ClearProgressBar();
            }

            Log.Info($"{LogTag} 동기화 끝: 테이블 {tableCount}개, 바뀐 컬렉션 {changedCollections}개.");
            return changedCollections;
        }

        //== 컬렉션 하나에 묶인 테이블을 반영합니다. 추가·갱신은 읽기에 성공한 테이블마다, 삭제는 모든 테이블을 읽었을 때 그 키들의 합집합 기준으로 한 번 합니다.
        private static bool SyncCollection(string collectionName, List<TargetRef> targets, Dictionary<string, StringTableCollection> collections,
            List<Locale> locales, bool interactive, ref int done, int total)
        {
            StringTableCollection collection;
            if (!collections.TryGetValue(collectionName, out collection) || collection == null)
            {
                if (!interactive)
                {
                    Log.Warning($"{LogTag} '{collectionName}' String Table Collection 이 없어 동기화를 건너뜁니다. 메뉴에서 동기화하면 만들 수 있습니다.");
                    done += targets.Count;
                    return false;
                }

                collection = CreateCollection(collectionName);
                if (collection == null)
                {
                    done += targets.Count;
                    return false;
                }

                collections[collectionName] = collection;
            }

            SharedTableData shared = collection.SharedData;
            HashSet<UnityEngine.Object> dirty = new HashSet<UnityEngine.Object>();
            bool allValid = true;

            //== 삭제는 묶인 모든 테이블이 RemoveMissingKeys 를 켰을 때만 합니다. 하나라도 끄면 그 테이블의 의도(다른 곳의 키 보존)를 지킵니다.
            bool removeMissing = true;
            List<TableWork> works = new List<TableWork>(targets.Count);

            //== 1. 모두 먼저 읽고 검사합니다.
            for (int t = 0; t < targets.Count; t++)
            {
                TargetRef target = targets[t];
                EditorUtility.DisplayProgressBar(ProgressTitle, $"{collectionName} ← {Path.GetFileNameWithoutExtension(target.Path)}", total > 0 ? (float)done / total : 1f);
                done++;

                TableWork work = new TableWork { Path = target.Path, Info = target.Info };
                work.Table = AssetDatabase.LoadAssetAtPath<MasterTableBase>(target.Path);
                work.IsValid = work.Table != null && ReadRows(work, interactive);
                works.Add(work);
                removeMissing &= target.Info.Attribute.RemoveMissingKeys;
                if (!work.IsValid)
                {
                    allValid = false;
                }
            }

            //== 2. 같은 컬렉션을 쓰는 테이블끼리 키가 겹치면 어느 값이 이길지 정해지지 않으므로 이 컬렉션은 아무것도 바꾸지 않습니다.
            List<string> crossDuplicates = FindCrossTableDuplicates(works);
            if (crossDuplicates.Count > 0)
            {
                Log.Error($"{LogTag} '{collectionName}' 를 쓰는 테이블들 사이에 같은 키가 있어 이 컬렉션의 동기화를 멈춥니다: {Join(crossDuplicates)}");
                return false;
            }

            //== 삭제 한도는 이번에 더하는 키를 빼고, 동기화 전에 이미 있던 키 수로 셉니다.
            int existingBefore = shared.Entries.Count;

            //== 3. 추가·갱신.
            for (int i = 0; i < works.Count; i++)
            {
                TableWork work = works[i];
                if (!work.IsValid)
                {
                    continue;
                }

                List<Column> columns = BuildColumns(work, collection, locales);
                if (columns.Count == 0)
                {
                    Log.Warning($"{LogTag} '{work.Table.name}' 에 프로젝트 Locale 과 맞는 언어 열이 없습니다. 열 이름을 Locale 코드(ko, en, es_ES)로 적으세요.");
                    continue;
                }

                ApplyRows(work, shared, columns, dirty);
            }

            //== 4. 삭제.
            int removed = 0;
            if (removeMissing)
            {
                if (!allValid)
                {
                    Log.Warning($"{LogTag} '{collectionName}' 를 쓰는 테이블 중 읽지 못한 것이 있어 키 삭제를 건너뜁니다.");
                }
                else
                {
                    removed = RemoveMissingKeys(collection, works, existingBefore, dirty, interactive);
                }
            }

            bool changed = dirty.Count > 0;
            if (changed)
            {
                foreach (UnityEngine.Object asset in dirty)
                {
                    EditorUtility.SetDirty(asset);
                    AssetDatabase.SaveAssetIfDirty(asset);
                }

                LocalizationEditorSettings.EditorEvents.RaiseCollectionModified(null, collection);
            }

            for (int i = 0; i < works.Count; i++)
            {
                TableWork work = works[i];
                bool tableChanged = work.Added > 0 || work.Updated > 0;
                if (work.IsValid && (interactive || tableChanged))
                {
                    Log.Info($"{LogTag} '{work.Table.name}' → '{collectionName}': 추가 {work.Added}, 갱신 {work.Updated}, 그대로 {work.Unchanged}");
                }
            }

            if (removed > 0 || interactive)
            {
                Log.Info($"{LogTag} '{collectionName}': 삭제 {removed}");
            }

            return changed;
        }

        //== 추가·갱신. 있는 키는 키 ID 를 그대로 두고 값만 바꿉니다. 값이 같으면 쓰지 않습니다.
        private static void ApplyRows(TableWork work, SharedTableData shared, List<Column> columns, HashSet<UnityEngine.Object> dirty)
        {
            for (int r = 0; r < work.Keys.Count; r++)
            {
                string key = work.Keys[r];
                object row = work.Rows[r];
                SharedTableData.SharedTableEntry sharedEntry = shared.GetEntry(key);
                bool isNew = sharedEntry == null;
                if (isNew)
                {
                    sharedEntry = shared.AddKey(key);
                    dirty.Add(shared);
                    work.Added++;
                }

                bool rowChanged = false;
                for (int c = 0; c < columns.Count; c++)
                {
                    Column column = columns[c];
                    string value = column.Field.GetValue(row) as string ?? string.Empty;
                    StringTableEntry entry = column.Table.GetEntry(sharedEntry.Id);
                    if (entry == null)
                    {
                        //== 빈 칸이면 항목을 만들지 않습니다. 번역 없음으로 남겨 대체 언어 설정을 따르게 합니다.
                        if (value.Length == 0)
                        {
                            continue;
                        }

                        column.Table.AddEntry(sharedEntry.Id, value);
                        dirty.Add(column.Table);
                        rowChanged = true;
                    }
                    else if (!string.Equals(entry.Value ?? string.Empty, value, StringComparison.Ordinal))
                    {
                        entry.Value = value;
                        dirty.Add(column.Table);
                        rowChanged = true;
                    }
                }

                if (!isNew)
                {
                    if (rowChanged)
                    {
                        work.Updated++;
                    }
                    else
                    {
                        work.Unchanged++;
                    }
                }
            }
        }

        //== 읽기에 성공한 테이블끼리 겹치는 키를 찾습니다(테이블 안의 중복은 ReadRows 가 이미 막음).
        private static List<string> FindCrossTableDuplicates(List<TableWork> works)
        {
            List<string> duplicates = new List<string>();
            if (works.Count < 2)
            {
                return duplicates;
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < works.Count; i++)
            {
                if (!works[i].IsValid)
                {
                    continue;
                }

                List<string> keys = works[i].Keys;
                for (int k = 0; k < keys.Count; k++)
                {
                    if (!seen.Add(keys[k]))
                    {
                        duplicates.Add(keys[k]);
                    }
                }
            }

            return duplicates;
        }

        //== 묶인 테이블들의 키 합집합에 없는 키를 지웁니다. 읽은 키가 없거나 삭제가 안전 한도를 넘으면 멈추거나 확인을 받습니다.
        //== existingBefore 는 이번 동기화가 키를 더하기 전의 키 수입니다(한도 계산용).
        private static int RemoveMissingKeys(StringTableCollection collection, List<TableWork> works, int existingBefore, HashSet<UnityEngine.Object> dirty, bool interactive)
        {
            SharedTableData shared = collection.SharedData;
            HashSet<string> keySet = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < works.Count; i++)
            {
                for (int k = 0; k < works[i].Keys.Count; k++)
                {
                    keySet.Add(works[i].Keys[k]);
                }
            }

            if (keySet.Count == 0)
            {
                if (shared.Entries.Count > 0)
                {
                    Log.Warning($"{LogTag} '{collection.TableCollectionName}' 에 넣을 키가 하나도 없어 삭제를 건너뜁니다(빈 테이블이거나 읽기 실패로 보입니다).");
                }

                return 0;
            }

            List<string> missing = new List<string>();
            foreach (SharedTableData.SharedTableEntry entry in shared.Entries)
            {
                if (entry != null && entry.Key != null && !keySet.Contains(entry.Key))
                {
                    missing.Add(entry.Key);
                }
            }

            if (missing.Count == 0)
            {
                return 0;
            }

            int limit = Math.Max(MinDeleteLimit, (int)Math.Ceiling(existingBefore * DeleteRatioLimit));
            if (missing.Count > limit)
            {
                string sample = Join(missing);
                if (!interactive)
                {
                    Log.Error($"{LogTag} '{collection.TableCollectionName}' 에서 지울 키가 {missing.Count}개로 안전 한도({limit})를 넘어 삭제를 멈춥니다(추가·갱신은 반영함). 의도한 것이면 메뉴에서 동기화해 확인하세요: {sample}");
                    return 0;
                }

                EditorUtility.ClearProgressBar();
                if (!EditorUtility.DisplayDialog(ProgressTitle,
                        $"'{collection.TableCollectionName}' 에서 키 {missing.Count}개를 지웁니다(기존 {existingBefore}개).\n\n예: {sample}\n\n지울까요?",
                        "지우기", "삭제 건너뛰기"))
                {
                    return 0;
                }
            }

            List<UnityEngine.Object> touched = new List<UnityEngine.Object> { shared };
            foreach (StringTable stringTable in collection.StringTables)
            {
                if (stringTable != null)
                {
                    touched.Add(stringTable);
                }
            }

            //== 메뉴 실행이면 되돌릴 수 있게 Undo 그룹 하나로 기록합니다. 자동 동기화는 사용자가 한 동작이 아니라 Undo 에 섞지 않고, 지운 키를 로그로 남깁니다.
            int undoGroup = -1;
            if (interactive)
            {
                Undo.IncrementCurrentGroup();
                Undo.SetCurrentGroupName(ProgressTitle);
                undoGroup = Undo.GetCurrentGroup();
                Undo.RecordObjects(touched.ToArray(), ProgressTitle);
            }
            else
            {
                Log.Info($"{LogTag} '{collection.TableCollectionName}' 에서 키 {missing.Count}개를 지웁니다: {Join(missing, DeletedLogCount)}");
            }

            for (int i = 0; i < missing.Count; i++)
            {
                if (missing.Count > 100 && i % 50 == 0)
                {
                    EditorUtility.DisplayProgressBar(ProgressTitle, $"{collection.TableCollectionName} 키 삭제 {i}/{missing.Count}", (float)i / missing.Count);
                }

                collection.RemoveEntry(missing[i]);
            }

            if (undoGroup >= 0)
            {
                Undo.CollapseUndoOperations(undoGroup);
            }

            for (int i = 0; i < touched.Count; i++)
            {
                dirty.Add(touched[i]);
            }

            return missing.Count;
        }

        //== 행과 키 문자열을 읽고 검사합니다. 하나라도 걸리면 오류를 남기고 false 이며, 그 테이블은 아무것도 바꾸지 않습니다.
        private static bool ReadRows(TableWork work, bool interactive)
        {
            Resolved info = work.Info;
            string tableName = work.Table.name;
            IEnumerable datas = info.DatasProperty.GetValue(work.Table) as IEnumerable;
            if (datas == null)
            {
                Log.Error($"{LogTag} '{tableName}' 의 데이터를 읽지 못해 동기화를 멈춥니다.");
                return false;
            }

            if (info.HasEnumAlias)
            {
                Log.Error($"{LogTag} '{tableName}' 의 키 enum {info.KeyType.Name} 에 같은 값을 가진 멤버(별칭)가 있어 키 이름이 하나로 정해지지 않습니다. 동기화하지 않습니다.");
                return false;
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<string> allKeys = new List<string>();
            List<string> duplicates = new List<string>();
            List<string> undefined = new List<string>();
            int emptyKeys = 0;
            foreach (object row in datas)
            {
                if (row == null)
                {
                    allKeys.Add(string.Empty);
                    continue;
                }

                object keyValue = info.KeyProperty.GetValue(row);
                string key = keyValue != null ? keyValue.ToString() : null;
                allKeys.Add(key ?? string.Empty);

                //== 키 없는 행이 있으면 데이터가 온전하지 않은 것이므로 이 테이블은 반영하지 않습니다(키를 잘못 지울 수 있음).
                if (string.IsNullOrEmpty(key))
                {
                    emptyKeys++;
                    continue;
                }

                //== 정의되지 않은 enum 값은 ToString 이 숫자를 돌려줍니다. 컴파일된 enum 이 데이터보다 오래됐다는 뜻입니다.
                if (info.DefinedKeys != null && !info.DefinedKeys.Contains(keyValue))
                {
                    undefined.Add(key);
                    continue;
                }

                if (!seen.Add(key))
                {
                    duplicates.Add(key);
                    continue;
                }

                work.Keys.Add(key);
                work.Rows.Add(row);
            }

            if (emptyKeys > 0)
            {
                Log.Error($"{LogTag} '{tableName}' 에 키가 빈 행이 {emptyKeys}개 있어 동기화를 멈춥니다.");
                return false;
            }

            if (undefined.Count > 0)
            {
                Log.Error($"{LogTag} '{tableName}' 의 키 중 enum {info.KeyType.Name} 에 정의되지 않은 값이 있어 동기화를 멈춥니다(컴파일된 enum 이 데이터보다 오래됨). 컴파일이 끝난 뒤 다시 동기화하세요: {Join(undefined)}");
                return false;
            }

            if (duplicates.Count > 0)
            {
                Log.Error($"{LogTag} '{tableName}' 에 같은 키가 여러 행에 있어 동기화를 멈춥니다: {Join(duplicates)}");
                return false;
            }

            return info.KeyType.IsEnum ? VerifyKeyMarker(work, allKeys, interactive) : true;
        }

        //== enum 키 테이블은 Table Generator 가 남긴 키 지문과 지금 읽은 키 이름을 비교합니다. 다르면 enum 순서가 밀렸을 수 있어 멈춥니다.
        //== 지문이 없으면(손으로 만든 테이블) 이 검사는 건너뜁니다. 컴파일 오류 중에는 애초에 동기화하지 않습니다.
        private static bool VerifyKeyMarker(TableWork work, List<string> allKeys, bool interactive)
        {
            AssetImporter importer = AssetImporter.GetAtPath(work.Path);
            string stored = importer != null ? MasterTableSyncMarker.FindKeysMarker(importer.userData) : null;
            if (stored == null)
            {
                return true;
            }

            string current = MasterTableSyncMarker.ComputeKeysMarker(allKeys);
            if (string.Equals(stored, current, StringComparison.Ordinal))
            {
                return true;
            }

            string message = $"'{work.Table.name}' 의 키 이름이 Table Generator 가 데이터를 넣을 때와 다릅니다. enum {work.Info.KeyType.Name} 이 다시 생성됐는데 데이터가 아직 옛 순서일 수 있습니다(먼저 컴파일하고 Table Generator 로 데이터를 다시 넣으세요).";
            if (interactive)
            {
                EditorUtility.ClearProgressBar();
                if (EditorUtility.DisplayDialog(ProgressTitle, message + "\n\n에셋을 손으로 고친 것이라 지금 키가 맞다면 그대로 진행할 수 있습니다.", "그대로 진행", "멈추기"))
                {
                    //== 지금 키를 맞는 것으로 확인했으므로 지문을 갱신합니다. 그대로 두면 이후 자동 동기화가 계속 멈춥니다.
                    importer.userData = MasterTableSyncMarker.ReplaceKeysMarker(importer.userData, current);
                    AssetDatabase.WriteImportSettingsIfDirty(work.Path);
                    return true;
                }
            }

            Log.Error($"{LogTag} {message}");
            return false;
        }

        //== 언어 열을 정합니다. Columns 를 지정했으면 그 필드만, 아니면 키 열을 뺀 공개 문자열 필드 중 이름이 Locale 코드와 같은 것입니다.
        private static List<Column> BuildColumns(TableWork work, StringTableCollection collection, List<Locale> locales)
        {
            List<Column> columns = new List<Column>();
            Dictionary<Locale, string> fieldByLocale = new Dictionary<Locale, string>();
            string[] explicitColumns = work.Info.Attribute.Columns;
            bool hasExplicit = explicitColumns != null && explicitColumns.Length > 0;

            FieldInfo[] fields = work.Info.RowType.GetFields(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (field.FieldType != typeof(string))
                {
                    continue;
                }

                if (hasExplicit ? Array.IndexOf(explicitColumns, field.Name) < 0 : IsKeyField(work, field))
                {
                    continue;
                }

                Locale locale = FindLocale(locales, field.Name.Replace('_', '-'));
                if (locale == null)
                {
                    WarnColumnOnce(work, field, $"'{field.Name}' 열과 코드가 같은 Locale 이 프로젝트에 없어 건너뜁니다. Locale 은 자동으로 만들지 않으며, 언어가 아닌 열이면 특성의 Columns 로 언어 열만 지정하세요.");
                    continue;
                }

                string firstField;
                if (fieldByLocale.TryGetValue(locale, out firstField))
                {
                    Log.Error($"{LogTag} '{work.Table.name}' 의 '{firstField}' 와 '{field.Name}' 가 같은 Locale '{locale.Identifier.Code}' 에 맞습니다. '{firstField}' 만 씁니다.");
                    continue;
                }

                StringTable stringTable = collection.GetTable(locale.Identifier) as StringTable;
                if (stringTable == null)
                {
                    WarnColumnOnce(work, field, $"'{collection.TableCollectionName}' 컬렉션에 '{locale.Identifier.Code}' 테이블이 없어 '{field.Name}' 열을 건너뜁니다. 컬렉션 창에서 그 Locale 의 테이블을 추가하세요.");
                    continue;
                }

                fieldByLocale.Add(locale, field.Name);
                columns.Add(new Column { Field = field, Table = stringTable });
            }

            return columns;
        }

        //== 키 열 판단. KeyField(생성기가 항상 적음)가 있으면 그 이름이고, 손으로 붙인 특성에서 비어 있으면 문자열 키일 때 모든 행에서 값이 키와 같은 필드입니다.
        private static bool IsKeyField(TableWork work, FieldInfo field)
        {
            string keyField = work.Info.Attribute.KeyField;
            if (!string.IsNullOrEmpty(keyField))
            {
                return string.Equals(field.Name, keyField, StringComparison.Ordinal);
            }

            if (work.Info.KeyType != typeof(string) || work.Rows.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < work.Rows.Count; i++)
            {
                if (!string.Equals(field.GetValue(work.Rows[i]) as string, work.Keys[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        //== 열 이름('_' → '-' 만 적용)과 Locale 코드가 대소문자만 무시하고 같을 때만 맞춥니다. 별칭 변환은 하지 않습니다.
        private static Locale FindLocale(List<Locale> locales, string code)
        {
            for (int i = 0; i < locales.Count; i++)
            {
                Locale locale = locales[i];
                if (locale != null && string.Equals(locale.Identifier.Code, code, StringComparison.OrdinalIgnoreCase))
                {
                    return locale;
                }
            }

            return null;
        }

        private static void WarnColumnOnce(TableWork work, FieldInfo field, string message)
        {
            if (_warnedColumns.Add(work.Info.RowType.FullName + "." + field.Name))
            {
                Log.Warning($"{LogTag} '{work.Table.name}': {message}");
            }
        }

        #endregion
    }
}
