namespace Cocoa.Lib.Editor.MasterTable
{
    /// <summary>
    /// 시트에 적힌 임의의 문자열을 C# 식별자로 정제합니다.
    /// </summary>
    /// <remarks>
    /// enum 멤버명을 만드는 코드 생성 단계와 셀 값을 그 멤버로 되돌리는 값 파싱 단계가 반드시 같은 규칙을 써야 하므로
    /// 정제 규칙을 이 클래스 하나에만 둡니다.
    /// </remarks>
    public static class TableIdentifier
    {
        #region Public API

        /// <summary>
        /// 영숫자와 '_' 외의 문자를 '_' 로 바꾸고, 숫자로 시작하거나 예약어와 겹치면 '_' 를 앞에 붙입니다.
        /// 빈 문자열은 "_" 가 됩니다.
        /// </summary>
        public static string Sanitize(string raw)
        {
            //== 숫자로 시작하면 이미 '_' 가 붙으므로 예약어와 겹칠 수 없습니다.
            string result = CodeGenUtility.ToIdentifier(raw);
            return CodeGenUtility.IsKeyword(result) ? "_" + result : result;
        }

        #endregion
    }
}
