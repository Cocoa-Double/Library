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
    public sealed partial class SpriteAnimationState : IAnimationHandleSource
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
            public Func<bool> IsAlive;

            //== 결과와 종료 콜백(OnEnd, OnComplete, OnInterrupt), 기다리기.
            public readonly PlaybackCallbacks Callbacks = new PlaybackCallbacks();

            //== 콜백은 모두 리스트로 들고 기록과 함께 풀에서 재사용합니다. 멀티캐스트 델리게이트를 합치거나 GetInvocationList 로 펼치지 않아
            //== 등록과 호출에 할당이 없고, 구독자 사이에서 끝났는지 다시 확인할 수 있습니다.
            public readonly List<Action> Starts = new List<Action>();
            public readonly List<Action> Loops = new List<Action>();
            public readonly List<AnyEventCallback> AnyEvents = new List<AnyEventCallback>();
            public readonly Dictionary<string, List<EventCallback>> EventCallbacks = new Dictionary<string, List<EventCallback>>(StringComparer.Ordinal);

            //== 종료 콜백을 부른 뒤, 기다리는 쪽을 깨우기 전에 나머지 콜백 목록을 비웁니다. 한 번만 만들어 재사용합니다.
            public readonly Action ClearOtherCallbacks;

            public Entry()
            {
                ClearOtherCallbacks = ClearCallbacks;
            }

            public bool IsResolved
            {
                get { return Callbacks.IsResolved; }
            }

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
                IsAlive = null;
                Callbacks.Reset();
                ClearCallbacks();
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

        //== PlaybackCallbacks 가 종료 콜백을 부를 때 InvokeOnce(_callbackDepth 를 올리고 예외를 로그로 남김)를 쓰게 합니다.
        private sealed class CallbackInvoker : IPlaybackCallbackInvoker
        {
            private readonly SpriteAnimationState _state;

            public CallbackInvoker(SpriteAnimationState state)
            {
                _state = state;
            }

            public void Invoke(Action callback)
            {
                _state.InvokeOnce(callback);
            }

            public void Invoke(Action<AnimationEndReason> callback, AnimationEndReason reason)
            {
                _state.InvokeOnce(callback, reason);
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

        //== 종료 콜백(PlaybackCallbacks)을 _callbackDepth 를 올린 채 부릅니다.
        private readonly CallbackInvoker _invoker;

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
                EndAll(AnimationEndReason.Interrupted);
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
            _invoker = new CallbackInvoker(this);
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
            ResolveScratch(AnimationEndReason.Interrupted);
        }

        /// <summary>모든 트랙의 재생과 큐를 Interrupted 로 끝내고 비웁니다.</summary>
        public void ClearAll()
        {
            EndAll(AnimationEndReason.Interrupted);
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

            ResolveScratch(AnimationEndReason.Canceled);
        }

        /// <summary>
        /// 모든 재생과 큐를 OwnerInactive 로 끝내고 트랙을 비웁니다. 렌더러 컴포넌트가 꺼질 때 부릅니다.
        /// </summary>
        public void Deactivate()
        {
            EndAll(AnimationEndReason.OwnerInactive);
        }

        #endregion

        #region Public API - Update

        /// <summary>시간을 진행합니다. 렌더러 컴포넌트가 매 프레임 부릅니다. NaN, 무한대, 음수는 0 으로 봅니다.</summary>
        public void Update(float deltaTime)
        {
            //== 콜백 안에서 Update 하면 방금 Play 한 재생이 핸들을 돌려주기도 전에 시작해 이어 건 콜백이 첫 이벤트를 놓칩니다.
            if (_isUpdating || _callbackDepth > 0)
            {
                Log.Warning("[SpriteAnimation] 콜백 안에서 Update 를 다시 불러 무시합니다.");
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
                Log.Warning($"[SpriteAnimation] 트랙 {trackIndex} 는 쓸 수 없습니다(0~{MaxTracks - 1}). '{animationName}' 을 재생하지 않습니다.");
                Resolve(entry, AnimationEndReason.AnimationNotFound);
                return new SpriteAnimHandle(this, entry.Id);
            }

            entry.Clip = _sheet != null ? _sheet.GetCompiled(animationName) : null;
            if (entry.Clip == null)
            {
                string sheetName = _sheet != null ? _sheet.name : "(시트 없음)";
                Log.Warning($"[SpriteAnimation] '{sheetName}' 에 애니메이션 '{animationName}' 이 없거나 프레임이 비어 있습니다.");
                Resolve(entry, AnimationEndReason.AnimationNotFound);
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
            ResolveScratch(AnimationEndReason.Interrupted);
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

    }
}
