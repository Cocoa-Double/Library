using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    /// <summary>슬롯에 무엇이 들어 있는지 적은 기록(slot.json)입니다.</summary>
    [Serializable]
    public sealed class PatchSlotRecord
    {
        /// <summary>이 슬롯을 만든(또는 마지막으로 확인한) 매니페스트의 sequence.</summary>
        public long sequence = -1;

        /// <summary>슬롯을 쓴 시각(UTC).</summary>
        public string committedAt;

        /// <summary>슬롯의 파일 목록(매니페스트 항목 그대로).</summary>
        public List<PatchEntry> entries = new List<PatchEntry>();

        /// <summary>id 의 항목을 찾습니다.</summary>
        public PatchEntry Find(string id)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] != null && string.Equals(entries[i].id, id, StringComparison.Ordinal))
                {
                    return entries[i];
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 종류(kind)마다 staging → active → previous 세 칸을 두는 캐시입니다. 모든 handler 가 이 한 가지 규칙을 씁니다.
    /// </summary>
    /// <remarks>
    /// <para><b>구조</b></para>
    /// <para>
    /// {root}/{kind}/blobs/{sha256}{확장자}: 항목 파일. 내용 해시가 이름이라 같은 파일은 한 번만 받고 한 번만 둡니다. 확장자는 항목 id 의 것을 붙입니다(Addressables 처럼 확장자로 읽는 방법을 고르는 쪽을 위해).
    /// {root}/{kind}/staging|active|previous/: slot.json(목록), manifest.pack(그 슬롯을 만든 매니페스트와 서명 원본을 한 파일로 묶은 것 — PatchFiles.Pack)만 둡니다.
    /// 서명 원본은 부팅 때 디스크의 파일을 다시 검증하는 데 씁니다. 매니페스트와 서명을 한 파일로 한 번에 바꾸므로 중간에 꺼져도 짝이 어긋나지 않습니다.
    /// </para>
    /// <para><b>흐름</b></para>
    /// <para>
    /// BeginStage 가 빈 staging 을 만들고, 바뀐 항목만 blob 으로 씁니다(바뀌지 않은 항목은 이미 있는 blob 을 그대로 가리킴 — 전체 복사가 없음).
    /// handler 검증이 끝나면 FinishStage 가 기록을 쓰고, Commit 이 previous 를 지우고 active → previous, staging → active 로 작은 폴더 이름만 바꿉니다.
    /// Revert 는 active 를 버리고 previous 를 active 로 되돌립니다. previous 의 blob 은 지우지 않았으므로 그대로 쓸 수 있습니다. 되돌리기는 한 단계입니다.
    /// 올리기·되돌리기 뒤 active 와 previous 어느 기록도 가리키지 않는 blob 을 지웁니다.
    /// </para>
    /// <para>
    /// 두 번의 이름 바꾸기 사이에서 앱이 꺼지면 active 가 없습니다. 다음에 그 종류를 처음 만질 때 Recover 가 staging 에 기록이 있으면(검증까지 끝난 슬롯) 마저 올리고,
    /// 아니면 previous 를 active 로 되돌립니다. 메인 스레드에서만 쓰세요.
    /// </para>
    /// </remarks>
    public sealed class PatchCacheSlots
    {
        #region Constants

        public const string StagingFolder = "staging";
        public const string ActiveFolder = "active";
        public const string PreviousFolder = "previous";
        public const string BlobsFolder = "blobs";
        public const string RecordFileName = "slot.json";
        /// <summary>슬롯을 만든 매니페스트와 서명을 묶은 파일(PatchFiles.Pack).</summary>
        public const string ManifestPackFileName = "manifest.pack";

        #endregion

        #region Fields

        private readonly string _root;
        private readonly HashSet<string> _recovered = new HashSet<string>(StringComparer.Ordinal);

        //== 확인 한 번에 같은 기록을 여러 번 읽지 않게 active 기록을 종류별로 둡니다. 슬롯을 바꾸는 메서드가 지웁니다.
        private readonly Dictionary<string, PatchSlotRecord> _activeRecords = new Dictionary<string, PatchSlotRecord>(StringComparer.Ordinal);

        #endregion

        #region Properties

        /// <summary>캐시 루트.</summary>
        public string Root
        {
            get { return _root; }
        }

        #endregion

        #region Constructors

        public PatchCacheSlots(string root)
        {
            if (string.IsNullOrEmpty(root))
            {
                throw new ArgumentException("캐시 루트가 비었습니다.", nameof(root));
            }

            _root = root;
        }

        #endregion

        #region Public API - Paths

        public string GetKindDirectory(string kind)
        {
            if (!PatchManifestValidator.IsSafeId(kind))
            {
                throw new ArgumentException($"쓸 수 없는 종류 이름 '{kind}'", nameof(kind));
            }

            return Path.Combine(_root, kind);
        }

        public string GetSlotDirectory(string kind, string slot)
        {
            return Path.Combine(GetKindDirectory(kind), slot);
        }

        /// <summary>항목의 blob 경로({kind}/blobs/{sha256}{id 의 확장자}). 파일이 없을 수 있습니다.</summary>
        public string GetBlobPath(string kind, PatchEntry entry)
        {
            string extension = Path.GetExtension(entry.id ?? string.Empty);
            if (extension.Length > 16 || !PatchManifestValidator.IsSafeId("x" + extension))
            {
                extension = string.Empty;
            }

            //== slot.json 은 서명이 없으므로 해시 모양이 아닌 값은 blob 이름으로 쓰지 않습니다(경로 조작 방지).
            string name = PatchManifestValidator.IsSha256Hex(entry.sha256) ? entry.sha256.ToLowerInvariant() : "invalid";
            return Path.Combine(Path.Combine(GetKindDirectory(kind), BlobsFolder), name + extension);
        }

        /// <summary>active 슬롯 항목의 파일 경로. 항목이 없으면 null.</summary>
        public string GetActivePath(string kind, string id)
        {
            PatchEntry entry = ReadActiveRecord(kind).Find(id);
            return entry != null ? GetBlobPath(kind, entry) : null;
        }

        #endregion

        #region Public API - Records

        /// <summary>
        /// 메모리에 둔 active 기록을 버려 다음에 디스크에서 다시 읽게 합니다. 같은 캐시 루트를 다른 PatchClient 가 바꿨을 수 있어, 루트 잠금을 얻은 직후에 부릅니다.
        /// </summary>
        public void InvalidateCache()
        {
            _activeRecords.Clear();
        }

        /// <summary>active 슬롯 기록. 없으면 빈 기록.</summary>
        public PatchSlotRecord ReadActiveRecord(string kind)
        {
            Recover(kind);
            if (!_activeRecords.TryGetValue(kind, out PatchSlotRecord record))
            {
                record = ReadRecord(GetSlotDirectory(kind, ActiveFolder)) ?? new PatchSlotRecord();
                record.entries = record.entries ?? new List<PatchEntry>();
                _activeRecords[kind] = record;
            }

            return record;
        }

        /// <summary>active 슬롯의 항목 바이트(해시는 확인하지 않음). 없으면 null.</summary>
        public byte[] ReadActive(string kind, string id)
        {
            string path = GetActivePath(kind, id);
            return path != null ? AtomicFile.ReadAllBytesOrNull(path) : null;
        }

        /// <summary>항목의 blob 이 이미 있는지.</summary>
        public bool HasBlob(string kind, PatchEntry entry)
        {
            //== 크기까지 맞아야 있는 것으로 봅니다(잘린 파일이면 다시 받음). 해시는 부팅 검증이 확인하고, 맞지 않으면 지워 다음 확인에서 다시 받습니다.
            string path = GetBlobPath(kind, entry);
            try
            {
                return PatchManifestValidator.IsSha256Hex(entry.sha256) && File.Exists(path) && new FileInfo(path).Length == entry.size;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>active 슬롯을 만든 매니페스트 원본과 서명. 없으면 false.</summary>
        public bool TryReadActiveManifest(string kind, out byte[] manifest, out byte[] signature)
        {
            Recover(kind);
            string directory = GetSlotDirectory(kind, ActiveFolder);
            return PatchFiles.TryUnpack(AtomicFile.ReadAllBytesOrNull(Path.Combine(directory, ManifestPackFileName)), out manifest, out signature);
        }

        public bool HasPrevious(string kind)
        {
            return File.Exists(Path.Combine(GetSlotDirectory(kind, PreviousFolder), RecordFileName));
        }

        #endregion

        #region Public API - Stage / Commit / Revert

        /// <summary>빈 staging 을 만듭니다.</summary>
        public bool BeginStage(string kind)
        {
            Recover(kind);
            string staging = GetSlotDirectory(kind, StagingFolder);
            if (!AtomicFile.TryDeleteDirectory(staging))
            {
                return false;
            }

            try
            {
                Directory.CreateDirectory(staging);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>검증이 끝난 항목 바이트를 blob 으로 씁니다. 같은 해시의 blob 이 있으면 쓰지 않습니다.</summary>
        public bool WriteBlob(string kind, PatchEntry entry, byte[] data)
        {
            if (!PatchManifestValidator.IsSafeId(entry.id) || !PatchManifestValidator.IsSha256Hex(entry.sha256))
            {
                return false;
            }

            string path = GetBlobPath(kind, entry);
            return HasBlob(kind, entry) || AtomicFile.TryWriteAllBytes(path, data);
        }

        /// <summary>staging 에 매니페스트 원본·서명(한 묶음 파일)과 기록을 씁니다. handler 검증이 끝난 뒤에 부르세요. 기록은 마지막에 씁니다(기록이 있으면 검증까지 마친 staging).</summary>
        public bool FinishStage(string kind, PatchSlotRecord record, byte[] manifest, byte[] signature)
        {
            return WriteSlotFiles(GetSlotDirectory(kind, StagingFolder), record, manifest, signature);
        }

        /// <summary>staging 을 버리고, 어느 슬롯도 가리키지 않는 blob 을 지웁니다.</summary>
        public void AbortStage(string kind)
        {
            AtomicFile.TryDeleteDirectory(GetSlotDirectory(kind, StagingFolder));
            CollectGarbage(kind);
        }

        /// <summary>staging 을 active 로 올리고 지금 active 를 previous 로 내립니다.</summary>
        public bool Commit(string kind)
        {
            string staging = GetSlotDirectory(kind, StagingFolder);
            string active = GetSlotDirectory(kind, ActiveFolder);
            string previous = GetSlotDirectory(kind, PreviousFolder);
            if (!File.Exists(Path.Combine(staging, RecordFileName)))
            {
                return false;
            }

            _activeRecords.Remove(kind);
            try
            {
                if (!AtomicFile.TryDeleteDirectory(previous))
                {
                    return false;
                }

                if (Directory.Exists(active))
                {
                    Directory.Move(active, previous);
                }

                Directory.Move(staging, active);
                CollectGarbage(kind);
                return true;
            }
            catch (Exception)
            {
                //== 두 번째 이름 바꾸기가 실패했으면 previous 를 되돌려 active 를 비워 두지 않습니다.
                RestorePreviousIfActiveMissing(active, previous);
                return false;
            }
        }

        /// <summary>active 를 버리고 previous 를 active 로 되돌립니다. previous 가 없으면 active 만 비웁니다(내장 데이터로 돌아감).</summary>
        public bool Revert(string kind)
        {
            string active = GetSlotDirectory(kind, ActiveFolder);
            string previous = GetSlotDirectory(kind, PreviousFolder);
            _activeRecords.Remove(kind);
            try
            {
                if (!AtomicFile.TryDeleteDirectory(active))
                {
                    return false;
                }

                if (Directory.Exists(previous))
                {
                    Directory.Move(previous, active);
                }

                CollectGarbage(kind);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 파일이 바뀌지 않은 active 슬롯의 매니페스트를 새로 받아들인 것으로 바꿉니다(previous 는 그대로).
        /// 부팅 검증이 "마지막으로 받은 sequence 보다 옛 슬롯" 을 거부하므로, 바뀐 파일이 없어도 확인할 때마다 슬롯의 매니페스트를 최신으로 맞춥니다.
        /// </summary>
        public bool Restamp(string kind, PatchSlotRecord record, byte[] manifest, byte[] signature)
        {
            string active = GetSlotDirectory(kind, ActiveFolder);
            if (!File.Exists(Path.Combine(active, RecordFileName)))
            {
                return false;
            }

            _activeRecords.Remove(kind);

            //== 매니페스트·서명 묶음을 먼저 한 번에 바꾸고 기록을 마지막에 씁니다. 중간에 꺼지면 기록과 매니페스트의 sequence 가 달라도 부팅 검증은 서명된 매니페스트만 믿습니다.
            return WriteSlotFiles(active, record, manifest, signature);
        }

        /// <summary>
        /// active 와 previous 슬롯을 지우고 쓰지 않는 blob 을 정리합니다(내장 데이터·원본 코드로 돌아감). 종류 폴더의 다른 파일(코드 핫픽스의 부팅 가드 등)은 남깁니다.
        /// </summary>
        public bool Deactivate(string kind)
        {
            _activeRecords.Remove(kind);
            bool ok = AtomicFile.TryDeleteDirectory(GetSlotDirectory(kind, ActiveFolder)) & AtomicFile.TryDeleteDirectory(GetSlotDirectory(kind, PreviousFolder));
            CollectGarbage(kind);
            return ok;
        }

        /// <summary>종류의 모든 슬롯과 blob 을 지웁니다(내장 데이터로 돌아감).</summary>
        public bool Clear(string kind)
        {
            _activeRecords.Remove(kind);
            return AtomicFile.TryDeleteDirectory(GetKindDirectory(kind));
        }

        #endregion

        #region Private Helpers

        private static bool WriteSlotFiles(string directory, PatchSlotRecord record, byte[] manifest, byte[] signature)
        {
            //== 매니페스트와 서명은 한 파일로 묶어 한 번에 바꿉니다(따로 쓰면 사이에 꺼졌을 때 짝이 어긋나 서명 확인이 실패).
            if (manifest != null && signature != null && !AtomicFile.TryWriteAllBytes(Path.Combine(directory, ManifestPackFileName), PatchFiles.Pack(manifest, signature)))
            {
                return false;
            }

            return AtomicFile.TryWriteAllBytes(Path.Combine(directory, RecordFileName), Encoding.UTF8.GetBytes(JsonUtility.ToJson(record)));
        }

        //== active·previous·staging 기록이 가리키지 않는 blob 을 지웁니다. 지우지 못한 파일은 다음 정리 때 다시 봅니다.
        private void CollectGarbage(string kind)
        {
            string blobs = Path.Combine(GetKindDirectory(kind), BlobsFolder);
            if (!Directory.Exists(blobs))
            {
                return;
            }

            HashSet<string> keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] slots = { StagingFolder, ActiveFolder, PreviousFolder };
            for (int s = 0; s < slots.Length; s++)
            {
                PatchSlotRecord record = ReadRecord(GetSlotDirectory(kind, slots[s]));
                if (record?.entries == null)
                {
                    continue;
                }

                for (int i = 0; i < record.entries.Count; i++)
                {
                    if (record.entries[i] != null)
                    {
                        keep.Add(Path.GetFileName(GetBlobPath(kind, record.entries[i])));
                    }
                }
            }

            try
            {
                foreach (string file in Directory.GetFiles(blobs))
                {
                    if (!keep.Contains(Path.GetFileName(file)))
                    {
                        AtomicFile.TryDelete(file);
                    }
                }
            }
            catch (Exception)
            {
                //== 다음 정리에서 다시 봅니다.
            }
        }

        //== Commit 의 두 이름 바꾸기 사이에서 꺼진 경우를 바로잡습니다. 종류마다 처음 한 번만 봅니다.
        private void Recover(string kind)
        {
            if (!_recovered.Add(kind))
            {
                return;
            }

            string staging = GetSlotDirectory(kind, StagingFolder);
            string active = GetSlotDirectory(kind, ActiveFolder);
            string previous = GetSlotDirectory(kind, PreviousFolder);
            if (Directory.Exists(active))
            {
                return;
            }

            try
            {
                //== 기록은 handler 검증이 끝난 뒤에 쓰므로, 기록이 있는 staging 은 검증까지 마친 슬롯입니다.
                if (File.Exists(Path.Combine(staging, RecordFileName)))
                {
                    Directory.Move(staging, active);
                    return;
                }

                RestorePreviousIfActiveMissing(active, previous);
            }
            catch (Exception)
            {
                //== 다음 실행에서 다시 시도합니다.
                _recovered.Remove(kind);
            }
        }

        private static void RestorePreviousIfActiveMissing(string active, string previous)
        {
            try
            {
                if (!Directory.Exists(active) && Directory.Exists(previous))
                {
                    Directory.Move(previous, active);
                }
            }
            catch (Exception)
            {
                //== 되돌리지 못하면 active 가 없는 상태, 즉 내장 데이터로 동작합니다.
            }
        }

        private static PatchSlotRecord ReadRecord(string directory)
        {
            byte[] bytes = AtomicFile.ReadAllBytesOrNull(Path.Combine(directory, RecordFileName));
            if (bytes == null)
            {
                return null;
            }

            return PatchManifestValidator.TryParse<PatchSlotRecord>(PatchManifestValidator.DecodeUtf8(bytes));
        }

        #endregion
    }

    /// <summary>
    /// 부팅 때 슬롯을 다시 검증하는 도우미입니다. 슬롯의 매니페스트 원본·서명을 PatchBootOptions 기준으로 확인하고, 서명된 매니페스트의 해시로 blob 을 대조합니다.
    /// </summary>
    public static class PatchSlotVerifier
    {
        /// <summary>active 슬롯의 서명된 매니페스트. 확인에 실패하면 Ok 가 아닌 결과.</summary>
        public static PatchValidationResult VerifyActive(PatchCacheSlots slots, string kind, PatchStoredCheck check, IPatchKeyResolver keys)
        {
            if (!slots.TryReadActiveManifest(kind, out byte[] manifest, out byte[] signature))
            {
                return new PatchValidationResult(PatchStatus.DownloadFailed, null, "슬롯에 매니페스트가 없습니다.");
            }

            return PatchManifestValidator.VerifyStored(manifest, signature, keys, check);
        }

        /// <summary>PatchBootOptions 와 그 루트의 state.json 으로 active 슬롯을 확인합니다.</summary>
        public static PatchValidationResult VerifyActiveForBoot(PatchCacheSlots slots, string kind, string localBuildId)
        {
            return VerifyActive(slots, kind, PatchStoredCheck.FromBootOptions(slots.Root, localBuildId, kind), PatchBootOptions.ResolveKeys());
        }

        /// <summary>서명된 매니페스트에서 kind·id 항목을 찾습니다.</summary>
        public static PatchEntry FindSigned(PatchManifest manifest, string kind, string id)
        {
            if (manifest?.entries == null)
            {
                return null;
            }

            for (int i = 0; i < manifest.entries.Count; i++)
            {
                PatchEntry entry = manifest.entries[i];
                if (entry != null && entry.kind == kind && entry.id == id)
                {
                    return entry;
                }
            }

            return null;
        }

        /// <summary>
        /// 슬롯 기록(slot.json)의 id ∩ 서명된 매니페스트 항목을 기록 순서대로 돌려줍니다. 돌려준 항목은 서명된 매니페스트의 것이라 해시·크기를 믿을 수 있습니다.
        /// slot.json 은 서명이 없어 목록 참고용입니다. 기록은 확인 때 이 앱에서 걸러진(꺼짐·다른 앱 버전·크기 초과) 항목을 빼고 실제로 받아 둔 목록이므로,
        /// 매니페스트 전체에서 고르면 걸러진 항목이 이전 슬롯이 남긴 같은 해시의 blob 으로 올라갈 수 있습니다. 부팅 때 올릴 항목은 이 교집합에서만 고르고 <see cref="ReadVerified"/> 로 읽으세요.
        /// </summary>
        public static List<PatchEntry> GetSignedRecordedEntries(PatchCacheSlots slots, string kind, PatchManifest signed)
        {
            List<PatchEntry> result = new List<PatchEntry>();
            PatchSlotRecord record = slots.ReadActiveRecord(kind);
            for (int i = 0; i < record.entries.Count; i++)
            {
                string id = record.entries[i]?.id;
                PatchEntry entry = id != null ? FindSigned(signed, kind, id) : null;
                if (entry != null)
                {
                    result.Add(entry);
                }
            }

            return result;
        }

        /// <summary>서명된 항목의 blob 을 읽어 크기·해시를 확인합니다. 맞지 않으면 null 이고, 손상·변조된 blob 은 지웁니다.</summary>
        public static byte[] ReadVerified(PatchCacheSlots slots, string kind, PatchEntry signed)
        {
            return signed != null ? ReadVerifiedFile(slots.GetBlobPath(kind, signed), signed, true) : null;
        }

        //== 파일을 읽어 크기·해시를 확인합니다. deleteOnMismatch 면 읽었지만 맞지 않는 파일을 지워, 다음 확인에서 needsDownload 가 되어 다시 받게 합니다.
        internal static byte[] ReadVerifiedFile(string path, PatchEntry entry, bool deleteOnMismatch)
        {
            byte[] bytes = AtomicFile.ReadAllBytesOrNull(path);
            if (PatchManifestValidator.VerifyFile(entry, bytes) == PatchStatus.Ok)
            {
                return bytes;
            }

            if (deleteOnMismatch && bytes != null)
            {
                AtomicFile.TryDelete(path);
            }

            return null;
        }
    }
}
