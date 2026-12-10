namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// SpriteAnimationTicker 가 매 프레임 한 번 부르는 대상입니다. 애니메이터 컴포넌트가 구현합니다.
    /// </summary>
    public interface ISpriteAnimationTickable
    {
        /// <summary>티커가 관리하는 자리 번호. 등록되지 않았으면 -1 이어야 하며, 티커만 바꿉니다.</summary>
        int TickerIndex { get; set; }

        /// <summary>프레임마다 한 번 불립니다.</summary>
        /// <param name="deltaTime">Time.deltaTime.</param>
        /// <param name="unscaledDeltaTime">Time.unscaledDeltaTime.</param>
        void Tick(float deltaTime, float unscaledDeltaTime);
    }
}
