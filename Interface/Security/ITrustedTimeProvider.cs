using System;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 기기 시계 대신 믿을 수 있는 현재 시각을 알려 주는 계약입니다. 시각 조작 감지가 기기 시계와 비교할 기준으로 씁니다.
    /// </summary>
    /// <remarks>
    /// 게임 서버 응답의 시각, Steam 서버 시각, NTP 처럼 사용자가 고칠 수 없는 출처를 감싸서 구현합니다.
    /// 서버 응답을 받을 때마다 기준을 갱신하는 경우는 <see cref="ServerTimeAnchor"/> 를 그대로 쓸 수 있습니다.
    /// </remarks>
    public interface ITrustedTimeProvider
    {
        /// <summary>믿을 수 있는 현재 UTC 시각을 가져옵니다. 아직 모르거나 지금은 믿을 수 없으면 false 를 돌려줍니다.</summary>
        bool TryGetUtcNow(out DateTime utcNow);
    }
}
