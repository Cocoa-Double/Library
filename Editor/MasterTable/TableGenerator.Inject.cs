using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Callbacks;

using Cocoa.Lib.MasterTable;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.MasterTable
{
    //== TableGenerator 의 컴파일 뒤 보류 데이터를 .asset 에 주입하는 단계와 주입 예약입니다. 전체 흐름은 TableGenerator.cs 의 설명을 보세요.
    public static partial class TableGenerator
    {
        #region Private Helpers - 데이터 주입

        private static bool InjectOneTable(PendingTable pending, List<KeyValuePair<string, string>> keyMarkers)
        {
            Type tableType = TableReflection.FindType(pending.TableTypeName);
            Type masterType = TableReflection.FindType(pending.MasterTypeName);
            if (tableType == null || masterType == null)
            {
                Log.Error($"[TableGen] 타입을 찾지 못했습니다(컴파일 실패로 보입니다): {pending.TableTypeName} / {pending.MasterTypeName}");
                return false;
            }

            MasterTableBase asset = LoadOrCreateAsset(masterType, pending.AssetPath);
            if (asset == null)
            {
                return false;
            }

            Dictionary<string, Type> subTypeByField = CollectSubTypes(pending);
            IList datas = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(tableType));
            int[] fieldColumns = CollectFieldColumns(pending);
            TableParseReport report = new TableParseReport();

            int skippedWithoutKey = 0;
            int firstSkippedRow = 0;

            for (int r = 0; r < pending.Rows.Count; r++)
            {
                List<string> row = pending.Rows[r] != null ? pending.Rows[r].Cells : null;

                //== 주석 컬럼만 채워진 행을 여기서 걸러야 합니다. 그 값은 어느 필드로도 들어가지 않으므로
                //== 통과시키면 전부 기본값인 껍데기가 생기고, 그런 행이 둘 이상이면 키까지 겹칩니다.
                if (!HasAnyFieldValue(row, fieldColumns))
                {
                    continue;
                }

                //== 값은 있는데 키만 빈 행은 조회가 불가능하므로 데이터 오류입니다.
                if (pending.KeyColumnIndex >= 0 &&
                    string.IsNullOrEmpty(TableValueParser.CellAt(row, pending.KeyColumnIndex).Trim()))
                {
                    if (skippedWithoutKey == 0)
                    {
                        firstSkippedRow = pending.SheetRowOffset + r;
                    }

                    skippedWithoutKey++;
                    continue;
                }

                object instance = Activator.CreateInstance(tableType);
                InjectLooseFields(pending, tableType, instance, row, report);
                InjectClusterFields(pending, tableType, instance, row, subTypeByField, report);
                datas.Add(instance);
            }

            if (skippedWithoutKey > 0)
            {
                Log.Warning($"[TableGen] '{tableType.Name}' 에서 키가 빈 행 {skippedWithoutKey}개를 건너뛰었습니다(첫 행: 시트 {firstSkippedRow}행).");
            }

            report.Flush(tableType.Name);

            asset.ApplyGeneratedDatas(datas);
            asset.RebuildCache();

            EditorUtility.SetDirty(asset);
            keyMarkers.Add(new KeyValuePair<string, string>(pending.AssetPath, ComputeKeyMarker(tableType, datas)));
            return true;
        }

        //== 넣은 행의 키 이름(행 순서)으로 지문을 만듭니다. String Table 동기화가 enum 순서 밀림을 알아채는 데 씁니다(MasterTableSyncMarker).
        private static string ComputeKeyMarker(Type tableType, IList datas)
        {
            PropertyInfo keyProperty = null;
            Type[] interfaces = tableType.GetInterfaces();
            for (int i = 0; i < interfaces.Length; i++)
            {
                if (interfaces[i].IsGenericType && interfaces[i].GetGenericTypeDefinition() == typeof(ITableData<>))
                {
                    keyProperty = interfaces[i].GetProperty("Key");
                    break;
                }
            }

            List<string> keys = new List<string>(datas.Count);
            for (int i = 0; i < datas.Count; i++)
            {
                object key = keyProperty != null && datas[i] != null ? keyProperty.GetValue(datas[i]) : null;
                keys.Add(key != null ? key.ToString() : string.Empty);
            }

            return MasterTableSyncMarker.ComputeKeysMarker(keys);
        }

        //== 키 지문을 테이블 에셋 임포터의 userData 에 씁니다. .meta 에만 남아 런타임 데이터 구조는 바뀌지 않으며, 다른 도구가 쓴 userData 는 보존합니다.
        private static void WriteKeyMarkers(List<KeyValuePair<string, string>> keyMarkers)
        {
            for (int i = 0; i < keyMarkers.Count; i++)
            {
                AssetImporter importer = AssetImporter.GetAtPath(keyMarkers[i].Key);
                if (importer == null)
                {
                    continue;
                }

                string userData = MasterTableSyncMarker.ReplaceKeysMarker(importer.userData, keyMarkers[i].Value);
                if (userData != importer.userData)
                {
                    importer.userData = userData;
                    AssetDatabase.WriteImportSettingsIfDirty(keyMarkers[i].Key);
                }
            }
        }

        //== 서브 클래스 타입은 행마다 찾을 필요가 없어 미리 한 번만 찾아 둡니다.
        private static Dictionary<string, Type> CollectSubTypes(PendingTable pending)
        {
            Dictionary<string, Type> subTypeByField = new Dictionary<string, Type>(StringComparer.Ordinal);
            for (int ci = 0; ci < pending.Clusters.Count; ci++)
            {
                PendingCluster cluster = pending.Clusters[ci];
                Type subType = TableReflection.FindType(cluster.SubClassFullName);
                if (subType == null)
                {
                    Log.Error($"[TableGen] 서브 클래스를 찾지 못했습니다: {cluster.SubClassFullName}");
                    continue;
                }

                subTypeByField[cluster.FieldName] = subType;
            }

            return subTypeByField;
        }

        //== 값이 실제로 들어가는 컬럼 인덱스들입니다. 일반 필드와 클러스터 멤버를 모두 포함합니다.
        private static int[] CollectFieldColumns(PendingTable pending)
        {
            List<int> columns = new List<int>(pending.LooseFields.Count + pending.Clusters.Count);

            for (int i = 0; i < pending.LooseFields.Count; i++)
            {
                columns.Add(pending.LooseFields[i].ColumnIndex);
            }

            for (int ci = 0; ci < pending.Clusters.Count; ci++)
            {
                List<PendingClusterMember> members = pending.Clusters[ci].Members;
                for (int mi = 0; mi < members.Count; mi++)
                {
                    columns.Add(members[mi].ColumnIndex);
                }
            }

            return columns.ToArray();
        }

        private static bool HasAnyFieldValue(List<string> row, int[] fieldColumns)
        {
            if (row == null)
            {
                return false;
            }

            for (int i = 0; i < fieldColumns.Length; i++)
            {
                if (TableValueParser.CellAt(row, fieldColumns[i]).Trim().Length > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static void InjectLooseFields(
            PendingTable pending, Type tableType, object instance, List<string> row, TableParseReport report)
        {
            for (int i = 0; i < pending.LooseFields.Count; i++)
            {
                PendingField field = pending.LooseFields[i];
                FieldInfo fieldInfo = tableType.GetField(field.Name);
                if (fieldInfo == null)
                {
                    continue;
                }

                string cell = TableValueParser.CellAt(row, field.ColumnIndex);
                fieldInfo.SetValue(instance, TableValueParser.ParseCell(
                    cell, fieldInfo.FieldType, pending.ListSeparator, report, field.Name));
            }
        }

        private static void InjectClusterFields(
            PendingTable pending, Type tableType, object instance, List<string> row,
            Dictionary<string, Type> subTypeByField, TableParseReport report)
        {
            for (int ci = 0; ci < pending.Clusters.Count; ci++)
            {
                PendingCluster cluster = pending.Clusters[ci];
                if (!subTypeByField.TryGetValue(cluster.FieldName, out Type subType))
                {
                    continue;
                }

                FieldInfo tableFieldInfo = tableType.GetField(cluster.FieldName);
                if (tableFieldInfo == null)
                {
                    continue;
                }

                object value = cluster.IsList
                    ? BuildClusterList(cluster, subType, row, pending.ListSeparator, report)
                    : BuildClusterSingle(cluster, subType, row, pending.ListSeparator, report);
                tableFieldInfo.SetValue(instance, value);
            }
        }

        //== 하위 컬럼이 전부 비면 빈 인스턴스 대신 null 을 넣습니다. "보상 없음" 과 "보상 0개" 는 구분되어야 합니다.
        private static object BuildClusterSingle(
            PendingCluster cluster, Type subType, IReadOnlyList<string> row, string listSeparator, TableParseReport report)
        {
            object instance = Activator.CreateInstance(subType);
            bool hasAnyValue = false;

            for (int i = 0; i < cluster.Members.Count; i++)
            {
                PendingClusterMember member = cluster.Members[i];
                FieldInfo fieldInfo = subType.GetField(member.SubFieldName);
                if (fieldInfo == null)
                {
                    continue;
                }

                string cell = TableValueParser.CellAt(row, member.ColumnIndex);
                if (!string.IsNullOrEmpty(cell))
                {
                    hasAnyValue = true;
                }

                fieldInfo.SetValue(instance, TableValueParser.ParseCell(
                    cell, fieldInfo.FieldType, listSeparator, report, cluster.FieldName + member.SubFieldName));
            }

            return hasAnyValue ? instance : null;
        }

        //== 하위 컬럼들이 각각 "1^2^3" 처럼 나열된다는 전제로 같은 인덱스끼리 묶습니다.
        //== 개수가 다르면 가장 긴 쪽을 기준으로 하고 짧은 쪽은 빈 값으로 채웁니다.
        private static object BuildClusterList(
            PendingCluster cluster, Type subType, IReadOnlyList<string> row, string listSeparator, TableParseReport report)
        {
            IList result = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(subType));

            string separator = string.IsNullOrEmpty(listSeparator) ? DefaultListSeparator : listSeparator;
            string[] separators = new string[] { separator };
            string[][] partsByMember = new string[cluster.Members.Count][];
            int maxCount = 0;

            for (int i = 0; i < cluster.Members.Count; i++)
            {
                string cell = TableValueParser.CellAt(row, cluster.Members[i].ColumnIndex);
                partsByMember[i] = string.IsNullOrEmpty(cell)
                    ? Array.Empty<string>()
                    : cell.Split(separators, StringSplitOptions.None);

                if (partsByMember[i].Length > maxCount)
                {
                    maxCount = partsByMember[i].Length;
                }
            }

            for (int index = 0; index < maxCount; index++)
            {
                object instance = Activator.CreateInstance(subType);
                for (int mi = 0; mi < cluster.Members.Count; mi++)
                {
                    PendingClusterMember member = cluster.Members[mi];
                    FieldInfo fieldInfo = subType.GetField(member.SubFieldName);
                    if (fieldInfo == null)
                    {
                        continue;
                    }

                    string part = index < partsByMember[mi].Length ? partsByMember[mi][index] : string.Empty;
                    fieldInfo.SetValue(instance, TableValueParser.ParseCell(
                        part, fieldInfo.FieldType, listSeparator, report, cluster.FieldName + member.SubFieldName));
                }

                result.Add(instance);
            }

            return result;
        }

        private static void ReportInjectResult(int injected, int total)
        {
            if (injected == 0)
            {
                Log.Error($"[TableGen] 데이터를 하나도 주입하지 못했습니다(테이블 {total}개). 컴파일 오류를 고친 뒤 다시 생성하세요. 받아 둔 데이터는 지웠습니다.");
                return;
            }

            if (injected < total)
            {
                Log.Warning($"[TableGen] 데이터 주입 {injected} / {total}개 성공. 실패한 테이블은 위 로그를 확인하세요.");
                return;
            }

            Log.Info($"[TableGen] 데이터 주입 완료 ({injected}개 테이블).");
        }

        #endregion

        #region Private Helpers - 주입 예약

        //== delayCall 은 호출된 뒤 초기화되는 방식이라 자기 안에서 다시 등록하면 버전에 따라 유실됩니다.
        //== 끝날 때 직접 구독을 떼는 update 폴링을 씁니다.
        private static void ScheduleImport()
        {
            EditorApplication.update -= WaitForCompileThenImport;
            EditorApplication.update += WaitForCompileThenImport;
        }

        private static void WaitForCompileThenImport()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                return;
            }

            EditorApplication.update -= WaitForCompileThenImport;
            ImportPendingData();
        }

        [DidReloadScripts]
        private static void OnScriptsReloaded()
        {
            //== 도메인 리로드로 위 구독이 날아가므로 보류 파일이 남아 있으면 다시 예약합니다.
            if (File.Exists(_pendingPath))
            {
                ScheduleImport();
            }
        }

        #endregion
    }
}
