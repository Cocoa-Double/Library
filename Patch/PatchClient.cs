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
    public sealed class PatchClient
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

        #region Private Helpers - Check

        private async Task<PatchPlan> CheckCoreAsync(CancellationToken cancellationToken)
        {
            PatchFetchResult manifestFetch = await FetchAsync(ResolveUrl(PatchManifest.FileName), _options.MaxManifestBytes, cancellationToken);
            if (!manifestFetch.Success)
            {
                return new PatchPlan(manifestFetch.TooLarge ? PatchStatus.TooLarge : PatchStatus.DownloadFailed, "매니페스트: " + manifestFetch.Error, null, null, null);
            }

            PatchFetchResult signatureFetch = await FetchAsync(ResolveUrl(PatchManifest.SignatureFileName), _options.MaxSignatureBytes, cancellationToken);
            if (!signatureFetch.Success)
            {
                return new PatchPlan(signatureFetch.TooLarge ? PatchStatus.TooLarge : PatchStatus.DownloadFailed, "서명: " + signatureFetch.Error, null, null, null);
            }

            DateTime now = _options.UtcNow != null ? _options.UtcNow() : DateTime.UtcNow;
            PatchValidationContext context = CreateContext(now);
            PatchValidationResult validation = PatchManifestValidator.Validate(manifestFetch.Data, signatureFetch.Data, _keys, context);
            if (!validation.IsOk)
            {
                Log.Warning($"[Patch] 매니페스트를 거부했습니다: {validation}");
                return new PatchPlan(validation.Status, validation.Message, null, null, null);
            }

            PatchManifest manifest = validation.Manifest;
            //== 서명된 원본(latest)을 먼저 쓰고 state 를 나중에 씁니다. 중간에 꺼져도 state 가 latest 보다 앞서지 않습니다.
            if (!_state.SaveLatest(manifest.channel, manifestFetch.Data, signatureFetch.Data) || !_state.Accept(manifest, now, HashUtil.Sha256Hex(manifestFetch.Data)))
            {
                Log.Warning("[Patch] state.json 이나 매니페스트 사본을 쓰지 못했습니다. 이번 실행에서는 계속하지만 다음 부팅에 남지 않을 수 있습니다.");
            }

            PatchKillSwitch.ApplyVerified(manifest.killSwitch);
            RemoteConfig.ApplyVerified(RemoteConfig.ManifestSource, manifest.config ?? new List<PatchConfigItem>());

            PatchPlan plan = new PatchPlan(PatchStatus.Ok, null, manifest, manifestFetch.Data, signatureFetch.Data);
            BuildItems(plan, context);
            RestampUnchanged(plan, now);
            return plan;
        }

        private PatchValidationContext CreateContext(DateTime now)
        {
            PatchValidationContext context = new PatchValidationContext
            {
                Channel = _options.Channel,
                LastAcceptedSequence = _state.GetSequence(_options.Channel),
                LastAcceptedManifestSha256 = _state.GetManifestSha256(_options.Channel),
                UtcNow = now,
                AppVersion = string.IsNullOrEmpty(_options.AppVersion) ? PatchBootOptions.DefaultAppVersion : _options.AppVersion,
                AppId = string.IsNullOrEmpty(_options.AppId) ? PatchBootOptions.DefaultAppId : _options.AppId,
                LocalBuildId = string.IsNullOrEmpty(_options.LocalBuildId) ? PatchBuildInfo.CodeBuildId : _options.LocalBuildId
            };
#if UNITY_EDITOR
            context.SkipSignature = _options.SkipSignatureInEditor;
#endif
            PatchBootOptions.WarnIfEmptyAppId(context.AppId);
            return context;
        }

        private void BuildItems(PatchPlan plan, PatchValidationContext context)
        {
            List<PatchEntry> entries = plan.Manifest.entries ?? new List<PatchEntry>();
            Dictionary<string, HashSet<string>> keptIdsByKind = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            for (int i = 0; i < entries.Count; i++)
            {
                PatchEntry entry = entries[i];
                PatchStatus status = PatchManifestValidator.CheckEntry(entry, context);
                _handlers.TryGetValue(entry.kind, out IPatchHandler handler);
                if (status == PatchStatus.Ok && handler == null)
                {
                    status = PatchStatus.NoHandler;
                }

                if (status == PatchStatus.Ok && !IsKindEnabled(entry.kind))
                {
                    status = PatchStatus.Disabled;
                }

                //== 받기 전에 크기를 거릅니다. 매니페스트의 size 가 받을 때의 상한이 되므로 큰 항목은 내려받기 자체를 시작하지 않습니다.
                if (status == PatchStatus.Ok && entry.size > _options.MaxEntryBytes)
                {
                    status = PatchStatus.TooLarge;
                }

                if (status == PatchStatus.Ok)
                {
                    status = handler.CheckEntry(entry);

                    //== handler 가 이 id 를 맡지 않는다고 하면(NoHandler — 등록하지 않은 테이블 등) 받지 않되, 이미 active 에 있으면 철회로 보지 않고
                    //== active 의 기록을 새 슬롯에 그대로 옮깁니다(handler 에는 넘기지 않음).
                    if (status == PatchStatus.NoHandler)
                    {
                        PatchEntry active = _slots.ReadActiveRecord(entry.kind).Find(entry.id);
                        if (active != null)
                        {
                            Keep(keptIdsByKind, entry);
                            if (!plan.PreservedByKind.TryGetValue(entry.kind, out List<PatchEntry> preserved))
                            {
                                preserved = new List<PatchEntry>();
                                plan.PreservedByKind.Add(entry.kind, preserved);
                            }

                            preserved.Add(active);
                        }
                    }
                }

                bool needsDownload = false;
                if (status == PatchStatus.Ok)
                {
                    Keep(keptIdsByKind, entry);
                    PatchEntry active = _slots.ReadActiveRecord(entry.kind).Find(entry.id);
                    needsDownload = active == null || !HashUtil.HexEquals(active.sha256, entry.sha256) || !_slots.HasBlob(entry.kind, entry)
                                    || IsUnreadable(_slots.GetBlobPath(entry.kind, entry));
                }

                plan.ItemList.Add(new PatchPlanItem(entry, status, needsDownload));
            }

            //== 같은 종류의 다른 항목에 딸린 항목(IPatchEntryDependency)을 거릅니다. 받지 않기로 한 항목은 Disabled 로 바꾸고 유지 목록에서도 뺍니다(슬롯 기록에서 철회).
            ApplyDependencies(plan, keptIdsByKind);

            //== active 슬롯에 있는데 이번 매니페스트에서 (적용 대상으로) 빠진 항목은 지웁니다. 꺼진 데이터 종류는 건드리지 않지만, 코드 철회는 꺼져 있어도 처리합니다.
            foreach (KeyValuePair<string, IPatchHandler> pair in _handlers)
            {
                string kind = pair.Key;
                if (!IsKindEnabled(kind) && kind != PatchKind.Code)
                {
                    continue;
                }

                PatchSlotRecord record = _slots.ReadActiveRecord(kind);
                keptIdsByKind.TryGetValue(kind, out HashSet<string> kept);
                List<string> removed = null;
                for (int i = 0; i < record.entries.Count; i++)
                {
                    string id = record.entries[i]?.id;
                    if (id != null && (kept == null || !kept.Contains(id)))
                    {
                        removed = removed ?? new List<string>();
                        removed.Add(id);
                    }
                }

                if (removed != null)
                {
                    plan.RemovedByKind[kind] = removed;
                }
            }
        }

        private void ApplyDependencies(PatchPlan plan, Dictionary<string, HashSet<string>> keptIdsByKind)
        {
            foreach (KeyValuePair<string, IPatchHandler> pair in _handlers)
            {
                if (!(pair.Value is IPatchEntryDependency dependency))
                {
                    continue;
                }

                List<PatchEntry> accepted = new List<PatchEntry>();
                for (int i = 0; i < plan.ItemList.Count; i++)
                {
                    if (plan.ItemList[i].Status == PatchStatus.Ok && plan.ItemList[i].Entry.kind == pair.Key)
                    {
                        accepted.Add(plan.ItemList[i].Entry);
                    }
                }

                for (int i = 0; i < plan.ItemList.Count; i++)
                {
                    PatchPlanItem item = plan.ItemList[i];
                    if (item.Status != PatchStatus.Ok || item.Entry.kind != pair.Key || dependency.IsNeeded(item.Entry, accepted))
                    {
                        continue;
                    }

                    plan.ItemList[i] = new PatchPlanItem(item.Entry, PatchStatus.Disabled, false);
                    if (keptIdsByKind.TryGetValue(pair.Key, out HashSet<string> kept))
                    {
                        kept.Remove(item.Entry.id);
                    }
                }
            }
        }

        private static void Keep(Dictionary<string, HashSet<string>> keptIdsByKind, PatchEntry entry)
        {
            if (!keptIdsByKind.TryGetValue(entry.kind, out HashSet<string> kept))
            {
                kept = new HashSet<string>(StringComparer.Ordinal);
                keptIdsByKind.Add(entry.kind, kept);
            }

            kept.Add(entry.id);
        }

        //== 파일이 하나도 바뀌지 않은 종류는 슬롯 매니페스트만 이번 것으로 바꿉니다. 그래야 부팅 검증의 "마지막으로 받은 sequence 이상" 조건을 만족합니다.
        private void RestampUnchanged(PatchPlan plan, DateTime now)
        {
            foreach (KeyValuePair<string, IPatchHandler> pair in _handlers)
            {
                string kind = pair.Key;
                if (!IsKindEnabled(kind) || plan.RemovedByKind.ContainsKey(kind))
                {
                    continue;
                }

                PatchSlotRecord record = _slots.ReadActiveRecord(kind);
                if (record.entries.Count == 0 || record.sequence >= plan.Manifest.sequence)
                {
                    continue;
                }

                List<PatchEntry> current = new List<PatchEntry>();
                bool changed = false;
                for (int i = 0; i < plan.ItemList.Count; i++)
                {
                    PatchPlanItem item = plan.ItemList[i];
                    if (item.Entry.kind == kind && item.Status == PatchStatus.Ok)
                    {
                        current.Add(item.Entry);
                        changed |= item.NeedsDownload;
                    }
                }

                if (plan.PreservedByKind.TryGetValue(kind, out List<PatchEntry> preserved))
                {
                    current.AddRange(preserved);
                }

                if (changed || current.Count != record.entries.Count)
                {
                    continue;
                }

                PatchSlotRecord stamped = new PatchSlotRecord { sequence = plan.Manifest.sequence, committedAt = PatchVersion.FormatUtc(now), entries = current };
                if (_slots.Restamp(kind, stamped, plan.ManifestBytes, plan.Signature))
                {
                    _state.RaiseSlotFloor(kind, plan.Manifest.sequence);
                }
            }
        }

        private static bool IsKindEnabled(string kind)
        {
            return kind == PatchKind.Code ? PatchKillSwitch.IsCodeHotfixEnabled : PatchKillSwitch.IsDataPatchEnabled;
        }

        #endregion

        #region Private Helpers - Apply

        private static List<string> OrderKinds(PatchPlan plan)
        {
            HashSet<string> kinds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < plan.ItemList.Count; i++)
            {
                if (plan.ItemList[i].Status == PatchStatus.Ok)
                {
                    kinds.Add(plan.ItemList[i].Entry.kind);
                }
            }

            foreach (KeyValuePair<string, List<string>> pair in plan.RemovedByKind)
            {
                kinds.Add(pair.Key);
            }

            List<string> ordered = new List<string>();
            for (int i = 0; i < KindOrder.Length; i++)
            {
                if (kinds.Remove(KindOrder[i]))
                {
                    ordered.Add(KindOrder[i]);
                }
            }

            List<string> rest = new List<string>(kinds);
            rest.Sort(StringComparer.Ordinal);
            ordered.AddRange(rest);
            return ordered;
        }

        private async Task<PatchKindResult> ApplyKindAsync(PatchPlan plan, string kind, CancellationToken cancellationToken)
        {
            if (!_handlers.TryGetValue(kind, out IPatchHandler handler))
            {
                return new PatchKindResult(kind, PatchStatus.NoHandler, PatchTiming.Runtime, null);
            }

            //== 확인과 적용 사이에 킬 스위치가 켜졌을 수 있어 다시 봅니다. 코드 철회(지우기만)는 꺼져 있어도 진행합니다.
            bool enabled = IsKindEnabled(kind);
            if (!enabled && kind != PatchKind.Code)
            {
                return new PatchKindResult(kind, PatchStatus.Disabled, handler.Timing, "킬 스위치로 꺼져 있습니다.");
            }

            List<PatchEntry> entries = new List<PatchEntry>();
            List<PatchEntry> changed = new List<PatchEntry>();
            if (enabled)
            {
                for (int i = 0; i < plan.ItemList.Count; i++)
                {
                    PatchPlanItem item = plan.ItemList[i];
                    if (item.Status == PatchStatus.Ok && item.Entry.kind == kind)
                    {
                        entries.Add(item.Entry);
                        if (item.NeedsDownload)
                        {
                            changed.Add(item.Entry);
                        }
                    }
                }
            }

            plan.RemovedByKind.TryGetValue(kind, out List<string> removed);
            removed = removed ?? new List<string>();
            if (changed.Count == 0 && removed.Count == 0)
            {
                return new PatchKindResult(kind, enabled ? PatchStatus.UpToDate : PatchStatus.Disabled, handler.Timing, null);
            }

            if (!_slots.BeginStage(kind))
            {
                return new PatchKindResult(kind, PatchStatus.StorageFailed, handler.Timing, "staging 슬롯을 만들지 못했습니다.");
            }

            //== ⑥ 파일별 크기·sha256. 항목 size 를 받기 상한으로 넘겨 그보다 큰 응답은 끝까지 받지 않습니다. 하나라도 틀리면 이 종류 전체를 버립니다.
            //== 바뀌지 않은 항목도 blob 을 읽어 크기·해시를 다시 확인합니다(받은 뒤 디스크에서 바뀌었을 수 있음). 확인한 바이트를 handler 에 그대로 넘깁니다.
            Dictionary<string, byte[]> verified = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            PatchKindResult failure;
            try
            {
                failure = await DownloadChangedAsync(kind, handler, changed, verified, cancellationToken);
                if (failure.Status == PatchStatus.Ok)
                {
                    failure = await VerifyUnchangedAsync(kind, handler, entries, verified);
                }
            }
            catch (OperationCanceledException)
            {
                _slots.AbortStage(kind);
                throw;
            }
            catch (Exception e)
            {
                //== 전송이 예외를 던졌습니다(설정으로 금지된 http 등). staging 을 버리고 이 종류만 실패로 둡니다.
                _slots.AbortStage(kind);
                return new PatchKindResult(kind, PatchStatus.DownloadFailed, handler.Timing, "전송 예외: " + e.Message);
            }

            if (failure.Status != PatchStatus.Ok)
            {
                _slots.AbortStage(kind);
                return failure;
            }

            PatchStageContext context = new PatchStageContext(kind, plan.Manifest, _slots, entries, changed, removed, verified);
            string error;
            bool staged;
            try
            {
                staged = handler.Stage(context, out error);
            }
            catch (Exception e)
            {
                staged = false;
                error = e.ToString();
            }

            if (!staged)
            {
                _slots.AbortStage(kind);
                return new PatchKindResult(kind, PatchStatus.HandlerFailed, handler.Timing, error);
            }

            //== handler 가 맡지 않아 그대로 둔 active 항목은 기록에만 옮깁니다(blob 은 해시 이름이라 그대로 남음).
            List<PatchEntry> recorded = entries;
            if (plan.PreservedByKind.TryGetValue(kind, out List<PatchEntry> preserved))
            {
                recorded = new List<PatchEntry>(entries);
                recorded.AddRange(preserved);
            }

            PatchSlotRecord record = new PatchSlotRecord
            {
                sequence = plan.Manifest.sequence,
                committedAt = PatchVersion.FormatUtc(_options.UtcNow != null ? _options.UtcNow() : DateTime.UtcNow),
                entries = recorded
            };

            if (!_slots.FinishStage(kind, record, plan.ManifestBytes, plan.Signature) || !_slots.Commit(kind))
            {
                _slots.AbortStage(kind);

                //== Stage 가 만든 것(테이블 인스턴스 등)을 handler 가 정리하게 합니다. Commit 전이라 게임 상태는 바뀌지 않았습니다.
                RevertHandler(kind, handler, context);
                return new PatchKindResult(kind, PatchStatus.StorageFailed, handler.Timing, "슬롯을 올리지 못했습니다.");
            }

            bool committed;
            string commitError = null;
            try
            {
                committed = await handler.CommitAsync(context);
            }
            catch (Exception e)
            {
                committed = false;
                commitError = e.ToString();
            }

            if (!committed)
            {
                _slots.Revert(kind);
                RevertHandler(kind, handler, context);
                return new PatchKindResult(kind, PatchStatus.HandlerFailed, handler.Timing, commitError ?? "적용에 실패해 되돌렸습니다.");
            }

            //== 이 종류의 슬롯이 이 매니페스트로 올라갔으므로 부팅 하한을 올립니다(확인만 하고 적용하지 못한 종류는 그대로라 기존 슬롯이 계속 쓰임).
            _state.RaiseSlotFloor(kind, plan.Manifest.sequence);
            return new PatchKindResult(kind, PatchStatus.Ok, handler.Timing, null);
        }

        //== 바뀐 항목을 받아 크기·해시를 확인하고 blob 으로 씁니다. 성공하면 Ok 상태의 결과.
        private async Task<PatchKindResult> DownloadChangedAsync(string kind, IPatchHandler handler, List<PatchEntry> changed, Dictionary<string, byte[]> verified,
                                                                 CancellationToken cancellationToken)
        {
            for (int i = 0; i < changed.Count; i++)
            {
                PatchEntry entry = changed[i];
                PatchFetchResult fetch = await _transport.FetchAsync(ResolveUrl(entry.url), Math.Max(1, entry.size), _options.StallTimeoutSeconds, cancellationToken);
                PatchStatus fileStatus = fetch.Success ? await VerifyBytesAsync(entry, fetch.Data) : fetch.TooLarge ? PatchStatus.TooLarge : PatchStatus.DownloadFailed;
                if (fileStatus != PatchStatus.Ok)
                {
                    return new PatchKindResult(kind, fileStatus, handler.Timing, $"'{entry.id}': {(fetch.Success ? fileStatus.ToString() : fetch.Error)}");
                }

                //== 전에 읽지 못한 blob 이면 받은 바이트로 다시 씁니다(같은 해시 파일이 있어도). 쓰기도 실패하면 받은 바이트로만 올리고 표시는 남깁니다.
                string blobPath = _slots.GetBlobPath(kind, entry);
                if (IsUnreadable(blobPath))
                {
                    if (AtomicFile.TryWriteAllBytes(blobPath, fetch.Data))
                    {
                        MarkUnreadable(blobPath, false);
                    }
                }
                else if (!_slots.WriteBlob(kind, entry, fetch.Data))
                {
                    return new PatchKindResult(kind, PatchStatus.StorageFailed, handler.Timing, $"'{entry.id}' 를 쓰지 못했습니다.");
                }

                verified[entry.id] = fetch.Data;
            }

            return new PatchKindResult(kind, PatchStatus.Ok, handler.Timing, null);
        }

        //== 이번에 받지 않은(바뀌지 않은) 항목의 blob 을 읽어 크기·해시를 확인합니다. 크기·해시가 틀리면 blob 을 지워 다음 확인에서 다시 받게 하고 이 종류를 실패로 둡니다.
        //== 읽기 자체가 실패하면(잠김, 일시적 I/O 오류) 지우지 않고 DownloadFailed 로만 둡니다(멀쩡한 파일을 지우지 않게).
        private async Task<PatchKindResult> VerifyUnchangedAsync(string kind, IPatchHandler handler, List<PatchEntry> entries, Dictionary<string, byte[]> verified)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                PatchEntry entry = entries[i];
                if (verified.ContainsKey(entry.id))
                {
                    continue;
                }

                string path = _slots.GetBlobPath(kind, entry);
                (byte[] bytes, PatchStatus status) = await ReadAndVerifyAsync(path, entry);
                if (bytes == null)
                {
                    //== 다음 확인은 이 항목을 다시 받습니다(읽기 실패가 계속돼도 영구 DownloadFailed 가 되지 않게).
                    MarkUnreadable(path, true);
                    return new PatchKindResult(kind, PatchStatus.DownloadFailed, handler.Timing, $"캐시의 '{entry.id}' 를 읽지 못했습니다. 다음 확인에서 다시 받습니다.");
                }

                if (status != PatchStatus.Ok)
                {
                    AtomicFile.TryDelete(path);
                    return new PatchKindResult(kind, status, handler.Timing, $"캐시의 '{entry.id}' 가 매니페스트와 다릅니다. 다음 확인에서 다시 받습니다.");
                }

                verified[entry.id] = bytes;
            }

            return new PatchKindResult(kind, PatchStatus.Ok, handler.Timing, null);
        }

        private static bool IsUnreadable(string path)
        {
            lock (BusyRoots)
            {
                return UnreadableBlobs.Count > 0 && UnreadableBlobs.Contains(path);
            }
        }

        private static void MarkUnreadable(string path, bool unreadable)
        {
            lock (BusyRoots)
            {
                if (unreadable)
                {
                    UnreadableBlobs.Add(path);
                }
                else
                {
                    UnreadableBlobs.Remove(path);
                }
            }
        }

        //== 큰 파일의 해시는 메인 스레드를 막지 않게 스레드 풀에서 계산합니다.
        private static async Task<PatchStatus> VerifyBytesAsync(PatchEntry entry, byte[] data)
        {
            if (data != null && data.Length > LargeHashBytes)
            {
                return await BackgroundWork.Run(() => PatchManifestValidator.VerifyFile(entry, data));
            }

            return PatchManifestValidator.VerifyFile(entry, data);
        }

        //== 캐시 blob 을 읽어 크기·해시를 확인합니다. 큰 파일은 읽기와 해시를 함께 스레드 풀에서 해 메인 스레드가 동기 읽기로 멈추지 않게 합니다. 읽지 못하면 bytes 가 null.
        private static async Task<(byte[] bytes, PatchStatus status)> ReadAndVerifyAsync(string path, PatchEntry entry)
        {
            if (entry.size > LargeHashBytes)
            {
                return await BackgroundWork.Run(() => ReadAndVerify(path, entry));
            }

            return ReadAndVerify(path, entry);
        }

        private static (byte[] bytes, PatchStatus status) ReadAndVerify(string path, PatchEntry entry)
        {
            byte[] bytes = AtomicFile.ReadAllBytesOrNull(path);
            return (bytes, bytes != null ? PatchManifestValidator.VerifyFile(entry, bytes) : PatchStatus.DownloadFailed);
        }

        private static void RevertHandler(string kind, IPatchHandler handler, PatchStageContext context)
        {
            try
            {
                handler.Revert(context);
            }
            catch (Exception e)
            {
                Log.Error($"[Patch] {kind} 되돌리기 중 예외: {e}");
            }
        }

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
