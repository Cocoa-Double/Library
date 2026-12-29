using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

using Cocoa.Lib.MasterTable;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// kind=table 항목으로 마스터 테이블을 실행 중에 바꾸는 handler 입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// MasterTableSO 는 데이터를 통째로 바꾸는 API 를 일부러 에디터 전용으로 두었습니다(빌드에서 게임 코드가 테이블을 덮어쓰지 못하게).
    /// 그래서 이 handler 는 기존 에셋을 고치지 않고, 같은 타입의 새 인스턴스를 만들어 JSON 을 덮어쓴 뒤 등록한 콜백으로 넘깁니다. 게임은 콜백에서 테이블 참조를 바꿉니다.
    /// 기존 에셋은 그대로라 패치를 되돌리면 원래 에셋을 다시 넘기면 됩니다.
    /// </para>
    /// <para>
    /// 파일 형식은 JsonUtility.ToJson(테이블 에셋) 결과 그대로입니다(필드 "_datas"). 에디터에서 테이블 에셋을 고른 뒤 JsonUtility.ToJson 으로 만들면 됩니다.
    /// Stage 에서 새 인스턴스를 만들고 행이 하나도 없으면(빈 JSON, 다른 테이블의 JSON) 거부합니다. 행 수 확인을 끄려면 AllowEmpty 를 켭니다.
    /// </para>
    /// <code>
    /// handler.Register("item", typeof(ItemTable), table =&gt; Tables.Item = (ItemTable)table, () =&gt; builtInItemTable);
    /// // 부팅 때 지난번 패치를 다시 적용(슬롯 서명을 PatchBootOptions 기준으로 다시 확인)
    /// handler.ApplyActive(client.Slots);
    /// </code>
    /// </remarks>
    public sealed class MasterTablePatchHandler : IPatchHandler
    {
        #region Nested Types

        private sealed class Binding
        {
            public Type TableType;
            public Action<MasterTableBase> Apply;
            public Func<MasterTableBase> BuiltIn;
            public MasterTableBase Current;
        }

        private sealed class StagedTables
        {
            public readonly Dictionary<string, MasterTableBase> Created = new Dictionary<string, MasterTableBase>(StringComparer.Ordinal);
            public readonly Dictionary<string, MasterTableBase> Before = new Dictionary<string, MasterTableBase>(StringComparer.Ordinal);
        }

        #endregion

        #region Fields

        private readonly Dictionary<string, Binding> _bindings = new Dictionary<string, Binding>(StringComparer.Ordinal);

        //== 이 handler 가 만든 인스턴스(파괴 대상)와, 적용 실패 시 되돌릴 수 있게 잠시 남겨 두는 인스턴스.
        private readonly HashSet<MasterTableBase> _created = new HashSet<MasterTableBase>();
        private readonly HashSet<MasterTableBase> _heldForRevert = new HashSet<MasterTableBase>();

        #endregion

        #region Properties

        public string Kind
        {
            get { return PatchKind.Table; }
        }

        public PatchTiming Timing
        {
            get { return PatchTiming.Runtime; }
        }

        /// <summary>행이 없는 테이블도 받을지(기본 false).</summary>
        public bool AllowEmpty { get; set; }

        /// <summary>테이블 파일 하나의 크기 상한(바이트, 기본 16MB).</summary>
        public long MaxEntryBytes { get; set; } = 16L * 1024 * 1024;

        #endregion

        #region Public API

        /// <summary>항목 id 와 테이블 타입, 적용 콜백을 등록합니다.</summary>
        /// <param name="id">매니페스트 항목 id.</param>
        /// <param name="tableType">MasterTableBase 를 상속한 구체 타입.</param>
        /// <param name="apply">새 테이블을 받는 콜백. 메인 스레드에서 불립니다.</param>
        /// <param name="builtIn">항목이 매니페스트에서 빠졌을 때 돌아갈 내장 테이블. null 이면 그대로 둡니다.</param>
        public void Register(string id, Type tableType, Action<MasterTableBase> apply, Func<MasterTableBase> builtIn = null)
        {
            if (!PatchManifestValidator.IsSafeId(id))
            {
                throw new ArgumentException($"쓸 수 없는 id '{id}'", nameof(id));
            }

            if (tableType == null || !typeof(MasterTableBase).IsAssignableFrom(tableType) || tableType.IsAbstract)
            {
                throw new ArgumentException("MasterTableBase 를 상속한 구체 타입이어야 합니다.", nameof(tableType));
            }

            _bindings[id] = new Binding { TableType = tableType, Apply = apply ?? throw new ArgumentNullException(nameof(apply)), BuiltIn = builtIn };
        }

        /// <summary>
        /// active 슬롯에 있는 테이블을 다시 적용합니다. 부팅 때(테이블을 처음 쓰기 전) 부르세요. 적용한 수를 돌려줍니다.
        /// 슬롯의 매니페스트 서명을 PatchBootOptions 기준으로 다시 확인하고, 서명된 매니페스트의 해시로 파일을 대조합니다. 맞지 않으면 내장 테이블을 씁니다.
        /// </summary>
        public int ApplyActive(PatchCacheSlots slots)
        {
            if (slots == null || !PatchKillSwitch.IsDataPatchEnabled)
            {
                return 0;
            }

            PatchValidationResult signed = PatchSlotVerifier.VerifyActiveForBoot(slots, Kind, null);
            if (!signed.IsOk)
            {
                if (signed.Status != PatchStatus.DownloadFailed)
                {
                    Log.Warning($"[Patch] 테이블 슬롯을 다시 확인하지 못해 내장 데이터를 씁니다: {signed}");
                }

                return 0;
            }

            //== 기록에는 있지만 서명된 매니페스트에 없는 테이블은 올리지 않고 내장 데이터를 씁니다.
            PatchSlotRecord record = slots.ReadActiveRecord(Kind);
            for (int i = 0; i < record.entries.Count; i++)
            {
                string id = record.entries[i]?.id;
                if (id != null && _bindings.ContainsKey(id) && PatchSlotVerifier.FindSigned(signed.Manifest, Kind, id) == null)
                {
                    Log.Warning($"[Patch] 테이블 '{id}' 가 서명된 매니페스트에 없습니다. 내장 데이터를 씁니다.");
                }
            }

            int count = 0;
            List<PatchEntry> entries = PatchSlotVerifier.GetSignedRecordedEntries(slots, Kind, signed.Manifest);
            for (int i = 0; i < entries.Count; i++)
            {
                string id = entries[i].id;
                if (!_bindings.TryGetValue(id, out Binding binding))
                {
                    continue;
                }

                byte[] bytes = PatchSlotVerifier.ReadVerified(slots, Kind, entries[i]);
                if (bytes == null)
                {
                    Log.Warning($"[Patch] 테이블 '{id}' 캐시가 서명된 매니페스트와 다릅니다. 내장 데이터를 씁니다.");
                    continue;
                }

                MasterTableBase table = Create(binding.TableType, bytes, out string error);
                if (table == null)
                {
                    Log.Warning($"[Patch] 테이블 '{id}' 캐시를 읽지 못했습니다: {error}");
                    continue;
                }

                Deliver(id, binding, table);
                count++;
            }

            return count;
        }

        /// <summary>
        /// 등록하지 않은 테이블 id 는 받지 않고 건너뜁니다(NoHandler). 그 항목 하나 때문에 table 종류 전체가 실패하지 않게 하려는 것입니다(새 앱 버전용 테이블을 같은 매니페스트에 넣는 경우 등).
        /// 등록한 항목은 크기 상한을 봅니다.
        /// </summary>
        public PatchStatus CheckEntry(PatchEntry entry)
        {
            if (entry.id == null || !_bindings.ContainsKey(entry.id))
            {
                return PatchStatus.NoHandler;
            }

            return entry.size > MaxEntryBytes ? PatchStatus.TooLarge : PatchStatus.Ok;
        }

        public bool Stage(PatchStageContext context, out string error)
        {
            StagedTables staged = new StagedTables();
            for (int i = 0; i < context.ChangedEntries.Count; i++)
            {
                string id = context.ChangedEntries[i].id;
                if (!_bindings.TryGetValue(id, out Binding binding))
                {
                    error = $"테이블 '{id}' 가 등록되지 않았습니다(MasterTablePatchHandler.Register).";
                    DestroyAll(staged.Created);
                    return false;
                }

                MasterTableBase table = Create(binding.TableType, context.ReadEntry(id), out error);
                if (table == null)
                {
                    error = $"테이블 '{id}': {error}";
                    DestroyAll(staged.Created);
                    return false;
                }

                staged.Created[id] = table;
            }

            context.State = staged;
            error = null;
            return true;
        }

        public Task<bool> CommitAsync(PatchStageContext context)
        {
            StagedTables staged = (StagedTables)context.State;
            foreach (KeyValuePair<string, MasterTableBase> pair in staged.Created)
            {
                Binding binding = _bindings[pair.Key];
                staged.Before[pair.Key] = binding.Current;
                if (binding.Current != null)
                {
                    _heldForRevert.Add(binding.Current);
                }

                Deliver(pair.Key, binding, pair.Value);
            }

            for (int i = 0; i < context.RemovedIds.Count; i++)
            {
                if (_bindings.TryGetValue(context.RemovedIds[i], out Binding binding) && binding.BuiltIn != null)
                {
                    staged.Before[context.RemovedIds[i]] = binding.Current;
                    Deliver(context.RemovedIds[i], binding, binding.BuiltIn());
                }
            }

            //== 성공했으므로 되돌리기용으로 잡아 둔 이전 인스턴스를 놓아 파괴합니다.
            ReleaseHeld(staged);
            return Task.FromResult(true);
        }

        /// <summary>
        /// 적용 실패 뒤 되돌립니다. Commit 이 넘긴 테이블은 이전 테이블(없으면 내장)로 돌리고, Stage 가 만들었지만 넘기지 못한 새 인스턴스(슬롯을 올리지 못해 Commit 전에 실패한 경우 포함)는 파괴합니다.
        /// </summary>
        public void Revert(PatchStageContext context)
        {
            if (!(context.State is StagedTables staged))
            {
                return;
            }

            foreach (KeyValuePair<string, MasterTableBase> pair in staged.Before)
            {
                _heldForRevert.Remove(pair.Value);
                Binding binding = _bindings[pair.Key];
                MasterTableBase restore = pair.Value ?? binding.BuiltIn?.Invoke();
                if (restore != null)
                {
                    Deliver(pair.Key, binding, restore);
                }
            }

            //== 지금 쓰이지 않는 새 인스턴스는 남기지 않습니다(누수 방지). 위의 Deliver 가 이미 파괴한 것은 _created 에 없어 건너뜁니다.
            foreach (KeyValuePair<string, MasterTableBase> pair in staged.Created)
            {
                if (pair.Value != null && (!_bindings.TryGetValue(pair.Key, out Binding binding) || binding.Current != pair.Value) && _created.Remove(pair.Value))
                {
                    DestroyObject(pair.Value);
                }
            }

            staged.Created.Clear();
        }

        private void ReleaseHeld(StagedTables staged)
        {
            foreach (KeyValuePair<string, MasterTableBase> pair in staged.Before)
            {
                if (pair.Value == null || !_heldForRevert.Remove(pair.Value))
                {
                    continue;
                }

                Binding binding = _bindings[pair.Key];
                if (pair.Value != binding.Current && _created.Remove(pair.Value))
                {
                    DestroyObject(pair.Value);
                }
            }
        }

        #endregion

        #region Private Helpers

        private MasterTableBase Create(Type type, byte[] bytes, out string error)
        {
            if (bytes == null)
            {
                error = "파일이 없습니다.";
                return null;
            }

            MasterTableBase table = (MasterTableBase)ScriptableObject.CreateInstance(type);
            try
            {
                JsonUtility.FromJsonOverwrite(PatchJson.DecodeUtf8(bytes), table);
            }
            catch (Exception e)
            {
                DestroyObject(table);
                error = e.Message;
                return null;
            }

            if (!AllowEmpty && table.Count == 0)
            {
                DestroyObject(table);
                error = "행이 하나도 없습니다(다른 테이블의 JSON 이거나 빈 파일).";
                return null;
            }

            table.name = type.Name + " (patched)";
            table.Warmup();
            _created.Add(table);
            error = null;
            return table;
        }

        //== 이 handler 가 만든 이전 인스턴스는 넘긴 뒤 파괴합니다(내장 에셋은 파괴하지 않음). 되돌리기용으로 Before 에 잡아 둔 인스턴스는 Revert 가 끝날 때까지 남깁니다.
        private void Deliver(string id, Binding binding, MasterTableBase table)
        {
            MasterTableBase previous = binding.Current;
            binding.Current = table;
            try
            {
                binding.Apply(table);
            }
            catch (Exception e)
            {
                Log.Error($"[Patch] 테이블 '{id}' 적용 콜백 예외: {e}");
            }

            if (previous != null && previous != table && _created.Contains(previous) && !_heldForRevert.Contains(previous))
            {
                _created.Remove(previous);
                DestroyObject(previous);
            }
        }

        //== 플레이 중에는 Destroy, Edit 모드(에디터 테스트·도구)에서는 Destroy 를 쓸 수 없어 DestroyImmediate 를 씁니다.
        private static void DestroyObject(UnityEngine.Object target)
        {
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(target);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        private void DestroyAll(Dictionary<string, MasterTableBase> tables)
        {
            foreach (KeyValuePair<string, MasterTableBase> pair in tables)
            {
                if (pair.Value != null)
                {
                    _created.Remove(pair.Value);
                    DestroyObject(pair.Value);
                }
            }

            tables.Clear();
        }

        #endregion
    }
}
