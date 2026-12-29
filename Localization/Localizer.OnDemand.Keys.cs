#if !COCOALIB_LOCALIZATION_PRELOAD
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine.AddressableAssets;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cocoa.Lib.Util;

using Conditional = System.Diagnostics.ConditionalAttribute;
using StringEntryResult = UnityEngine.Localization.Settings.LocalizedDatabase<UnityEngine.Localization.Tables.StringTable, UnityEngine.Localization.Tables.StringTableEntry>.TableEntryResult;

#if COCOALIB_UNITASK
using LocalizationTask = Cysharp.Threading.Tasks.UniTask;
using BoolTask = Cysharp.Threading.Tasks.UniTask<bool>;
using BoolSource = Cysharp.Threading.Tasks.UniTaskCompletionSource<bool>;
using StringTask = Cysharp.Threading.Tasks.UniTask<string>;
using CachedText = System.String;
#else
using LocalizationTask = System.Threading.Tasks.Task;
using BoolTask = System.Threading.Tasks.Task<bool>;
using BoolSource = System.Threading.Tasks.TaskCompletionSource<bool>;
using StringTask = System.Threading.Tasks.Task<string>;
using CachedText = System.Threading.Tasks.Task<string>;
#endif

namespace Cocoa.Lib.Localization
{
    public static partial class Localizer
    {
        #region Nested Types

        //== 캐시 항목 하나. IsMissing 이면 없는 키를 기억한 부정 캐시이며 Text 는 키 자체입니다. FormatAsync 는 이 경우 서식을 적용하지 않고 키를 돌려줍니다.
        private readonly struct CacheEntry
        {
            public readonly CachedText Text;
            public readonly bool IsMissing;

            public CacheEntry(CachedText text, bool isMissing)
            {
                Text = text;
                IsMissing = isMissing;
            }
        }

        //== 테이블 참조 + 항목 참조를 캐시 키 하나로 묶습니다. 문자열을 이어 붙이지 않아 조회마다 할당이 없습니다.
        //== Unity 참조 타입의 Equals/GetHashCode 구현에 기대지 않고, 참조 종류에 맞는 값(이름, GUID, 키 이름, 키 ID)만 직접 비교합니다.
        //== 같은 테이블을 이름과 GUID 로 따로 가리키면 캐시 칸이 둘이 될 뿐 결과는 같습니다.
        private readonly struct ReferenceKey : IEquatable<ReferenceKey>
        {
            public readonly string TableName;
            public readonly Guid TableGuid;
            public readonly string EntryName;
            public readonly long EntryId;
            public readonly bool IsTableGuid;
            public readonly bool IsEntryId;

            private ReferenceKey(string tableName, Guid tableGuid, bool isTableGuid, string entryName, long entryId, bool isEntryId)
            {
                TableName = tableName;
                TableGuid = tableGuid;
                IsTableGuid = isTableGuid;
                EntryName = entryName;
                EntryId = entryId;
                IsEntryId = isEntryId;
            }

            //== 비어 있는 참조면 false 입니다. 참조 종류에 맞는 속성만 읽습니다.
            public static bool TryCreate(TableReference table, TableEntryReference entry, out ReferenceKey key)
            {
                key = default;
                string tableName = null;
                Guid tableGuid = Guid.Empty;
                bool isTableGuid;
                switch (table.ReferenceType)
                {
                    case TableReference.Type.Name:
                        {
                            tableName = table.TableCollectionName;
                            if (string.IsNullOrEmpty(tableName))
                            {
                                return false;
                            }

                            isTableGuid = false;
                            break;
                        }
                    case TableReference.Type.Guid:
                        {
                            tableGuid = table.TableCollectionNameGuid;
                            isTableGuid = true;
                            break;
                        }
                    default:
                        {
                            return false;
                        }
                }

                switch (entry.ReferenceType)
                {
                    case TableEntryReference.Type.Name:
                        {
                            string entryName = entry.Key;
                            if (string.IsNullOrEmpty(entryName))
                            {
                                return false;
                            }

                            key = new ReferenceKey(tableName, tableGuid, isTableGuid, entryName, 0L, false);
                            return true;
                        }
                    case TableEntryReference.Type.Id:
                        {
                            key = new ReferenceKey(tableName, tableGuid, isTableGuid, null, entry.KeyId, true);
                            return true;
                        }
                    default:
                        {
                            return false;
                        }
                }
            }

            public bool Equals(ReferenceKey other)
            {
                return IsTableGuid == other.IsTableGuid
                    && IsEntryId == other.IsEntryId
                    && TableGuid == other.TableGuid
                    && EntryId == other.EntryId
                    && string.Equals(TableName, other.TableName, StringComparison.Ordinal)
                    && string.Equals(EntryName, other.EntryName, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is ReferenceKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = IsTableGuid ? TableGuid.GetHashCode() : (TableName != null ? TableName.GetHashCode() : 0);
                    hash = hash * 31 + (IsEntryId ? EntryId.GetHashCode() : (EntryName != null ? EntryName.GetHashCode() : 0));
                    return hash;
                }
            }

            //== 로그에만 씁니다.
            public override string ToString()
            {
                string table = IsTableGuid ? TableGuid.ToString() : TableName;
                string entry = IsEntryId ? "#" + EntryId : EntryName;
                return table + "/" + entry;
            }
        }

        #endregion
    }
}
#endif
