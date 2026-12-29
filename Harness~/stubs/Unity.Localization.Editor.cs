// com.unity.localization Editor 어셈블리 시그니처 스텁. 하네스 컴파일 전용 — 동작 없음.
// 실제 Editor 어셈블리는 Addressables Editor·QuickSearch 등 하네스에 없는 의존이 많아 CocoaLib 이 쓰는 표면만 실제 시그니처대로 옮겼다(1.5.x 기준).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Tables;

namespace UnityEditor.Localization
{
    public abstract class LocalizationTableCollection : ScriptableObject
    {
        public virtual string TableCollectionName { get; set; }
        public TableReference TableCollectionNameReference => default;
        public virtual SharedTableData SharedData { get => null; internal set { } }
        public virtual LocalizationTable GetTable(LocaleIdentifier localeIdentifier) => null;
        public virtual bool ContainsTable(LocaleIdentifier localeIdentifier) => false;
        public virtual void RemoveEntry(TableEntryReference entryReference) { }
    }

    public class StringTableCollection : LocalizationTableCollection
    {
        public virtual ReadOnlyCollection<StringTable> StringTables => new ReadOnlyCollection<StringTable>(new List<StringTable>());
    }

    public class AssetTableCollection : LocalizationTableCollection
    {
        public virtual ReadOnlyCollection<AssetTable> AssetTables => new ReadOnlyCollection<AssetTable>(new List<AssetTable>());
    }

    public class LocalizationEditorEvents
    {
        public event EventHandler<LocalizationTableCollection> CollectionModified { add { } remove { } }
        public virtual void RaiseCollectionModified(object sender, LocalizationTableCollection collection) { }
        public virtual void RaiseTableEntryModified(SharedTableData.SharedTableEntry tableEntry) { }
    }

    public class LocalizationEditorSettings
    {
        public static LocalizationEditorEvents EditorEvents { get; internal set; } = new LocalizationEditorEvents();
        public static ReadOnlyCollection<Locale> GetLocales() => new ReadOnlyCollection<Locale>(new List<Locale>());
        public static ReadOnlyCollection<StringTableCollection> GetStringTableCollections() => new ReadOnlyCollection<StringTableCollection>(new List<StringTableCollection>());
        public static ReadOnlyCollection<AssetTableCollection> GetAssetTableCollections() => new ReadOnlyCollection<AssetTableCollection>(new List<AssetTableCollection>());
        public static StringTableCollection GetStringTableCollection(TableReference tableNameOrGuid) => null;
        public static StringTableCollection CreateStringTableCollection(string tableName, string assetDirectory) => null;
        public static StringTableCollection CreateStringTableCollection(string tableName, string assetDirectory, IList<Locale> selectedLocales) => null;
        public static void AddLocale(Locale locale, bool createUndo = false) { }
    }
}
