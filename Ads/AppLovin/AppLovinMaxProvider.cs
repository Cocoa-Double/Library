using System;
using System.Threading;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Ads
{
    /// <summary>
    /// AppLovin MAX 미디에이션을 감싼 공급자입니다. 보상형과 전면 광고를 지원합니다.
    /// </summary>
    /// <remarks>
    /// AppLovin MAX Unity 플러그인이 있을 때만 컴파일됩니다. UPM 으로 설치하면 COCOALIB_APPLOVIN_MAX 가 자동으로 정의되고,
    /// .unitypackage 로 넣었다면 Scripting Define Symbols 에 직접 추가하세요.
    /// <para>
    /// AppLovin MAX Unity 플러그인 8.x 이상을 기준으로 합니다. SDK 키는 코드에 넣지 않고 AppLovin Integration Manager 에 설정합니다(이 버전부터 SetSdkKey 없이 Integration Manager 의 키를 씁니다).
    /// 광고 단위 ID 는 플랫폼마다 달라 생성자로 받습니다. 키와 광고 단위 ID 는 저장소에 올라가는 코드에 직접 쓰지 말고 빌드 설정에서 주입하세요.
    /// <code>
    /// #if UNITY_IOS
    /// var max = new AppLovinMaxProvider(rewardedAdUnitId: "ios-rewarded", interstitialAdUnitId: "ios-interstitial");
    /// #else
    /// var max = new AppLovinMaxProvider(rewardedAdUnitId: "android-rewarded", interstitialAdUnitId: "android-interstitial");
    /// #endif
    /// </code>
    /// </para>
    /// <para>
    /// 로드에 실패하면 2, 4, 8 ... 최대 64초 간격으로 다시 시도하고, 광고가 닫히면 다음 광고를 바로 로드합니다.
    /// 보상 이벤트가 광고가 닫힌 뒤에 오는 네트워크가 있어, 보상형 광고가 닫히면 RewardGraceSeconds 동안 보상을 더 기다린 뒤 결과를 정합니다.
    /// 매출은 MAX 가 알려 준 값(USD)을 RevenuePaid 로 넘기고, 매출을 받지 못한 노출(-1)은 넘기지 않습니다.
    /// MAX 콜백은 메인 스레드에서 온다고 가정합니다(플러그인 기본 설정).
    /// </para>
    /// <para>
    /// IsReady 는 로드 콜백으로 갱신한 상태를 돌려주고 SDK 를 부르지 않습니다. Android 에서 SDK 확인은 Java 호출이라, UI 가 매 프레임 물어도 부담이 없게 하기 위해서입니다.
    /// 실제 SDK 확인은 보여 주기 직전과 로드 요청 때 합니다. 만료 등으로 상태가 어긋나면 ShowAsync 가 NotReady 를 돌려주고 다시 로드합니다.
    /// </para>
    /// </remarks>
    public sealed class AppLovinMaxProvider : IAdProvider, IDisposable
    {
        #region Nested Types

        //== 형식마다 로드와 보여 주기 상태를 따로 둡니다.
        private sealed class Slot
        {
            public readonly AdFormat Format;
            public readonly string AdUnitId;
            public bool IsLoading;

            //== 로드 콜백으로 갱신하는 준비 상태. IsReady 가 SDK 를 부르지 않고 이 값을 돌려줍니다.
            public bool IsLoaded;
            public int RetryAttempt;
            public UniTaskCompletionSource<AdShowStatus> ShowSource;
            public bool IsRewardReceived;
            public bool IsHidden;

            public Slot(AdFormat format, string adUnitId)
            {
                Format = format;
                AdUnitId = adUnitId;
            }
        }

        #endregion

        #region Constants

        private const int MaxRetryExponent = 6;

        #endregion

        #region Fields

        private readonly Slot _rewarded;
        private readonly Slot _interstitial;
        private UniTaskCompletionSource<bool> _initializeSource;
        private bool _isCallbacksAttached;
        private Action<AdRevenue> _revenuePaid;

        #endregion

        #region Properties

        public string Name
        {
            get { return "AppLovinMAX"; }
        }

        public bool IsInitialized { get; private set; }

        /// <summary>보상형 광고가 닫힌 뒤 보상 이벤트를 더 기다리는 시간(초). 기본값 1초.</summary>
        public float RewardGraceSeconds { get; set; } = 1f;

        #endregion

        #region Events

        public event Action<AdRevenue> RevenuePaid
        {
            add { _revenuePaid += value; }
            remove { _revenuePaid -= value; }
        }

        #endregion

        #region Constructors

        /// <param name="rewardedAdUnitId">보상형 광고 단위 ID. 쓰지 않으면 null.</param>
        /// <param name="interstitialAdUnitId">전면 광고 단위 ID. 쓰지 않으면 null.</param>
        public AppLovinMaxProvider(string rewardedAdUnitId, string interstitialAdUnitId = null)
        {
            _rewarded = string.IsNullOrEmpty(rewardedAdUnitId) ? null : new Slot(AdFormat.Rewarded, rewardedAdUnitId);
            _interstitial = string.IsNullOrEmpty(interstitialAdUnitId) ? null : new Slot(AdFormat.Interstitial, interstitialAdUnitId);

            if (_rewarded == null && _interstitial == null)
            {
                throw new ArgumentException("광고 단위 ID 를 하나 이상 넘겨야 합니다.");
            }
        }

        #endregion

        #region Public API

        public UniTask<bool> InitializeAsync(CancellationToken cancellationToken)
        {
            if (_initializeSource != null)
            {
                return _initializeSource.Task;
            }

            UniTaskCompletionSource<bool> source = new UniTaskCompletionSource<bool>();
            _initializeSource = source;

            if (MaxSdk.IsInitialized())
            {
                OnSdkInitialized(null);
            }
            else
            {
                MaxSdkCallbacks.OnSdkInitializedEvent += OnSdkInitialized;
                MaxSdk.InitializeSdk();
            }

            return source.Task.AttachExternalCancellation(cancellationToken);
        }

        public bool Supports(AdFormat format)
        {
            return GetSlot(format) != null;
        }

        public bool IsReady(AdFormat format)
        {
            Slot slot = GetSlot(format);
            return slot != null && IsInitialized && slot.IsLoaded;
        }

        public void Load(AdFormat format)
        {
            Slot slot = GetSlot(format);
            if (slot == null || !IsInitialized || slot.IsLoading)
            {
                return;
            }

            //== 로드는 자주 불리지 않으므로 여기서 SDK 에 직접 물어 준비 상태를 바로잡습니다. 이미 준비됐으면 다시 로드하지 않습니다.
            slot.IsLoaded = IsSdkReady(slot);
            if (slot.IsLoaded)
            {
                return;
            }

            slot.IsLoading = true;
            if (format == AdFormat.Rewarded)
            {
                MaxSdk.LoadRewardedAd(slot.AdUnitId);
            }
            else
            {
                MaxSdk.LoadInterstitial(slot.AdUnitId);
            }
        }

        public UniTask<AdShowStatus> ShowAsync(AdFormat format, string placement, CancellationToken cancellationToken)
        {
            Slot slot = GetSlot(format);
            if (slot == null || !IsInitialized || !IsSdkReady(slot))
            {
                //== 들고 있던 상태가 낡았을 수 있어 지우고 다시 로드합니다.
                if (slot != null)
                {
                    slot.IsLoaded = false;
                }

                Load(format);
                return UniTask.FromResult(AdShowStatus.NotReady);
            }

            //== 보여 주는 광고는 소비되므로 다음 로드 콜백까지는 준비되지 않은 것으로 봅니다.
            slot.IsLoaded = false;

            //== 앞선 요청이 결과 없이 남아 있으면 실패로 끝냅니다. AdManager 가 시간 초과로 포기한 경우입니다.
            slot.ShowSource?.TrySetResult(AdShowStatus.Failed);

            UniTaskCompletionSource<AdShowStatus> source = new UniTaskCompletionSource<AdShowStatus>();
            slot.ShowSource = source;
            slot.IsRewardReceived = false;
            slot.IsHidden = false;

            if (format == AdFormat.Rewarded)
            {
                MaxSdk.ShowRewardedAd(slot.AdUnitId, placement);
            }
            else
            {
                MaxSdk.ShowInterstitial(slot.AdUnitId, placement);
            }

            return source.Task.AttachExternalCancellation(cancellationToken);
        }

        #endregion

        #region Private Helpers - Setup

        private void OnSdkInitialized(MaxSdk.SdkConfiguration configuration)
        {
            MaxSdkCallbacks.OnSdkInitializedEvent -= OnSdkInitialized;

            if (IsInitialized)
            {
                return;
            }

            AttachCallbacks();
            IsInitialized = true;
            Log.Info("[AppLovinMaxProvider] SDK 초기화 완료.");

            Load(AdFormat.Rewarded);
            Load(AdFormat.Interstitial);
            _initializeSource?.TrySetResult(true);
        }

        /// <summary>MAX 의 정적 이벤트 구독을 풉니다. AdManager.Default 를 다시 만들 때 자동으로 불립니다.</summary>
        public void Dispose()
        {
            MaxSdkCallbacks.OnSdkInitializedEvent -= OnSdkInitialized;

            if (!_isCallbacksAttached)
            {
                return;
            }

            _isCallbacksAttached = false;

            MaxSdkCallbacks.Rewarded.OnAdLoadedEvent -= OnRewardedLoaded;
            MaxSdkCallbacks.Rewarded.OnAdLoadFailedEvent -= OnRewardedLoadFailed;
            MaxSdkCallbacks.Rewarded.OnAdDisplayFailedEvent -= OnRewardedDisplayFailed;
            MaxSdkCallbacks.Rewarded.OnAdHiddenEvent -= OnRewardedHidden;
            MaxSdkCallbacks.Rewarded.OnAdReceivedRewardEvent -= OnRewardedReceivedReward;
            MaxSdkCallbacks.Rewarded.OnAdRevenuePaidEvent -= OnRevenuePaid;

            MaxSdkCallbacks.Interstitial.OnAdLoadedEvent -= OnInterstitialLoaded;
            MaxSdkCallbacks.Interstitial.OnAdLoadFailedEvent -= OnInterstitialLoadFailed;
            MaxSdkCallbacks.Interstitial.OnAdDisplayFailedEvent -= OnInterstitialDisplayFailed;
            MaxSdkCallbacks.Interstitial.OnAdHiddenEvent -= OnInterstitialHidden;
            MaxSdkCallbacks.Interstitial.OnAdRevenuePaidEvent -= OnRevenuePaid;

            _rewarded?.ShowSource?.TrySetResult(AdShowStatus.Failed);
            _interstitial?.ShowSource?.TrySetResult(AdShowStatus.Failed);
        }

        private void AttachCallbacks()
        {
            if (_isCallbacksAttached)
            {
                return;
            }

            _isCallbacksAttached = true;

            MaxSdkCallbacks.Rewarded.OnAdLoadedEvent += OnRewardedLoaded;
            MaxSdkCallbacks.Rewarded.OnAdLoadFailedEvent += OnRewardedLoadFailed;
            MaxSdkCallbacks.Rewarded.OnAdDisplayFailedEvent += OnRewardedDisplayFailed;
            MaxSdkCallbacks.Rewarded.OnAdHiddenEvent += OnRewardedHidden;
            MaxSdkCallbacks.Rewarded.OnAdReceivedRewardEvent += OnRewardedReceivedReward;
            MaxSdkCallbacks.Rewarded.OnAdRevenuePaidEvent += OnRevenuePaid;

            MaxSdkCallbacks.Interstitial.OnAdLoadedEvent += OnInterstitialLoaded;
            MaxSdkCallbacks.Interstitial.OnAdLoadFailedEvent += OnInterstitialLoadFailed;
            MaxSdkCallbacks.Interstitial.OnAdDisplayFailedEvent += OnInterstitialDisplayFailed;
            MaxSdkCallbacks.Interstitial.OnAdHiddenEvent += OnInterstitialHidden;
            MaxSdkCallbacks.Interstitial.OnAdRevenuePaidEvent += OnRevenuePaid;
        }

        private Slot GetSlot(AdFormat format)
        {
            return format == AdFormat.Rewarded ? _rewarded : _interstitial;
        }

        //== SDK 에 직접 묻습니다. Android 에서는 Java 호출이라 보여 주기와 로드처럼 드문 경로에서만 부릅니다.
        private static bool IsSdkReady(Slot slot)
        {
            return slot.Format == AdFormat.Rewarded ? MaxSdk.IsRewardedAdReady(slot.AdUnitId) : MaxSdk.IsInterstitialReady(slot.AdUnitId);
        }

        //== MAX 콜백은 모든 광고 단위에 대해 오므로 이 공급자의 단위인지 확인합니다.
        private static Slot Match(Slot slot, string adUnitId)
        {
            return slot != null && string.Equals(slot.AdUnitId, adUnitId, StringComparison.Ordinal) ? slot : null;
        }

        #endregion

        #region Private Helpers - Callbacks

        private void OnRewardedLoaded(string adUnitId, MaxSdk.AdInfo adInfo)
        {
            OnLoaded(Match(_rewarded, adUnitId));
        }

        private void OnInterstitialLoaded(string adUnitId, MaxSdk.AdInfo adInfo)
        {
            OnLoaded(Match(_interstitial, adUnitId));
        }

        private void OnRewardedLoadFailed(string adUnitId, MaxSdk.ErrorInfo errorInfo)
        {
            OnLoadFailed(Match(_rewarded, adUnitId), errorInfo);
        }

        private void OnInterstitialLoadFailed(string adUnitId, MaxSdk.ErrorInfo errorInfo)
        {
            OnLoadFailed(Match(_interstitial, adUnitId), errorInfo);
        }

        private void OnRewardedDisplayFailed(string adUnitId, MaxSdk.ErrorInfo errorInfo, MaxSdk.AdInfo adInfo)
        {
            OnDisplayFailed(Match(_rewarded, adUnitId), errorInfo);
        }

        private void OnInterstitialDisplayFailed(string adUnitId, MaxSdk.ErrorInfo errorInfo, MaxSdk.AdInfo adInfo)
        {
            OnDisplayFailed(Match(_interstitial, adUnitId), errorInfo);
        }

        private void OnRewardedReceivedReward(string adUnitId, MaxSdk.Reward reward, MaxSdk.AdInfo adInfo)
        {
            Slot slot = Match(_rewarded, adUnitId);
            if (slot == null)
            {
                return;
            }

            slot.IsRewardReceived = true;

            //== 광고가 이미 닫혀 보상을 기다리던 중이면 바로 보상으로 끝냅니다.
            if (slot.IsHidden)
            {
                slot.ShowSource?.TrySetResult(AdShowStatus.Rewarded);
            }
        }

        private void OnRewardedHidden(string adUnitId, MaxSdk.AdInfo adInfo)
        {
            Slot slot = Match(_rewarded, adUnitId);
            if (slot == null)
            {
                return;
            }

            slot.IsHidden = true;
            Load(AdFormat.Rewarded);

            if (slot.IsRewardReceived)
            {
                slot.ShowSource?.TrySetResult(AdShowStatus.Rewarded);
                return;
            }

            ResolveRewardedAfterGraceAsync(slot, slot.ShowSource).Forget();
        }

        private void OnInterstitialHidden(string adUnitId, MaxSdk.AdInfo adInfo)
        {
            Slot slot = Match(_interstitial, adUnitId);
            if (slot == null)
            {
                return;
            }

            slot.ShowSource?.TrySetResult(AdShowStatus.Closed);
            Load(AdFormat.Interstitial);
        }

        private void OnRevenuePaid(string adUnitId, MaxSdk.AdInfo adInfo)
        {
            //== MAX 콜백은 모든 광고 단위에 대해 오므로, 다른 광고 단위의 매출이 섞여 두 번 집계되지 않게 거릅니다.
            if (Match(_rewarded, adUnitId) == null && Match(_interstitial, adUnitId) == null)
            {
                return;
            }

            //== 매출을 받지 못하면 MAX 는 -1 을 줍니다. 잘못된 값이 집계되지 않게 넘기지 않습니다.
            if (adInfo == null || adInfo.Revenue < 0d)
            {
                return;
            }

            Action<AdRevenue> handlers = _revenuePaid;
            if (handlers == null)
            {
                return;
            }

            AdRevenue revenue = new AdRevenue(Name, adInfo.NetworkName, adUnitId, adInfo.AdFormat, adInfo.Placement, adInfo.Revenue, "USD");
            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<AdRevenue>)list[i]).Invoke(revenue);
                }
                catch (Exception exception)
                {
                    Log.Error($"[AppLovinMaxProvider] RevenuePaid 구독자에서 예외 발생: {exception}", LogColor.Red);
                }
            }
        }

        #endregion

        #region Private Helpers - State

        private void OnLoaded(Slot slot)
        {
            if (slot == null)
            {
                return;
            }

            slot.IsLoading = false;
            slot.IsLoaded = true;
            slot.RetryAttempt = 0;
        }

        private void OnLoadFailed(Slot slot, MaxSdk.ErrorInfo errorInfo)
        {
            if (slot == null)
            {
                return;
            }

            slot.IsLoading = false;
            slot.IsLoaded = false;
            slot.RetryAttempt++;
            double delaySeconds = Math.Pow(2d, Math.Min(MaxRetryExponent, slot.RetryAttempt));
            Log.Warning($"[AppLovinMaxProvider] {slot.Format} 로드 실패({errorInfo?.Code}: {errorInfo?.Message}). {delaySeconds}초 뒤 다시 시도합니다.", LogColor.Yellow);
            RetryLoadAsync(slot.Format, delaySeconds).Forget();
        }

        private void OnDisplayFailed(Slot slot, MaxSdk.ErrorInfo errorInfo)
        {
            if (slot == null)
            {
                return;
            }

            Log.Warning($"[AppLovinMaxProvider] {slot.Format} 표시 실패({errorInfo?.Code}: {errorInfo?.Message}).", LogColor.Yellow);
            slot.IsLoaded = false;
            slot.ShowSource?.TrySetResult(AdShowStatus.Failed);
            Load(slot.Format);
        }

        private async UniTaskVoid RetryLoadAsync(AdFormat format, double delaySeconds)
        {
            try
            {
                await UniTask.Delay(TimeSpan.FromSeconds(delaySeconds), DelayType.Realtime);
                Load(format);
            }
            catch (Exception exception)
            {
                Log.Warning($"[AppLovinMaxProvider] 로드 재시도 실패: {exception.Message}", LogColor.Yellow);
            }
        }

        //== 닫힌 뒤 늦게 오는 보상을 잠시 기다립니다. 그 사이 새 보여 주기가 시작됐다면 이 결과는 버립니다.
        private async UniTaskVoid ResolveRewardedAfterGraceAsync(Slot slot, UniTaskCompletionSource<AdShowStatus> source)
        {
            if (source == null)
            {
                return;
            }

            try
            {
                await UniTask.Delay(TimeSpan.FromSeconds(Math.Max(0f, RewardGraceSeconds)), DelayType.Realtime);
            }
            catch (Exception)
            {
            }

            if (slot.ShowSource == source)
            {
                source.TrySetResult(slot.IsRewardReceived ? AdShowStatus.Rewarded : AdShowStatus.Closed);
            }
        }

        #endregion
    }
}
