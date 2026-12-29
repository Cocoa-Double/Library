using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.MasterTable;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.MasterTable
{
    using FieldMeta = TableHeaderParser.FieldMeta;
    using ClusterMeta = TableClusterMap.ClusterMeta;

    //== TableGenerator 의 시트 분석, enum·서브 클래스·Table/MasterTable 코드 생성, 보류 데이터 구성입니다. 전체 흐름은 TableGenerator.cs 의 설명을 보세요.
    public static partial class TableGenerator
    {
        #region Private Helpers - 코드 생성 파이프라인

        private static void FinishPipeline(TableGenSettings settings, List<SheetData> sheets)
        {
            if (sheets.Count == 0)
            {
                Log.Warning("[TableGen] 다운로드된 시트가 없습니다.");
                return;
            }

            int headerIndex = Mathf.Max(0, settings.HeaderRow - 1);
            int dataStartIndex = Mathf.Max(headerIndex + 1, settings.DataStartRow - 1);

            AnalyzeSheets(settings, sheets, headerIndex);
            if (sheets.Count == 0)
            {
                Log.Warning("[TableGen] 유효한 시트가 없습니다.");
                return;
            }

            //== 외부 매핑에 걸리는 enum 은 이름을 먼저 바꿔 둬야 뒤따르는 생성이 알아서 그 이름을 씁니다.
            RewriteEnumTypeNamesByExternalMap(settings, sheets);

            List<string> writtenPaths = new List<string>();
            GenerateEnums(settings, sheets, dataStartIndex, writtenPaths);
            GenerateClusterSubClasses(settings, sheets, writtenPaths);

            PendingBatch batch = new PendingBatch();
            for (int i = 0; i < sheets.Count; i++)
            {
                GenerateTableAndMaster(settings, sheets[i], dataStartIndex, batch, writtenPaths);
            }

            if (batch.Tables.Count == 0)
            {
                Log.Warning("[TableGen] 생성된 테이블이 없습니다.");
                return;
            }

            SavePending(batch);
            Log.Info($"[TableGen] 코드 생성 완료 (테이블 {batch.Tables.Count}개, 변경된 파일 {writtenPaths.Count}개). 컴파일이 끝나면 데이터를 주입합니다.");

            WarnLocalizationSheets(settings, sheets);

            //== 코드를 새로 썼으면 String Table 동기화가 스크립트 리로드 전에 옛 타입으로 돌지 않도록 표시합니다(MasterTableSyncMarker 참고).
            if (HasScriptPath(writtenPaths))
            {
                SessionState.SetBool(MasterTableSyncMarker.AwaitReloadSessionKey, true);
            }

            ImportWrittenAssets(writtenPaths);
            ScheduleImport();
        }

        //== Localization Sheets 의 잘못된 항목을 알립니다. 이번 생성에 없는 시트(오타일 수 있음)와 한 컬렉션을 여러 시트가 쓰는 경우입니다.
        //== 같은 컬렉션을 여러 시트가 쓰면 시트마다 다른 키 목록으로 서로의 키를 지울 수 있습니다(동기화 도구는 합집합으로 막지만 의도를 확인하세요).
        private static void WarnLocalizationSheets(TableGenSettings settings, List<SheetData> sheets)
        {
            if (settings.LocalizationSheets == null || settings.LocalizationSheets.Count == 0)
            {
                return;
            }

            HashSet<string> sheetNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < sheets.Count; i++)
            {
                sheetNames.Add(sheets[i].SheetName);
            }

            Dictionary<string, string> sheetByCollection = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < settings.LocalizationSheets.Count; i++)
            {
                TableGenSettings.LocalizationSheet map = settings.LocalizationSheets[i];
                if (map == null || !map.Enabled || string.IsNullOrEmpty(map.SheetName))
                {
                    continue;
                }

                if (!sheetNames.Contains(map.SheetName))
                {
                    Log.Warning($"[TableGen] Localization Sheets 의 '{map.SheetName}' 은 이번에 생성한 시트에 없습니다. 이름을 확인하세요.");
                }

                if (string.IsNullOrEmpty(map.CollectionName))
                {
                    continue;
                }

                string otherSheet;
                if (sheetByCollection.TryGetValue(map.CollectionName, out otherSheet))
                {
                    Log.Warning($"[TableGen] '{otherSheet}' 와 '{map.SheetName}' 이 같은 String Table Collection '{map.CollectionName}' 을 씁니다.");
                }
                else
                {
                    sheetByCollection.Add(map.CollectionName, map.SheetName);
                }
            }
        }

        private static bool HasScriptPath(List<string> writtenPaths)
        {
            for (int i = 0; i < writtenPaths.Count; i++)
            {
                if (writtenPaths[i].EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        //== 헤더를 읽고 클러스터를 나눈 뒤 키 컬럼을 정합니다. 쓸 수 없는 시트는 목록에서 빼냅니다.
        private static void AnalyzeSheets(TableGenSettings settings, List<SheetData> sheets, int headerIndex)
        {
            for (int i = sheets.Count - 1; i >= 0; i--)
            {
                SheetData sheet = sheets[i];

                if (sheet.Rows.Count <= headerIndex)
                {
                    Log.Error($"[TableGen] '{sheet.SheetName}' 에 헤더 행이 없습니다. 건너뜁니다.");
                    sheets.RemoveAt(i);
                    continue;
                }

                sheet.AllFields = TableHeaderParser.Parse(sheet.Rows[headerIndex], sheet.SheetName);
                if (sheet.AllFields.Count == 0)
                {
                    Log.Warning($"[TableGen] '{sheet.SheetName}' 에 접두사가 붙은 컬럼이 없습니다. 건너뜁니다.");
                    sheets.RemoveAt(i);
                    continue;
                }

                sheet.ClusterAnalysis = TableClusterMap.Analyze(sheet.AllFields, settings);
                sheet.KeyField = ResolveKeyField(sheet);
            }
        }

        //== 키는 Table 클래스에 직접 선언된 단일 값 필드여야 합니다.
        //== 첫 컬럼이 클러스터에 묶여 있으면 그 필드는 클래스에 아예 없고, List 면 키로 쓸 수 없습니다.
        private static FieldMeta ResolveKeyField(SheetData sheet)
        {
            List<FieldMeta> looseFields = sheet.ClusterAnalysis.LooseFields;
            for (int i = 0; i < looseFields.Count; i++)
            {
                if (looseFields[i].Type.IsList)
                {
                    continue;
                }

                FieldMeta key = looseFields[i];
                if (!ReferenceEquals(key, sheet.AllFields[0]))
                {
                    Log.Warning($"[TableGen] '{sheet.SheetName}' 의 첫 컬럼은 키로 쓸 수 없어 '{key.Name}' 을 키로 씁니다.");
                }

                return key;
            }

            Log.Error($"[TableGen] '{sheet.SheetName}' 에서 키로 쓸 컬럼을 찾지 못했습니다. 클러스터에 묶이지 않은 단일 값 컬럼이 하나는 있어야 합니다.");
            return null;
        }

        //== enum 이름별로 모든 시트의 값을 모아 하나의 타입으로 만듭니다. 외부 참조로 등록된 이름은 전부 건너뜁니다.
        private static void GenerateEnums(
            TableGenSettings settings, List<SheetData> sheets, int dataStartIndex, List<string> writtenPaths)
        {
            HashSet<string> externalNames = settings.GetExternalEnumNames();
            List<EnumBucket> buckets = new List<EnumBucket>();
            Dictionary<string, EnumBucket> bucketByName = new Dictionary<string, EnumBucket>(StringComparer.Ordinal);

            for (int si = 0; si < sheets.Count; si++)
            {
                SheetData sheet = sheets[si];
                List<List<string>> dataRows = ExtractDataRows(sheet.Rows, dataStartIndex);

                for (int fi = 0; fi < sheet.AllFields.Count; fi++)
                {
                    FieldMeta field = sheet.AllFields[fi];
                    if (!field.Type.IsEnum)
                    {
                        continue;
                    }

                    string typeName = field.EnumTypeName;
                    if (string.IsNullOrEmpty(typeName) || externalNames.Contains(typeName))
                    {
                        continue;
                    }

                    if (!bucketByName.TryGetValue(typeName, out EnumBucket bucket))
                    {
                        bucket = new EnumBucket { TypeName = typeName };
                        bucketByName.Add(typeName, bucket);
                        buckets.Add(bucket);
                    }

                    List<string> values = TableValueParser.CollectColumn(dataRows, field.ColumnIndex);

                    //== es_ 컬럼은 셀 하나가 "A^B^C" 형태라 쪼개야 개별 멤버가 나옵니다.
                    if (field.Type.IsList)
                    {
                        values = SplitListValues(values, settings.ListSeparator);
                    }

                    for (int vi = 0; vi < values.Count; vi++)
                    {
                        if (!string.IsNullOrEmpty(values[vi]))
                        {
                            bucket.Add(values[vi]);
                        }
                    }
                }
            }

            for (int i = 0; i < buckets.Count; i++)
            {
                EnumBucket bucket = buckets[i];
                string source = TableCodeGenerator.GenerateEnum(bucket.TypeName, bucket.OrderedValues, settings.TableNamespace);
                CodeGenUtility.WriteIfChanged(Path.Combine(settings.TableOutputPath, $"{bucket.TypeName}.cs"), source, writtenPaths);
            }
        }

        //== 프로젝트에 없는 서브 클래스만 만듭니다. 여러 시트가 같은 것을 가리키면 먼저 만난 시트의 멤버 구조를 씁니다.
        private static void GenerateClusterSubClasses(
            TableGenSettings settings, List<SheetData> sheets, List<string> writtenPaths)
        {
            HashSet<string> generated = new HashSet<string>(StringComparer.Ordinal);
            string clusterFolder = Path.Combine(settings.TableOutputPath, ClustersSubfolder);

            for (int si = 0; si < sheets.Count; si++)
            {
                TableClusterMap.AnalyzeResult analysis = sheets[si].ClusterAnalysis;
                if (analysis == null)
                {
                    continue;
                }

                for (int ci = 0; ci < analysis.Clusters.Count; ci++)
                {
                    ClusterMeta cluster = analysis.Clusters[ci];
                    if (!cluster.NeedsGeneration || !generated.Add(cluster.SubClassFullName))
                    {
                        continue;
                    }

                    int lastDot = cluster.SubClassFullName.LastIndexOf('.');
                    string clusterNamespace = lastDot >= 0
                        ? cluster.SubClassFullName.Substring(0, lastDot)
                        : settings.TableNamespace;

                    string source = TableCodeGenerator.GenerateClusterSubClass(
                        cluster, clusterNamespace, settings.EnumExternalMaps);
                    CodeGenUtility.WriteIfChanged(Path.Combine(clusterFolder, $"{cluster.SubClassSimpleName}.cs"), source, writtenPaths);
                }
            }
        }

        private static void GenerateTableAndMaster(
            TableGenSettings settings, SheetData sheet, int dataStartIndex, PendingBatch batch, List<string> writtenPaths)
        {
            string baseClassFullName = settings.GetBaseClass(sheet.SheetName);
            HashSet<string> inheritedFieldNames = CollectInheritedFieldNames(baseClassFullName);
            settings.TryGetLocalizationSheet(sheet.SheetName, out TableGenSettings.LocalizationSheet localization);

            //== DontAutoClass 는 손으로 쓴 클래스를 덮어쓰지 않으면서 데이터와 MasterTable 은 계속 갱신하려는 목록입니다.
            if (settings.IsDontAutoClass(sheet.SheetName))
            {
                Log.Info($"[TableGen] '{sheet.SheetName}' 은 DontAutoClass 목록에 있어 Table 클래스 생성을 건너뜁니다.");

                //== 클래스를 만들지 않으니 [LocalizationTable] 도 붙지 않습니다. 손으로 쓴 클래스에 직접 붙여야 동기화됩니다.
                if (ResolveLocalizationCollection(sheet.SheetName, localization) != null)
                {
                    Log.Warning($"[TableGen] '{sheet.SheetName}' 은 DontAutoClass 라 [LocalizationTable] 을 붙이지 않습니다. 손으로 쓴 클래스에 직접 붙이세요.");
                }
            }
            else
            {
                string tableSource = TableCodeGenerator.GenerateTableClass(
                    sheet.SheetName,
                    sheet.ClusterAnalysis.LooseFields,
                    sheet.ClusterAnalysis.Clusters,
                    sheet.KeyField,
                    settings.TableNamespace,
                    settings.RuntimeNamespace,
                    settings.EnumExternalMaps,
                    baseClassFullName,
                    inheritedFieldNames,
                    ResolveLocalizationCollection(sheet.SheetName, localization),
                    ResolveLocalizationColumns(localization, sheet));
                CodeGenUtility.WriteIfChanged(Path.Combine(settings.TableOutputPath, $"{sheet.SheetName}.cs"), tableSource, writtenPaths);
            }

            string masterSource = TableCodeGenerator.GenerateMasterTableClass(
                sheet.SheetName,
                sheet.KeyField,
                settings.TableNamespace,
                settings.MasterTableNamespace,
                settings.RuntimeNamespace,
                settings.EnumExternalMaps);
            CodeGenUtility.WriteIfChanged(
                Path.Combine(settings.MasterTableOutputPath, $"MasterTable_{sheet.SheetName}.cs"),
                masterSource,
                writtenPaths);

            batch.Tables.Add(BuildPendingTable(settings, sheet, dataStartIndex));
        }

        private static PendingTable BuildPendingTable(TableGenSettings settings, SheetData sheet, int dataStartIndex)
        {
            string assetFolder = settings.GetMasterAssetFolder();
            PendingTable pending = new PendingTable
            {
                TableTypeName = $"{settings.TableNamespace}.{sheet.SheetName}",
                MasterTypeName = $"{settings.MasterTableNamespace}.MasterTable_{sheet.SheetName}",
                AssetPath = $"{assetFolder}/MasterTable_{sheet.SheetName}.asset",
                ListSeparator = settings.ListSeparator,
                KeyColumnIndex = sheet.KeyField != null ? sheet.KeyField.ColumnIndex : -1,
                SheetRowOffset = dataStartIndex + 1
            };

            List<FieldMeta> looseFields = sheet.ClusterAnalysis.LooseFields;
            for (int i = 0; i < looseFields.Count; i++)
            {
                pending.LooseFields.Add(new PendingField
                {
                    ColumnIndex = looseFields[i].ColumnIndex,
                    Name = looseFields[i].Name
                });
            }

            List<ClusterMeta> clusters = sheet.ClusterAnalysis.Clusters;
            for (int i = 0; i < clusters.Count; i++)
            {
                pending.Clusters.Add(BuildPendingCluster(clusters[i]));
            }

            //== 헤더와 설명 행은 주입에 쓰이지 않습니다. 잘라 두면 보류 JSON 이 작아지고 시작 인덱스도 다시 계산할 필요가 없습니다.
            for (int r = dataStartIndex; r < sheet.Rows.Count; r++)
            {
                pending.Rows.Add(new PendingRow { Cells = sheet.Rows[r] });
            }

            return pending;
        }

        private static PendingCluster BuildPendingCluster(ClusterMeta cluster)
        {
            PendingCluster pending = new PendingCluster
            {
                FieldName = cluster.FieldName,
                SubClassFullName = cluster.SubClassFullName,
                IsList = cluster.IsList
            };

            for (int i = 0; i < cluster.Members.Count; i++)
            {
                FieldMeta member = cluster.Members[i];
                pending.Members.Add(new PendingClusterMember
                {
                    ColumnIndex = member.ColumnIndex,
                    SubFieldName = TableClusterMap.ExtractSubFieldName(cluster.FieldName, member.Name)
                });
            }

            return pending;
        }

        #endregion

        #region Private Helpers - 생성 설정 해석

        //== 아직 컴파일되지 않은 베이스면 null 을 돌려주고 그 회차는 필드를 다 선언합니다. 다음 회차에 정리됩니다.
        private static HashSet<string> CollectInheritedFieldNames(string baseClassFullName)
        {
            if (string.IsNullOrEmpty(baseClassFullName))
            {
                return null;
            }

            Type baseType = TableReflection.FindType(baseClassFullName);
            if (baseType == null)
            {
                Log.Warning($"[TableGen] 베이스 클래스를 찾지 못했습니다(컴파일이 필요합니다): {baseClassFullName}");
                return null;
            }

            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            FieldInfo[] fields = baseType.GetFields(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < fields.Length; i++)
            {
                names.Add(fields[i].Name);
            }

            return names;
        }

        //== 이 시트를 동기화할 String Table Collection 이름. 목록에 없으면 null 이라 생성 결과가 바뀌지 않습니다.
        private static string ResolveLocalizationCollection(string sheetName, TableGenSettings.LocalizationSheet map)
        {
            if (map == null)
            {
                return null;
            }

            //== 줄바꿈이나 탭이 든 이름은 잘못 적은 것이므로 특성을 붙이지 않습니다.
            if (map.CollectionName.IndexOfAny(_controlChars) >= 0)
            {
                Log.Error($"[TableGen] '{sheetName}' 의 컬렉션 이름에 줄바꿈이나 탭이 있어 [LocalizationTable] 을 붙이지 않습니다.");
                return null;
            }

            return map.CollectionName;
        }

        //== 특성의 Columns 에 적을 언어 열. 생성기(CocoaLib.Editor)는 Localization 패키지를 참조하지 않아 프로젝트 Locale 목록을 볼 수 없으므로,
        //== Locale 대신 설정과 시트 구조로 정합니다. LocaleColumns 를 적었으면 그 이름만(시트에 없으면 경고), 비었으면 키 열을 뺀 모든 단일 문자열 필드입니다.
        //== 실제 Locale 과 맞추는 일은 동기화 도구가 합니다(맞는 Locale 이 없는 열은 그쪽에서 경고).
        private static List<string> ResolveLocalizationColumns(TableGenSettings.LocalizationSheet map, SheetData sheet)
        {
            if (map == null)
            {
                return null;
            }

            bool hasExplicit = map.LocaleColumns != null && map.LocaleColumns.Count > 0;
            List<string> columns = new List<string>();
            List<FieldMeta> fields = sheet.ClusterAnalysis.LooseFields;
            for (int i = 0; i < fields.Count; i++)
            {
                FieldMeta field = fields[i];
                bool isPlainString = field.Type.ElementType == "string" && !field.Type.IsList && !field.Type.IsEnum;
                bool isKey = sheet.KeyField != null && field.Name == sheet.KeyField.Name;
                if (!isPlainString || isKey)
                {
                    continue;
                }

                if (!hasExplicit || map.LocaleColumns.Contains(field.Name))
                {
                    columns.Add(field.Name);
                }
            }

            if (hasExplicit)
            {
                for (int i = 0; i < map.LocaleColumns.Count; i++)
                {
                    string name = map.LocaleColumns[i];
                    if (!string.IsNullOrEmpty(name) && !columns.Contains(name))
                    {
                        Log.Warning($"[TableGen] '{sheet.SheetName}' 의 LocaleColumns '{name}' 은 키가 아닌 단일 문자열(s_) 필드에 없습니다.");
                    }
                }
            }

            if (columns.Count == 0)
            {
                Log.Warning($"[TableGen] '{sheet.SheetName}' 에 언어 열로 쓸 문자열 필드가 없습니다.");
            }

            return columns;
        }

        //== 별칭을 안 써도 필드명이 외부 매핑에 있으면 그 타입을 쓰게 이름을 바꿔 둡니다.
        private static void RewriteEnumTypeNamesByExternalMap(TableGenSettings settings, List<SheetData> sheets)
        {
            HashSet<string> mappedNames = settings.GetExternalEnumNames();
            if (mappedNames.Count == 0)
            {
                return;
            }

            for (int si = 0; si < sheets.Count; si++)
            {
                List<FieldMeta> fields = sheets[si].AllFields;
                if (fields == null)
                {
                    continue;
                }

                for (int fi = 0; fi < fields.Count; fi++)
                {
                    FieldMeta field = fields[fi];

                    //== 별칭을 직접 적었다면 그 이름이 이미 의도한 타입명입니다.
                    if (!field.Type.IsEnum || field.HasEnumAlias)
                    {
                        continue;
                    }

                    if (mappedNames.Contains(field.Name))
                    {
                        field.EnumTypeName = field.Name;
                    }
                }
            }
        }

        #endregion

        #region Private Helpers - 값 목록

        private static List<List<string>> ExtractDataRows(List<List<string>> allRows, int dataStartIndex)
        {
            List<List<string>> result = new List<List<string>>();
            for (int r = dataStartIndex; r < allRows.Count; r++)
            {
                result.Add(allRows[r]);
            }

            return result;
        }

        private static List<string> SplitListValues(List<string> raw, string listSeparator)
        {
            string separator = string.IsNullOrEmpty(listSeparator) ? DefaultListSeparator : listSeparator;
            string[] separators = new string[] { separator };

            List<string> result = new List<string>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                string cell = raw[i];
                if (string.IsNullOrEmpty(cell))
                {
                    continue;
                }

                string[] parts = cell.Split(separators, StringSplitOptions.None);
                for (int j = 0; j < parts.Length; j++)
                {
                    string part = parts[j].Trim();
                    if (part.Length > 0)
                    {
                        result.Add(part);
                    }
                }
            }

            return result;
        }

        #endregion
    }
}
