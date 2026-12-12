using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Save;
using Cocoa.Lib.Security;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Ads
{
    /// <summary>
    /// 광고의 진입점입니다. 여러 광고 SDK 를 우선순위대로 묶고, 배치 위치별 대기 시간과 광고 제거 상태를 관리합니다.
    /// </summary>
    /// <remarks>
    /// <code>
    /// AdManager ads = AdManager.Default;
    /// ads.AddProvider(new AppLovinMaxProvider(rewardedAdUnitId));   // 먼저 추가한 공급자가 우선입니다
    /// ads.SetCooldown("stage_reward", TimeSpan.FromSeconds(60));
    /// ads.TimeProvider = serverTimeAnchor;                           // 대기 시간을 기기 시계 조작으로 건너뛰지 못하게 합니다
    /// await ads.InitializeAsync();
    ///
    /// AdResult result = await ads.ShowRewardedAsync("stage_reward");
    /// if (result.ShouldGrantReward) { GiveReward(); }
    /// </code>
    /// <para>
    /// 보여 주기는 준비된 공급자 중 먼저 추가한 것부터 고릅니다. 하나가 광고를 못 받아 와도 다음 공급자로 넘어갑니다.
    /// 결과는 콜백 대신 AdResult 로 돌려줍니다. 보상은 ShouldGrantReward 가 true 일 때만 주세요. 끝까지 보지 않고 닫은 광고, 시간 초과, 실패는 보상이 없습니다.
    /// </para>
    /// <para>
    /// 대기 시간은 배치 위치마다 정하고, 보상을 받았거나 광고 제거 상태로 보상을 줬을 때, 전면 광고는 끝까지 띄웠을 때부터 셉니다. 마지막 시각은 저장소에 남아 앱을 다시 켜도 이어집니다.
    /// 기기 시계로 재면 시계를 앞으로 돌려 대기 시간을 건너뛸 수 있으므로, TimeProvider 에 서버 시각을 넘기는 것을 권합니다.
    /// TimeProvider 가 잠시 시각을 주지 못하면 기기 시계로 대신하고, RequireTrustedTime 을 켜면 그동안 대기 시간이 있는 배치 위치는 CoolingDown 으로 막습니다.
    /// </para>
    /// <para>
    /// 광고를 보여 주는 동안 PauseAudioWhileShowing 이 켜져 있으면 AudioListener.pause 로 게임 소리를 멈추고, 끝나면 원래 값으로 돌립니다.
    /// 공급자가 결과를 알리지 않으면 ShowTimeout 뒤 Timeout 으로 끝냅니다. 광고가 앱을 백그라운드로 내리는 동안의 시간은 세지 않습니다.
    /// 취소 토큰은 광고를 띄우기 전(준비 대기)까지만 적용합니다. 광고가 화면에 뜬 뒤에는 취소해도 결과를 끝까지 기다려, 화면 전환 때문에 이미 본 광고의 보상이 사라지지 않게 합니다.
    /// 메인 스레드에서만 다루세요.
    /// </para>
    /// </remarks>
    public sealed class AdManager
    {
        #region Nested Types

        [Serializable]
        private sealed class CooldownEntry
        {
            public string placement;
            public long lastShownUnixMs;
        }

        [Serializable]
        private sealed class CooldownFile
        {
            public List<CooldownEntry> entries = new List<CooldownEntry>();
        }

        #endregion

        #region Constants

        private const string CooldownStorageKey = "cocoalib_ads_cooldown";

        //== 기본 저장소의 PlayerPrefs 접두어. SaveManager.Light 와 같은 접두어를 쓰면 대기 시간 기록이 그 키 목록에 섞여, LoadAll 이 엉뚱한 데이터를 읽으려 합니다.
        private const string CooldownKeyPrefix = "Cocoa.Lib.Ads.";
        private const float ReadyPollSeconds = 0.25f;

        #endregion

        #region Static

        private static AdManager _default;

        /// <summary>공용 인스턴스. 첫 접근 때 공급자 없이 만들어집니다.</summary>
        public static AdManager Default
        {
            get { return _default ?? (_default = new AdManager()); }
        }

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 공급자와 상태가 남지 않게 합니다.
        //== 공급자가 SDK 의 정적 이벤트를 구독했다면 IDisposable 로 풀어, 이전 플레이의 핸들러가 남아 두 번 불리지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            if (_default != null)
            {
                for (int i = 0; i < _default._providers.Count; i++)
                {
                    (_default._providers[i] as IDisposable)?.Dispose();
                }
            }

            _default = null;
        }

        #endregion

        #region Fields

        private readonly List<IAdProvider> _providers = new List<IAdProvider>();
        private readonly Dictionary<string, TimeSpan> _cooldownByPlacement = new Dictionary<string, TimeSpan>();
        private readonly Dictionary<string, long> _lastShownUnixMsByPlacement = new Dictionary<string, long>();
        private bool _isCooldownLoaded;
        private ISaveStorage _cooldownStorage;

        //== CooldownStorage 가 이 클래스가 만든 기본 저장소인지. 이전 버전이 SaveManager.Light 의 접두어로 남긴 기록을 옮길 때만 씁니다.
        private bool _isDefaultCooldownStorage;

        private Action<AdRevenue> _revenuePaid;
        private Action<AdFormat, string> _adShowing;
        private Action<AdResult> _adCompleted;

        private UniTaskCompletionSource<bool> _initializeSource;
        private bool _isShowing;
        private bool _isLifecycleHooked;

        #endregion

        #region Properties

        /// <summary>초기화가 끝났는지.</summary>
        public bool IsInitialized { get; private set; }

        /// <summary>
        /// 광고 제거 상태. true 면 보상형은 광고 없이 AdFree(보상 지급)로, 전면은 띄우지 않고 AdFree 로 끝납니다.
        /// 광고 제거 상품 구매 여부를 복원한 뒤 정하세요.
        /// </summary>
        public bool IsAdFree { get; set; }

        /// <summary>대기 시간을 잴 믿을 수 있는 시각. null 이거나 시각을 주지 못하면 기기 시계를 씁니다.</summary>
        public ITrustedTimeProvider TimeProvider { get; set; }

        /// <summary>
        /// 대기 시간 기록을 남길 저장소. 기본값은 광고 전용 접두어를 쓰는 PlayerPrefsSaveStorage 입니다. 첫 사용 전에 바꾸세요.
        /// </summary>
        /// <remarks>기본 저장소는 이전 버전이 SaveManager.Light 와 같은 접두어로 남긴 기록을 처음 읽을 때 옮겨 오고, 옛 자리는 지웁니다.</remarks>
        public ISaveStorage CooldownStorage
        {
            get
            {
                if (_cooldownStorage == null)
                {
                    _cooldownStorage = new PlayerPrefsSaveStorage(CooldownKeyPrefix);
                    _isDefaultCooldownStorage = true;
                }

                return _cooldownStorage;
            }
            set
            {
                _cooldownStorage = value;
                _isDefaultCooldownStorage = false;
            }
        }

        /// <summary>
        /// TimeProvider 가 시각을 주지 못할 때 대기 시간이 있는 배치 위치를 막을지. 기본값 false 면 기기 시계로 대신합니다.
        /// 보상이 큰 배치 위치라 시계 조작을 확실히 막아야 할 때 켜세요. 서버 시각을 받기 전에는 광고를 볼 수 없게 됩니다.
        /// </summary>
        public bool RequireTrustedTime { get; set; }

        /// <summary>광고를 보여 주는 동안 게임 소리를 멈출지. 기본값 true.</summary>
        public bool PauseAudioWhileShowing { get; set; } = true;

        /// <summary>
        /// 준비된 광고가 없을 때 로드를 기다릴 최대 시간. 기본값 0 이면 기다리지 않고 바로 NotReady 를 돌려줍니다.
        /// 버튼을 누른 뒤 로딩 표시를 띄우고 기다리게 하려면 몇 초를 주세요.
        /// </summary>
        public TimeSpan ReadyWaitTimeout { get; set; } = TimeSpan.Zero;

        /// <summary>공급자가 결과를 알리지 않을 때 포기할 시간. 앱이 백그라운드에 있는 동안은 세지 않습니다. 기본값 3분.</summary>
        public TimeSpan ShowTimeout { get; set; } = TimeSpan.FromMinutes(3);

        /// <summary>광고를 보여 주는 중인지.</summary>
        public bool IsShowing
        {
            get { return _isShowing; }
        }

        /// <summary>등록된 공급자. 우선순위 순서입니다.</summary>
        public IReadOnlyList<IAdProvider> Providers
        {
            get { return _providers; }
        }

        #endregion

        #region Events

        /// <summary>광고 노출로 매출이 생겼을 때 발생합니다. 어트리뷰션 도구로 넘기는 데 씁니다.</summary>
        public event Action<AdRevenue> RevenuePaid
        {
            add { _revenuePaid += value; }
            remove { _revenuePaid -= value; }
        }

        /// <summary>광고를 띄우기 직전에 발생합니다. 게임 일시정지 같은 처리를 붙입니다.</summary>
        public event Action<AdFormat, string> AdShowing
        {
            add { _adShowing += value; }
            remove { _adShowing -= value; }
        }

        /// <summary>요청 하나가 끝날 때마다 결과와 함께 발생합니다. 분석 로그를 남기는 데 씁니다.</summary>
        public event Action<AdResult> AdCompleted
        {
            add { _adCompleted += value; }
            remove { _adCompleted -= value; }
        }

        #endregion

        #region Public API - Setup

        /// <summary>공급자를 추가합니다. 먼저 추가한 공급자가 우선입니다. 초기화 뒤에 추가했다면 InitializeAsync 를 다시 불러 주세요.</summary>
        public AdManager AddProvider(IAdProvider provider)
        {
            if (provider == null)
            {
                throw new ArgumentNullException(nameof(provider));
            }

            if (_providers.Contains(provider))
            {
                return this;
            }

            _providers.Add(provider);
            provider.RevenuePaid += OnProviderRevenuePaid;
            return this;
        }

        /// <summary>배치 위치의 대기 시간을 정합니다. 0 이면 대기 시간이 없습니다.</summary>
        public AdManager SetCooldown(string placement, TimeSpan cooldown)
        {
            _cooldownByPlacement[placement ?? string.Empty] = cooldown < TimeSpan.Zero ? TimeSpan.Zero : cooldown;
            return this;
        }

        /// <summary>
        /// 아직 초기화되지 않은 공급자를 초기화합니다. 초기화된 공급자가 하나라도 있으면 true. 진행 중에 다시 부르면 같은 결과를 함께 기다립니다.
        /// 실패한 공급자와 나중에 추가한 공급자는 다시 부를 때 초기화합니다.
        /// 광고 제거 상태라도 전면 광고를 쓸 수 있으므로 초기화는 합니다. 필요 없다면 부르지 마세요.
        /// </summary>
        public UniTask<bool> InitializeAsync(CancellationToken cancellationToken = default)
        {
            if (_initializeSource != null)
            {
                return _initializeSource.Task;
            }

            UniTaskCompletionSource<bool> source = new UniTaskCompletionSource<bool>();
            _initializeSource = source;
            InitializeCoreAsync(source, cancellationToken).Forget();
            return source.Task;
        }

        #endregion

        #region Public API - Show

        /// <summary>보상형 광고를 보여 줍니다. 보상은 결과의 ShouldGrantReward 가 true 일 때만 주세요.</summary>
        public UniTask<AdResult> ShowRewardedAsync(string placement, CancellationToken cancellationToken = default)
        {
            return ShowAsync(AdFormat.Rewarded, placement, cancellationToken);
        }

        /// <summary>전면 광고를 보여 줍니다.</summary>
        public UniTask<AdResult> ShowInterstitialAsync(string placement, CancellationToken cancellationToken = default)
        {
            return ShowAsync(AdFormat.Interstitial, placement, cancellationToken);
        }

        /// <summary>지금 바로 보여 줄 수 있는 광고가 있는지. 광고 버튼의 활성 표시에 씁니다. 대기 시간과 광고 제거 상태는 따지지 않습니다.</summary>
        public bool IsReady(AdFormat format)
        {
            return FindReadyProvider(format) != null;
        }

        /// <summary>배치 위치의 남은 대기 시간. 대기 시간이 없거나 지났으면 0 입니다.</summary>
        public TimeSpan GetRemainingCooldown(string placement)
        {
            placement = placement ?? string.Empty;
            if (!_cooldownByPlacement.TryGetValue(placement, out TimeSpan cooldown) || cooldown <= TimeSpan.Zero)
            {
                return TimeSpan.Zero;
            }

            bool isTrusted = TryGetNowUnixMs(out long nowUnixMs);
            if (!isTrusted && RequireTrustedTime)
            {
                return cooldown;
            }

            EnsureCooldownLoaded();
            if (!_lastShownUnixMsByPlacement.TryGetValue(placement, out long lastShownUnixMs))
            {
                return TimeSpan.Zero;
            }

            //== 마지막 시각이 지금보다 미래라면 시계가 뒤로 갔거나, 서버 시각으로 기록한 값을 기기 시계로 읽은 경우입니다.
            //== 믿을 수 있는 시각이면 지금부터 다시 세고, 기기 시계라면 기록을 고치지 않고 대기 시간이 남은 것으로 봅니다.
            if (lastShownUnixMs > nowUnixMs)
            {
                if (!isTrusted)
                {
                    return cooldown;
                }

                lastShownUnixMs = nowUnixMs;
                _lastShownUnixMsByPlacement[placement] = nowUnixMs;
                SaveCooldowns();
            }

            TimeSpan remaining = cooldown - TimeSpan.FromMilliseconds(nowUnixMs - lastShownUnixMs);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        /// <summary>배치 위치의 대기 시간 기록을 지웁니다. 운영 이벤트로 대기 시간을 풀어 줄 때 씁니다.</summary>
        public void ResetCooldown(string placement)
        {
            EnsureCooldownLoaded();
            if (_lastShownUnixMsByPlacement.Remove(placement ?? string.Empty))
            {
                SaveCooldowns();
            }
        }

        #endregion

        #region Private Helpers - Initialize

        private async UniTaskVoid InitializeCoreAsync(UniTaskCompletionSource<bool> source, CancellationToken cancellationToken)
        {
            bool anySucceeded = false;

            //== 목록을 떠 두고 돕니다. 초기화를 기다리는 사이 공급자가 추가돼도 다음 호출에서 처리합니다.
            IAdProvider[] providers = _providers.ToArray();
            for (int i = 0; i < providers.Length; i++)
            {
                IAdProvider provider = providers[i];
                try
                {
                    bool succeeded = provider.IsInitialized || await provider.InitializeAsync(cancellationToken);
                    anySucceeded |= succeeded;

                    if (!succeeded)
                    {
                        Log.Warning($"[AdManager] {provider.Name} 초기화 실패. 다음 공급자로 넘어갑니다.", LogColor.Yellow);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception exception)
                {
                    Log.Error($"[AdManager] {provider.Name} 초기화 중 예외 발생.\n{exception}", LogColor.Red);
                }
            }

            IsInitialized |= anySucceeded;

            //== 끝난 초기화는 비워, 다음 호출에서 실패했거나 나중에 추가한 공급자를 다시 초기화하게 합니다.
            _initializeSource = null;
            source.TrySetResult(IsInitialized);
        }

        #endregion

        #region Private Helpers - Show

        private async UniTask<AdResult> ShowAsync(AdFormat format, string placement, CancellationToken cancellationToken)
        {
            placement = placement ?? string.Empty;

            if (_isShowing)
            {
                return Complete(new AdResult(AdShowStatus.Busy, format, placement));
            }

            TimeSpan remaining = GetRemainingCooldown(placement);
            if (remaining > TimeSpan.Zero)
            {
                return Complete(new AdResult(AdShowStatus.CoolingDown, format, placement, null, remaining));
            }

            if (IsAdFree)
            {
                if (format == AdFormat.Rewarded)
                {
                    RecordShown(placement);
                }

                return Complete(new AdResult(AdShowStatus.AdFree, format, placement));
            }

            _isShowing = true;
            bool isAudioPaused = false;
            bool previousAudioPause = false;

            try
            {
                IAdProvider provider = await WaitForReadyProviderAsync(format, cancellationToken);

                //== 준비됐다던 공급자가 막상 NotReady 를 돌려주면 다음 공급자로 넘어갑니다.
                while (provider != null)
                {
                    RaiseAdShowing(format, placement);
                    if (PauseAudioWhileShowing && !isAudioPaused)
                    {
                        previousAudioPause = AudioListener.pause;
                        AudioListener.pause = true;
                        isAudioPaused = true;
                    }

                    AdShowStatus status = await ShowWithTimeoutAsync(provider, format, placement);
                    if (status == AdShowStatus.NotReady)
                    {
                        provider = FindReadyProvider(format, provider);
                        continue;
                    }

                    //== 보상형은 보상을 받았을 때, 전면은 끝까지 띄웠을 때부터 대기 시간을 셉니다.
                    if (status == AdShowStatus.Rewarded || (format == AdFormat.Interstitial && status == AdShowStatus.Closed))
                    {
                        RecordShown(placement);
                    }

                    provider.Load(format);
                    return Complete(new AdResult(status, format, placement, provider.Name));
                }

                RequestLoadAll(format);
                return Complete(new AdResult(AdShowStatus.NotReady, format, placement));
            }
            catch (OperationCanceledException)
            {
                return Complete(new AdResult(AdShowStatus.Canceled, format, placement));
            }
            catch (Exception exception)
            {
                Log.Error($"[AdManager] '{placement}' 광고를 보여 주는 중 예외 발생.\n{exception}", LogColor.Red);
                return Complete(new AdResult(AdShowStatus.Failed, format, placement));
            }
            finally
            {
                //== 실제로 멈춘 경우에만, 멈추기 직전 값으로 되돌립니다.
                if (isAudioPaused)
                {
                    AudioListener.pause = previousAudioPause;
                }

                _isShowing = false;
            }
        }

        //== 공급자의 결과와, 포그라운드에서 흐른 시간만 센 제한 시간 중 먼저 끝나는 쪽을 씁니다.
        //== 광고가 앱을 백그라운드로 내리는 동안을 세면, 돌아오자마자 보상 결과가 오기 전에 시간 초과가 날 수 있습니다.
        //== 광고가 뜬 뒤에는 호출자의 취소를 받지 않습니다. 화면 전환으로 취소돼도 이미 본 광고의 결과를 끝까지 받습니다.
        private async UniTask<AdShowStatus> ShowWithTimeoutAsync(IAdProvider provider, AdFormat format, string placement)
        {
            EnsureLifecycleHooked();

            using (CancellationTokenSource timeoutSource = new CancellationTokenSource())
            {
                UniTask<AdShowStatus> showTask = provider.ShowAsync(format, placement, CancellationToken.None);
                UniTask timeoutTask = WaitForegroundAsync(ShowTimeout, timeoutSource.Token);

                (bool hasResult, AdShowStatus status) = await UniTask.WhenAny(showTask, timeoutTask);
                timeoutSource.Cancel();

                if (hasResult)
                {
                    return status;
                }

                Log.Warning($"[AdManager] {provider.Name} 가 '{placement}' 광고 결과를 {ShowTimeout.TotalSeconds:F0}초 안에 알리지 않았습니다.", LogColor.Yellow);
                return AdShowStatus.Timeout;
            }
        }

        //== AppLifecycle.IsPaused 는 구독자가 있어야 갱신되므로 한 번 구독해 둡니다.
        private void EnsureLifecycleHooked()
        {
            if (_isLifecycleHooked || AppLifecycle.IsQuitting)
            {
                return;
            }

            _isLifecycleHooked = true;
            AppLifecycle.PauseChanged += OnAppPauseChanged;
        }

        private static void OnAppPauseChanged(bool isPaused)
        {
        }

        private static async UniTask WaitForegroundAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            double remaining = duration.TotalSeconds;
            while (remaining > 0d)
            {
                await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);

                //== 복귀 첫 프레임의 큰 간격이 한꺼번에 더해지지 않게 프레임당 상한을 둡니다.
                if (!AppLifecycle.IsPaused)
                {
                    remaining -= Math.Min(Time.unscaledDeltaTime, 0.25f);
                }
            }
        }

        private async UniTask<IAdProvider> WaitForReadyProviderAsync(AdFormat format, CancellationToken cancellationToken)
        {
            IAdProvider provider = FindReadyProvider(format);
            if (provider != null || ReadyWaitTimeout <= TimeSpan.Zero)
            {
                return provider;
            }

            RequestLoadAll(format);

            float deadline = Time.realtimeSinceStartup + (float)ReadyWaitTimeout.TotalSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                await UniTask.Delay(TimeSpan.FromSeconds(ReadyPollSeconds), DelayType.Realtime, PlayerLoopTiming.Update, cancellationToken);

                provider = FindReadyProvider(format);
                if (provider != null)
                {
                    return provider;
                }
            }

            return null;
        }

        //== after 를 주면 그 공급자 다음 순서부터 찾습니다.
        private IAdProvider FindReadyProvider(AdFormat format, IAdProvider after = null)
        {
            int start = after != null ? _providers.IndexOf(after) + 1 : 0;
            for (int i = start; i < _providers.Count; i++)
            {
                IAdProvider provider = _providers[i];
                try
                {
                    if (provider.IsInitialized && provider.Supports(format) && provider.IsReady(format))
                    {
                        return provider;
                    }
                }
                catch (Exception exception)
                {
                    Log.Warning($"[AdManager] {provider.Name} 준비 상태 확인 실패: {exception.Message}", LogColor.Yellow);
                }
            }

            return null;
        }

        private void RequestLoadAll(AdFormat format)
        {
            for (int i = 0; i < _providers.Count; i++)
            {
                IAdProvider provider = _providers[i];
                try
                {
                    if (provider.IsInitialized && provider.Supports(format))
                    {
                        provider.Load(format);
                    }
                }
                catch (Exception exception)
                {
                    Log.Warning($"[AdManager] {provider.Name} 로드 요청 실패: {exception.Message}", LogColor.Yellow);
                }
            }
        }

        private AdResult Complete(AdResult result)
        {
            Log.Info($"[AdManager] {result}");

            Action<AdResult> handlers = _adCompleted;
            if (handlers != null)
            {
                Delegate[] list = handlers.GetInvocationList();
                for (int i = 0; i < list.Length; i++)
                {
                    try
                    {
                        ((Action<AdResult>)list[i]).Invoke(result);
                    }
                    catch (Exception exception)
                    {
                        Log.Error($"[AdManager] AdCompleted 구독자에서 예외 발생: {exception}", LogColor.Red);
                    }
                }
            }

            return result;
        }

        private void RaiseAdShowing(AdFormat format, string placement)
        {
            Action<AdFormat, string> handlers = _adShowing;
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<AdFormat, string>)list[i]).Invoke(format, placement);
                }
                catch (Exception exception)
                {
                    Log.Error($"[AdManager] AdShowing 구독자에서 예외 발생: {exception}", LogColor.Red);
                }
            }
        }

        private void OnProviderRevenuePaid(AdRevenue revenue)
        {
            Action<AdRevenue> handlers = _revenuePaid;
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<AdRevenue>)list[i]).Invoke(revenue);
                }
                catch (Exception exception)
                {
                    Log.Error($"[AdManager] RevenuePaid 구독자에서 예외 발생: {exception}", LogColor.Red);
                }
            }
        }

        #endregion

        #region Private Helpers - Cooldown

        //== 지금 시각을 구합니다. TimeProvider 의 시각이면 true, 기기 시계로 대신했으면 false 입니다.
        private bool TryGetNowUnixMs(out long nowUnixMs)
        {
            DateTime nowUtc = DateTime.UtcNow;
            bool isTrusted = false;

            try
            {
                if (TimeProvider != null && TimeProvider.TryGetUtcNow(out DateTime trusted))
                {
                    //== Kind 가 Local 이면 시간대만큼 어긋나므로 UTC 로 맞춥니다. Unspecified 는 UTC 로 봅니다.
                    nowUtc = trusted.Kind == DateTimeKind.Local ? trusted.ToUniversalTime() : DateTime.SpecifyKind(trusted, DateTimeKind.Utc);
                    isTrusted = true;
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"[AdManager] 시각 공급자에서 예외 발생, 기기 시계를 씁니다: {exception.Message}", LogColor.Yellow);
            }

            nowUnixMs = new DateTimeOffset(nowUtc).ToUnixTimeMilliseconds();
            return isTrusted || TimeProvider == null;
        }

        private void RecordShown(string placement)
        {
            if (!_cooldownByPlacement.TryGetValue(placement, out TimeSpan cooldown) || cooldown <= TimeSpan.Zero)
            {
                return;
            }

            EnsureCooldownLoaded();
            TryGetNowUnixMs(out long nowUnixMs);
            _lastShownUnixMsByPlacement[placement] = nowUnixMs;
            SaveCooldowns();
        }

        private void EnsureCooldownLoaded()
        {
            if (_isCooldownLoaded)
            {
                return;
            }

            _isCooldownLoaded = true;

            try
            {
                ISaveStorage storage = CooldownStorage;
                if (_isDefaultCooldownStorage)
                {
                    MigrateLegacyCooldown(storage);
                }

                if (!storage.TryRead(CooldownStorageKey, out string text) || string.IsNullOrEmpty(text))
                {
                    return;
                }

                CooldownFile file = JsonUtility.FromJson<CooldownFile>(text);
                if (file == null || file.entries == null)
                {
                    return;
                }

                for (int i = 0; i < file.entries.Count; i++)
                {
                    CooldownEntry entry = file.entries[i];
                    if (entry != null && entry.placement != null)
                    {
                        _lastShownUnixMsByPlacement[entry.placement] = entry.lastShownUnixMs;
                    }
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"[AdManager] 대기 시간 기록을 읽지 못해 비웁니다: {exception.Message}", LogColor.Yellow);
                _lastShownUnixMsByPlacement.Clear();
            }
        }

        //== 이전 버전은 SaveManager.Light 와 같은 접두어에 기록을 남겼습니다. 새 자리에 기록이 없으면 옮기고, 옛 자리는 지워 Light 의 키 목록에서 뺍니다.
        //== 옛 자리는 새 자리에 기록이 있거나 옛 기록이 비어 있을 때만 지웁니다. 옮기다 실패해도 다음 실행에서 다시 옮길 수 있습니다.
        private static void MigrateLegacyCooldown(ISaveStorage storage)
        {
            PlayerPrefsSaveStorage legacy = new PlayerPrefsSaveStorage(PlayerPrefsSaveStorage.DefaultKeyPrefix);
            if (!legacy.Exists(CooldownStorageKey))
            {
                return;
            }

            //== 옛 기록이 비어 있으면 옮길 것이 없으니 지우기만 합니다. 새 자리에 쓰지 못했을 때만 옛 기록을 남겨 다음 실행에서 다시 옮깁니다.
            if (!storage.Exists(CooldownStorageKey)
                && legacy.TryRead(CooldownStorageKey, out string legacyText)
                && !string.IsNullOrEmpty(legacyText)
                && !storage.Write(CooldownStorageKey, legacyText))
            {
                return;
            }

            legacy.Delete(CooldownStorageKey);
        }

        private void SaveCooldowns()
        {
            try
            {
                CooldownFile file = new CooldownFile();
                foreach (KeyValuePair<string, long> pair in _lastShownUnixMsByPlacement)
                {
                    file.entries.Add(new CooldownEntry { placement = pair.Key, lastShownUnixMs = pair.Value });
                }

                CooldownStorage.Write(CooldownStorageKey, JsonUtility.ToJson(file));
            }
            catch (Exception exception)
            {
                Log.Warning($"[AdManager] 대기 시간 기록 저장 실패: {exception.Message}", LogColor.Yellow);
            }
        }

        #endregion
    }
}
