using System;
using UnityEngine;

using Cocoa.Lib.Common;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 스프라이트 시트 애니메이터의 공통 부분입니다. 재생 상태를 들고, 중앙 티커에서 시간을 진행하고, 바뀐 프레임을 트랙마다 그리게 합니다.
    /// SpriteRenderer 용 SpriteSheetAnimator 와 UI Image 용 SpriteSheetGraphic 이 이 클래스를 상속합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 켜질 때 티커에 등록하고 Initial Animation 이 있으면 재생합니다(켜기 전에 이미 Play 했다면 그 재생을 둡니다). 꺼질 때는 모든 재생을 OwnerInactive 로 끝내고 등록을 풉니다.
    /// 그래서 풀에 반납했다 다시 꺼낸 오브젝트도 이전 재생의 콜백을 받지 않고 처음 상태로 시작합니다.
    /// </para>
    /// <para>
    /// 트랙은 겹쳐 그리는 레이어입니다. 트랙 0 은 이 오브젝트의 렌더러에 그리고, 트랙 1 부터는 처음 쓰일 때 자식 렌더러를 만들어 위에 겹칩니다.
    /// </para>
    /// <para>
    /// Play, Queue 와 콜백 규칙은 SpriteAnimationState 와 같습니다. 직접 상태를 다루려면 State 를 쓰세요.
    /// IAnimationPlayer 를 구현하므로 Spine 과 같은 코드로 다룰 수 있습니다(공통 핸들은 AnimationHandle).
    /// </para>
    /// <para>
    /// 상속해서 Awake, OnEnable, OnDisable, OnDestroy 를 재정의하면 반드시 base 를 부르세요. 특히 OnDisable 과 OnDestroy 는 티커 등록을 풀어,
    /// 콜백 안에서 꺼지거나 파괴된 애니메이터를 그리지 않게 합니다. base 를 부르지 않으면 꺼진 뒤에도 진행하고 그립니다.
    /// </para>
    /// </remarks>
    public abstract class SpriteAnimatorBase : MonoBehaviour, ISpriteAnimationTickable, IAnimationPlayer
    {
        #region Nested Types

        /// <summary>시간을 재는 기준.</summary>
        public enum TimeMode
        {
            /// <summary>Time.timeScale 의 영향을 받습니다. 게임이 멈추면 애니메이션도 멈춥니다.</summary>
            [InspectorName("게임 시간 (timeScale 영향)")]
            Scaled,

            /// <summary>Time.timeScale 과 상관없이 진행합니다. 일시정지 메뉴의 UI 처럼 씁니다.</summary>
            [InspectorName("실제 시간 (timeScale 무시)")]
            Unscaled
        }

        #endregion

        #region Constants

        //== 트랙에 그린 프레임을 아직 모른다는 표시. 프레임 번호(-1 이상)와 겹치지 않습니다.
        private const int UnknownFrame = int.MinValue;

        #endregion

        #region Serialized Fields

        [Tooltip("재생할 스프라이트 시트.")]
        [SerializeField] private SpriteSheetAsset _sheet;

        [Tooltip("켜질 때 자동으로 재생할 애니메이션. 비우면 재생하지 않습니다.")]
        [SpriteAnimationName]
        [SerializeField] private string _initialAnimation;

        [Tooltip("자동 재생을 반복할지.")]
        [SerializeField] private bool _initialLoop = true;

        [Tooltip("자동 재생을 한 바퀴 중 아무 지점에서 시작합니다. 같은 애니메이션을 쓰는 개체가 많을 때 움직임이 똑같이 맞지 않게 합니다.")]
        [SerializeField] private bool _randomStartTime;

        [Tooltip("재생 속도 배율.")]
        [SerializeField] private float _timeScale = 1f;

        [Tooltip("시간을 재는 기준.")]
        [SerializeField] private TimeMode _timeMode = TimeMode.Scaled;

        #endregion

        #region Fields

        private SpriteAnimationState _state;
        private int _appliedVersion = -1;
        private int _appliedTrackCount;
        private int _tickerIndex = -1;

        //== 트랙마다 마지막으로 그린 시트 프레임 번호. 프레임이 바뀐 트랙만 다시 그립니다.
        private readonly int[] _appliedFrames = CreateAppliedFrames();

        //== _appliedFrames 를 그릴 때의 시트. State.Sheet 를 직접 바꾸면 같은 번호라도 스프라이트가 다르므로 모두 다시 그립니다.
        private SpriteSheetAsset _appliedSheet;

        //== 마지막으로 판정한 컬링 결과. 프레임이 바뀌지 않은 Tick 에서는 다시 묻지 않고 이 값을 씁니다.
        private bool _isCulled;

        #endregion

        #region Properties

        /// <summary>재생 상태. 콜백과 트랙을 직접 다룰 때 씁니다.</summary>
        public SpriteAnimationState State
        {
            get
            {
                EnsureState();
                return _state;
            }
        }

        /// <summary>
        /// 재생할 시트. 바꾸면 모든 재생이 Interrupted 로 끝나고 트랙이 비워집니다. 대입하면 보류 중인 SwapSheet 는 취소됩니다(지금 시트를 다시 대입해도).
        /// SwapSheet 를 미루는 동안에는 이전 시트를 돌려주고, State 가 실제로 바꿀 때 함께 바뀝니다.
        /// </summary>
        public SpriteSheetAsset Sheet
        {
            get { return _sheet; }
            set
            {
                _sheet = value;
                State.Sheet = value;

                //== 같은 프레임 번호라도 시트가 다르면 스프라이트가 다르므로 모든 트랙을 다시 그립니다.
                RefreshFrames();
            }
        }

        /// <summary>
        /// 재생을 끊지 않고 시트를 바꿉니다. 스킨처럼 애니메이션 이름이 같은 시트로 갈아입힐 때 씁니다. 끊긴 트랙 수를 돌려줍니다
        /// (모두 이어지면 0, Update 도중(이벤트·시작·반복·종료 콜백 안)이라 그 Update 가 끝날 때로 미뤘으면 -1).
        /// </summary>
        /// <remarks>
        /// Sheet 를 바꾸는 것과 달리 트랙마다 지금 애니메이션과 경과 시간, 핸들과 콜백을 그대로 두고 새 시트의 같은 이름으로 이어 그립니다.
        /// 바꾼 시각까지 이미 보낸 이벤트는 다시 보내지 않습니다. 새 시트에 그 이름이 없는 트랙만 Interrupted 로 끝납니다.
        /// 미루는 동안 Sheet 와 HasClip 은 이전 시트 기준이고, State 가 바꿀 때(SheetSwapped) 함께 바뀌어 다음 그리기에서 새 그림이 나옵니다.
        /// 같은 콜백에서 Sheet 에 대입하면 미룬 교체는 취소됩니다.
        /// 자세한 규칙은 SpriteAnimationState.SwapSheet 를 보세요. 교체 순간의 스파이크를 피하려면 로딩 때 새 시트의 Prewarm 을 부르세요.
        /// <code>
        /// _animator.SwapSheet(_pinkYukataSheet); // idle 2.3 초 지점이면 새 시트의 2.3 초 그림부터 이어집니다.
        /// </code>
        /// </remarks>
        public int SwapSheet(SpriteSheetAsset sheet)
        {
            //== _sheet 는 State 가 실제로 바꿀 때 OnStateSheetSwapped 가 맞춥니다. 미뤘으면(-1) 그때까지 이전 시트를 유지해 OnValidate 가 강제로 교체하지 않게 합니다.
            int interrupted = State.SwapSheet(sheet);
            if (interrupted >= 0)
            {
                //== 같은 프레임 번호라도 시트가 다르면 스프라이트가 다르므로 모든 트랙을 다시 그립니다.
                RefreshFrames();
            }

            return interrupted;
        }

        /// <summary>재생 속도 배율. 0 이면 멈춥니다.</summary>
        public float TimeScale
        {
            get { return _timeScale; }
            set
            {
                _timeScale = value;
                State.TimeScale = value;
            }
        }

        /// <summary>시간을 재는 기준.</summary>
        public TimeMode TimeSource
        {
            get { return _timeMode; }
            set { _timeMode = value; }
        }

        /// <summary>모든 재생에 적용할 owner 술어. false 가 되면 진행 중인 재생은 OwnerInactive 로 끝납니다. State.IsOwnerAlive 와 같습니다.</summary>
        public Func<bool> IsOwnerAlive
        {
            get { return State.IsOwnerAlive; }
            set { State.IsOwnerAlive = value; }
        }

        /// <summary>true 면 시간을 진행하지 않습니다.</summary>
        public bool IsPaused
        {
            get { return State.IsPaused; }
            set { State.IsPaused = value; }
        }

        /// <summary>켜질 때 자동으로 재생할 애니메이션.</summary>
        public string InitialAnimation
        {
            get { return _initialAnimation; }
            set { _initialAnimation = value; }
        }

        /// <inheritdoc/>
        int ISpriteAnimationTickable.TickerIndex
        {
            get { return _tickerIndex; }
            set { _tickerIndex = value; }
        }

        #endregion

        #region Unity Messages

        protected virtual void Awake()
        {
            EnsureState();
        }

        protected virtual void OnEnable()
        {
            EnsureState();
            SpriteAnimationTicker.Register(this);
            PlayInitial();

            //== 풀에 반납하며 렌더러의 스프라이트를 비웠을 수 있으므로 프레임 번호가 같아도 모든 트랙을 다시 그립니다.
            RefreshFrames();
        }

        protected virtual void OnDisable()
        {
            SpriteAnimationTicker.Unregister(this);

            //== 꺼진 동안의 재생은 OwnerInactive 로 끝냅니다. 풀에서 다시 꺼냈을 때 이전 주인의 콜백이 오지 않게 합니다.
            _state?.Deactivate();
        }

        protected virtual void OnDestroy()
        {
            SpriteAnimationTicker.Unregister(this);

            //== 꺼진 채 Play 한 뒤 파괴되면 OnDisable 이 다시 오지 않으므로 여기서도 끝냅니다. 한 번도 켜진 적 없는 오브젝트는 Unity 가 OnDestroy 를 보내지 않습니다.
            _state?.Deactivate();
        }

#if UNITY_EDITOR
        protected virtual void OnValidate()
        {
            //== 미리보기는 에디터 도구가 맡습니다. 여기서 렌더러를 바꾸면 씬과 프리팹이 몰래 바뀌므로 상태만 맞춥니다.
            if (_state != null)
            {
                _state.TimeScale = _timeScale;
                if (_state.Sheet != _sheet && Application.isPlaying)
                {
                    _state.Sheet = _sheet;
                }
            }
        }
#endif

        #endregion

        #region Public API - Play

        /// <summary>애니메이션을 바로 재생하고 핸들을 돌려줍니다. 같은 트랙의 기존 재생과 큐는 Interrupted 로 끝납니다.</summary>
        public SpriteAnimHandle Play(string animationName, bool loop = false, int track = 0)
        {
            SpriteAnimHandle handle = State.Play(animationName, loop, track);
            ApplyFrames();
            return handle;
        }

        /// <summary>트랙의 지금 재생(과 큐)이 끝난 뒤 이어서 재생하도록 큐에 넣습니다.</summary>
        public SpriteAnimHandle Queue(string animationName, bool loop = false, int track = 0, float delay = 0f)
        {
            return State.Queue(animationName, loop, track, delay);
        }

        /// <summary>이 재생에만 isOwnerAlive 를 적용해 바로 재생합니다. false 가 되면 OwnerInactive 로 끝납니다.</summary>
        public SpriteAnimHandle PlayFor(Func<bool> isOwnerAlive, string animationName, bool loop = false, int track = 0)
        {
            SpriteAnimHandle handle = State.PlayFor(isOwnerAlive, animationName, loop, track);
            ApplyFrames();
            return handle;
        }

        /// <summary>이 재생에만 isOwnerAlive 를 적용해 큐에 넣습니다.</summary>
        public SpriteAnimHandle QueueFor(Func<bool> isOwnerAlive, string animationName, bool loop = false, int track = 0, float delay = 0f)
        {
            return State.QueueFor(isOwnerAlive, animationName, loop, track, delay);
        }

        /// <summary>트랙의 재생과 큐를 Interrupted 로 끝내고 비웁니다.</summary>
        public void ClearTrack(int track)
        {
            State.ClearTrack(track);
            ApplyFrames();
        }

        /// <summary>모든 트랙의 재생과 큐를 Interrupted 로 끝내고 비웁니다.</summary>
        public void ClearAll()
        {
            State.ClearAll();
            ApplyFrames();
        }

        /// <summary>모든 재생의 추적을 Canceled 로 끝냅니다. 재생과 큐는 그대로 진행합니다.</summary>
        public void CancelAll()
        {
            State.CancelAll();
        }

        /// <summary>트랙에서 지금 재생 중인 애니메이션 이름. 없으면 빈 문자열.</summary>
        public string GetCurrentAnimationName(int track = 0)
        {
            return State.GetCurrentAnimationName(track);
        }

        /// <summary>트랙이 무언가를 재생 중이거나 큐에 기다리는 재생이 있는지.</summary>
        public bool IsPlaying(int track = 0)
        {
            return State.IsPlaying(track);
        }

        /// <summary>시트에 애니메이션이 있는지.</summary>
        public bool HasAnimation(string animationName)
        {
            return _sheet != null && _sheet.HasClip(animationName);
        }

        #endregion

        #region IAnimationPlayer

        //== 공통 계약은 원래 API 를 그대로 부르고 SpriteAnimHandle 을 AnimationHandle 로 바꿔 돌려줍니다.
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

        #region Public API - Socket

        /// <summary>
        /// 트랙에 보이는 프레임의 기준점 월드 위치. 기준점이나 프레임이 없으면 false 이고 position 은 이 오브젝트의 위치입니다.
        /// 이펙트를 무기 끝에서 생성할 때처럼 씁니다.
        /// </summary>
        public bool TryGetSocketPosition(string socketName, out Vector3 position, int track = 0)
        {
            Sprite sprite = State.GetSprite(track);
            if (sprite == null || !State.TryGetSocket(track, socketName, out Vector2 pixelOffset))
            {
                position = transform.position;
                return false;
            }

            position = SocketToWorld(track, sprite, pixelOffset);
            return true;
        }

        #endregion

        #region Protected API

        /// <summary>트랙의 렌더러에 스프라이트를 그립니다. null 이면 아무것도 그리지 않게 합니다. 처음 쓰는 트랙이면 렌더러를 만듭니다.</summary>
        protected abstract void SetTrackSprite(int track, Sprite sprite);

        /// <summary>기준점(스프라이트 피벗에서 떨어진 픽셀)을 월드 위치로 바꿉니다.</summary>
        protected abstract Vector3 SocketToWorld(int track, Sprite sprite, Vector2 pixelOffset);

        /// <summary>true 면 화면에 보이지 않아 그리기를 건너뜁니다. 시간과 이벤트는 그대로 진행합니다.</summary>
        protected virtual bool IsCulled
        {
            get { return false; }
        }

        /// <summary>프레임을 그린 뒤 매 Tick 불립니다. 트랙 렌더러의 색, 뒤집기 등을 맞출 때 씁니다.</summary>
        protected virtual void AfterTick()
        {
        }

        /// <summary>
        /// 프레임이 바뀌지 않았어도 지금 모든 트랙을 다시 그립니다. 그리기 설정을 바꿨거나 렌더러의 스프라이트를 코드로 직접 바꿨을 때 씁니다.
        /// </summary>
        public void RefreshFrames()
        {
            _appliedVersion = -1;
            ResetAppliedFrames();
            ApplyFrames();
        }

        /// <summary>바뀐 프레임을 지금 그립니다. 보통은 자동으로 불리므로 직접 부를 일이 없습니다.</summary>
        /// <remarks>프레임 번호가 그대로인 트랙은 건너뜁니다. 렌더러의 스프라이트를 코드로 직접 바꿨다면 RefreshFrames 로 다시 맞추세요.</remarks>
        protected void ApplyFrames()
        {
            if (_state == null || _state.Version == _appliedVersion)
            {
                return;
            }

            _appliedVersion = _state.Version;
            if (!ReferenceEquals(_state.Sheet, _appliedSheet))
            {
                _appliedSheet = _state.Sheet;
                ResetAppliedFrames();
            }

            //== 그렸으므로 컬링 판정은 다음에 프레임이 바뀔 때 다시 합니다.
            _isCulled = false;
            int trackCount = Mathf.Min(Mathf.Max(_state.TrackCount, _appliedTrackCount), _appliedFrames.Length);
            for (int track = 0; track < trackCount; track++)
            {
                int frame = _state.GetFrameIndex(track);
                if (_appliedFrames[track] == frame)
                {
                    continue;
                }

                _appliedFrames[track] = frame;
                SetTrackSprite(track, _state.GetSprite(track));
            }

            _appliedTrackCount = _state.TrackCount;
        }

        #endregion

        #region ISpriteAnimationTickable

        void ISpriteAnimationTickable.Tick(float deltaTime, float unscaledDeltaTime)
        {
            //== 티커는 등록된(켜져 있고 파괴되지 않은) 애니메이터만 부르므로 Unity 의 null 비교를 하지 않습니다.
            if (_state == null)
            {
                return;
            }

            _state.Update(_timeMode == TimeMode.Unscaled ? unscaledDeltaTime : deltaTime);

            //== 콜백 안에서 꺼지거나 파괴됐으면 그리지 않습니다. OnDisable, OnDestroy 가 그 자리에서 등록을 풀어 자리 번호가 -1 이 됩니다.
            if (_tickerIndex < 0)
            {
                return;
            }

            //== 컬링은 그릴 프레임이 바뀌었을 때만 다시 판정합니다. 컬링된 동안은 그리지 않으므로 계속 바뀐 상태로 남아 매 Tick 다시 판정합니다.
            if (_state.Version != _appliedVersion)
            {
                _isCulled = IsCulled;
            }

            if (!_isCulled)
            {
                ApplyFrames();
                AfterTick();
            }
        }

        #endregion

        #region Private Helpers

        private void ResetAppliedFrames()
        {
            for (int i = 0; i < _appliedFrames.Length; i++)
            {
                _appliedFrames[i] = UnknownFrame;
            }
        }

        private static int[] CreateAppliedFrames()
        {
            int[] frames = new int[SpriteAnimationState.MaxTracks];
            for (int i = 0; i < frames.Length; i++)
            {
                frames[i] = UnknownFrame;
            }

            return frames;
        }

        private void EnsureState()
        {
            if (_state != null)
            {
                return;
            }

            _state = new SpriteAnimationState(_sheet);
            _state.TimeScale = _timeScale;
            _state.SheetSwapped += OnStateSheetSwapped;
        }

        //== State 가 SwapSheet 를 적용한 순간(미뤘다가 Update 끝에 적용한 경우 포함) Sheet 를 맞춥니다.
        //== 그리기는 ApplyFrames 가 시트가 바뀐 것을 보고 모든 트랙을 다시 그리므로 여기서는 하지 않습니다(콜백 안에서 꺼졌거나 파괴됐을 수 있음).
        private void OnStateSheetSwapped(SpriteSheetAsset sheet)
        {
            _sheet = sheet;
        }

        private void PlayInitial()
        {
            //== 켜기 전에 Play 해 둔 재생(풀에서 꺼내며 Play 후 SetActive)은 덮어쓰지 않습니다.
            if (_sheet == null || string.IsNullOrEmpty(_initialAnimation) || !_sheet.HasClip(_initialAnimation) || _state.IsPlaying(0))
            {
                return;
            }

            _state.Play(_initialAnimation, _initialLoop);
            if (_randomStartTime)
            {
                _state.SetNormalizedTime(0, UnityEngine.Random.value);
            }
        }

        #endregion
    }
}
