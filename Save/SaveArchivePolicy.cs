using System;

namespace Cocoa.Lib.Save
{
    /// <summary>
    /// SaveArchive 가 사본을 얼마나 오래, 얼마나 촘촘히 남길지 정합니다.
    /// </summary>
    /// <remarks>
    /// 기본값은 최근 48시간은 1시간마다 하나, 30일까지는 하루에 하나, 그보다 오래된 것은 지웁니다.
    /// 최근 사본일수록 촘촘하게, 오래될수록 듬성듬성 남겨 파일 수를 일정하게 유지합니다(최대 약 48 + 28 = 76개).
    /// </remarks>
    public sealed class SaveArchivePolicy
    {
        #region Properties

        /// <summary>이 기간 안의 사본은 시간마다 하나씩 모두 남깁니다. 기본값 48시간.</summary>
        public TimeSpan HourlyWindow { get; set; } = TimeSpan.FromHours(48);

        /// <summary>HourlyWindow 를 지나 이 기간까지는 하루의 마지막 사본 하나만 남깁니다. 기본값 30일.</summary>
        public TimeSpan DailyWindow { get; set; } = TimeSpan.FromDays(30);

        /// <summary>
        /// 나이와 상관없이 항상 남기는 최신 사본 수. 기본값 3.
        /// 기기 시계가 크게 앞으로 가 있으면 모든 사본이 오래된 것으로 보여 한꺼번에 지워질 수 있어 둡니다.
        /// </summary>
        public int MinKeepCount { get; set; } = 3;

        /// <summary>Take 를 이 간격보다 자주 부르면 건너뜁니다. 저장이 잦은 게임에서 매번 파일을 쓰지 않게 합니다. 기본값 60초.</summary>
        public TimeSpan MinInterval { get; set; } = TimeSpan.FromSeconds(60);

        #endregion
    }
}
