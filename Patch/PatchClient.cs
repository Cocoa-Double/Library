using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

using Cocoa.Lib.Util;

#if COCOALIB_UNITASK
using PlanTask = Cysharp.Threading.Tasks.UniTask<Cocoa.Lib.Patch.PatchPlan>;
using ApplyTask = Cysharp.Threading.Tasks.UniTask<Cocoa.Lib.Patch.PatchApplyResult>;
#else
using PlanTask = System.Threading.Tasks.Task<Cocoa.Lib.Patch.PatchPlan>;
using ApplyTask = System.Threading.Tasks.Task<Cocoa.Lib.Patch.PatchApplyResult>;
#endif

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 원격 패치의 진입점입니다. <see cref="CheckAsync"/> 로 서명된 매니페스트를 받아 검증하고, <see cref="ApplyAsync"/> 로 종류별 handler 에 적용합니다.
    /// </summary>
    /// <remarks>
    /// <para><b>사용</b></para>
    /// <code>
    /// var client = new PatchClient(new PatchClientOptions { BaseUrl = "https://cdn.example.com/patch/live/", Channel = "live" });
    /// client.AddHandler(new RemoteConfigPatchHandler());
    /// PatchPlan plan = await client.CheckAsync();
    /// if (plan.HasUpdates)
    /// {
    ///     PatchApplyResult result = await client.ApplyAsync(plan);
    /// }
    /// </code>
    /// <para><b>CheckAsync</b></para>
    /// <para>
    /// 매니페스트(256KB 상한)와 서명(4KB 상한)을 받아 PatchManifestValidator 로 검증합니다(서명 → 스키마·채널·appId → 만료 → sequence(같은 번호는 마지막으로 받아들인 것과 바이트가 같을 때만) → appVersion·buildId → 항목).
    /// 통과하면 sequence 와 킬 스위치, 매니페스트 원본·서명을 디스크에 남기고, 킬 스위치와 인라인 config 를 바로 반영합니다. 끄는 신호는 파일을 받기 전에 효과가 나야 하기 때문입니다.
    /// 그 뒤 항목마다 받을지(최소 앱 버전, 빌드 ID, handler 유무와 상한, 킬 스위치)와 새로 받아야 하는지(active 슬롯의 해시와 blob 유무)를 계획에 적습니다.
    /// 파일이 바뀌지 않은 종류는 슬롯의 매니페스트만 이번 것으로 바꿉니다(부팅 검증이 옛 sequence 의 슬롯을 거부하기 때문).
    /// 네트워크에 실패하면 아무것도 바꾸지 않으며, 원격 설정은 마지막으로 검증된 값이 그대로 남습니다.
    /// </para>
    /// <para><b>ApplyAsync</b></para>
    /// <para>
    /// 계획의 sequence 가 그 사이에 받아들인 것보다 옛것이면 거부합니다. 종류마다 따로 처리합니다(config → table → catalog → code → 그 밖, 이름순).
    /// 한 종류 안에서는 바뀐 파일만 받아(항목 size 가 상한) 크기·해시를 확인하고 blob 으로 씀, 바뀌지 않은 항목의 blob 도 읽어서 크기·해시를 다시 확인 → handler.Stage 로 내용 검증
    /// (확인한 바이트를 그대로 넘김) → 슬롯을 active 로 올림 → handler.CommitAsync. 어느 단계든 실패하면 그 종류만 되돌리고(staging 버림 또는 슬롯 previous 복원 + handler.Revert)
    /// 다음 종류로 넘어갑니다. 전송이 예외를 던져도(http 금지 설정 등) 그 종류의 staging 을 버리고 DownloadFailed 로 돌려줍니다.
    /// 킬 스위치로 꺼진 종류는 새로 받지 않지만, 코드 항목의 철회(매니페스트에서 빠짐)는 꺼져 있어도 처리합니다.
    /// 코드 핫픽스(Boot)는 슬롯에만 올리고 다음 실행의 부팅 때 적용되며, 결과의 RequiresRestart 가 true 가 됩니다.
    /// </para>
    /// <para>
    /// 같은 캐시 루트에서는 한 번에 하나의 Check 또는 Apply 만 돕니다(같은 루트를 쓰는 PatchClient 가 여럿이어도 루트 단위 잠금). 겹쳐 부르면 Canceled 상태의 결과를 바로 돌려줍니다.
    /// 메인 스레드에서 부르세요.
    /// UniTask(com.cysharp.unitask 2.3.0 이상)가 있으면 UniTask, 없으면 Task 를 돌려줍니다.
    /// </para>
    /// </remarks>
    public sealed partial class PatchClient
    {
        #region Static Fields

        //== 적용 순서. 가벼운 설정이 먼저 반영되고, 다음 실행에 효과가 나는 코드는 뒤입니다.
        private static readonly string[] KindOrder = { PatchKind.Config, PatchKind.Table, PatchKind.Catalog, PatchKind.Code };

        //== 이보다 큰 파일의 해시는 스레드 풀에서 계산합니다.
        private const int LargeHashBytes = 256 * 1024;

        //== 지금 Check·Apply 중인 캐시 루트. 같은 루트의 슬롯·state 를 두 클라이언트가 동시에 바꾸지 못하게 합니다.
        private static readonly HashSet<string> BusyRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        //== 적용 중 읽지 못한(I/O 오류) 바뀌지 않은 blob 경로. 다음 확인에서 다시 받게 해 같은 DownloadFailed 가 계속되지 않게 합니다. BusyRoots 잠금으로 보호합니다.
        private static readonly HashSet<string> UnreadableBlobs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Fields

        private readonly PatchClientOptions _options;
        private readonly IPatchTransport _transport;
        private readonly IPatchKeyResolver _keys;
        private readonly PatchCacheSlots _slots;
        private readonly PatchStateStore _state;
        private readonly Dictionary<string, IPatchHandler> _handlers = new Dictionary<string, IPatchHandler>(StringComparer.Ordinal);
        private readonly string _rootKey;

        #endregion

        #region Properties

        /// <summary>캐시 슬롯. handler 가 부팅 때 active 내용을 읽을 때 씁니다.</summary>
        public PatchCacheSlots Slots
        {
            get { return _slots; }
        }

        #endregion

        #region Constructors

        public PatchClient(PatchClientOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            if (string.IsNullOrEmpty(options.BaseUrl))
            {
                throw new ArgumentException("BaseUrl 이 비었습니다.", nameof(options));
            }

            if (options.MaxSignatureBytes > PatchFiles.MaxSignatureBytes)
            {
                throw new ArgumentException($"MaxSignatureBytes 는 {PatchFiles.MaxSignatureBytes} 바이트를 넘을 수 없습니다(캐시의 매니페스트·서명 묶음 상한).", nameof(options));
            }

            _options = options;
            _transport = options.Transport ?? new UnityWebRequestPatchTransport();
            _keys = options.Keys ?? PatchKeyRing.Default;
            string root = string.IsNullOrEmpty(options.CacheRoot) ? PatchFiles.DefaultRoot : options.CacheRoot;
            _slots = new PatchCacheSlots(root);
            _state = new PatchStateStore(root);
            _rootKey = NormalizeRoot(root);
        }

        #endregion

        #region Public API

        /// <summary>handler 를 등록합니다. 같은 종류를 다시 등록하면 바꿉니다.</summary>
        public PatchClient AddHandler(IPatchHandler handler)
        {
            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            _handlers[handler.Kind] = handler;
            return this;
        }

        /// <summary>매니페스트를 받아 검증하고 계획을 만듭니다.</summary>
        public async PlanTask CheckAsync(CancellationToken cancellationToken = default)
        {
            if (!TryEnterRoot())
            {
                return new PatchPlan(PatchStatus.Canceled, "같은 캐시 루트에서 다른 확인·적용이 진행 중입니다.", null, null, null);
            }

            try
            {
                return await CheckCoreAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return new PatchPlan(PatchStatus.Canceled, null, null, null, null);
            }
            finally
            {
                ExitRoot();
            }
        }

        /// <summary>계획을 적용합니다.</summary>
        public async ApplyTask ApplyAsync(PatchPlan plan, CancellationToken cancellationToken = default)
        {
            PatchApplyResult result = new PatchApplyResult();
            if (plan == null || plan.Status != PatchStatus.Ok)
            {
                result.KindList.Add(new PatchKindResult(string.Empty, plan?.Status ?? PatchStatus.InvalidFormat, PatchTiming.Runtime, "적용할 수 있는 계획이 아닙니다."));
                return result;
            }

            if (!TryEnterRoot())
            {
                result.KindList.Add(new PatchKindResult(string.Empty, PatchStatus.Canceled, PatchTiming.Runtime, "같은 캐시 루트에서 다른 확인·적용이 진행 중입니다."));
                return result;
            }

            try
            {
                //== 확인과 적용 사이에 더 새 매니페스트를 받아들였으면 이 계획은 옛것입니다.
                long accepted = _state.GetSequence(plan.Manifest.channel);
                if (plan.Manifest.sequence < accepted)
                {
                    result.KindList.Add(new PatchKindResult(string.Empty, PatchStatus.OldSequence, PatchTiming.Runtime, $"계획의 sequence {plan.Manifest.sequence} 가 받아들인 {accepted} 보다 작습니다."));
                    return result;
                }

                List<string> kinds = OrderKinds(plan);
                for (int i = 0; i < kinds.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    PatchKindResult kindResult = await ApplyKindAsync(plan, kinds[i], cancellationToken);
                    result.KindList.Add(kindResult);
                    if (kindResult.Status == PatchStatus.Ok && kindResult.Timing == PatchTiming.Boot)
                    {
                        result.RequiresRestart = true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                result.KindList.Add(new PatchKindResult(string.Empty, PatchStatus.Canceled, PatchTiming.Runtime, null));
            }
            finally
            {
                ExitRoot();
            }

            return result;
        }

        #endregion

        #region Private Helpers - Transport / Root Lock

        //== 매니페스트·서명 받기. 전송이 예외를 던지면(취소 제외) 실패 결과로 바꿉니다.
        private async Task<PatchFetchResult> FetchAsync(string url, long maxBytes, CancellationToken cancellationToken)
        {
            try
            {
                return await _transport.FetchAsync(url, maxBytes, _options.StallTimeoutSeconds, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                return PatchFetchResult.Fail("전송 예외: " + e.Message);
            }
        }

        //== 루트 잠금을 얻으면 이 인스턴스가 들고 있던 state·슬롯 기록을 버립니다. 같은 루트를 쓰는 다른 클라이언트가 그사이 하한·sequence 를 올렸을 수 있어,
        //== 옛 값으로 state.json 을 다시 써 하한을 되돌리지 않게 디스크에서 다시 읽습니다.
        private bool TryEnterRoot()
        {
            lock (BusyRoots)
            {
                if (!BusyRoots.Add(_rootKey))
                {
                    return false;
                }
            }

            _state.Reload();
            _slots.InvalidateCache();
            return true;
        }

        private void ExitRoot()
        {
            lock (BusyRoots)
            {
                BusyRoots.Remove(_rootKey);
            }
        }

        private static string NormalizeRoot(string root)
        {
            try
            {
                return System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            }
            catch (Exception)
            {
                return root;
            }
        }

        private string ResolveUrl(string url)
        {
            if (url.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                return url;
            }

            string baseUrl = _options.BaseUrl;
            bool isHttp = baseUrl.IndexOf("://", StringComparison.Ordinal) >= 0;
            if (!isHttp)
            {
                //== 로컬 폴더 기준이면 경로 합치기로 둡니다(FolderPatchTransport 가 그대로 읽음).
                return System.IO.Path.Combine(baseUrl, url.Replace('/', System.IO.Path.DirectorySeparatorChar));
            }

            return baseUrl.EndsWith("/", StringComparison.Ordinal) ? baseUrl + url : baseUrl + "/" + url;
        }

        #endregion
    }
}
