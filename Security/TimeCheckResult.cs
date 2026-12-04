namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 시각 조작 검사 한 번의 결과입니다.
    /// </summary>
    public enum TimeCheckResult
    {
        /// <summary>검사하지 않았습니다. 감지기가 멈춰 있을 때 돌려줍니다.</summary>
        Unknown,

        /// <summary>기기 시계가 믿을 수 있는 시각과 맞고, 직전 검사 이후 옮겨지지 않았습니다.</summary>
        Passed,

        /// <summary>기기 시계가 처음부터 크게 틀려 있습니다. 조작인지 설정 실수인지는 알 수 없습니다.</summary>
        WrongClock,

        /// <summary>실행 중에 기기 시계를 크게 옮겼습니다.</summary>
        Detected,

        /// <summary>믿을 수 있는 시각을 가져오지 못해 비교하지 못했습니다.</summary>
        Unavailable,
    }
}
