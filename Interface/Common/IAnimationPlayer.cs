using System;

namespace Cocoa.Lib.Common
{
    /// <summary>
    /// 애니메이션 재생기의 공통 계약입니다. SpineAnimator 와 스프라이트 시트 애니메이터(SpriteSheetAnimator, SpriteSheetGraphic)가 구현합니다.
    /// </summary>
    /// <remarks>
    /// 게임 코드가 이 계약만 알면 캐릭터를 Spine 에서 스프라이트 시트로(또는 반대로) 바꿔도 재생 코드를 고치지 않아도 됩니다.
    /// <code>
    /// public sealed class Unit : MonoBehaviour
    /// {
    ///     private IAnimationPlayer _player;
    ///
    ///     private void Awake()
    ///     {
    ///         _player = GetComponent&lt;SpriteSheetAnimator&gt;();   // 또는 new SpineAnimator(skeletonAnimation)
    ///     }
    ///
    ///     public void Attack()
    ///     {
    ///         _player.Play("attack").OnEvent("hit", Hit).OnComplete(() => _player.Play("idle", true));
    ///     }
    /// }
    /// </code>
    /// 트랙의 의미는 구현마다 다릅니다. Spine 은 트랙끼리 섞이고, 스프라이트 시트는 트랙이 위로 겹쳐 그리는 레이어입니다.
    /// </remarks>
    public interface IAnimationPlayer
    {
        /// <summary>애니메이션을 바로 재생합니다. 같은 트랙의 기존 재생은 Interrupted 로 끝납니다.</summary>
        AnimationHandle Play(string animationName, bool loop = false, int track = 0);

        /// <summary>트랙의 지금 재생이 끝난 뒤 이어서 재생하도록 큐에 넣습니다.</summary>
        AnimationHandle Queue(string animationName, bool loop = false, int track = 0, float delay = 0f);

        /// <summary>이 재생에만 isOwnerAlive 를 적용해 바로 재생합니다. false 가 되면 OwnerInactive 로 끝납니다.</summary>
        AnimationHandle PlayFor(Func<bool> isOwnerAlive, string animationName, bool loop = false, int track = 0);

        /// <summary>이 재생에만 isOwnerAlive 를 적용해 큐에 넣습니다.</summary>
        AnimationHandle QueueFor(Func<bool> isOwnerAlive, string animationName, bool loop = false, int track = 0, float delay = 0f);

        /// <summary>애니메이션이 있는지.</summary>
        bool HasAnimation(string animationName);

        /// <summary>트랙에서 지금 재생 중인 애니메이션 이름. 없으면 빈 문자열.</summary>
        string GetCurrentAnimationName(int track = 0);

        /// <summary>모든 재생의 추적을 Canceled 로 끝냅니다. 애니메이션 자체는 멈추지 않습니다.</summary>
        void CancelAll();
    }
}
