using System;
using System.Collections.Generic;
using UnityEngine;
using Spine.Unity;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

using Cocoa.Lib.Common;
using Cocoa.Lib.Util;

using SpineAnimation = Spine.Animation;
using SpineData = Spine.SkeletonData;
using SpineEvent = Spine.Event;
using SpineState = Spine.AnimationState;
using SpineTrackEntry = Spine.TrackEntry;

namespace Cocoa.Lib.Spine
{
    /// <summary>
    /// Spine 대상 하나(ISpineAnimator)를 감싸 재생, 이벤트, 종료를 추적합니다. 대상마다 인스턴스를 하나씩 만듭니다.
    /// </summary>
    /// <remarks>
    /// Spine 의 TrackEntry 이벤트를 직접 구독하면 콜백이 오지 않는 경우를 구분하기 어렵습니다. 이 클래스는 그 경우들을 결과로 바꿉니다.
    /// <list type="bullet">
    /// <item>같은 트랙에 다른 애니메이션을 설정하면 이전 재생은 Interrupted 로 끝납니다.</item>
    /// <item>대상이 비활성화, 파괴되거나 owner 술어가 false 가 되면 OwnerInactive 로 끝납니다. 끝나지 않는 대기를 막습니다.</item>
    /// <item>없는 애니메이션은 경고를 남기고 AnimationNotFound 로 바로 끝나며, 없는 이벤트에 콜백을 걸면 그 자리에서 경고합니다.</item>
    /// <item>콜백은 재생이 끝나면 자동으로 해제되므로 TrackEntry 이벤트를 직접 빼지 않아도 됩니다.</item>
    /// </list>
    /// <para>
    /// 비활성 감지는 UniTask 가 있을 때 매 프레임 확인합니다(모든 SpineAnimator 를 루프 하나에서 확인합니다). UniTask 가 없으면 재생 시작과 Complete, Interrupt 시점에만 판정하므로,
    /// 루프 재생 중에 대상이 사라지면 OwnerInactive 로 끝나지 않을 수 있습니다.
    /// 풀링하는 대상은 owner 술어를 넘기거나 반납할 때 CancelAll 을 불러, 루프 재생의 감시가 끝나지 않고 남지 않게 하세요.
    /// </para>
    /// <para>
    /// 재생을 시작하는 도중 이전 재생이 끝나면 그 콜백은 새 재생을 연결한 뒤에 부릅니다. 콜백 안에서 다시 Play 해도 새 재생의 추적이 끊기지 않습니다.
    /// </para>
    /// <para>모든 메서드는 메인 스레드에서 호출해야 합니다.</para>
    /// </remarks>
    public class SpineAnimator : IAnimationPlayer, IAnimationHandleSource
    {
        #region Nested Types

        //== SpineHandle.OnEnd(Action<SpinePlayResult>) 와 공통 핸들의 OnEnd(Action<AnimationEndReason>) 를 감싸는 람다 없이
        //== 한 목록에 등록 순서대로 담기 위한 구조체입니다.
        private readonly struct EndCallback
        {
            private readonly Action<SpinePlayResult> _result;
            private readonly Action<AnimationEndReason> _reason;

            public EndCallback(Action<SpinePlayResult> result)
            {
                _result = result;
                _reason = null;
            }

            public EndCallback(Action<AnimationEndReason> reason)
            {
                _result = null;
                _reason = reason;
            }

            public void Invoke(SpinePlayResult value)
            {
                if (_result != null)
                {
                    _result(value);
                }
                else
                {
                    _reason((AnimationEndReason)value);
                }
            }
        }

        //== 재생 하나의 기록. 끝난 기록은 다음 재생 때 정리되어 풀로 돌아가며, 핸들은 ID 로만 찾으므로 재사용해도 안전합니다.
        //== TrackEntry 구독 델리게이트는 기록을 만들 때 한 번만 만들어 재사용합니다.
        private sealed class PlayEntry
        {
            public readonly SpineAnimator Owner;
            public readonly SpineState.TrackEntryDelegate CompleteHandler;
            public readonly SpineState.TrackEntryDelegate InterruptHandler;
            public readonly SpineState.TrackEntryDelegate DisposeHandler;
            public readonly SpineState.TrackEntryEventDelegate EventFiredHandler;

            public long Id;
            public string AnimationName;
            public int Track;
            public bool Loop;
            public int FrameStamp;

            //== 이 재생에 적용하는 owner 유효성 술어. null 이면 대상 활성 여부만 봅니다.
            public Func<bool> IsAlive;

            //== 재생을 건 AnimationState. 대상이 다시 초기화되어 상태가 바뀌면 옛 TrackEntry 에는 종료 신호가 오지 않으므로 이 값으로 감지합니다.
            public SpineState State;
            public SpineTrackEntry TrackEntry;
            public bool IsResolved;
            public SpinePlayResult Result;

            //== 이 기록의 콜백을 부르는 중인 깊이. 0 보다 크면 콜백 안에서 Play 가 불려도 이 기록은 풀로 돌아가지 않습니다.
            public int InvokeDepth;

            //== 종료 알림이 _pendingNotifications 에서 차례를 기다리는 중인지. 기다리는 동안은 풀로 돌아가지 않습니다.
            public bool IsNotifyPending;

            //== 콜백은 모두 리스트로 들고 기록과 함께 풀에서 재사용합니다. 멀티캐스트 델리게이트를 합치지 않아
            //== 등록과 호출에 할당이 없고, 한 구독자의 예외가 나머지를 막지 않으며, 구독자 사이에서 끝났는지 다시 확인할 수 있습니다.
            public readonly List<EndCallback> Ends = new List<EndCallback>();
            public readonly List<Action> Completes = new List<Action>();
            public readonly List<Action> Interrupts = new List<Action>();
            public readonly List<Action<string>> AnyEvents = new List<Action<string>>();

            //== 이벤트 이름별 구독자. 이벤트를 쓰는 재생에서 처음 만들고, 이후에는 비우기만 해 다음 재생에서 다시 씁니다.
            public Dictionary<string, List<Action>> EventCallbacks;

#if COCOALIB_UNITASK
            //== WaitAsync 를 처음 부를 때 만듭니다. 여러 곳에서 함께 기다릴 수 있습니다.
            public UniTaskCompletionSource<SpinePlayResult> Completion;
#endif

            public PlayEntry(SpineAnimator owner)
            {
                Owner = owner;
                CompleteHandler = OnTrackComplete;
                InterruptHandler = OnTrackInterrupt;
                DisposeHandler = OnTrackDispose;
                EventFiredHandler = OnTrackEvent;
            }

            public void Reset()
            {
                Id = 0;
                AnimationName = null;
                Track = 0;
                Loop = false;
                FrameStamp = 0;
                IsAlive = null;
                State = null;
                TrackEntry = null;
                IsResolved = false;
                Result = default;
                InvokeDepth = 0;
                IsNotifyPending = false;
                ClearCallbacks();
#if COCOALIB_UNITASK
                Completion = null;
#endif
            }

            public void ClearCallbacks()
            {
                Ends.Clear();
                Completes.Clear();
                Interrupts.Clear();
                AnyEvents.Clear();
                if (EventCallbacks != null)
                {
                    foreach (List<Action> subscribers in EventCallbacks.Values)
                    {
                        subscribers.Clear();
                    }
                }
            }

            private void OnTrackComplete(SpineTrackEntry trackEntry)
            {
                //== 루프는 한 바퀴마다 Complete 가 오므로 끝으로 보지 않습니다.
                if (!Loop)
                {
                    Owner.Resolve(this, SpinePlayResult.Completed);
                }
            }

            private void OnTrackInterrupt(SpineTrackEntry trackEntry)
            {
                Owner.Resolve(this, SpinePlayResult.Interrupted);
            }

            //== 큐에서 시작하기 전에 지워진 항목은 Interrupt 없이 Dispose 만 옵니다.
            private void OnTrackDispose(SpineTrackEntry trackEntry)
            {
                Owner.Resolve(this, SpinePlayResult.Interrupted);
            }

            private void OnTrackEvent(SpineTrackEntry trackEntry, SpineEvent spineEvent)
            {
                Owner.HandleEvent(this, spineEvent);
            }
        }

        #endregion

        #region Fields

        private readonly ISpineAnimator _target;
        private readonly Func<bool> _isOwnerAlive;
        private readonly Dictionary<long, PlayEntry> _entries = new Dictionary<long, PlayEntry>();
        private readonly List<long> _pruneBuffer = new List<long>();
        private readonly Stack<List<PlayEntry>> _cancelBuffers = new Stack<List<PlayEntry>>();
        private readonly Stack<PlayEntry> _entryPool = new Stack<PlayEntry>();
        private long _idCounter;

        //== StartPlay 안에서 끝난 재생의 콜백은 새 재생을 TrackEntry 에 연결한 뒤에 부릅니다.
        //== SetAnimation 도중 이전 재생의 콜백이 다시 Play 를 부르면, 아직 연결하지 않은 새 TrackEntry 가 풀로 돌아간 뒤에 연결되는 일을 막습니다.
        private readonly Queue<PlayEntry> _pendingNotifications = new Queue<PlayEntry>();
        private int _startDepth;

#if COCOALIB_UNITASK
        //== 비활성 감시는 재생마다나 인스턴스마다가 아니라 모든 인스턴스를 도는 정적 루프 하나로 합니다.
        //== 진행 중인 재생이 있는 인스턴스만 목록에 두고, 목록이 비면 루프를 멈춥니다.
        private static readonly List<SpineAnimator> _monitored = new List<SpineAnimator>();
        private static bool _isMonitorLoopRunning;

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 루프가 다시 깨어나도 새 목록을 건드리지 않게 하는 세대 번호.
        private static int _monitorGeneration;

        private readonly List<PlayEntry> _monitorBuffer = new List<PlayEntry>();

        //== 정적 감시 목록에 들어 있는지.
        private bool _isMonitoring;
#endif

        #endregion

        #region Properties

        /// <summary>감싸고 있는 대상.</summary>
        public ISpineAnimator Target
        {
            get { return _target; }
        }

        /// <summary>대상이 활성 상태인지.</summary>
        public bool IsTargetActive
        {
            get { return _target.IsActive; }
        }

        #endregion

        #region Constructors

        /// <param name="target">감쌀 대상.</param>
        /// <param name="isOwnerAlive">
        /// owner 가 아직 유효한지 판정하는 술어. 예: <c>() =&gt; !monster.IsReturned</c>
        /// 풀 반납과 파괴를 여기서 잡습니다. false 가 되면 재생은 OwnerInactive 로 끝나고, OnComplete, OnInterrupt, OnEvent 는 호출되지 않습니다.
        /// </param>
        public SpineAnimator(ISpineAnimator target, Func<bool> isOwnerAlive = null)
        {
            _target = target ?? throw new ArgumentNullException(nameof(target));
            _isOwnerAlive = isOwnerAlive;
        }

        /// <summary>SkeletonAnimation 을 감쌉니다.</summary>
        public SpineAnimator(SkeletonAnimation skeletonAnimation, Func<bool> isOwnerAlive = null)
            : this(new SpineAdapter(skeletonAnimation), isOwnerAlive)
        {
        }

        /// <summary>SkeletonGraphic 을 감쌉니다.</summary>
        public SpineAnimator(SkeletonGraphic skeletonGraphic, Func<bool> isOwnerAlive = null)
            : this(new SpineAdapter(skeletonGraphic), isOwnerAlive)
        {
        }

        #endregion

        #region Public API - Play

        /// <summary>애니메이션을 바로 재생하고 핸들을 돌려줍니다. 같은 트랙의 기존 재생은 Interrupted 로 끝납니다.</summary>
        public SpineHandle Play(string animationName, bool loop = false, int track = 0)
        {
            return StartPlay(animationName, loop, track, false, 0f, null);
        }

        /// <summary>현재 트랙의 재생이 끝난 뒤 이어서 재생하도록 큐에 넣습니다.</summary>
        public SpineHandle Queue(string animationName, bool loop = false, int track = 0, float delay = 0f)
        {
            return StartPlay(animationName, loop, track, true, delay, null);
        }

        /// <summary>이 재생에만 생성자의 owner 술어 대신 isOwnerAlive 를 적용해 바로 재생합니다.</summary>
        public SpineHandle PlayFor(Func<bool> isOwnerAlive, string animationName, bool loop = false, int track = 0)
        {
            return StartPlay(animationName, loop, track, false, 0f, isOwnerAlive);
        }

        /// <summary>이 재생에만 생성자의 owner 술어 대신 isOwnerAlive 를 적용해 큐에 넣습니다.</summary>
        public SpineHandle QueueFor(Func<bool> isOwnerAlive, string animationName, bool loop = false, int track = 0, float delay = 0f)
        {
            return StartPlay(animationName, loop, track, true, delay, isOwnerAlive);
        }

        #endregion

        #region Public API - Control

        /// <summary>
        /// 진행 중인 모든 재생의 추적을 취소합니다. 결과는 Canceled 이며 애니메이션 자체는 멈추지 않습니다.
        /// 대상을 풀에 반납하거나 버리기 전에 부르면 남은 콜백과 감시가 정리됩니다.
        /// </summary>
        public void CancelAll()
        {
            //== 취소 콜백 안에서 Play 나 CancelAll 이 불려도 순회가 깨지지 않도록 풀에서 빌린 목록에 먼저 떠 둡니다.
            List<PlayEntry> active = _cancelBuffers.Count > 0 ? _cancelBuffers.Pop() : new List<PlayEntry>();
            foreach (PlayEntry entry in _entries.Values)
            {
                if (!entry.IsResolved)
                {
                    active.Add(entry);
                }
            }

            try
            {
                for (int i = 0; i < active.Count; i++)
                {
                    Resolve(active[i], SpinePlayResult.Canceled);
                }
            }
            finally
            {
                active.Clear();
                _cancelBuffers.Push(active);
            }
        }

        #endregion

        #region Public API - Query

        /// <summary>대상의 SkeletonData 에 애니메이션이 있는지.</summary>
        public bool HasAnimation(string animationName)
        {
            return SpineDiagnostics.HasAnimation(_target.SkeletonData, animationName);
        }

        /// <summary>트랙에서 지금 재생 중인 애니메이션 이름. 없으면 빈 문자열입니다.</summary>
        public string GetCurrentAnimationName(int track = 0)
        {
            SpineState state = _target.AnimationState;
            if (state == null)
            {
                return string.Empty;
            }

#if COCOALIB_SPINE_4_3_OR_NEWER
            SpineTrackEntry current = state.GetTrack(track);
#else
            SpineTrackEntry current = state.GetCurrent(track);
#endif
            return current != null && current.Animation != null ? current.Animation.Name : string.Empty;
        }

        #endregion

        #region IAnimationPlayer

        //== 공통 계약은 원래 API 를 그대로 부르고 SpineHandle 을 AnimationHandle 로 바꿔 돌려줍니다.
        AnimationHandle IAnimationPlayer.Play(string animationName, bool loop, int track)
        {
            return Play(animationName, loop, track);
        }

        AnimationHandle IAnimationPlayer.Queue(string animationName, bool loop, int track, float delay)
        {
            return Queue(animationName, loop, track, delay);
        }

        AnimationHandle IAnimationPlayer.PlayFor(Func<bool> isOwnerAlive, string animationName, bool loop, int track)
        {
            return PlayFor(isOwnerAlive, animationName, loop, track);
        }

        AnimationHandle IAnimationPlayer.QueueFor(Func<bool> isOwnerAlive, string animationName, bool loop, int track, float delay)
        {
            return QueueFor(isOwnerAlive, animationName, loop, track, delay);
        }

        #endregion

        #region IAnimationHandleSource

        //== SpinePlayResult 와 AnimationEndReason 은 값의 순서가 같아 그대로 바꿉니다.
        bool IAnimationHandleSource.IsActive(long id)
        {
            return IsActiveEntry(id);
        }

        void IAnimationHandleSource.AddEnd(long id, Action<AnimationEndReason> callback)
        {
            if (callback == null || !_entries.TryGetValue(id, out PlayEntry entry))
            {
                return;
            }

            if (entry.IsResolved)
            {
                SafeInvoke(callback, (AnimationEndReason)entry.Result);
                return;
            }

            entry.Ends.Add(new EndCallback(callback));
        }

        void IAnimationHandleSource.AddComplete(long id, Action callback)
        {
            AddComplete(id, callback);
        }

        void IAnimationHandleSource.AddInterrupt(long id, Action callback)
        {
            AddInterrupt(id, callback);
        }

        void IAnimationHandleSource.AddEvent(long id, string eventName, Action callback)
        {
            AddEvent(id, eventName, callback);
        }

        void IAnimationHandleSource.AddAnyEvent(long id, Action<string> callback)
        {
            AddAnyEvent(id, callback);
        }

        void IAnimationHandleSource.Cancel(long id)
        {
            Cancel(id);
        }

#if COCOALIB_UNITASK
        async UniTask<AnimationEndReason> IAnimationHandleSource.WaitAsync(long id, CancellationToken cancellationToken)
        {
            return (AnimationEndReason)await WaitAsync(id, cancellationToken);
        }
#endif

        #endregion

        #region Internal API - SpineHandle

        internal bool IsActiveEntry(long id)
        {
            return _entries.TryGetValue(id, out PlayEntry entry) && !entry.IsResolved;
        }

        internal void AddEnd(long id, Action<SpinePlayResult> callback)
        {
            if (callback == null || !_entries.TryGetValue(id, out PlayEntry entry))
            {
                return;
            }

            if (entry.IsResolved)
            {
                SafeInvoke(callback, entry.Result);
                return;
            }

            entry.Ends.Add(new EndCallback(callback));
        }

        internal void AddComplete(long id, Action callback)
        {
            if (callback == null || !_entries.TryGetValue(id, out PlayEntry entry))
            {
                return;
            }

            if (entry.IsResolved)
            {
                if (entry.Result == SpinePlayResult.Completed)
                {
                    SafeInvoke(callback);
                }

                return;
            }

            entry.Completes.Add(callback);
        }

        internal void AddInterrupt(long id, Action callback)
        {
            if (callback == null || !_entries.TryGetValue(id, out PlayEntry entry))
            {
                return;
            }

            if (entry.IsResolved)
            {
                if (entry.Result == SpinePlayResult.Interrupted)
                {
                    SafeInvoke(callback);
                }

                return;
            }

            entry.Interrupts.Add(callback);
        }

        internal void AddEvent(long id, string eventName, Action callback)
        {
            if (callback == null || string.IsNullOrEmpty(eventName) || !_entries.TryGetValue(id, out PlayEntry entry))
            {
                return;
            }

            //== 이벤트는 재생 중에만 발생하므로 끝난 재생에는 걸 의미가 없습니다.
            if (entry.IsResolved)
            {
                return;
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            //== 오타나 빠진 이벤트로 콜백이 영영 불리지 않는 일을 등록 시점에 알립니다. 타임라인을 훑으므로 개발 빌드에서만 확인합니다.
            var data = _target.SkeletonData;
            if (data != null && !SpineDiagnostics.HasEvent(data, entry.AnimationName, eventName))
            {
                List<string> available = SpineDiagnostics.GetEventNames(data, entry.AnimationName);
                string list = available.Count > 0 ? string.Join(", ", available) : "(없음)";
                Log.Warning($"[SpineAnimator] '{entry.AnimationName}' 에 '{eventName}' 이벤트가 없어 콜백이 호출되지 않습니다. 있는 이벤트: {list}", LogColor.Yellow);
            }
#endif

            if (entry.EventCallbacks == null)
            {
                entry.EventCallbacks = new Dictionary<string, List<Action>>(StringComparer.Ordinal);
            }

            if (!entry.EventCallbacks.TryGetValue(eventName, out List<Action> subscribers))
            {
                subscribers = new List<Action>();
                entry.EventCallbacks.Add(eventName, subscribers);
            }

            subscribers.Add(callback);
        }

        internal void AddAnyEvent(long id, Action<string> callback)
        {
            if (callback == null || !_entries.TryGetValue(id, out PlayEntry entry) || entry.IsResolved)
            {
                return;
            }

            entry.AnyEvents.Add(callback);
        }

        internal void Cancel(long id)
        {
            if (_entries.TryGetValue(id, out PlayEntry entry))
            {
                Resolve(entry, SpinePlayResult.Canceled);
            }
        }

#if COCOALIB_UNITASK
        internal UniTask<SpinePlayResult> WaitAsync(long id, CancellationToken cancellationToken)
        {
            if (!_entries.TryGetValue(id, out PlayEntry entry))
            {
                return UniTask.FromResult(SpinePlayResult.Canceled);
            }

            if (entry.IsResolved)
            {
                return UniTask.FromResult(entry.Result);
            }

            if (entry.Completion == null)
            {
                entry.Completion = new UniTaskCompletionSource<SpinePlayResult>();
            }

            return entry.Completion.Task.AttachExternalCancellation(cancellationToken);
        }
#endif

        #endregion

        #region Private Helpers - Play

        private SpineHandle StartPlay(string animationName, bool loop, int track, bool isQueue, float delay, Func<bool> overrideAlive)
        {
            SpineHandle handle;

            _startDepth++;
            try
            {
                handle = StartPlayCore(animationName, loop, track, isQueue, delay, overrideAlive ?? _isOwnerAlive);
            }
            finally
            {
                _startDepth--;
            }

            //== 바깥쪽 StartPlay 에서만 밀린 콜백을 부릅니다. 콜백 안에서 다시 Play 해도 그 재생은 이미 연결된 상태입니다.
            if (_startDepth == 0)
            {
                FlushNotifications();
            }

            return handle;
        }

        private SpineHandle StartPlayCore(string animationName, bool loop, int track, bool isQueue, float delay, Func<bool> alivePredicate)
        {
            PruneResolved();

            PlayEntry entry = RentEntry();
            entry.Id = ++_idCounter;
            entry.AnimationName = animationName;
            entry.Track = track;
            entry.Loop = loop;
            entry.FrameStamp = Time.frameCount;
            entry.IsAlive = alivePredicate;
            _entries[entry.Id] = entry;

            //== 재생할 수 없으면 바로 끝난 재생으로 돌려줘 끝나지 않는 대기를 막습니다.
            SpineState state = _target.AnimationState;
            if (state == null)
            {
                Log.Warning($"[SpineAnimator] '{_target.Name}' 에 AnimationState 가 없어 '{animationName}' 을 재생할 수 없습니다.", LogColor.Yellow);
                Resolve(entry, SpinePlayResult.AnimationNotFound);
                return new SpineHandle(this, entry.Id);
            }

            //== SetAnimation(이름) 이 안에서 다시 찾지 않도록 한 번 찾은 Animation 을 그대로 넘깁니다. 이름으로 재생할 때와 같은 데이터에서 찾습니다.
            SpineData data = state.Data != null ? state.Data.SkeletonData : null;
            SpineAnimation animation = data != null && !string.IsNullOrEmpty(animationName) ? data.FindAnimation(animationName) : null;
            if (animation == null)
            {
                List<string> names = SpineDiagnostics.GetAnimationNames(data);
                string list = names.Count > 0 ? string.Join(", ", names) : "(조회 불가)";
                Log.Warning($"[SpineAnimator] '{_target.Name}' 에 '{animationName}' 애니메이션이 없습니다. 있는 애니메이션: {list}", LogColor.Yellow);
                Resolve(entry, SpinePlayResult.AnimationNotFound);
                return new SpineHandle(this, entry.Id);
            }

            //== 같은 프레임에 같은 트랙을 다시 설정하면 직전 재생이 바로 Interrupted 로 끝납니다. 흔한 실수라 알립니다.
            if (!isQueue && TryFindActiveOnTrack(track, entry, out PlayEntry previous) && previous.FrameStamp == Time.frameCount)
            {
                Log.Warning($"[SpineAnimator] 같은 프레임에 트랙 {track} 을 다시 설정했습니다 ('{previous.AnimationName}' → '{animationName}'). 이전 재생은 Interrupted 로 끝납니다.", LogColor.Yellow);
            }

            entry.State = state;
            entry.TrackEntry = isQueue
                ? state.AddAnimation(track, animation, loop, delay)
                : state.SetAnimation(track, animation, loop);

            Wire(entry);

            //== 이미 사라진 대상이면 감시 루프를 기다리지 않고 바로 끝냅니다.
            if (!IsOwnerAlive(entry))
            {
                Resolve(entry, SpinePlayResult.OwnerInactive);
            }
#if COCOALIB_UNITASK
            else
            {
                EnsureMonitoring();
            }
#endif

            return new SpineHandle(this, entry.Id);
        }

        private PlayEntry RentEntry()
        {
            return _entryPool.Count > 0 ? _entryPool.Pop() : new PlayEntry(this);
        }

        private static void Wire(PlayEntry entry)
        {
            SpineTrackEntry trackEntry = entry.TrackEntry;
            trackEntry.Complete += entry.CompleteHandler;
            trackEntry.Interrupt += entry.InterruptHandler;
            trackEntry.Dispose += entry.DisposeHandler;
            trackEntry.Event += entry.EventFiredHandler;
        }

        private static void Unwire(PlayEntry entry)
        {
            SpineTrackEntry trackEntry = entry.TrackEntry;
            if (trackEntry == null)
            {
                return;
            }

            trackEntry.Complete -= entry.CompleteHandler;
            trackEntry.Interrupt -= entry.InterruptHandler;
            trackEntry.Dispose -= entry.DisposeHandler;
            trackEntry.Event -= entry.EventFiredHandler;

            //== Spine 은 TrackEntry 를 풀에서 재사용하므로 참조를 끊어 다른 재생의 항목을 건드리지 않게 합니다.
            entry.TrackEntry = null;
        }

        private void HandleEvent(PlayEntry entry, SpineEvent spineEvent)
        {
            if (entry.IsResolved || spineEvent == null || spineEvent.Data == null)
            {
                return;
            }

            //== owner 가 사라졌으면 이벤트 콜백도 부르지 않습니다. 재사용된 객체를 건드리지 않기 위해서입니다.
            if (!IsOwnerAlive(entry))
            {
                return;
            }

            //== 앞 구독자가 재생을 끝내거나 취소하면 남은 구독자는 부르지 않습니다.
            //== 부르는 동안에는 InvokeDepth 로 이 기록이 풀로 돌아가 다른 재생에 재사용되지 않게 막습니다.
            string name = spineEvent.Data.Name;
            long id = entry.Id;
            entry.InvokeDepth++;
            try
            {
                if (entry.EventCallbacks != null && entry.EventCallbacks.TryGetValue(name, out List<Action> subscribers))
                {
                    InvokeWhilePending(entry, id, subscribers);
                }

                InvokeWhilePending(entry, id, entry.AnyEvents, name);
            }
            finally
            {
                entry.InvokeDepth--;
            }
        }

        private void Resolve(PlayEntry entry, SpinePlayResult result)
        {
            if (entry.IsResolved)
            {
                return;
            }

            //== 완료나 중단이어도 owner 가 사라졌으면 OwnerInactive 로 바꿉니다. OnComplete, OnInterrupt 가 재사용된 객체를 건드리지 않게 합니다.
            if ((result == SpinePlayResult.Completed || result == SpinePlayResult.Interrupted) && !IsOwnerAlive(entry))
            {
                result = SpinePlayResult.OwnerInactive;
            }

            entry.IsResolved = true;
            entry.Result = result;
            Unwire(entry);

            if (_startDepth > 0)
            {
                entry.IsNotifyPending = true;
                _pendingNotifications.Enqueue(entry);
                return;
            }

            Notify(entry);
        }

        private void Notify(PlayEntry entry)
        {
            //== 콜백을 부르는 동안에는 InvokeDepth 로 이 기록이 풀로 돌아가지 않으므로 목록을 그대로 돌며 부르고 끝나면 비웁니다.
            //== 이미 끝난 기록이라 콜백 안에서 새로 거는 종료 콜백은 목록에 쌓이지 않고 바로 불립니다.
            SpinePlayResult result = entry.Result;
#if COCOALIB_UNITASK
            UniTaskCompletionSource<SpinePlayResult> completion = entry.Completion;
#endif
            entry.InvokeDepth++;
            try
            {
                if (result == SpinePlayResult.Interrupted)
                {
                    InvokeAll(entry.Interrupts);
                }
                else if (result == SpinePlayResult.Completed)
                {
                    InvokeAll(entry.Completes);
                }

                InvokeAll(entry.Ends, result);
            }
            finally
            {
                entry.InvokeDepth--;
            }

            entry.ClearCallbacks();

#if COCOALIB_UNITASK
            completion?.TrySetResult(result);
#endif
        }

        private void FlushNotifications()
        {
            while (_pendingNotifications.Count > 0)
            {
                PlayEntry entry = _pendingNotifications.Dequeue();
                entry.IsNotifyPending = false;
                Notify(entry);
            }
        }

        private bool IsOwnerAlive(PlayEntry entry)
        {
            return IsOwnerAlive(entry, _target.IsActive);
        }

        //== 대상의 활성 여부를 이미 읽었다면 넘겨받아 다시 묻지 않습니다.
        private static bool IsOwnerAlive(PlayEntry entry, bool isTargetActive)
        {
            if (!isTargetActive)
            {
                return false;
            }

            if (entry.IsAlive == null)
            {
                return true;
            }

            try
            {
                return entry.IsAlive();
            }
            catch (Exception e)
            {
                Log.Error($"[SpineAnimator] owner 유효성 술어에서 예외 발생: {e}", LogColor.Red);
                return false;
            }
        }

        private bool TryFindActiveOnTrack(int track, PlayEntry exclude, out PlayEntry found)
        {
            foreach (PlayEntry entry in _entries.Values)
            {
                if (entry != exclude && !entry.IsResolved && entry.Track == track && entry.TrackEntry != null)
                {
                    found = entry;
                    return true;
                }
            }

            found = null;
            return false;
        }

        //== 끝났고 콜백까지 마친 기록을 정리해 풀로 돌려줍니다. 정리된 ID 의 핸들은 아무 일도 하지 않습니다.
        private void PruneResolved()
        {
            if (_entries.Count == 0)
            {
                return;
            }

            _pruneBuffer.Clear();
            foreach (KeyValuePair<long, PlayEntry> pair in _entries)
            {
                if (pair.Value.IsResolved && pair.Value.InvokeDepth == 0 && !pair.Value.IsNotifyPending)
                {
                    _pruneBuffer.Add(pair.Key);
                }
            }

            for (int i = 0; i < _pruneBuffer.Count; i++)
            {
                if (_entries.Remove(_pruneBuffer[i], out PlayEntry entry))
                {
                    entry.Reset();
                    _entryPool.Push(entry);
                }
            }
        }

#if COCOALIB_UNITASK
        private void EnsureMonitoring()
        {
            if (_isMonitoring)
            {
                return;
            }

            _isMonitoring = true;
            _monitored.Add(this);
            if (!_isMonitorLoopRunning)
            {
                _isMonitorLoopRunning = true;
                MonitorLoopAsync(_monitorGeneration).Forget();
            }
        }

        //== 감시 목록의 인스턴스를 매 프레임 한 번씩 확인합니다. 진행 중인 재생이 없어진 인스턴스는 목록에서 뺍니다.
        //== 확인 도중(콜백 안의 Play)에 새로 들어온 인스턴스는 다음 프레임부터 확인합니다.
        private static async UniTaskVoid MonitorLoopAsync(int generation)
        {
            try
            {
                while (true)
                {
                    await UniTask.Yield();
                    if (generation != _monitorGeneration)
                    {
                        return;
                    }

                    int count = _monitored.Count;
                    int write = 0;
                    for (int read = 0; read < count; read++)
                    {
                        SpineAnimator animator = _monitored[read];
                        bool isKept;
                        try
                        {
                            isKept = animator.MonitorStep();
                        }
                        catch (Exception exception)
                        {
                            //== 한 인스턴스의 예외가 다른 인스턴스의 감시를 막지 않게 합니다. 예외가 난 인스턴스는 감시를 멈춥니다(다음 Play 에서 다시 시작합니다).
                            Debug.LogException(exception);
                            isKept = false;
                        }

                        if (isKept)
                        {
                            _monitored[write] = animator;
                            write++;
                        }
                        else
                        {
                            animator._isMonitoring = false;
                        }
                    }

                    //== 확인 도중 새로 들어온 인스턴스를 빈자리 뒤로 당깁니다.
                    for (int read = count; read < _monitored.Count; read++)
                    {
                        _monitored[write] = _monitored[read];
                        write++;
                    }

                    _monitored.RemoveRange(write, _monitored.Count - write);
                    if (_monitored.Count == 0)
                    {
                        return;
                    }
                }
            }
            finally
            {
                if (generation == _monitorGeneration)
                {
                    _isMonitorLoopRunning = false;
                }
            }
        }

        //== Complete 가 영영 오지 않는 경우를 확인해 끝냅니다. 진행 중인 재생이 없으면 false 를 돌려줘 감시 목록에서 빠집니다.
        //== 대상이 비활성화되거나 owner 술어가 false 가 되면 OwnerInactive, 대상이 다시 초기화되어 AnimationState 가 바뀌면 Interrupted 입니다.
        private bool MonitorStep()
        {
            //== 콜백 안에서 Play 가 불려 _entries 가 바뀔 수 있으므로 먼저 목록을 떠 둡니다.
            _monitorBuffer.Clear();
            foreach (PlayEntry entry in _entries.Values)
            {
                if (!entry.IsResolved)
                {
                    _monitorBuffer.Add(entry);
                }
            }

            if (_monitorBuffer.Count == 0)
            {
                return false;
            }

            try
            {
                //== 대상의 활성 여부는 한 번만 읽고, 콜백이 불려 바뀌었을 수 있는 재생 종료 뒤에만 다시 읽습니다.
                SpineState currentState = _target.AnimationState;
                bool isTargetActive = _target.IsActive;
                for (int i = 0; i < _monitorBuffer.Count; i++)
                {
                    PlayEntry entry = _monitorBuffer[i];
                    if (entry.IsResolved)
                    {
                        continue;
                    }

                    if (!IsOwnerAlive(entry, isTargetActive))
                    {
                        Resolve(entry, SpinePlayResult.OwnerInactive);
                        isTargetActive = _target.IsActive;
                    }
                    else if (!ReferenceEquals(entry.State, currentState))
                    {
                        Resolve(entry, SpinePlayResult.Interrupted);
                        isTargetActive = _target.IsActive;
                    }
                }
            }
            finally
            {
                _monitorBuffer.Clear();
            }

            return true;
        }

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 감시 목록이 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetMonitorStatics()
        {
            for (int i = 0; i < _monitored.Count; i++)
            {
                _monitored[i]._isMonitoring = false;
            }

            _monitored.Clear();
            _isMonitorLoopRunning = false;
            _monitorGeneration++;
        }
#endif

        private static bool IsPending(PlayEntry entry, long id)
        {
            return entry.Id == id && !entry.IsResolved;
        }

        //== 구독자를 차례로 부르되, 앞 구독자가 재생을 끝내거나 취소하면 남은 구독자는 부르지 않습니다.
        //== 부르기 시작할 때의 개수만 부르므로 콜백 안에서 더한 구독자는 이번 이벤트에 섞이지 않습니다. 할당하지 않습니다.
        private static void InvokeWhilePending(PlayEntry entry, long id, List<Action> list)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count && IsPending(entry, id); i++)
            {
                SafeInvoke(list[i]);
            }
        }

        private static void InvokeWhilePending<T>(PlayEntry entry, long id, List<Action<T>> list, T value)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count && IsPending(entry, id); i++)
            {
                SafeInvoke(list[i], value);
            }
        }

        //== 종료 콜백 목록을 모두 부릅니다. 한 구독자의 예외가 나머지를 막지 않고, 할당하지 않습니다.
        private static void InvokeAll(List<Action> list)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count; i++)
            {
                SafeInvoke(list[i]);
            }
        }

        private static void InvokeAll(List<EndCallback> list, SpinePlayResult result)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count; i++)
            {
                try
                {
                    list[i].Invoke(result);
                }
                catch (Exception e)
                {
                    Log.Error($"[SpineAnimator] 콜백에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        private static void SafeInvoke(Action callback)
        {
            if (callback == null)
            {
                return;
            }

            try
            {
                callback();
            }
            catch (Exception e)
            {
                Log.Error($"[SpineAnimator] 콜백에서 예외 발생: {e}", LogColor.Red);
            }
        }

        private static void SafeInvoke<T>(Action<T> callback, T arg)
        {
            if (callback == null)
            {
                return;
            }

            try
            {
                callback(arg);
            }
            catch (Exception e)
            {
                Log.Error($"[SpineAnimator] 콜백에서 예외 발생: {e}", LogColor.Red);
            }
        }

        #endregion
    }
}
