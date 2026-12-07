namespace Cocoa.Lib.Ads
{
    /// <summary>
    /// 광고 보여 주기 요청의 결과입니다.
    /// </summary>
    public enum AdShowStatus
    {
        /// <summary>보상형 광고를 끝까지 봐 보상을 받았습니다.</summary>
        Rewarded,

        /// <summary>광고가 닫혔습니다. 전면 광고는 정상 종료이고, 보상형 광고는 끝까지 보지 않아 보상이 없습니다.</summary>
        Closed,

        /// <summary>광고 제거 상태라 광고 없이 끝났습니다. 보상형이면 보상을 주세요.</summary>
        AdFree,

        /// <summary>이 배치 위치의 대기 시간이 아직 남았습니다. AdResult.RemainingCooldown 을 안내하세요.</summary>
        CoolingDown,

        /// <summary>보여 줄 수 있는 광고가 없습니다. 잠시 뒤 다시 시도하세요.</summary>
        NotReady,

        /// <summary>이미 다른 광고를 보여 주는 중입니다.</summary>
        Busy,

        /// <summary>광고를 띄우는 중 실패했습니다.</summary>
        Failed,

        /// <summary>공급자가 정해진 시간 안에 결과를 알리지 않았습니다. 보상을 주지 않습니다.</summary>
        Timeout,

        /// <summary>요청이 취소됐습니다.</summary>
        Canceled,
    }
}
