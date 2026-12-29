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
    public static partial class LocalizationTableSync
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

    }
}
