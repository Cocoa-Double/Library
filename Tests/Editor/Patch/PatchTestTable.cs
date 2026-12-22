using System;

using Cocoa.Lib.MasterTable;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>MasterTablePatchHandlerTests 의 행 타입입니다.</summary>
    [Serializable]
    public sealed class PatchTestRow : ITableData<int>
    {
        public int id;
        public string name;

        public int Key
        {
            get { return id; }
        }
    }

    /// <summary>MasterTablePatchHandlerTests 의 테이블입니다. ScriptableObject.CreateInstance 가 스크립트를 찾도록 파일 이름과 클래스 이름이 같습니다.</summary>
    public sealed class PatchTestTable : MasterTableSO<int, PatchTestRow>
    {
    }
}
