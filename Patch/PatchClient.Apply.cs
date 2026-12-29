using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    public sealed partial class PatchClient
    {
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

        #endregion
    }
}
