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
                    Log.Warning($"{LogTag} '{requestedPaths[i]}' 는 [LocalizationTable] 이 붙은 마스터 테이블이 아닙니다.");
                    continue;
                }

                if (string.IsNullOrEmpty(info.Attribute.CollectionName))
                {
                    Log.Error($"{LogTag} '{info.RowType.Name}' 의 [LocalizationTable] 에 컬렉션 이름이 비어 있습니다.");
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

            EditorAssetPaths.EnsureFolder(folder);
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
