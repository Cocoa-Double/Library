using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.MasterTable
{
    using FieldMeta = TableHeaderParser.FieldMeta;

    /// <summary>
    /// 시트 다운로드부터 코드 생성, 컴파일 대기, 데이터 주입까지 엮는 실행기입니다.
    /// </summary>
    /// <remarks>
    /// 생성한 클래스에 데이터를 넣으려면 그 클래스가 컴파일되어 있어야 하는데 같은 프레임에는 불가능합니다.
    /// 그래서 코드 생성 단계에서 데이터를 파일로 보류해 두고, 컴파일이 끝난 뒤 다시 읽어 주입하는 2패스 구조입니다.
    /// 앞 단계는 enum 합치기와 서브 클래스 재사용 판정 때문에 시트 전체를 먼저 봐야 해서
    /// 다운로드, 헤더 분석, enum, 서브 클래스, Table/MasterTable, 보류 저장 순으로 다시 나뉩니다.
    /// </remarks>
    public static partial class TableGenerator
    {
        #region Nested Types - 보류 데이터

        //== 컴파일 경계를 넘겨야 해서 JsonUtility 로 직렬화됩니다. 중첩 제네릭을 못 다루는 제약에 맞춰 전부 평평한 클래스입니다.

        [Serializable]
        private sealed class PendingBatch
        {
            public List<PendingTable> Tables = new List<PendingTable>();
        }

        [Serializable]
        private sealed class PendingTable
        {
            public string TableTypeName;
            public string MasterTypeName;
            public string AssetPath;
            public string ListSeparator;

            //== 키 컬럼의 0-based 인덱스. 키를 정하지 못했으면 -1 입니다.
            public int KeyColumnIndex = -1;

            //== Rows[0] 이 시트에서 몇 번째 행인지(1부터). 경고에 시트 행 번호를 적기 위한 값입니다.
            public int SheetRowOffset;

            public List<PendingField> LooseFields = new List<PendingField>();
            public List<PendingCluster> Clusters = new List<PendingCluster>();
            public List<PendingRow> Rows = new List<PendingRow>();
        }

        [Serializable]
        private sealed class PendingField
        {
            public int ColumnIndex;
            public string Name;
        }

        [Serializable]
        private sealed class PendingCluster
        {
            public string FieldName;
            public string SubClassFullName;
            public bool IsList;
            public List<PendingClusterMember> Members = new List<PendingClusterMember>();
        }

        [Serializable]
        private sealed class PendingClusterMember
        {
            public int ColumnIndex;
            public string SubFieldName;
        }

        //== JsonUtility 가 List<List<string>> 을 직렬화하지 못해 행마다 래퍼를 씌웁니다.
        [Serializable]
        private sealed class PendingRow
        {
            public List<string> Cells = new List<string>();
        }

        #endregion

        #region Nested Types - 파이프라인 작업 데이터

        //== 다운로드한 원본과 헤더 분석 결과를 시트당 하나씩 들고 다닙니다.
        private sealed class SheetData
        {
            public string SheetName;
            public List<List<string>> Rows;
            public List<FieldMeta> AllFields;
            public TableClusterMap.AnalyzeResult ClusterAnalysis;
            public FieldMeta KeyField;
        }

        //== enum 이름별로 값을 모으는 통입니다. 번호가 순서에 달려 있어 등장 순서 목록과 중복 판정 집합을 함께 둡니다.
        private sealed class EnumBucket
        {
            public string TypeName;
            public HashSet<string> Seen = new HashSet<string>(StringComparer.Ordinal);
            public List<string> OrderedValues = new List<string>();

            public void Add(string value)
            {
                if (Seen.Add(value))
                {
                    OrderedValues.Add(value);
                }
            }
        }

        #endregion

        #region Constants

        private const string ClustersSubfolder = "Clusters";
        private const string DefaultListSeparator = "^";

        #endregion

        #region Static Fields

        //== Temp 는 에디터를 껐다 켜면 비워지므로 컴파일 중에만 살아 있어야 하는 파일에 적당합니다.
        private static readonly string _pendingPath = Path.Combine("Temp", "CocoaTableGen_pending.json");

        private static readonly char[] _controlChars = { '\r', '\n', '\t' };

        #endregion

        #region Public API - 코드 생성

        /// <summary>시트를 순차로 받아 코드를 생성하고, 데이터는 보류 저장한 뒤 임포트를 예약합니다.</summary>
        public static void GenerateSheets(TableGenSettings settings, List<string> sheetNames, Action onComplete = null)
        {
            if (settings == null)
            {
                Log.Error("[TableGen] 설정(TableGenSettings)이 없습니다.");
                InvokeSafe(onComplete);
                return;
            }

            if (sheetNames == null || sheetNames.Count == 0)
            {
                Log.Warning("[TableGen] 생성할 시트가 없습니다.");
                InvokeSafe(onComplete);
                return;
            }

            List<SheetData> downloaded = new List<SheetData>();
            int index = 0;

            //== 동시에 던지면 API 쿼터에 걸리고 실패한 시트를 특정하기도 어려워 하나씩 받습니다.
            Action downloadNext = null;
            downloadNext = () =>
            {
                if (index >= sheetNames.Count)
                {
                    FinishPipeline(settings, downloaded);
                    InvokeSafe(onComplete);
                    return;
                }

                string sheetName = sheetNames[index];
                index++;

                if (string.IsNullOrEmpty(sheetName))
                {
                    downloadNext();
                    return;
                }

                TableSheetDownloader.DownloadAsync(settings.SpreadsheetId, sheetName, settings.ApiKey, result =>
                {
                    if (!result.Success)
                    {
                        Log.Error($"[TableGen] '{sheetName}' 다운로드 실패: {result.Error}");
                    }
                    else
                    {
                        BackupCsv(settings, sheetName, result.Rows);
                        downloaded.Add(new SheetData { SheetName = sheetName, Rows = result.Rows });
                    }

                    downloadNext();
                });
            };

            downloadNext();
        }

        #endregion

        #region Public API - 데이터 주입

        /// <summary>보류 데이터를 읽어 .asset 에 주입합니다. 컴파일 후 자동으로 불리며 직접 불러도 됩니다.</summary>
        public static void ImportPendingData()
        {
            if (!File.Exists(_pendingPath))
            {
                return;
            }

            PendingBatch batch;
            try
            {
                batch = JsonUtility.FromJson<PendingBatch>(File.ReadAllText(_pendingPath));
            }
            catch (Exception e)
            {
                Log.Error($"[TableGen] 보류 데이터를 읽지 못했습니다: {e.Message}");
                ClearPending();
                return;
            }

            if (batch == null || batch.Tables == null)
            {
                ClearPending();
                return;
            }

            int injected = 0;
            List<KeyValuePair<string, string>> keyMarkers = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < batch.Tables.Count; i++)
            {
                if (InjectOneTable(batch.Tables[i], keyMarkers))
                {
                    injected++;
                }
            }

            AssetDatabase.SaveAssets();
            WriteKeyMarkers(keyMarkers);

            //== 성공이든 실패든 보류 데이터는 지웁니다. 남기면 리로드마다 같은 실패를 반복하고,
            //== 원인은 대개 생성된 코드의 컴파일 오류라 고친 뒤 다시 생성하는 것이 정상 절차입니다.
            ClearPending();
            ReportInjectResult(injected, batch.Tables.Count);
        }

        #endregion

        #region Private Helpers - 그 외

        private static void InvokeSafe(Action action)
        {
            if (action != null)
            {
                action();
            }
        }

        #endregion
    }
}
