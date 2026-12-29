using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    public sealed partial class PatchClient
    {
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
    }
}
