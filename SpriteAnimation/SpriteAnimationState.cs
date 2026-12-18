using System;
using System.Collections.Generic;
using UnityEngine;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

using Cocoa.Lib.Common;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 스프라이트 시트 애니메이션의 재생 상태입니다. 트랙마다 지금 재생 중인 애니메이션과 큐를 들고, Update 로 시간을 진행하며 이벤트와 종료를 알립니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 그리기는 하지 않습니다. 렌더러 컴포넌트가 Update 뒤에 Version 이 바뀌었는지 보고 GetFrame 으로 트랙마다 보일 프레임을 가져갑니다.
    /// 트랙은 겹쳐 그리는 레이어입니다. 트랙 0 은 몸통처럼 바탕이 되는 레이어로, 반복하지 않는 애니메이션이 끝나면 마지막 프레임을 유지합니다.
    /// 다른 트랙은 위에 겹쳐 그리며, 끝나고 큐가 비어 있으면 비어(아무것도 그리지 않음) 아래 레이어가 보이게 됩니다.
    /// </para>
    /// <para>
    /// 시간이 한 번에 여러 칸을 지나쳐도(낮은 FPS, 잠깐 멈춤) 그 사이 칸의 이벤트를 시간 순서대로 빠짐없이 한 번씩 보냅니다.
    /// 다만 반복 재생이 한 번의 Update 에서 MaxCatchUpLoops 바퀴보다 많이 돌면, 그보다 오래된 바퀴의 이벤트와 OnLoop 는 건너뛰고
    /// 마지막 MaxCatchUpLoops 바퀴와 지금 바퀴의 이벤트만 보냅니다(앱 복귀 직후의 이벤트 폭주 방지).
    /// </para>
    /// <para>
    /// Play 는 새 재생의 콜백을 그 자리에서 부르지 않습니다(밀려나는 이전 재생의 OnInterrupt, OnEnd 는 Play 안에서 바로 불립니다).
    /// 새 재생의 첫 프레임은 바로 보이지만, 시작(OnStart)과 첫 칸의 이벤트는 다음 Update 에서 발생하고 그 Update 에서는 시간이 흐르지 않습니다.
    /// 그래서 Play 뒤에 이어서 건 콜백이 첫 이벤트를 놓치지 않습니다.
    /// </para>
    /// <para>
    /// 큐: 앞 재생이 반복하지 않으면 끝난 뒤 delay 초가 지나 시작하고, 기다리는 동안 앞 재생의 마지막 프레임을 보여 줍니다.
    /// 앞 재생이 반복이면 지금 바퀴가 끝나는 시점부터 delay 초 뒤에 넘어가며, 그동안은 계속 반복합니다(그 바퀴의 OnLoop 도 옵니다). 반복 재생은 Interrupted 로 끝납니다.
    /// 큐의 재생은 Update 도중 차례가 오는 순간 시작해 OnStart 와 첫 칸 이벤트를 보내고, 그 Update 의 남은 시간만큼 바로 진행합니다.
    /// 비어 있는 트랙에 Queue 하면 delay 뒤의 Update 에서 이렇게 시작하므로, 남은 시간이 길면 첫 칸이 화면에 보이지 않고 지나갈 수 있습니다.
    /// </para>
    /// <para>메인 스레드에서만 다루세요. 콜백(owner 술어 포함) 안에서 Update 를 부르면 무시합니다.</para>
    /// </remarks>
    public sealed class SpriteAnimationState : IAnimationHandleSource
    {
        #region Nested Types

        private sealed class Entry
        {
            public long Id;
            public CompiledClip Clip;
            public string ClipName;
            public int Track;
            public bool Loop;
            public float Delay;
            public double Time;
            public double StopAt;
            public bool IsStarted;
            public bool IsOnTrack;
            public bool IsResolved;
            public SpritePlayResult Result;
            public Func<bool> IsAlive;

            //== 콜백은 모두 리스트로 들고 기록과 함께 풀에서 재사용합니다. 멀티캐스트 델리게이트를 합치거나 GetInvocationList 로 펼치지 않아
            //== 등록과 호출에 할당이 없고, 구독자 사이에서 끝났는지 다시 확인할 수 있습니다.
            public readonly List<Action> Starts = new List<Action>();
            public readonly List<Action> Loops = new List<Action>();
            public readonly List<AnyEventCallback> AnyEvents = new List<AnyEventCallback>();
            public readonly Dictionary<string, List<EventCallback>> EventCallbacks = new Dictionary<string, List<EventCallback>>(StringComparer.Ordinal);
            public readonly List<EndCallback> Ends = new List<EndCallback>();
            public readonly List<Action> Completes = new List<Action>();
            public readonly List<Action> Interrupts = new List<Action>();
#if COCOALIB_UNITASK
            public UniTaskCompletionSource<SpritePlayResult> Completion;
#endif

            public void Reset()
            {
                Id = 0;
                Clip = null;
                ClipName = null;
                Track = 0;
                Loop = false;
                Delay = 0f;
                Time = 0d;
                StopAt = double.PositiveInfinity;
                IsStarted = false;
                IsOnTrack = false;
                IsResolved = false;
                Result = SpritePlayResult.Completed;
                IsAlive = null;
                ClearCallbacks();
#if COCOALIB_UNITASK
                Completion = null;
#endif
            }

            public void ClearCallbacks()
            {
                Starts.Clear();
                Loops.Clear();
                AnyEvents.Clear();
                foreach (List<EventCallback> subscribers in EventCallbacks.Values)
                {
                    subscribers.Clear();
                }

                Ends.Clear();
                Completes.Clear();
                Interrupts.Clear();
            }
        }

        //== 모양이 다른 콜백(값을 받는 것과 받지 않는 것 등)을 감싸는 람다 없이 한 목록에 등록 순서대로 담기 위한 구조체입니다.
        //== 호출하는 쪽은 where T : struct 제약으로 부르므로 박싱 없이 인터페이스 메서드가 바로 불립니다.
        private interface ICallback<T>
        {
            void Invoke(T value);
        }

        //== 이름 있는 이벤트 구독자: OnEvent(name, Action) 또는 OnEvent(name, Action<SpriteEvent>)
        private readonly struct EventCallback : ICallback<SpriteEvent>
        {
            private readonly Action _plain;
            private readonly Action<SpriteEvent> _withValue;

            public EventCallback(Action plain)
            {
                _plain = plain;
                _withValue = null;
            }

            public EventCallback(Action<SpriteEvent> withValue)
            {
                _plain = null;
                _withValue = withValue;
            }

            public void Invoke(SpriteEvent value)
            {
                if (_plain != null)
                {
                    _plain();
                }
                else
                {
                    _withValue(value);
                }
            }
        }

        //== 모든 이벤트 구독자: SpriteAnimHandle.OnAnyEvent(Action<SpriteEvent>) 또는 공통 핸들의 OnAnyEvent(Action<string>)
        private readonly struct AnyEventCallback : ICallback<SpriteEvent>
        {
            private readonly Action<SpriteEvent> _withValue;
            private readonly Action<string> _nameOnly;

            public AnyEventCallback(Action<SpriteEvent> withValue)
            {
                _withValue = withValue;
                _nameOnly = null;
            }

            public AnyEventCallback(Action<string> nameOnly)
            {
                _withValue = null;
                _nameOnly = nameOnly;
            }

            public void Invoke(SpriteEvent value)
            {
                if (_withValue != null)
                {
                    _withValue(value);
                }
                else
                {
                    _nameOnly(value.Name);
                }
            }
        }

        //== 종료 구독자: SpriteAnimHandle.OnEnd(Action<SpritePlayResult>) 또는 공통 핸들의 OnEnd(Action<AnimationEndReason>)
        private readonly struct EndCallback : ICallback<SpritePlayResult>
        {
            private readonly Action<SpritePlayResult> _result;
            private readonly Action<AnimationEndReason> _reason;

            public EndCallback(Action<SpritePlayResult> result)
            {
                _result = result;
                _reason = null;
            }

            public EndCallback(Action<AnimationEndReason> reason)
            {
                _result = null;
                _reason = reason;
            }

            public void Invoke(SpritePlayResult value)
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

        private sealed class Track
        {
            public Entry Current;
            public readonly List<Entry> Queue = new List<Entry>();

            //== 지금 아무것도 재생하지 않을 때 큐의 첫 재생이 시작되기까지 남은 시간.
            public double Wait;

            //== 보이는 시트 프레임 번호. -1 이면 아무것도 그리지 않습니다.
            public int Frame = -1;
        }

        #endregion

        #region Constants

        /// <summary>쓸 수 있는 트랙 수.</summary>
        public const int MaxTracks = 16;

        //== 한 번의 Update 에서 큐의 재생을 시작하는 횟수의 한계. 아주 짧은 애니메이션이 큐에 많아도 멈추지 않게 합니다.
        private const int MaxTransitionsPerUpdate = 64;

        #endregion

        #region Fields

        private readonly List<Track> _tracks = new List<Track>();
        private readonly Dictionary<long, Entry> _entryById = new Dictionary<long, Entry>();
        private readonly Stack<Entry> _pool = new Stack<Entry>();
        private readonly List<Entry> _scratch = new List<Entry>();
        private readonly Stack<List<Entry>> _listPool = new Stack<List<Entry>>();
        private readonly List<long> _releaseBuffer = new List<long>();
        private SpriteSheetAsset _sheet;
        private float _timeScale = 1f;
        private long _nextId;
        private int _version;
        private bool _isUpdating;

        //== 끝났고 트랙에도 없어 풀로 돌릴 기록이 생겼는지. 없으면 ReleaseFinished 가 기록을 훑지 않습니다.
        private bool _hasReleasable;

        //== 콜백을 부르는 중인 깊이. 콜백 안에서 Play 해도 처리 중인 기록을 풀로 돌려 재사용하지 않게 합니다.
        private int _callbackDepth;

        //== Update 도중(이벤트·시작·반복·종료 콜백 안) 부른 SwapSheet 는 칸을 훑는 중인 시간표를 바꾸면 안 되므로 Update 가 끝날 때 적용합니다. 여러 번 부르면 마지막 것만 씁니다.
        private bool _hasPendingSwap;
        private SpriteSheetAsset _pendingSwap;

        #endregion

        #region Events

        /// <summary>
        /// SwapSheet 가 실제로 시트를 바꾼 직후에 새 시트를 넘겨 부릅니다(바로 바꿨을 때와, Update 도중이라 미뤘다가 그 Update 끝에 바꿨을 때 모두).
        /// 끊긴 트랙의 Interrupted 콜백보다 먼저 옵니다. Sheet 대입으로 바꿀 때는 부르지 않습니다. SpriteAnimatorBase 가 자기 Sheet 를 맞추는 데 씁니다.
        /// </summary>
        public event Action<SpriteSheetAsset> SheetSwapped;

        #endregion

        #region Properties

        /// <summary>
        /// 재생할 시트. 바꾸면 모든 재생이 Interrupted 로 끝나고 트랙이 비워집니다. 대입하면 보류 중인 SwapSheet 는 취소됩니다(같은 시트를 대입해도).
        /// SwapSheet 를 미루는 동안에는 이전 시트를 돌려줍니다.
        /// </summary>
        public SpriteSheetAsset Sheet
        {
            get { return _sheet; }
            set
            {
                //== 보류 중인 SwapSheet 는 이 대입으로 취소됩니다. 지금 시트를 다시 대입해도(같은 값) 취소만 하고 재생은 그대로 둡니다.
                _hasPendingSwap = false;
                _pendingSwap = null;
                if (_sheet == value)
                {
                    return;
                }

                _sheet = value;
                EndAll(SpritePlayResult.Interrupted);
            }
        }

        /// <summary>Update 도중 부른 SwapSheet 가 그 Update 끝에 적용되기를 기다리는지.</summary>
        public bool HasPendingSwap
        {
            get { return _hasPendingSwap; }
        }

        /// <summary>재생 속도 배율. 0 이면 멈춥니다. 음수, NaN, 무한대는 0 으로 봅니다.</summary>
        public float TimeScale
        {
            get { return _timeScale; }
            set { _timeScale = value > 0f && !float.IsInfinity(value) ? value : 0f; }
        }

        /// <summary>true 면 Update 가 시간을 진행하지 않습니다. 시작 이벤트도 미뤄집니다. owner 확인은 계속합니다.</summary>
        public bool IsPaused { get; set; }

        /// <summary>반복 재생이 한 번의 Update 에서 이보다 많이 돌면 오래된 바퀴의 이벤트를 건너뜁니다. 기본값 3, 최소 1.</summary>
        public int MaxCatchUpLoops { get; set; } = 3;

        /// <summary>
        /// 모든 재생에 공통으로 적용할 owner 술어. false 가 되면 진행 중인 재생은 OwnerInactive 로 끝나고 콜백이 더 오지 않습니다(그리기는 계속됩니다).
        /// 풀로 돌아간 오브젝트처럼 컴포넌트는 살아 있지만 주인이 바뀐 경우를 잡습니다.
        /// </summary>
        public Func<bool> IsOwnerAlive { get; set; }

        /// <summary>보이는 프레임이 바뀔 때마다 오르는 값. 렌더러가 다시 그릴지 판단하는 데 씁니다.</summary>
        public int Version
        {
            get { return _version; }
        }

        /// <summary>한 번이라도 쓴 트랙 수(가장 큰 트랙 번호 + 1).</summary>
        public int TrackCount
        {
            get { return _tracks.Count; }
        }

        #endregion

        #region Constructors

        /// <param name="sheet">재생할 시트.</param>
        /// <param name="isOwnerAlive">모든 재생에 적용할 owner 술어. IsOwnerAlive 와 같습니다.</param>
        public SpriteAnimationState(SpriteSheetAsset sheet = null, Func<bool> isOwnerAlive = null)
        {
            _sheet = sheet;
            IsOwnerAlive = isOwnerAlive;
        }

        #endregion

        #region Public API - Play

        /// <summary>애니메이션을 바로 재생하고 핸들을 돌려줍니다. 같은 트랙의 기존 재생과 큐는 Interrupted 로 끝납니다.</summary>
        public SpriteAnimHandle Play(string animationName, bool loop = false, int track = 0)
        {
            return StartPlay(animationName, loop, track, false, 0f, null);
        }

        /// <summary>트랙의 지금 재생(과 큐)이 끝난 뒤 이어서 재생하도록 큐에 넣습니다.</summary>
        public SpriteAnimHandle Queue(string animationName, bool loop = false, int track = 0, float delay = 0f)
        {
            return StartPlay(animationName, loop, track, true, delay, null);
        }

        /// <summary>이 재생에만 IsOwnerAlive 대신 isOwnerAlive 를 적용해 바로 재생합니다.</summary>
        public SpriteAnimHandle PlayFor(Func<bool> isOwnerAlive, string animationName, bool loop = false, int track = 0)
        {
            return StartPlay(animationName, loop, track, false, 0f, isOwnerAlive);
        }

        /// <summary>이 재생에만 IsOwnerAlive 대신 isOwnerAlive 를 적용해 큐에 넣습니다.</summary>
        public SpriteAnimHandle QueueFor(Func<bool> isOwnerAlive, string animationName, bool loop = false, int track = 0, float delay = 0f)
        {
            return StartPlay(animationName, loop, track, true, delay, isOwnerAlive);
        }

        /// <summary>트랙의 재생과 큐를 Interrupted 로 끝내고 트랙을 비웁니다. 트랙 0 도 아무것도 그리지 않게 됩니다.</summary>
        public void ClearTrack(int track)
        {
            if (track < 0 || track >= _tracks.Count)
            {
                return;
            }

            Track target = _tracks[track];
            DetachAll(target, _scratch);
            target.Wait = 0d;
            SetFrame(target, -1);
            ResolveScratch(SpritePlayResult.Interrupted);
        }

        /// <summary>모든 트랙의 재생과 큐를 Interrupted 로 끝내고 비웁니다.</summary>
        public void ClearAll()
        {
            EndAll(SpritePlayResult.Interrupted);
        }

        /// <summary>
        /// 모든 재생의 추적을 Canceled 로 끝냅니다. 콜백은 더 오지 않지만 재생과 큐는 그대로 진행합니다. 풀에 반납할 때처럼 콜백만 끊을 때 씁니다.
        /// </summary>
        public void CancelAll()
        {
            for (int i = 0; i < _tracks.Count; i++)
            {
                Track track = _tracks[i];
                if (track.Current != null)
                {
                    _scratch.Add(track.Current);
                }

                //== AddRange 는 Unity 의 List 구현에서 임시 배열을 만들므로 직접 옮깁니다.
                for (int j = 0; j < track.Queue.Count; j++)
                {
                    _scratch.Add(track.Queue[j]);
                }
            }

            ResolveScratch(SpritePlayResult.Canceled);
        }

        /// <summary>
        /// 모든 재생과 큐를 OwnerInactive 로 끝내고 트랙을 비웁니다. 렌더러 컴포넌트가 꺼질 때 부릅니다.
        /// </summary>
        public void Deactivate()
        {
            EndAll(SpritePlayResult.OwnerInactive);
        }

        #endregion

        #region Public API - Swap

        /// <summary>
        /// 재생을 끊지 않고 시트를 바꿉니다. 스킨(색 바꾸기, 부품 덧씌우기, 통째 다른 그림)처럼 애니메이션 이름은 같고 그림만 다른 시트로 갈아입을 때 씁니다.
        /// 끊긴(Interrupted 로 끝난) 트랙 수를 돌려줍니다. 모두 이어지면 0 이고, Update 도중(이벤트·시작·반복·종료 콜백 안)이라 교체를 미뤘으면 -1 입니다.
        /// </summary>
        /// <remarks>
        /// <para>
        /// 트랙마다 지금 재생 중인 애니메이션을 새 시트에서 같은 이름으로 찾아, 경과 시간을 유지한 채 새 시간표로 이어 그립니다.
        /// 핸들, 콜백, 반복 여부, 큐, owner 술어는 그대로입니다. 바꾼 시각까지 이미 보낸 이벤트는 다시 보내지 않습니다(다음 Update 는 바꾼 시각 이후의 칸만 보냅니다).
        /// 아직 시작하지 않은 재생(Play 직후 첫 Update 전)은 다음 Update 에서 평소처럼 시작과 지금 칸의 이벤트를 보냅니다.
        /// </para>
        /// <para>
        /// 새 시트에 지금 재생의 이름이 없으면 그 트랙만 기존 Sheet 교체처럼 재생과 큐를 Interrupted 로 끝내고 비웁니다.
        /// 지금 재생은 있는데 큐의 어떤 재생만 없으면 그 큐 항목만 Interrupted 로 뺍니다.
        /// 재생이 끝나 마지막 프레임만 보여 주는 트랙은 같은 이름의 프레임을 새 시트에서 찾아 보여 주고, 없으면 비웁니다.
        /// </para>
        /// <para>
        /// 길이가 다르면 FoldSwapTime 규칙으로 경과 시간을 새 길이 안으로 접습니다. 스킨 시트끼리는 길이가 같다는 전제이며, 다를 때는 접힌 지점 이후의 이벤트가 한 번 더 나올 수 있습니다.
        /// 같은 시트를 넘기면 아무것도 하지 않습니다. null 을 넘기면 모든 트랙이 끊깁니다.
        /// </para>
        /// <para>
        /// Update 도중(이벤트·시작·반복·종료 콜백 안)에 부르면 바로 바꾸지 않고 그 Update 가 끝날 때 바꿉니다(-1 을 돌려주고 HasPendingSwap 이 true). 그 Update 의 남은 진행과 이벤트는 이전 시간표로 마치고,
        /// 마친 시각을 기준으로 위 규칙대로 이어집니다. 여러 번 부르면 마지막 것만 적용합니다. 그 사이 Sheet 에 대입하면(지금 시트를 다시 대입해도) 미룬 교체는 취소됩니다.
        /// 미루는 동안 Sheet 는 이전 시트를 돌려주고, 실제로 바꾸면 SheetSwapped 가 옵니다. Update 밖의 콜백(Stop 등이 바로 부르는 콜백)에서는 바로 바꿉니다.
        /// </para>
        /// <para>
        /// 반복 재생 뒤 큐가 기다리는 중이면 넘어갈 시각(바퀴 경계 + delay)의 바퀴 번호를 유지한 채 새 길이로 옮깁니다. 길이가 같으면 그대로입니다.
        /// </para>
        /// <para>
        /// 할당: 기록과 큐는 그대로 쓰고 풀링한 목록만 써서 할당하지 않습니다. 새 시트의 시간표를 처음 만드는 비용은 있으니, 교체 순간의 스파이크를 피하려면 미리 SpriteSheetAsset.Prewarm 을 부르세요.
        /// </para>
        /// </remarks>
        public int SwapSheet(SpriteSheetAsset sheet)
        {
            if (_isUpdating)
            {
                _hasPendingSwap = true;
                _pendingSwap = sheet;
                return -1;
            }

            if (ReferenceEquals(_sheet, sheet))
            {
                return 0;
            }

            SpriteSheetAsset previous = _sheet;
            _sheet = sheet;
            int interrupted = 0;

            for (int i = 0; i < _tracks.Count; i++)
            {
                Track track = _tracks[i];
                Entry current = track.Current;
                if (current != null)
                {
                    CompiledClip next = sheet != null ? sheet.GetCompiled(current.ClipName) : null;
                    if (next == null)
                    {
                        //== 지금 재생을 이어 갈 수 없으면 기존 Sheet 교체처럼 그 트랙 전체를 끝냅니다.
                        DetachAll(track, _scratch);
                        track.Wait = 0d;
                        SetFrame(track, -1);
                        interrupted++;
                        continue;
                    }

                    double oldDuration = current.Clip.Duration;
                    bool hadStop = current.Loop && !double.IsPositiveInfinity(current.StopAt);
                    float oldHeadDelay = track.Queue.Count > 0 ? track.Queue[0].Delay : 0f;
                    current.Clip = next;
                    current.Time = FoldSwapTime(current.Time, oldDuration, next.Duration, current.Loop);
                    SwapQueue(track, sheet);

                    //== 반복 재생 뒤에 큐가 있으면 넘어갈 시각을 새 길이로 다시 정합니다.
                    if (current.Loop && track.Queue.Count > 0)
                    {
                        float headDelay = track.Queue[0].Delay;
                        if (!hadStop)
                        {
                            SetLoopStop(current, headDelay);
                        }
                        else if (oldDuration != next.Duration || oldHeadDelay != headDelay)
                        {
                            current.StopAt = MoveLoopStop(current.StopAt, oldDuration, oldHeadDelay, next.Duration, headDelay, current.Time);
                        }
                    }
                    else if (current.Loop)
                    {
                        current.StopAt = double.PositiveInfinity;
                    }

                    track.Frame = FrameAt(current, current.Time);
                    continue;
                }

                //== 재생이 없으면(큐 대기 중이거나 끝난 재생의 마지막 프레임을 보여 주는 중) 큐를 옮기고 보이는 프레임을 이름으로 다시 찾습니다.
                SwapQueue(track, sheet);
                SpriteFrame shown = previous != null ? previous.GetFrame(track.Frame) : null;
                track.Frame = shown != null && sheet != null ? sheet.FindFrameIndex(shown.name) : -1;
            }

            //== 같은 프레임 번호라도 시트가 달라 그림이 다르므로 렌더러가 다시 그리게 합니다.
            _version++;
            SheetSwapped?.Invoke(sheet);
            ResolveScratch(SpritePlayResult.Interrupted);
            return interrupted;
        }

        /// <summary>
        /// 반복 재생의 넘어갈 시각(바퀴 경계 k × 길이 + delay)을 새 길이로 옮기는 규칙입니다. 바퀴 번호 k 는 유지하고, 결과가 지금 시각보다 이르면 지금 시각으로 둡니다(다음 Update 에서 넘어감).
        /// 이미 바퀴가 끝나 delay 를 기다리는 중에 바꿔도 한 바퀴 더 돌지 않습니다.
        /// </summary>
        public static double MoveLoopStop(double stopAt, double oldDuration, double oldDelay, double newDuration, double newDelay, double time)
        {
            if (!(oldDuration > 0d) || !(newDuration > 0d) || double.IsInfinity(stopAt))
            {
                return stopAt;
            }

            double boundary = Math.Round((stopAt - oldDelay) / oldDuration);
            return Math.Max(time, boundary * newDuration + newDelay);
        }

        /// <summary>
        /// SwapSheet 가 경과 시간을 새 길이에 맞추는 규칙입니다. 길이가 같으면 그대로입니다.
        /// 반복이면 지금까지 돈 바퀴 수는 유지하고 바퀴 안 위치를 새 길이로 나눈 나머지로 접습니다(바퀴 수를 지켜야 OnLoop 와 큐 전환 시각이 어긋나지 않음).
        /// 반복이 아니면 새 길이로 자릅니다(넘었으면 다음 Update 에서 끝남).
        /// </summary>
        public static double FoldSwapTime(double time, double oldDuration, double newDuration, bool loop)
        {
            if (!(time > 0d) || double.IsInfinity(time) || !(newDuration > 0d))
            {
                return 0d;
            }

            if (oldDuration == newDuration)
            {
                return time;
            }

            if (!loop)
            {
                return Math.Min(time, newDuration);
            }

            if (!(oldDuration > 0d))
            {
                return time % newDuration;
            }

            double cycle = CycleOf(time, oldDuration);
            double phase = time - cycle * oldDuration;
            double folded = phase - CycleOf(phase, newDuration) * newDuration;
            return cycle * newDuration + folded;
        }

        #endregion

        #region Public API - Update

        /// <summary>시간을 진행합니다. 렌더러 컴포넌트가 매 프레임 부릅니다. NaN, 무한대, 음수는 0 으로 봅니다.</summary>
        public void Update(float deltaTime)
        {
            //== 콜백 안에서 Update 하면 방금 Play 한 재생이 핸들을 돌려주기도 전에 시작해 이어 건 콜백이 첫 이벤트를 놓칩니다.
            if (_isUpdating || _callbackDepth > 0)
            {
                Log.Warning("[SpriteAnimation] 콜백 안에서 Update 를 다시 불러 무시합니다.", LogColor.Yellow);
                return;
            }

            _isUpdating = true;
            try
            {
                //== 공통 owner 술어는 이번 Update 에서 한 번만 부르고, 따로 술어를 받은 재생만 각자 확인합니다.
                int sharedAlive = 0;
                for (int i = 0; i < _tracks.Count; i++)
                {
                    CheckAlive(_tracks[i], ref sharedAlive);
                }

                if (!IsPaused)
                {
                    double delta = (double)deltaTime * _timeScale;
                    if (!(delta > 0d) || double.IsInfinity(delta))
                    {
                        delta = 0d;
                    }

                    for (int i = 0; i < _tracks.Count; i++)
                    {
                        UpdateTrack(_tracks[i], delta);
                    }
                }
            }
            finally
            {
                _isUpdating = false;
            }

            //== Update 도중 부른 SwapSheet 를 이제 적용합니다(진행이 끝나 훑는 중인 시간표가 없음).
            if (_hasPendingSwap)
            {
                SpriteSheetAsset pending = _pendingSwap;
                _hasPendingSwap = false;
                _pendingSwap = null;
                SwapSheet(pending);
            }

            //== 콜백 안에서만 Play 하는 흐름(끝나면 다음 동작)에서도 기록이 쌓이지 않게 Update 끝에서도 정리합니다.
            ReleaseFinished();
        }

        #endregion

        #region Public API - Query

        /// <summary>트랙에 보이는 시트 프레임 번호. 아무것도 그리지 않으면 -1.</summary>
        public int GetFrameIndex(int track)
        {
            return track >= 0 && track < _tracks.Count ? _tracks[track].Frame : -1;
        }

        /// <summary>트랙에 보이는 프레임. 아무것도 그리지 않으면 null.</summary>
        public SpriteFrame GetFrame(int track)
        {
            return _sheet != null ? _sheet.GetFrame(GetFrameIndex(track)) : null;
        }

        /// <summary>트랙에 보이는 스프라이트. 아무것도 그리지 않으면 null.</summary>
        public Sprite GetSprite(int track)
        {
            return GetFrame(track)?.sprite;
        }

        /// <summary>트랙에서 지금 재생 중인 애니메이션 이름. 없으면 빈 문자열.</summary>
        public string GetCurrentAnimationName(int track = 0)
        {
            Entry current = track >= 0 && track < _tracks.Count ? _tracks[track].Current : null;
            return current != null ? current.ClipName : string.Empty;
        }

        /// <summary>트랙이 무언가를 재생 중이거나 큐에 기다리는 재생이 있는지.</summary>
        public bool IsPlaying(int track = 0)
        {
            if (track < 0 || track >= _tracks.Count)
            {
                return false;
            }

            return _tracks[track].Current != null || _tracks[track].Queue.Count > 0;
        }

        /// <summary>트랙의 지금 재생이 시작된 뒤 흐른 시간(초). 반복이면 바퀴를 모두 더한 값입니다. 재생이 없으면 0.</summary>
        public float GetTime(int track = 0)
        {
            Entry current = track >= 0 && track < _tracks.Count ? _tracks[track].Current : null;
            return current != null ? (float)current.Time : 0f;
        }

        /// <summary>
        /// 트랙에 보이는 프레임의 기준점 위치(피벗에서 떨어진 픽셀). 기준점이나 프레임이 없으면 false.
        /// 월드 위치는 렌더러 컴포넌트에서 구하세요.
        /// </summary>
        public bool TryGetSocket(int track, string socketName, out Vector2 pixelOffset)
        {
            SpriteSocket socket = GetFrame(track)?.FindSocket(socketName);
            pixelOffset = socket != null ? socket.position : Vector2.zero;
            return socket != null;
        }

        #endregion

        #region Public API - Seek

        /// <summary>
        /// 트랙의 지금 재생을 seconds 초 지점으로 옮깁니다. 지나친 이벤트는 보내지 않습니다.
        /// Play 직후 첫 Update 전에 옮기면, 첫 Update 는 옮긴 지점의 칸 이벤트를 보냅니다.
        /// </summary>
        public void SetTime(int track, float seconds)
        {
            if (float.IsNaN(seconds) || float.IsInfinity(seconds))
            {
                return;
            }

            SetTimeCore(track, seconds);
        }

        /// <summary>트랙의 지금 재생을 지금 바퀴 안의 비율(0~1) 지점으로 옮깁니다. 지나친 이벤트는 보내지 않습니다.</summary>
        public void SetNormalizedTime(int track, float normalized)
        {
            Entry current = track >= 0 && track < _tracks.Count ? _tracks[track].Current : null;
            if (current == null || float.IsNaN(normalized))
            {
                return;
            }

            //== float 로 바꾸면 바퀴 경계 아래로 반올림될 수 있어 double 그대로 옮깁니다.
            double duration = current.Clip.Duration;
            double cycleStart = current.Loop ? CycleOf(current.Time, duration) * duration : 0d;
            SetTimeCore(track, cycleStart + Mathf.Clamp01(normalized) * duration);
        }

        #endregion

        #region Private Helpers - Swap

        //== 큐의 재생마다 새 시트의 시간표로 바꾸고, 없는 이름은 큐에서 빼 끝낼 목록(_scratch)에 넣습니다. 앞에서부터 순서를 지켜 옮깁니다.
        private void SwapQueue(Track track, SpriteSheetAsset sheet)
        {
            int write = 0;
            for (int read = 0; read < track.Queue.Count; read++)
            {
                Entry queued = track.Queue[read];
                CompiledClip next = sheet != null ? sheet.GetCompiled(queued.ClipName) : null;
                if (next == null)
                {
                    MarkOffTrack(queued);
                    _scratch.Add(queued);
                    continue;
                }

                queued.Clip = next;
                track.Queue[write++] = queued;
            }

            //== RemoveRange 는 할당하지 않습니다.
            if (write < track.Queue.Count)
            {
                track.Queue.RemoveRange(write, track.Queue.Count - write);
            }
        }

        #endregion

        #region Private Helpers - Seek

        private void SetTimeCore(int track, double seconds)
        {
            Entry current = track >= 0 && track < _tracks.Count ? _tracks[track].Current : null;
            if (current == null)
            {
                return;
            }

            Track target = _tracks[track];
            //== 반복 재생도 너무 큰 시각이면 시간을 더해도 값이 바뀌지 않아 멈추므로 1억 바퀴로 제한합니다.
            double limit = current.Loop ? current.Clip.Duration * 1e8 : current.Clip.Duration;
            current.Time = Math.Max(0d, Math.Min(seconds, limit));

            //== 반복 재생 뒤에 큐가 있으면 옮긴 지점의 바퀴를 기준으로 넘어갈 시각을 다시 정합니다.
            if (current.Loop && target.Queue.Count > 0)
            {
                SetLoopStop(current, target.Queue[0].Delay);
            }

            SetFrame(target, FrameAt(current, current.Time));
        }

        #endregion

        #region IAnimationHandleSource

        //== 공통 핸들(AnimationHandle)이 부르는 쪽입니다. SpritePlayResult 와 AnimationEndReason 은 값의 순서가 같아 그대로 바꿉니다.
        bool IAnimationHandleSource.IsActive(long id)
        {
            return IsActiveEntry(id);
        }

        void IAnimationHandleSource.AddEnd(long id, Action<AnimationEndReason> callback)
        {
            if (callback == null || !_entryById.TryGetValue(id, out Entry entry))
            {
                return;
            }

            if (entry.IsResolved)
            {
                InvokeOnce(callback, (AnimationEndReason)entry.Result);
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
            if (callback != null && TryGetPending(id, out Entry entry))
            {
                entry.AnyEvents.Add(new AnyEventCallback(callback));
            }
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

        #region Internal API - Handle

        internal bool IsActiveEntry(long id)
        {
            return _entryById.TryGetValue(id, out Entry entry) && !entry.IsResolved;
        }

        internal void AddStart(long id, Action callback)
        {
            if (callback != null && TryGetPending(id, out Entry entry) && !entry.IsStarted)
            {
                entry.Starts.Add(callback);
            }
        }

        internal void AddEnd(long id, Action<SpritePlayResult> callback)
        {
            if (callback == null || !_entryById.TryGetValue(id, out Entry entry))
            {
                return;
            }

            if (entry.IsResolved)
            {
                InvokeOnce(callback, entry.Result);
                return;
            }

            entry.Ends.Add(new EndCallback(callback));
        }

        internal void AddComplete(long id, Action callback)
        {
            if (callback == null || !_entryById.TryGetValue(id, out Entry entry))
            {
                return;
            }

            if (entry.IsResolved)
            {
                if (entry.Result == SpritePlayResult.Completed)
                {
                    InvokeOnce(callback);
                }

                return;
            }

            entry.Completes.Add(callback);
        }

        internal void AddInterrupt(long id, Action callback)
        {
            if (callback == null || !_entryById.TryGetValue(id, out Entry entry))
            {
                return;
            }

            if (entry.IsResolved)
            {
                if (entry.Result == SpritePlayResult.Interrupted)
                {
                    InvokeOnce(callback);
                }

                return;
            }

            entry.Interrupts.Add(callback);
        }

        internal void AddLoop(long id, Action callback)
        {
            if (callback != null && TryGetPending(id, out Entry entry))
            {
                entry.Loops.Add(callback);
            }
        }

        internal void AddEvent(long id, string eventName, Action<SpriteEvent> callback)
        {
            if (callback != null && TryGetSubscribers(id, eventName, out List<EventCallback> subscribers))
            {
                subscribers.Add(new EventCallback(callback));
            }
        }

        internal void AddEvent(long id, string eventName, Action callback)
        {
            if (callback != null && TryGetSubscribers(id, eventName, out List<EventCallback> subscribers))
            {
                subscribers.Add(new EventCallback(callback));
            }
        }

        //== 이벤트 이름의 구독자 목록. 기록과 함께 풀에서 재사용되므로 같은 이름은 처음 한 번만 만듭니다.
        private bool TryGetSubscribers(long id, string eventName, out List<EventCallback> subscribers)
        {
            subscribers = null;
            if (string.IsNullOrEmpty(eventName) || !TryGetPending(id, out Entry entry))
            {
                return false;
            }

            WarnIfUnknownEvent(entry, eventName);
            if (!entry.EventCallbacks.TryGetValue(eventName, out subscribers))
            {
                subscribers = new List<EventCallback>();
                entry.EventCallbacks.Add(eventName, subscribers);
            }

            return true;
        }

        internal void AddAnyEvent(long id, Action<SpriteEvent> callback)
        {
            if (callback != null && TryGetPending(id, out Entry entry))
            {
                entry.AnyEvents.Add(new AnyEventCallback(callback));
            }
        }

        internal void Cancel(long id)
        {
            if (_entryById.TryGetValue(id, out Entry entry))
            {
                Resolve(entry, SpritePlayResult.Canceled);
            }
        }

#if COCOALIB_UNITASK
        internal UniTask<SpritePlayResult> WaitAsync(long id, CancellationToken cancellationToken)
        {
            if (!_entryById.TryGetValue(id, out Entry entry))
            {
                return UniTask.FromResult(SpritePlayResult.Canceled);
            }

            if (entry.IsResolved)
            {
                return UniTask.FromResult(entry.Result);
            }

            if (entry.Completion == null)
            {
                entry.Completion = new UniTaskCompletionSource<SpritePlayResult>();
            }

            return cancellationToken.CanBeCanceled
                ? entry.Completion.Task.AttachExternalCancellation(cancellationToken)
                : entry.Completion.Task;
        }
#endif

        #endregion

        #region Private Helpers - Start

        private SpriteAnimHandle StartPlay(string animationName, bool loop, int trackIndex, bool isQueue, float delay, Func<bool> alive)
        {
            ReleaseFinished();

            Entry entry = Rent();
            entry.ClipName = animationName ?? string.Empty;
            entry.Loop = loop;
            entry.Track = trackIndex;
            entry.Delay = delay > 0f && !float.IsInfinity(delay) ? delay : 0f;
            entry.IsAlive = alive;
            _entryById.Add(entry.Id, entry);

            if (trackIndex < 0 || trackIndex >= MaxTracks)
            {
                Log.Warning($"[SpriteAnimation] 트랙 {trackIndex} 는 쓸 수 없습니다(0~{MaxTracks - 1}). '{animationName}' 을 재생하지 않습니다.", LogColor.Yellow);
                Resolve(entry, SpritePlayResult.AnimationNotFound);
                return new SpriteAnimHandle(this, entry.Id);
            }

            entry.Clip = _sheet != null ? _sheet.GetCompiled(animationName) : null;
            if (entry.Clip == null)
            {
                string sheetName = _sheet != null ? _sheet.name : "(시트 없음)";
                Log.Warning($"[SpriteAnimation] '{sheetName}' 에 애니메이션 '{animationName}' 이 없거나 프레임이 비어 있습니다.", LogColor.Yellow);
                Resolve(entry, SpritePlayResult.AnimationNotFound);
                return new SpriteAnimHandle(this, entry.Id);
            }

            Track track = GetOrCreateTrack(trackIndex);
            if (isQueue)
            {
                Enqueue(track, entry);
                return new SpriteAnimHandle(this, entry.Id);
            }

            //== 새 재생을 먼저 트랙에 올린 뒤 이전 재생들을 끝냅니다. 이전 재생의 콜백이 다시 Play 해도 새 재생을 정상적으로 끝낼 수 있습니다.
            DetachAll(track, _scratch);
            track.Current = entry;
            track.Wait = 0d;
            entry.IsOnTrack = true;
            SetFrame(track, FrameAt(entry, 0d));
            ResolveScratch(SpritePlayResult.Interrupted);
            return new SpriteAnimHandle(this, entry.Id);
        }

        private void Enqueue(Track track, Entry entry)
        {
            entry.IsOnTrack = true;
            if (track.Current == null && track.Queue.Count == 0)
            {
                //== 비어 있거나 끝난 재생의 마지막 프레임을 보여 주는 중이면 지금부터 delay 초 뒤에 시작합니다.
                track.Queue.Add(entry);
                track.Wait = entry.Delay;
                return;
            }

            //== 반복 중인 재생 뒤에 처음 들어온 큐는, 지금 바퀴가 끝나는 시점부터 delay 초 뒤로 넘어갈 시각을 정합니다.
            if (track.Queue.Count == 0 && track.Current != null && track.Current.Loop)
            {
                SetLoopStop(track.Current, entry.Delay);
            }

            track.Queue.Add(entry);
        }

        private static void SetLoopStop(Entry loopEntry, float delay)
        {
            double duration = loopEntry.Clip.Duration;
            loopEntry.StopAt = (CycleOf(loopEntry.Time, duration) + 1d) * duration + delay;
        }

        //== c * d <= t 를 만족하는 가장 큰 c. t / d 의 부동소수 오차로 바퀴 경계에서 한 바퀴 모자라게 세지 않게 보정합니다.
        private static double CycleOf(double time, double duration)
        {
            double cycle = Math.Floor(time / duration);
            if ((cycle + 1d) * duration <= time)
            {
                cycle += 1d;
            }
            else if (cycle * duration > time)
            {
                cycle -= 1d;
            }

            return cycle;
        }

        #endregion

        #region Private Helpers - Update

        private void UpdateTrack(Track track, double delta)
        {
            double remaining = delta;
            int transitions = 0;

            //== 반복 한계는 큐의 재생을 시작한 횟수로 셉니다. 한계에 닿으면 남은 시간은 버리고 다음 Update 에서 이어 갑니다.
            while (transitions < MaxTransitionsPerUpdate)
            {
                Entry entry = track.Current;
                if (entry == null)
                {
                    if (track.Queue.Count == 0)
                    {
                        return;
                    }

                    if (remaining < track.Wait)
                    {
                        track.Wait -= remaining;
                        return;
                    }

                    remaining -= track.Wait;
                    track.Wait = 0d;
                    transitions++;
                    entry = StartQueued(track);
                    if (track.Current != entry)
                    {
                        //== 시작 콜백 안에서 같은 트랙을 다시 Play 했습니다. 새 재생은 다음 Update 부터 진행합니다.
                        return;
                    }

                    continue;
                }

                if (!entry.IsStarted)
                {
                    //== Play 로 시작한 재생은 첫 Update 에서 시작과 지금 칸의 이벤트만 보내고 시간을 흘리지 않습니다.
                    entry.IsStarted = true;
                    FireStart(entry);
                    if (track.Current == entry)
                    {
                        FireStep(entry, StepAt(entry, entry.Time));
                    }

                    return;
                }

                double end = entry.Loop ? entry.StopAt : entry.Clip.Duration;
                double from = entry.Time;
                double to = from + remaining;
                bool isEnding = to >= end;
                double target = isEnding ? end : to;

                if (!FireRange(track, entry, from, target, isEnding))
                {
                    return;
                }

                entry.Time = target;
                SetFrame(track, FrameAt(entry, target));
                if (!isEnding)
                {
                    return;
                }

                remaining = to - end;
                FinishCurrent(track, entry);
                if (track.Current != null)
                {
                    //== 종료 콜백 안에서 같은 트랙을 다시 Play 했습니다.
                    return;
                }
            }
        }

        private Entry StartQueued(Track track)
        {
            Entry entry = track.Queue[0];
            track.Queue.RemoveAt(0);
            track.Current = entry;
            entry.IsStarted = true;
            entry.Time = 0d;

            //== 반복 재생 뒤에 이미 큐가 있으면 첫 바퀴가 끝나는 시점부터 다음 큐의 delay 뒤에 넘어갑니다.
            if (entry.Loop && track.Queue.Count > 0)
            {
                SetLoopStop(entry, track.Queue[0].Delay);
            }

            SetFrame(track, FrameAt(entry, 0d));
            FireStart(entry);
            if (track.Current == entry)
            {
                FireStep(entry, 0);
            }

            return entry;
        }

        private void FinishCurrent(Track track, Entry entry)
        {
            track.Current = null;
            MarkOffTrack(entry);

            if (track.Queue.Count > 0)
            {
                //== 반복 재생은 delay 를 StopAt 에 이미 넣었습니다.
                track.Wait = entry.Loop ? 0d : track.Queue[0].Delay;
            }
            else if (entry.Track != 0)
            {
                //== 위 레이어는 끝나면 비워 아래 레이어가 보이게 합니다. 트랙 0 은 마지막 프레임을 유지합니다.
                SetFrame(track, -1);
            }

            Resolve(entry, entry.Loop ? SpritePlayResult.Interrupted : SpritePlayResult.Completed);
        }

        //== (from, target] 사이에 시작하는 칸의 이벤트와 바퀴 경계를 순서대로 보냅니다. isEnding 이면 target 자체의 칸은 보내지 않습니다.
        //== 콜백 안에서 트랙이 바뀌면 false 를 돌려줍니다.
        private bool FireRange(Track track, Entry entry, double from, double target, bool isEnding)
        {
            if (!entry.Loop)
            {
                return FireSteps(track, entry, from, target, !isEnding);
            }

            double duration = entry.Clip.Duration;
            double cycleFrom = CycleOf(from, duration);
            double cycleTo = CycleOf(target, duration);
            double phaseFrom = from - cycleFrom * duration;
            double phaseTo = target - cycleTo * duration;

            int maxCatchUp = Math.Max(1, MaxCatchUpLoops);
            double crossed = cycleTo - cycleFrom;
            bool isSkipping = crossed > maxCatchUp;
            int wraps = isSkipping ? maxCatchUp : (int)crossed;
            if (isSkipping)
            {
                //== 오래된 바퀴를 건너뛰고, 남긴 첫 바퀴는 처음부터 보냅니다.
                phaseFrom = 0d;
                FireStep(entry, 0);
                if (track.Current != entry)
                {
                    return false;
                }
            }

            for (int wrap = 0; wrap < wraps; wrap++)
            {
                if (!FireSteps(track, entry, phaseFrom, duration, false))
                {
                    return false;
                }

                FireLoop(entry);
                if (track.Current != entry)
                {
                    return false;
                }

                phaseFrom = 0d;
                if (wrap == wraps - 1 && isEnding && phaseTo <= 0d)
                {
                    //== 넘어가는 시각이 바퀴 경계와 같으면 새 바퀴의 첫 칸은 보이지 않으므로 보내지 않습니다.
                    return true;
                }

                FireStep(entry, 0);
                if (track.Current != entry)
                {
                    return false;
                }
            }

            return FireSteps(track, entry, phaseFrom, phaseTo, !isEnding);
        }

        //== 한 바퀴 안에서 시작 시각이 (low, high] 인 칸(includeHigh 가 false 면 (low, high))의 이벤트를 보냅니다.
        private bool FireSteps(Track track, Entry entry, double low, double high, bool includeHigh)
        {
            CompiledClip clip = entry.Clip;
            for (int step = clip.FindStep(low) + 1; step < clip.StepCount; step++)
            {
                double start = clip.GetStart(step);
                if (start <= low)
                {
                    continue;
                }

                if (includeHigh ? start > high : start >= high)
                {
                    break;
                }

                FireStep(entry, step);
                if (track.Current != entry)
                {
                    return false;
                }
            }

            return true;
        }

        private void FireStep(Entry entry, int step)
        {
            SpriteEventKey[] keys = entry.Clip.GetEvents(step);
            if (keys == null)
            {
                return;
            }

            long id = entry.Id;
            for (int i = 0; i < keys.Length && IsPending(entry, id); i++)
            {
                SpriteEventKey key = keys[i];
                if (key == null || string.IsNullOrEmpty(key.name))
                {
                    continue;
                }

                SpriteEvent spriteEvent = new SpriteEvent(key.name, key.intValue, key.floatValue, key.stringValue, entry.ClipName, entry.Track);
                if (entry.EventCallbacks.TryGetValue(key.name, out List<EventCallback> subscribers))
                {
                    InvokeWhilePending(entry, id, subscribers, spriteEvent);
                }

                InvokeWhilePending(entry, id, entry.AnyEvents, spriteEvent);
            }
        }

        private void FireStart(Entry entry)
        {
            InvokeWhilePending(entry, entry.Id, entry.Starts);
            if (entry.Id != 0)
            {
                entry.Starts.Clear();
            }
        }

        private void FireLoop(Entry entry)
        {
            InvokeWhilePending(entry, entry.Id, entry.Loops);
        }

        private int StepAt(Entry entry, double time)
        {
            CompiledClip clip = entry.Clip;
            double duration = clip.Duration;
            if (!entry.Loop && time >= duration)
            {
                return clip.StepCount - 1;
            }

            return clip.FindStep(time - CycleOf(time, duration) * duration);
        }

        private int FrameAt(Entry entry, double time)
        {
            return entry.Clip.GetSheetFrame(StepAt(entry, time));
        }

        private void SetFrame(Track track, int frame)
        {
            if (track.Frame == frame)
            {
                return;
            }

            track.Frame = frame;
            _version++;
        }

        //== sharedAlive 는 공통 owner 술어의 결과입니다. 0 이면 아직 부르지 않았고, 1 이면 살아 있음, -1 이면 사라짐입니다.
        private void CheckAlive(Track track, ref int sharedAlive)
        {
            if (track.Current != null)
            {
                CheckAlive(track.Current, ref sharedAlive);
            }

            for (int i = 0; i < track.Queue.Count; i++)
            {
                CheckAlive(track.Queue[i], ref sharedAlive);
            }
        }

        private void CheckAlive(Entry entry, ref int sharedAlive)
        {
            if (entry.IsResolved)
            {
                return;
            }

            bool isAlive;
            if (entry.IsAlive != null)
            {
                isAlive = InvokeAlive(entry.IsAlive);
            }
            else
            {
                if (sharedAlive == 0)
                {
                    sharedAlive = InvokeAlive(IsOwnerAlive) ? 1 : -1;
                }

                isAlive = sharedAlive > 0;
            }

            if (!isAlive)
            {
                Resolve(entry, SpritePlayResult.OwnerInactive);

                //== 종료 콜백이 owner 상태를 바꿨을 수 있으므로 공통 술어는 다음 재생에서 다시 부릅니다.
                sharedAlive = 0;
            }
        }

        #endregion

        #region Private Helpers - Resolve

        private void Resolve(Entry entry, SpritePlayResult result)
        {
            if (entry.IsResolved)
            {
                return;
            }

            //== 완료나 중단이어도 주인이 사라졌으면 OwnerInactive 로 바꿔, 재사용된 오브젝트에 콜백이 가지 않게 합니다.
            if ((result == SpritePlayResult.Completed || result == SpritePlayResult.Interrupted) && !IsEntryAlive(entry))
            {
                result = SpritePlayResult.OwnerInactive;
            }

            entry.IsResolved = true;
            entry.Result = result;
            if (!entry.IsOnTrack)
            {
                _hasReleasable = true;
            }

            //== 기록은 콜백을 부르는 동안 풀로 돌아가지 않으므로(_callbackDepth) 목록을 그대로 돌며 부르고 끝나면 비웁니다.
            //== 이미 끝난 기록이라 콜백 안에서 새로 거는 종료 콜백은 목록에 쌓이지 않고 바로 불립니다.
#if COCOALIB_UNITASK
            UniTaskCompletionSource<SpritePlayResult> completion = entry.Completion;
#endif
            if (result == SpritePlayResult.Interrupted)
            {
                InvokeAll(entry.Interrupts);
            }
            else if (result == SpritePlayResult.Completed)
            {
                InvokeAll(entry.Completes);
            }

            InvokeAll(entry.Ends, result);
            entry.ClearCallbacks();
#if COCOALIB_UNITASK
            completion?.TrySetResult(result);
#endif
        }

        private bool IsEntryAlive(Entry entry)
        {
            return InvokeAlive(entry.IsAlive ?? IsOwnerAlive);
        }

        private bool InvokeAlive(Func<bool> alive)
        {
            if (alive == null)
            {
                return true;
            }

            //== 술어 안에서 Play 해도 처리 중인 기록이 재사용되지 않게 콜백과 같이 다룹니다.
            _callbackDepth++;
            try
            {
                return alive();
            }
            catch (Exception exception)
            {
                Log.Error($"[SpriteAnimation] owner 술어에서 예외 발생: {exception}", LogColor.Red);
                return false;
            }
            finally
            {
                _callbackDepth--;
            }
        }

        private void EndAll(SpritePlayResult result)
        {
            for (int i = 0; i < _tracks.Count; i++)
            {
                DetachAll(_tracks[i], _scratch);
                _tracks[i].Wait = 0d;
                SetFrame(_tracks[i], -1);
            }

            ResolveScratch(result);
        }

        //== 트랙의 지금 재생과 큐를 떼어 list 에 모읍니다. 콜백은 아직 부르지 않습니다.
        private void DetachAll(Track track, List<Entry> list)
        {
            if (track.Current != null)
            {
                MarkOffTrack(track.Current);
                list.Add(track.Current);
                track.Current = null;
            }

            for (int i = 0; i < track.Queue.Count; i++)
            {
                MarkOffTrack(track.Queue[i]);
                list.Add(track.Queue[i]);
            }

            track.Queue.Clear();
        }

        //== 트랙에서 뗀 기록이 이미 끝났다면 풀로 돌릴 수 있다고 표시합니다. 아직 끝나지 않았다면 Resolve 에서 표시합니다.
        private void MarkOffTrack(Entry entry)
        {
            entry.IsOnTrack = false;
            if (entry.IsResolved)
            {
                _hasReleasable = true;
            }
        }

        private void ResolveScratch(SpritePlayResult result)
        {
            if (_scratch.Count == 0)
            {
                return;
            }

            //== 콜백 안에서 다시 _scratch 를 쓸 수 있으므로 풀에서 빌린 리스트로 옮겨 처리합니다.
            List<Entry> entries = _listPool.Count > 0 ? _listPool.Pop() : new List<Entry>();
            for (int i = 0; i < _scratch.Count; i++)
            {
                entries.Add(_scratch[i]);
            }

            _scratch.Clear();
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    Resolve(entries[i], result);
                }
            }
            finally
            {
                entries.Clear();
                _listPool.Push(entries);
            }
        }

        #endregion

        #region Private Helpers - Pool

        private Entry Rent()
        {
            //== 풀에 넣을 때 이미 Reset 했으므로 새로 만든 기록만 초기화합니다.
            Entry entry;
            if (_pool.Count > 0)
            {
                entry = _pool.Pop();
            }
            else
            {
                entry = new Entry();
                entry.Reset();
            }

            entry.Id = ++_nextId;
            return entry;
        }

        //== 끝났고 트랙에도 없는 기록을 풀로 돌립니다. 핸들은 ID 로만 찾으므로 재사용해도 옛 핸들이 새 재생을 건드리지 않습니다.
        private void ReleaseFinished()
        {
            if (!_hasReleasable || _callbackDepth > 0 || _isUpdating)
            {
                return;
            }

            //== 아래에서 조건에 맞는 기록을 모두 돌려보내므로 표시를 지웁니다. 이후에 끝나는 기록은 다시 표시됩니다.
            _hasReleasable = false;
            _releaseBuffer.Clear();
            foreach (KeyValuePair<long, Entry> pair in _entryById)
            {
                if (pair.Value.IsResolved && !pair.Value.IsOnTrack)
                {
                    _releaseBuffer.Add(pair.Key);
                }
            }

            for (int i = 0; i < _releaseBuffer.Count; i++)
            {
                Entry entry = _entryById[_releaseBuffer[i]];
                _entryById.Remove(_releaseBuffer[i]);
                entry.Reset();
                _pool.Push(entry);
            }

            _releaseBuffer.Clear();
        }

        private bool TryGetPending(long id, out Entry entry)
        {
            return _entryById.TryGetValue(id, out entry) && !entry.IsResolved;
        }

        private static bool IsPending(Entry entry, long id)
        {
            return entry.Id == id && !entry.IsResolved;
        }

        private Track GetOrCreateTrack(int index)
        {
            while (_tracks.Count <= index)
            {
                _tracks.Add(new Track());
            }

            return _tracks[index];
        }

        #endregion

        #region Private Helpers - Safety

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private void WarnIfUnknownEvent(Entry entry, string eventName)
        {
            if (_sheet != null && !_sheet.HasEvent(entry.ClipName, eventName))
            {
                Log.Warning($"[SpriteAnimation] 애니메이션 '{entry.ClipName}' 에 이벤트 '{eventName}' 이 없습니다. 콜백이 호출되지 않습니다.", LogColor.Yellow);
            }
        }

        //== 구독자를 차례로 부르되, 앞 구독자가 재생을 끝내거나 취소하면 남은 구독자는 부르지 않습니다. 할당하지 않습니다.
        private void InvokeWhilePending(Entry entry, long id, List<Action> list)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count && IsPending(entry, id); i++)
            {
                _callbackDepth++;
                try
                {
                    list[i]();
                }
                catch (Exception exception)
                {
                    Log.Error($"[SpriteAnimation] 콜백에서 예외 발생: {exception}", LogColor.Red);
                }
                finally
                {
                    _callbackDepth--;
                }
            }
        }

        private void InvokeWhilePending<TCallback, T>(Entry entry, long id, List<TCallback> list, T value)
            where TCallback : struct, ICallback<T>
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count && IsPending(entry, id); i++)
            {
                _callbackDepth++;
                try
                {
                    list[i].Invoke(value);
                }
                catch (Exception exception)
                {
                    Log.Error($"[SpriteAnimation] 콜백에서 예외 발생: {exception}", LogColor.Red);
                }
                finally
                {
                    _callbackDepth--;
                }
            }
        }

        //== 종료 콜백 목록을 모두 부릅니다. 한 구독자의 예외가 나머지를 막지 않고, 할당하지 않습니다.
        //== 부르기 시작할 때의 개수만 부르므로 콜백 안에서 목록이 늘어나도 이번 호출에는 섞이지 않습니다.
        private void InvokeAll(List<Action> list)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count; i++)
            {
                InvokeOnce(list[i]);
            }
        }

        private void InvokeAll<TCallback, T>(List<TCallback> list, T value)
            where TCallback : struct, ICallback<T>
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count; i++)
            {
                _callbackDepth++;
                try
                {
                    list[i].Invoke(value);
                }
                catch (Exception exception)
                {
                    Log.Error($"[SpriteAnimation] 콜백에서 예외 발생: {exception}", LogColor.Red);
                }
                finally
                {
                    _callbackDepth--;
                }
            }
        }

        private void InvokeOnce(Action callback)
        {
            _callbackDepth++;
            try
            {
                callback();
            }
            catch (Exception exception)
            {
                Log.Error($"[SpriteAnimation] 콜백에서 예외 발생: {exception}", LogColor.Red);
            }
            finally
            {
                _callbackDepth--;
            }
        }

        private void InvokeOnce<T>(Action<T> callback, T value)
        {
            _callbackDepth++;
            try
            {
                callback(value);
            }
            catch (Exception exception)
            {
                Log.Error($"[SpriteAnimation] 콜백에서 예외 발생: {exception}", LogColor.Red);
            }
            finally
            {
                _callbackDepth--;
            }
        }

        #endregion
    }
}
