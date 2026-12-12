using System;

namespace Cocoa.Lib.MasterTable
{
    /// <summary>
    /// 마스터 테이블의 행 클래스에 붙여, 그 테이블을 Unity Localization 의 String Table Collection 과 동기화하도록 표시합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 시트 열은 키 하나와 언어 코드 열들로 둡니다. 예: Key | ko | en | ja | es_ES | zh_Hans.
    /// 에디터 도구(CocoaLib.Localization.Editor 의 LocalizationTableSync)가 언어 코드 열을 프로젝트의 Locale 과 맞춰 컬렉션의 항목을 추가·갱신·삭제합니다.
    /// 필드 이름의 '_' 는 '-' 로 바꿔 읽으므로 es_ES 는 es-ES 입니다.
    /// </para>
    /// <para>
    /// 이 특성은 Localization 패키지에 의존하지 않는 코어 어셈블리에 있습니다. Table Generator 가 만든 코드는 패키지를 설치하지 않은 프로젝트에서도 컴파일되어야 하기 때문입니다.
    /// 보통 직접 붙이지 않고 TableGenSettings 의 Localization Sheets 에 시트를 적으면 생성기가 붙여 줍니다.
    /// </para>
    /// </remarks>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class LocalizationTableAttribute : Attribute
    {
        #region Fields

        private readonly string _collectionName;

        #endregion

        #region Properties

        /// <summary>동기화할 String Table Collection 의 이름.</summary>
        public string CollectionName
        {
            get { return _collectionName; }
        }

        /// <summary>
        /// 시트에서 사라진 키를 컬렉션에서도 지울지. 기본값은 true 입니다.
        /// </summary>
        /// <remarks>다른 곳에서 컬렉션에 직접 키를 더해 함께 쓰는 경우에만 끄세요. 켜 두면 시트가 컬렉션의 유일한 원본이 됩니다.</remarks>
        public bool RemoveMissingKeys { get; set; } = true;

        /// <summary>
        /// 키 열의 필드 이름. Table Generator 는 항상 시트의 키 열 이름을 적어 줍니다.
        /// </summary>
        /// <remarks>
        /// 키 열은 언어 열로 읽지 않습니다. 손으로 붙인 특성에서 비우면, 문자열 키일 때 모든 행에서 값이 Key 와 같은 문자열 필드를 키 열로 봅니다(대체 판단).
        /// </remarks>
        public string KeyField { get; set; }

        /// <summary>
        /// 언어 열로 쓸 필드 이름 목록. 비우면 키 열을 뺀 모든 공개 문자열 필드 중 이름이 프로젝트 Locale 코드와 같은 것을 씁니다.
        /// </summary>
        /// <remarks>설명이나 메모처럼 언어가 아닌 문자열 열이 함께 있는 시트에서 지정하면, 그 열을 잘못 읽거나 경고하지 않습니다.</remarks>
        public string[] Columns { get; set; }

        #endregion

        #region Constructors

        public LocalizationTableAttribute(string collectionName)
        {
            _collectionName = collectionName;
        }

        #endregion
    }
}
