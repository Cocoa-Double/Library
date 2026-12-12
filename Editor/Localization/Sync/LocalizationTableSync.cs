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
    /// <summary>
    /// [LocalizationTable] 이 붙은 마스터 테이블(MasterTableSO)의 행을 Unity Localization 의 String Table Collection 으로 옮깁니다.
    /// </summary>
    /// <remarks>
    /// <para><b>쓰는 법</b></para>
    /// <para>
    /// 1) 구글 시트에 키 열 하나와 언어 코드 열을 둡니다. 예: Key | ko | en | ja | es_ES | zh_Hans. 열 이름의 '_' 는 '-' 로 읽습니다(es_ES → es-ES).
    /// 2) TableGenSettings 의 Localization Sheets 에 시트 이름과 컬렉션 이름을 적고 생성하면, 생성기가 행 클래스에 [LocalizationTable("컬렉션", KeyField = "키 열")] 을 붙입니다.
    /// 3) MasterTable 에셋이 다시 만들어질(임포트될) 때마다 자동으로 동기화됩니다. 손으로 돌리려면 메뉴 Cocoa/Lib/Localization/테이블 → String Table 동기화 (전체),
    /// MasterTable 에셋 인스펙터의 톱니 메뉴, Project 창의 Assets/Cocoa/Lib/String Table 동기화를 쓰세요.
    /// </para>
    /// <para><b>동기화 규칙</b></para>
    /// <list type="bullet">
    /// <item>언어 열은 필드 이름('_' → '-')이 프로젝트에 이미 있는 Locale 의 코드와 대소문자만 무시하고 같을 때만 씁니다. 별칭 변환(no → nb 등)은 하지 않으며 Locale 을 새로 만들지 않습니다.
    /// 특성의 Columns 로 쓸 필드를 직접 정할 수 있습니다. 두 필드가 같은 Locale 에 맞으면 오류를 남기고 앞의 것만 씁니다.</item>
    /// <item>키는 행의 Key.ToString() 입니다. 새 키는 추가하고, 있는 키는 키 ID 를 그대로 둔 채 값만 고칩니다. 지웠다 다시 만들지 않으므로 LocalizedString 의 연결(키 ID)이 유지됩니다.</item>
    /// <item>값이 같은 항목은 쓰지 않고, 바뀐 에셋만 저장합니다(SaveAssetIfDirty).</item>
    /// <item>빈 칸은 이미 항목이 있으면 빈 문자열로 바꾸고, 없으면 만들지 않습니다. Unity 는 빈 항목을 번역 없음으로 보고 대체 언어 설정을 따릅니다.</item>
    /// <item>시트에서 사라진 키는 RemoveMissingKeys(기본 true)면 컬렉션에서도 지웁니다. 같은 컬렉션을 쓰는 테이블이 여럿이면 모두 RemoveMissingKeys 일 때만, 그 키들의 합집합에 없는 키만 지웁니다.</item>
    /// </list>
    /// <para><b>데이터를 지키는 장치</b></para>
    /// <list type="bullet">
    /// <item>행을 읽지 못했거나 키가 비어 있는 행이 있으면 그 테이블은 아무것도 바꾸지 않습니다. 읽은 키가 하나도 없으면 삭제를 하지 않습니다.</item>
    /// <item>삭제가 max(5, 동기화 전 기존 키의 30%) 를 넘으면 자동 동기화에서는 삭제만 멈추고(추가·갱신은 함) 오류로 알리며, 메뉴 실행에서는 개수와 예시를 보여 주고 확인을 받습니다. 메뉴 실행의 삭제는 Undo 그룹 하나로 기록하고, 자동 동기화의 삭제는 지운 키를 로그로 남깁니다.</item>
    /// <item>키가 겹치면(한 테이블 안이든, 같은 컬렉션을 쓰는 테이블 사이든) 아무것도 바꾸지 않습니다.</item>
    /// <item>enum 키: 별칭(같은 값의 멤버가 둘 이상)이 있는 enum 은 거부합니다. 모든 키가 정의된 멤버여야 하고, Table Generator 가 남긴 키 지문(MasterTableSyncMarker)과 지금 읽은 키 이름이 다르면 멈춥니다.
    /// enum 을 다시 생성해 멤버 순서가 바뀌었는데 데이터를 아직 다시 넣지 않으면 .asset 의 숫자가 다른 이름으로 읽히는데, Enum.IsDefined 로는 이 밀림을 잡을 수 없기 때문입니다.</item>
    /// <item>스크립트 컴파일·에셋 갱신 중, 컴파일 오류가 있는 동안, 코드를 새로 쓴 뒤 스크립트 리로드를 기다리는 동안에는 미뤘다가 끝난 뒤 돌립니다. 미룬 목록과 대화형 여부는 SessionState 에 남겨 리로드 뒤에도 이어집니다.</item>
    /// <item>컬렉션이 없으면 메뉴 실행(대화형)일 때만 만들지 묻고, 자동 동기화에서는 경고하고 건너뜁니다.</item>
    /// </list>
    /// <para>Locale 순서를 시트 열 순서에 맞추는 기능은 Unity 내부 API(리플렉션)가 필요해 넣지 않았습니다.</para>
    /// </remarks>
    public static class LocalizationTableSync
    {
        #region Nested Types

        //== 테이블 타입 하나를 리플렉션으로 해석한 결과. 타입마다 한 번만 만들고 캐시합니다(대상이 아니면 null 을 캐시).
        private sealed class Resolved
        {
            public Type RowType;
            public Type KeyType;
            public PropertyInfo KeyProperty;
            public PropertyInfo DatasProperty;
            public LocalizationTableAttribute Attribute;

            //== enum 키일 때 정의된 값 집합과 별칭(같은 값의 멤버가 둘 이상) 여부.
            public HashSet<object> DefinedKeys;
            public bool HasEnumAlias;
        }

        //== 동기화할 테이블 에셋 하나(경로와 해석 결과). 에셋은 실제로 동기화할 때만 읽습니다.
        private struct TargetRef
        {
            public string Path;
            public Resolved Info;
        }

        //== 읽은 테이블 하나의 작업 데이터.
        private sealed class TableWork
        {
            public MasterTableBase Table;
            public string Path;
            public Resolved Info;
            public bool IsValid;
            public readonly List<string> Keys = new List<string>();
            public readonly List<object> Rows = new List<object>();
            public int Added;
            public int Updated;
            public int Unchanged;
        }

        //== 언어 열 하나. 행의 문자열 필드와 그 언어의 String Table.
        private sealed class Column
        {
            public FieldInfo Field;
            public StringTable Table;
        }

        #endregion

        #region Constants

        private const string LogTag = "[LocalizationTableSync]";
        private const string ProgressTitle = "String Table 동기화";
        private const string PendingKey = "Cocoa.Lib.Localization.TableSync.Pending";
        private const string PendingInteractiveKey = "Cocoa.Lib.Localization.TableSync.PendingInteractive";
        private const string DefaultCollectionFolder = "Assets/Localization/Tables";

        //== 삭제 안전 한도: max(MinDeleteLimit, 동기화 전 기존 키 수 × DeleteRatioLimit).
        private const int MinDeleteLimit = 5;
        private const float DeleteRatioLimit = 0.3f;
        private const int SampleCount = 20;
        private const int DeletedLogCount = 50;

        //== 리로드 대기 표시를 스스로 푸는 조건: 컴파일이 시작되지 않은 채 이만큼의 프레임과 시간이 지나면 코드가 바뀌지 않은 것으로 봅니다.
        private const int SettleFrames = 30;
        private const double SettleSeconds = 2.0;

        #endregion

        #region Static Fields

        private static readonly Dictionary<Type, Resolved> _resolveCache = new Dictionary<Type, Resolved>();

        //== 컴파일·갱신이 끝나기를 기다리는 테이블 에셋 GUID.
        private static readonly HashSet<string> _pending = new HashSet<string>(StringComparer.Ordinal);
        private static bool _isWaiting;
        private static bool _hasLoggedDeferred;
        private static bool _hasLoggedCompileFailed;
        private static bool _isSyncing;

        //== 리로드 대기 표시를 푸는 판단용. 도메인 리로드 때 함께 초기화됩니다.
        private static bool _compileRunning;
        private static int _settleFrames;
        private static double _settleStart;

        //== 같은 열 경고를 동기화마다 되풀이하지 않습니다.
        private static readonly HashSet<string> _warnedColumns = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Properties

        /// <summary>지금 동기화 중인지. 동기화가 저장한 에셋의 임포트가 다시 동기화를 부르지 않게 할 때 씁니다.</summary>
        public static bool IsSyncing
        {
            get { return _isSyncing; }
        }

        #endregion

        #region Public API

        /// <summary>
        /// 프로젝트의 동기화 대상 테이블을 모두 동기화합니다. 에디터가 바쁘면 끝난 뒤로 미루며, 대화형 여부도 함께 기억합니다.
        /// </summary>
        /// <param name="interactive">true 면 컬렉션 만들기와 큰 삭제를 묻고 모든 테이블의 결과를 로그로 남깁니다. false 면 묻지 않고 바뀐 테이블만 남깁니다.</param>
        public static void SyncAll(bool interactive = true)
        {
            List<TargetRef> targets = FindTargets();
            if (targets.Count == 0)
            {
                Log.Info($"{LogTag} [LocalizationTable] 이 붙은 마스터 테이블이 없습니다.");
                return;
            }

            List<string> paths = new List<string>(targets.Count);
            for (int i = 0; i < targets.Count; i++)
            {
                paths.Add(targets[i].Path);
            }

            RunOrDefer(paths, interactive);
        }

        /// <summary>
        /// 테이블 하나를 동기화합니다(같은 컬렉션을 쓰는 다른 테이블도 함께 읽습니다). 에디터가 바쁘면 끝난 뒤로 미루고 false 를 돌려줍니다.
        /// </summary>
        public static bool Sync(MasterTableBase table, bool interactive)
        {
            if (table == null)
            {
                return false;
            }

            string path = AssetDatabase.GetAssetPath(table);
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            List<string> paths = new List<string>(1) { path };
            return RunOrDefer(paths, interactive) > 0;
        }

        /// <summary>이 테이블이 동기화 대상(행 클래스에 [LocalizationTable])인지.</summary>
        public static bool IsSyncTarget(MasterTableBase table)
        {
            return table != null && Resolve(table.GetType()) != null;
        }

        /// <summary>이 테이블 타입이 동기화 대상인지. 에셋을 읽지 않고 판단할 때 씁니다.</summary>
        public static bool IsSyncTargetType(Type tableType)
        {
            return Resolve(tableType) != null;
        }

        #endregion

        #region Internal API - Deferred

        //== 에셋 GUID 묶음을 미뤄 둡니다. 저장(SessionState)은 묶음마다 한 번만 합니다.
        internal static void EnqueueGuids(List<string> guids, bool interactive)
        {
            bool added = false;
            for (int i = 0; i < guids.Count; i++)
            {
                if (!string.IsNullOrEmpty(guids[i]) && _pending.Add(guids[i]))
                {
                    added = true;
                }
            }

            if (interactive)
            {
                SessionState.SetBool(PendingInteractiveKey, true);
            }

            if (added)
            {
                SavePending();
            }

            if (_pending.Count > 0)
            {
                ScheduleFlush();
            }
        }

        //== 스크립트가 바뀌어 리로드를 기다려야 함을 표시합니다(임포트된 .cs 가 있을 때 후처리기가 부름).
        internal static void MarkAwaitReload()
        {
            SessionState.SetBool(MasterTableSyncMarker.AwaitReloadSessionKey, true);
            _settleFrames = 0;
        }

        #endregion

        #region Private Helpers - Deferred

        //== 도메인이 다시 로드됐다는 것은 스크립트가 새로 컴파일·로드됐다는 뜻이므로 리로드 대기 표시를 풉니다(afterAssemblyReload 에서도 한 번 더).
        //== 컴파일 시작·끝을 구독해 리로드 없이 끝나는 경우도 판단하고, 미뤄 둔 목록을 이어서 돌립니다.
        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            SessionState.SetBool(MasterTableSyncMarker.AwaitReloadSessionKey, false);
            AssemblyReloadEvents.afterAssemblyReload -= OnAfterAssemblyReload;
            AssemblyReloadEvents.afterAssemblyReload += OnAfterAssemblyReload;
            CompilationPipeline.compilationStarted -= OnCompilationStarted;
            CompilationPipeline.compilationStarted += OnCompilationStarted;
            CompilationPipeline.compilationFinished -= OnCompilationFinished;
            CompilationPipeline.compilationFinished += OnCompilationFinished;

            string saved = SessionState.GetString(PendingKey, string.Empty);
            if (string.IsNullOrEmpty(saved))
            {
                return;
            }

            string[] guids = saved.Split(';');
            for (int i = 0; i < guids.Length; i++)
            {
                if (!string.IsNullOrEmpty(guids[i]))
                {
                    _pending.Add(guids[i]);
                }
            }

            if (_pending.Count > 0)
            {
                ScheduleFlush();
            }
        }

        private static void OnAfterAssemblyReload()
        {
            SessionState.SetBool(MasterTableSyncMarker.AwaitReloadSessionKey, false);
        }

        private static void OnCompilationStarted(object context)
        {
            _compileRunning = true;
            _settleFrames = 0;
        }

        //== 컴파일이 끝났는데 어셈블리가 같아 리로드가 없을 수도 있으므로, 끝난 시점부터 다시 기다림을 셉니다(리로드가 오면 그쪽에서 풉니다).
        private static void OnCompilationFinished(object context)
        {
            _compileRunning = false;
            _settleFrames = 0;
        }

        private static void ScheduleFlush()
        {
            if (_isWaiting)
            {
                return;
            }

            _isWaiting = true;
            EditorApplication.update += FlushWhenReady;
        }

        //== 컴파일·갱신이 끝났고, 컴파일 오류가 없고, 리로드 대기가 풀린 첫 프레임에 미뤄 둔 테이블을 동기화합니다.
        private static void FlushWhenReady()
        {
            if (!CanSyncNow(true))
            {
                return;
            }

            EditorApplication.update -= FlushWhenReady;
            _isWaiting = false;
            _hasLoggedDeferred = false;
            _hasLoggedCompileFailed = false;

            List<string> paths = new List<string>(_pending.Count);
            foreach (string guid in _pending)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.IsNullOrEmpty(path))
                {
                    paths.Add(path);
                }
            }

            bool interactive = SessionState.GetBool(PendingInteractiveKey, false);
            _pending.Clear();
            SavePending();
            SessionState.EraseBool(PendingInteractiveKey);

            if (paths.Count > 0)
            {
                SyncPaths(paths, interactive);
            }
        }

        //== 지금 동기화해도 되는지. 안 되면 이유를 한 번만 알립니다. fromFlush 면 리로드 대기 표시를 스스로 풀지 판단합니다.
        private static bool CanSyncNow(bool fromFlush)
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                _settleFrames = 0;
                LogDeferredOnce();
                return false;
            }

            if (EditorUtility.scriptCompilationFailed)
            {
                if (!_hasLoggedCompileFailed)
                {
                    _hasLoggedCompileFailed = true;
                    Log.Warning($"{LogTag} 스크립트 컴파일 오류가 있어 String Table 동기화를 미룹니다. 오류를 고치면 이어서 합니다.", LogColor.Yellow);
                }

                return false;
            }

            if (SessionState.GetBool(MasterTableSyncMarker.AwaitReloadSessionKey, false))
            {
                if (!fromFlush || !TrySettleAwaitReload())
                {
                    LogDeferredOnce();
                    return false;
                }
            }

            return true;
        }

        //== 리로드 대기 표시가 영영 남지 않게 합니다. 컴파일이 진행 중이 아니고(시작 이벤트가 없었거나 끝남) 일정 프레임과 시간이 지나면,
        //== 코드가 실제로는 바뀌지 않아 리로드가 오지 않는 경우로 보고 표시를 풉니다. 리로드가 오면 Initialize 가 먼저 풉니다.
        private static bool TrySettleAwaitReload()
        {
            if (_compileRunning)
            {
                _settleFrames = 0;
                return false;
            }

            double now = EditorApplication.timeSinceStartup;
            if (_settleFrames == 0)
            {
                _settleStart = now;
            }

            _settleFrames++;
            if (_settleFrames < SettleFrames || now - _settleStart < SettleSeconds)
            {
                return false;
            }

            _settleFrames = 0;
            SessionState.SetBool(MasterTableSyncMarker.AwaitReloadSessionKey, false);
            return true;
        }

        private static void LogDeferredOnce()
        {
            if (!_hasLoggedDeferred)
            {
                _hasLoggedDeferred = true;
                Log.Info($"{LogTag} 컴파일/에셋 갱신/스크립트 리로드가 끝나면 String Table 동기화를 이어서 합니다.");
            }
        }

        //== 바로 돌릴 수 있으면 돌리고, 아니면 미룹니다. 미룰 때 대화형 여부도 함께 남깁니다.
        private static int RunOrDefer(List<string> paths, bool interactive)
        {
            if (!CanSyncNow(false))
            {
                List<string> guids = new List<string>(paths.Count);
                for (int i = 0; i < paths.Count; i++)
                {
                    guids.Add(AssetDatabase.AssetPathToGUID(paths[i]));
                }

                EnqueueGuids(guids, interactive);
                return 0;
            }

            return SyncPaths(paths, interactive);
        }

        private static void SavePending()
        {
            if (_pending.Count == 0)
            {
                SessionState.EraseString(PendingKey);
                return;
            }

            SessionState.SetString(PendingKey, string.Join(";", _pending));
        }

        #endregion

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
                        Log.Error($"{LogTag} '{group.Key}' 동기화 중 예외 발생: {e}", LogColor.Red);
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
                    Log.Warning($"{LogTag} '{collectionName}' String Table Collection 이 없어 동기화를 건너뜁니다. 메뉴에서 동기화하면 만들 수 있습니다.", LogColor.Yellow);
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
                Log.Error($"{LogTag} '{collectionName}' 를 쓰는 테이블들 사이에 같은 키가 있어 이 컬렉션의 동기화를 멈춥니다: {Join(crossDuplicates)}", LogColor.Red);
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
                    Log.Warning($"{LogTag} '{work.Table.name}' 에 프로젝트 Locale 과 맞는 언어 열이 없습니다. 열 이름을 Locale 코드(ko, en, es_ES)로 적으세요.", LogColor.Yellow);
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
                    Log.Warning($"{LogTag} '{collectionName}' 를 쓰는 테이블 중 읽지 못한 것이 있어 키 삭제를 건너뜁니다.", LogColor.Yellow);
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
                    Log.Warning($"{LogTag} '{collection.TableCollectionName}' 에 넣을 키가 하나도 없어 삭제를 건너뜁니다(빈 테이블이거나 읽기 실패로 보입니다).", LogColor.Yellow);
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
                    Log.Error($"{LogTag} '{collection.TableCollectionName}' 에서 지울 키가 {missing.Count}개로 안전 한도({limit})를 넘어 삭제를 멈춥니다(추가·갱신은 반영함). 의도한 것이면 메뉴에서 동기화해 확인하세요: {sample}", LogColor.Red);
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
                Log.Error($"{LogTag} '{tableName}' 의 데이터를 읽지 못해 동기화를 멈춥니다.", LogColor.Red);
                return false;
            }

            if (info.HasEnumAlias)
            {
                Log.Error($"{LogTag} '{tableName}' 의 키 enum {info.KeyType.Name} 에 같은 값을 가진 멤버(별칭)가 있어 키 이름이 하나로 정해지지 않습니다. 동기화하지 않습니다.", LogColor.Red);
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
                Log.Error($"{LogTag} '{tableName}' 에 키가 빈 행이 {emptyKeys}개 있어 동기화를 멈춥니다.", LogColor.Red);
                return false;
            }

            if (undefined.Count > 0)
            {
                Log.Error($"{LogTag} '{tableName}' 의 키 중 enum {info.KeyType.Name} 에 정의되지 않은 값이 있어 동기화를 멈춥니다(컴파일된 enum 이 데이터보다 오래됨). 컴파일이 끝난 뒤 다시 동기화하세요: {Join(undefined)}", LogColor.Red);
                return false;
            }

            if (duplicates.Count > 0)
            {
                Log.Error($"{LogTag} '{tableName}' 에 같은 키가 여러 행에 있어 동기화를 멈춥니다: {Join(duplicates)}", LogColor.Red);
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

            Log.Error($"{LogTag} {message}", LogColor.Red);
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
                    Log.Error($"{LogTag} '{work.Table.name}' 의 '{firstField}' 와 '{field.Name}' 가 같은 Locale '{locale.Identifier.Code}' 에 맞습니다. '{firstField}' 만 씁니다.", LogColor.Red);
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
                Log.Warning($"{LogTag} '{work.Table.name}': {message}", LogColor.Yellow);
            }
        }

        #endregion

        #region Private Helpers - Targets

        //== 프로젝트의 동기화 대상 테이블. 에셋을 읽지 않고 메인 타입만 보고 고릅니다.
        private static List<TargetRef> FindTargets()
        {
            List<TargetRef> targets = new List<TargetRef>();
            string[] guids = AssetDatabase.FindAssets("t:MasterTableBase");
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                Resolved info = Resolve(AssetDatabase.GetMainAssetTypeAtPath(path));
                if (info != null)
                {
                    targets.Add(new TargetRef { Path = path, Info = info });
                }
            }

            return targets;
        }

        //== 요청한 테이블이 쓰는 컬렉션마다, 그 컬렉션을 쓰는 프로젝트의 모든 대상 테이블을 묶습니다. 삭제를 키 합집합으로 판단하기 위해서입니다.
        private static Dictionary<string, List<TargetRef>> GroupByCollection(List<string> requestedPaths)
        {
            HashSet<string> collectionNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < requestedPaths.Count; i++)
            {
                Resolved info = Resolve(AssetDatabase.GetMainAssetTypeAtPath(requestedPaths[i]));
                if (info == null)
                {
                    Log.Warning($"{LogTag} '{requestedPaths[i]}' 는 [LocalizationTable] 이 붙은 마스터 테이블이 아닙니다.", LogColor.Yellow);
                    continue;
                }

                if (string.IsNullOrEmpty(info.Attribute.CollectionName))
                {
                    Log.Error($"{LogTag} '{info.RowType.Name}' 의 [LocalizationTable] 에 컬렉션 이름이 비어 있습니다.", LogColor.Red);
                    continue;
                }

                collectionNames.Add(info.Attribute.CollectionName);
            }

            Dictionary<string, List<TargetRef>> groups = new Dictionary<string, List<TargetRef>>(StringComparer.Ordinal);
            if (collectionNames.Count == 0)
            {
                return groups;
            }

            List<TargetRef> all = FindTargets();
            for (int i = 0; i < all.Count; i++)
            {
                string name = all[i].Info.Attribute.CollectionName;
                if (name == null || !collectionNames.Contains(name))
                {
                    continue;
                }

                List<TargetRef> list;
                if (!groups.TryGetValue(name, out list))
                {
                    list = new List<TargetRef>();
                    groups.Add(name, list);
                }

                list.Add(all[i]);
            }

            return groups;
        }

        //== 테이블 타입의 상속 사슬에서 MasterTableSO<TKey, T> 를 찾아 행 타입과 키 타입을 얻고, 행 타입의 [LocalizationTable] 을 읽습니다.
        //== 결과는 대상이 아닌 경우(null)까지 타입별로 캐시합니다. 도메인 리로드 때 함께 비워집니다.
        private static Resolved Resolve(Type tableType)
        {
            if (tableType == null)
            {
                return null;
            }

            Resolved cached;
            if (_resolveCache.TryGetValue(tableType, out cached))
            {
                return cached;
            }

            Resolved resolved = ResolveUncached(tableType);
            _resolveCache[tableType] = resolved;
            return resolved;
        }

        private static Resolved ResolveUncached(Type tableType)
        {
            if (!typeof(MasterTableBase).IsAssignableFrom(tableType))
            {
                return null;
            }

            Type type = tableType;
            while (type != null && !(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(MasterTableSO<,>)))
            {
                type = type.BaseType;
            }

            if (type == null)
            {
                return null;
            }

            Type[] arguments = type.GetGenericArguments();
            LocalizationTableAttribute attribute = arguments[1].GetCustomAttribute<LocalizationTableAttribute>(false);
            if (attribute == null)
            {
                return null;
            }

            Resolved resolved = new Resolved
            {
                RowType = arguments[1],
                KeyType = arguments[0],
                KeyProperty = typeof(ITableData<>).MakeGenericType(arguments[0]).GetProperty("Key"),
                DatasProperty = type.GetProperty("Datas", BindingFlags.Public | BindingFlags.Instance),
                Attribute = attribute
            };

            if (resolved.KeyProperty == null || resolved.DatasProperty == null)
            {
                return null;
            }

            //== enum 키: 정의된 값 집합을 한 번만 만들고, 이름 수와 값 수가 다르면 별칭이 있는 것으로 봅니다.
            if (resolved.KeyType.IsEnum)
            {
                Array values = Enum.GetValues(resolved.KeyType);
                resolved.DefinedKeys = new HashSet<object>();
                for (int i = 0; i < values.Length; i++)
                {
                    resolved.DefinedKeys.Add(values.GetValue(i));
                }

                resolved.HasEnumAlias = resolved.DefinedKeys.Count != Enum.GetNames(resolved.KeyType).Length;
            }

            return resolved;
        }

        #endregion

        #region Private Helpers - Collection

        //== 동기화 한 번에 컬렉션 이름 → 컬렉션 표를 한 번만 만듭니다.
        private static Dictionary<string, StringTableCollection> BuildCollectionMap()
        {
            Dictionary<string, StringTableCollection> map = new Dictionary<string, StringTableCollection>(StringComparer.Ordinal);
            foreach (StringTableCollection collection in LocalizationEditorSettings.GetStringTableCollections())
            {
                if (collection != null && !string.IsNullOrEmpty(collection.TableCollectionName) && !map.ContainsKey(collection.TableCollectionName))
                {
                    map.Add(collection.TableCollectionName, collection);
                }
            }

            return map;
        }

        //== 프로젝트의 모든 Locale 로 컬렉션을 만들지 묻고 만듭니다. 위치는 기존 컬렉션 옆, 없으면 Assets/Localization/Tables 입니다.
        private static StringTableCollection CreateCollection(string collectionName)
        {
            EditorUtility.ClearProgressBar();
            string folder = FindCollectionFolder(collectionName);
            if (!EditorUtility.DisplayDialog("String Table Collection 만들기",
                    $"'{collectionName}' String Table Collection 이 없습니다.\n프로젝트의 모든 Locale 로 새로 만들까요?\n\n위치: {folder}",
                    "만들기", "건너뛰기"))
            {
                return null;
            }

            EnsureFolder(folder);
            return LocalizationEditorSettings.CreateStringTableCollection(collectionName, folder);
        }

        //== 기존 컬렉션이 자기 이름의 폴더에 있으면(UI/UI.asset) 같은 방식으로 형제 폴더를, 아니면 같은 폴더를 씁니다.
        private static string FindCollectionFolder(string collectionName)
        {
            foreach (StringTableCollection collection in LocalizationEditorSettings.GetStringTableCollections())
            {
                string path = collection != null ? AssetDatabase.GetAssetPath(collection) : null;
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                string folder = Path.GetDirectoryName(path).Replace('\\', '/');
                if (string.Equals(Path.GetFileName(folder), collection.TableCollectionName, StringComparison.Ordinal))
                {
                    return Path.GetDirectoryName(folder).Replace('\\', '/') + "/" + collectionName;
                }

                return folder;
            }

            return DefaultCollectionFolder;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            string[] parts = folder.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }

                current = next;
            }
        }

        private static string Join(List<string> values)
        {
            return Join(values, SampleCount);
        }

        private static string Join(List<string> values, int limit)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < values.Count && i < limit; i++)
            {
                if (i > 0)
                {
                    builder.Append(", ");
                }

                builder.Append(values[i]);
            }

            if (values.Count > limit)
            {
                builder.Append(" 외 ").Append(values.Count - limit).Append(" 개");
            }

            return builder.ToString();
        }

        #endregion
    }
}
