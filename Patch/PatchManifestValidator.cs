using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    /// <summary>매니페스트 검증에 쓰는 이 기기의 기준 값입니다.</summary>
    public sealed class PatchValidationContext
    {
        /// <summary>받아들일 채널.</summary>
        public string Channel;

        /// <summary>마지막으로 받아들인 sequence. 없으면 -1.</summary>
        public long LastAcceptedSequence = -1;

        /// <summary>
        /// 이 채널에서 마지막으로 받아들인 매니페스트 바이트의 SHA-256(state.json). 같은 sequence 는 이 값과 바이트가 같을 때만 받아들입니다.
        /// 모르면 null — 비교할 수 없어 같은 sequence 를 받아들입니다(옛 state·사본 소실로 같은 번호가 영구 거부되지 않게. 로컬 파일 변조는 범위 밖).
        /// </summary>
        public string LastAcceptedManifestSha256;

        /// <summary>지금 UTC 시각. 서버 시각을 아는 게임은 기기 시계 대신 그 값을 넣으세요.</summary>
        public DateTime UtcNow;

        /// <summary>지금 앱 버전(Application.version).</summary>
        public string AppVersion;

        /// <summary>지금 앱 식별자(Application.identifier). 매니페스트의 appId 와 같아야 합니다.</summary>
        public string AppId;

        /// <summary>지금 앱의 코드 빌드 ID. 핫픽스를 쓰지 않으면 비웁니다.</summary>
        public string LocalBuildId;

        /// <summary>dev- 키를 거부할지. 기본은 <see cref="PatchKeyRing.RejectsDevKeys"/>.</summary>
        public bool RejectDevKeys = PatchKeyRing.RejectsDevKeys;

        //== 서명 확인 끄기. 에디터에서만 켤 수 있도록 공개하지 않고, PatchClientOptions 가 UNITY_EDITOR 에서만 채웁니다.
        internal bool SkipSignature;
    }

    /// <summary>부팅 때 디스크의 매니페스트를 다시 확인하는 기준입니다(PatchBootOptions 에서 만듦).</summary>
    public sealed class PatchStoredCheck
    {
        /// <summary>받아들일 채널.</summary>
        public string Channel = "live";

        /// <summary>지금 앱 식별자. 매니페스트의 appId 와 같아야 합니다.</summary>
        public string AppId;

        /// <summary>지금 앱 버전. 매니페스트의 appVersion(값이 있을 때)과 항목의 minAppVersion 을 확인 때와 같은 규칙으로 다시 봅니다.</summary>
        public string AppVersion;

        /// <summary>
        /// 지금 앱의 코드 빌드 ID. 빈 문자열이면 빌드 ID 가 없는 앱으로 보고(buildId 가 있는 항목은 올리지 않음), null 이면 알 수 없는 것으로 보고 buildId 를 보지 않습니다
        /// (데이터 슬롯은 핫픽스 부팅보다 먼저 읽힐 수 있어 null 을 씀). 값이 있으면 최상위 buildId 와 항목 buildId 를 확인합니다.
        /// </summary>
        public string LocalBuildId;

        /// <summary>지금 UTC 시각.</summary>
        public DateTime UtcNow;

        /// <summary>만료 뒤 유예 일수.</summary>
        public int ExpiryGraceDays = 30;

        /// <summary>받아들일 최소 sequence(슬롯이면 그 종류의 슬롯 하한, latest 매니페스트면 받아들인 sequence).</summary>
        public long MinSequence = -1;

        /// <summary>dev- 키 거부 여부.</summary>
        public bool RejectDevKeys = PatchKeyRing.RejectsDevKeys;

        /// <summary>PatchBootOptions 와 state.json 으로 만듭니다. kind 를 주면 그 종류의 슬롯 하한, 아니면 채널의 받아들인 sequence 를 하한으로 씁니다.</summary>
        public static PatchStoredCheck FromBootOptions(string root, string localBuildId, string kind = null)
        {
            PatchStateStore state = new PatchStateStore(root);
            return new PatchStoredCheck
            {
                Channel = PatchBootOptions.Channel,
                AppId = PatchBootOptions.ResolveAppId(),
                AppVersion = PatchBootOptions.ResolveAppVersion(),
                LocalBuildId = localBuildId,
                UtcNow = PatchBootOptions.ResolveNow(),
                ExpiryGraceDays = PatchBootOptions.ExpiryGraceDays,
                MinSequence = kind != null ? state.GetSlotFloor(kind) : state.GetSequence(PatchBootOptions.Channel)
            };
        }
    }

    /// <summary>매니페스트 검증 결과입니다.</summary>
    public readonly struct PatchValidationResult
    {
        public PatchValidationResult(PatchStatus status, PatchManifest manifest, string message)
        {
            Status = status;
            Manifest = manifest;
            Message = message;
        }

        /// <summary>결과 상태. Ok 일 때만 Manifest 를 믿을 수 있습니다.</summary>
        public PatchStatus Status { get; }

        /// <summary>서명까지 확인된 매니페스트. 서명 확인 전 단계에서 실패하면 null 입니다.</summary>
        public PatchManifest Manifest { get; }

        /// <summary>사람이 읽을 실패 이유.</summary>
        public string Message { get; }

        public bool IsOk
        {
            get { return Status == PatchStatus.Ok; }
        }

        public override string ToString()
        {
            return Status + (string.IsNullOrEmpty(Message) ? string.Empty : ": " + Message);
        }
    }

    /// <summary>
    /// 매니페스트와 파일을 정해진 순서로 검증하는 순수 로직입니다. 네트워크와 디스크를 만지지 않아 단위 테스트로 모든 거부 경로를 확인할 수 있습니다.
    /// </summary>
    /// <remarks>
    /// <para><b>검증 순서와 이유</b></para>
    /// <list type="number">
    /// <item><b>서명</b>: keyId 한 값만 먼저 읽어 공개키를 찾고(없으면 UnknownKey, 릴리스 빌드의 dev- 키는 DevKeyRejected), 매니페스트 바이트 전체의 서명을 확인합니다.
    /// 공격자가 만든 JSON 의 나머지 값은 서명이 맞기 전까지 해석하지 않습니다. keyId 는 서명된 바이트 안에 있으므로, 서명이 맞으면 keyId 도 바뀌지 않은 값입니다.</item>
    /// <item><b>스키마·채널·appId</b>: 모르는 형식, 다른 채널(qa 매니페스트를 live 에 끼우기), 다른 앱(같은 키를 쓰는 다른 게임)의 매니페스트를 거부합니다.</item>
    /// <item><b>만료</b>: expiresAt 이 없거나 지났으면 거부합니다. 유출된 옛 매니페스트의 수명을 제한합니다.</item>
    /// <item><b>sequence</b>: 마지막으로 받아들인 값보다 작으면 거부합니다(옛 패치로 되돌리는 재전송). 같은 값은 마지막으로 받아들인 매니페스트와 바이트가 똑같을 때만 허용합니다
    /// (같은 번호로 다른 내용이 서명됐을 때 둘 사이를 오가며 되돌리지 못하게).</item>
    /// <item><b>appVersion·buildId</b>: 다른 앱 버전, 다른 코드 빌드용 매니페스트를 거부합니다. 항목별 buildId·minAppVersion 은 <see cref="CheckEntry"/> 가 항목 단위로 거릅니다.
    /// 항목 형식(안전한 id, sha256, code 항목의 buildId)과 같은 (kind, id) 중복도 여기서 거부합니다.</item>
    /// <item><b>파일 sha256</b>: 내려받은 파일마다 <see cref="VerifyFile"/> 로 크기 → 해시 순서로 확인합니다. 크기를 먼저 보는 것은 중단된 다운로드를 해시 계산 없이 걸러 내기 위해서입니다.</item>
    /// </list>
    /// </remarks>
    public static class PatchManifestValidator
    {
        #region Static Fields

        //== 캐시 슬롯이 쓰는 파일·폴더 이름. 항목 id 나 종류 이름으로 쓰면 슬롯 기록을 덮어쓸 수 있습니다.
        private static readonly string[] ReservedNames =
        {
            "slot.json", "manifest.json", "manifest.sig", "manifest.pack", "staging", "active", "previous", "blobs", "state.json", "latest.json", "latest.sig", "latest.pack",
            "boot-guard.txt"
        };

        //== 공통 검사 단계가 "통과" 를 돌려줄 때 씁니다.
        private static readonly PatchValidationResult Passed = new PatchValidationResult(PatchStatus.Ok, null, null);

        #endregion

        #region Nested Types

        //== 서명 확인 전에는 keyId 하나만 읽습니다.
        [Serializable]
        private sealed class KeyIdProbe
        {
            public string keyId;
        }

        #endregion

        #region Public API

        /// <summary>매니페스트 바이트와 서명을 검증합니다.</summary>
        public static PatchValidationResult Validate(byte[] manifestBytes, byte[] signature, IPatchKeyResolver keys, PatchValidationContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            //== ① 서명. 서명 끄기는 에디터에서만 채워지는 SkipSignature 로만 됩니다(부팅 재검증에는 없음).
            PatchValidationResult result = VerifySignature(manifestBytes, signature, keys, context.RejectDevKeys, context.SkipSignature, false, out string json);
            if (!result.IsOk)
            {
                return result;
            }

            //== ② 스키마·채널 (여기부터는 서명이 확인된 값)
            PatchManifest manifest = TryParse<PatchManifest>(json);
            if (manifest == null)
            {
                return Fail(PatchStatus.InvalidFormat, null, "매니페스트 JSON 을 읽지 못했습니다.");
            }

            if (manifest.schema != PatchManifest.CurrentSchema)
            {
                return Fail(PatchStatus.SchemaMismatch, manifest, $"스키마 {manifest.schema} 는 지원하지 않습니다(지원: {PatchManifest.CurrentSchema}).");
            }

            result = CheckChannelAndApp(manifest, context.Channel, context.AppId, false);
            if (!result.IsOk)
            {
                return result;
            }

            //== ③ 만료
            if (!PatchVersion.TryParseUtc(manifest.expiresAt, out DateTime expiresAt))
            {
                return Fail(PatchStatus.Expired, manifest, "expiresAt 이 없거나 읽을 수 없습니다.");
            }

            DateTime now = NormalizeUtc(context.UtcNow);
            if (now >= expiresAt)
            {
                return Fail(PatchStatus.Expired, manifest, $"{PatchVersion.FormatUtc(expiresAt)} 에 만료됐습니다.");
            }

            //== ④ sequence
            if (manifest.sequence < 0)
            {
                return Fail(PatchStatus.InvalidFormat, manifest, "sequence 가 음수입니다.");
            }

            if (manifest.sequence < context.LastAcceptedSequence)
            {
                return Fail(PatchStatus.OldSequence, manifest, $"sequence {manifest.sequence} 는 마지막으로 받은 {context.LastAcceptedSequence} 보다 작습니다.");
            }

            //== 같은 sequence 는 마지막으로 받아들인 매니페스트 그 자체일 때만 다시 받습니다. 같은 번호로 다른 내용을 서명했다면(도구 실수) 둘 중 옛 것으로 되돌아가지 못하게 거부합니다.
            if (manifest.sequence == context.LastAcceptedSequence && !string.IsNullOrEmpty(context.LastAcceptedManifestSha256)
                && !HashUtil.HexEquals(HashUtil.Sha256Hex(manifestBytes), context.LastAcceptedManifestSha256))
            {
                return Fail(PatchStatus.OldSequence, manifest, $"sequence {manifest.sequence} 는 마지막으로 받은 매니페스트와 번호가 같지만 내용이 다릅니다. 서버는 내용을 바꿀 때마다 sequence 를 올려야 합니다.");
            }

            //== ⑤ appVersion·buildId
            result = CheckAppVersionAndBuild(manifest, context.AppVersion, context.LocalBuildId);
            if (!result.IsOk)
            {
                return result;
            }

            if (manifest.entries != null)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < manifest.entries.Count; i++)
                {
                    PatchEntry entry = manifest.entries[i];
                    if (entry == null || !IsSafeId(entry.kind) || !IsSafeId(entry.id) || string.IsNullOrEmpty(entry.url)
                        || !IsSha256Hex(entry.sha256) || entry.size < 0)
                    {
                        return Fail(PatchStatus.InvalidFormat, manifest, $"entries[{i}] 의 kind, id, url, sha256, size 중 빈 값이나 쓸 수 없는 값이 있습니다.");
                    }

                    //== 코드 항목은 정확히 한 빌드에만 맞으므로 buildId 가 없으면 형식 오류입니다(모든 빌드에 적용되는 코드 패치를 막음).
                    if (entry.kind == PatchKind.Code && string.IsNullOrEmpty(entry.buildId))
                    {
                        return Fail(PatchStatus.InvalidFormat, manifest, $"entries[{i}] 는 code 항목인데 buildId 가 없습니다.");
                    }

                    //== 같은 (kind, id) 가 둘이면 슬롯 기록·blob 이 어느 쪽을 가리킬지 정해지지 않으므로 형식 오류입니다.
                    if (!seen.Add(entry.kind + "/" + entry.id))
                    {
                        return Fail(PatchStatus.InvalidFormat, manifest, $"entries[{i}] 의 ({entry.kind}, {entry.id}) 가 앞 항목과 겹칩니다.");
                    }
                }
            }

            return new PatchValidationResult(PatchStatus.Ok, manifest, null);
        }

        /// <summary>
        /// 디스크에 남겨 둔(이미 한 번 받아들인) 매니페스트를 부팅 때 다시 확인합니다(PatchBootOptions 기준).
        /// </summary>
        /// <remarks>
        /// 서명과 dev- 키 규칙, 채널, appId, appVersion(값이 있을 때 — 앱을 업데이트하면 옛 버전용 매니페스트는 쓰지 않음), 최상위 buildId(값이 있고 앱에 빌드 ID 가 있을 때),
        /// 만료 + 유예 일수, sequence 가 check.MinSequence 이상인지를 Validate 와 같은 비교로 봅니다. 그 뒤 항목마다 <see cref="CheckEntry"/> 와 같은 규칙(minAppVersion, buildId)을
        /// 다시 적용해, 지금 앱에 맞지 않는 항목은 돌려주는 매니페스트의 entries 에서 뺍니다(그 항목·슬롯은 올리지 않음).
        /// 받은 뒤 디스크에서 파일이 바뀌었으면(루팅 기기, 다른 앱) 올리지 않고, 옛 슬롯(되돌리기 공격, 롤백으로 올라온 이전 슬롯 포함)도 올리지 않습니다.
        /// 만료는 유예를 두어 오프라인으로 며칠 켜도 이미 받은 수정이 바로 사라지지 않게 합니다. 서명 확인은 끌 수 없습니다.
        /// </remarks>
        public static PatchValidationResult VerifyStored(byte[] manifestBytes, byte[] signature, IPatchKeyResolver keys, PatchStoredCheck check)
        {
            if (check == null)
            {
                throw new ArgumentNullException(nameof(check));
            }

            PatchValidationResult result = VerifySignature(manifestBytes, signature, keys, check.RejectDevKeys, false, true, out string json);
            if (!result.IsOk)
            {
                return result;
            }

            PatchManifest manifest = TryParse<PatchManifest>(json);
            if (manifest == null || manifest.schema != PatchManifest.CurrentSchema)
            {
                return Fail(PatchStatus.InvalidFormat, null, "매니페스트 JSON 이나 스키마가 맞지 않습니다.");
            }

            result = CheckChannelAndApp(manifest, check.Channel, check.AppId, true);
            if (!result.IsOk)
            {
                return result;
            }

            if (!PatchVersion.TryParseUtc(manifest.expiresAt, out DateTime expiresAt) || NormalizeUtc(check.UtcNow) >= expiresAt.AddDays(Math.Max(0, check.ExpiryGraceDays)))
            {
                return Fail(PatchStatus.Expired, manifest, "만료 유예 기간까지 지났습니다.");
            }

            if (manifest.sequence < check.MinSequence)
            {
                return Fail(PatchStatus.OldSequence, manifest, $"슬롯의 sequence {manifest.sequence} 가 마지막으로 받은 {check.MinSequence} 보다 작습니다.");
            }

            //== 앱을 업데이트한 뒤에는 옛 버전용 매니페스트(설정·테이블·카탈로그·인라인 값·코드)를 올리지 않습니다. 확인(Validate)과 같은 비교입니다.
            result = CheckAppVersionAndBuild(manifest, check.AppVersion, check.LocalBuildId);
            if (!result.IsOk)
            {
                return result;
            }

            //== 항목 단위 규칙(최소 앱 버전, 코드 항목의 빌드 ID)을 확인 때와 같이 다시 적용합니다. 맞지 않는 항목은 빼서, FindSigned 가 찾지 못하게(올리지 않게) 합니다.
            if (manifest.entries != null)
            {
                manifest.entries.RemoveAll(entry => entry == null || CheckEntry(entry, check.AppVersion, check.LocalBuildId, check.LocalBuildId != null) != PatchStatus.Ok);
            }

            return new PatchValidationResult(PatchStatus.Ok, manifest, null);
        }

        /// <summary>SHA-256 16 진수 64 자([0-9a-fA-F])인지. blob 파일 이름으로 쓰므로 그 밖의 글자는 받지 않습니다.</summary>
        public static bool IsSha256Hex(string value)
        {
            if (value == null || value.Length != 64)
            {
                return false;
            }

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>항목을 이 기기에서 받을지 판단합니다. Ok 가 아니면 그 항목만 건너뜁니다.</summary>
        public static PatchStatus CheckEntry(PatchEntry entry, PatchValidationContext context)
        {
            return CheckEntry(entry, context.AppVersion, context.LocalBuildId, true);
        }

        /// <summary>
        /// 시각을 UTC 로 맞춥니다. Utc 는 그대로, Local 은 UTC 로 바꾸고, Unspecified 는 이미 UTC 값으로 봅니다(옵션 설명이 "UTC 시각"). 확인과 부팅 재검증이 같은 함수를 씁니다.
        /// </summary>
        public static DateTime NormalizeUtc(DateTime time)
        {
            switch (time.Kind)
            {
                case DateTimeKind.Utc:
                    return time;
                case DateTimeKind.Local:
                    return time.ToUniversalTime();
                default:
                    return DateTime.SpecifyKind(time, DateTimeKind.Utc);
            }
        }


        /// <summary>내려받은 파일을 크기 → SHA-256 순서로 확인합니다.</summary>
        public static PatchStatus VerifyFile(PatchEntry entry, byte[] data)
        {
            if (entry == null || data == null)
            {
                return PatchStatus.DownloadFailed;
            }

            if (data.LongLength != entry.size)
            {
                return PatchStatus.SizeMismatch;
            }

            return HashUtil.HexEquals(HashUtil.Sha256Hex(data), entry.sha256) ? PatchStatus.Ok : PatchStatus.HashMismatch;
        }

        /// <summary>
        /// id 가 파일 이름으로 써도 안전한지. 영문, 숫자, '-', '_', '.' 만 쓰고, '..', 빈 값, 캐시가 쓰는 예약 이름(slot.json, manifest.pack, *.tmp, blobs 등)은 거부합니다.
        /// </summary>
        public static bool IsSafeId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 128 || id == "." || id.Contains(".."))
            {
                return false;
            }

            if (id.EndsWith(PatchFiles.TempSuffix, StringComparison.OrdinalIgnoreCase) || Array.IndexOf(ReservedNames, id.ToLowerInvariant()) >= 0
                || id.StartsWith(PatchStateStore.LatestPackPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }

        #endregion

        #region Internal API

        internal static string DecodeUtf8(byte[] bytes)
        {
            //== BOM 이 붙은 UTF-8 도 받습니다. 서명은 BOM 을 포함한 원본 바이트 전체에 대한 것입니다.
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        }

        internal static T TryParse<T>(string json) where T : class
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            try
            {
                return JsonUtility.FromJson<T>(json);
            }
            catch (Exception)
            {
                return null;
            }
        }

        #endregion

        #region Private Helpers

        private static PatchValidationResult Fail(PatchStatus status, PatchManifest manifest, string message)
        {
            return new PatchValidationResult(status, manifest, message);
        }

        //== Validate 와 VerifyStored 가 함께 쓰는 서명 단계. keyId 한 값만 먼저 읽어 공개키를 찾고(dev- 키 거부 포함) 매니페스트 바이트 전체의 서명을 확인합니다.
        //== 통과하면 Ok 와 JSON 문자열(서명 전에는 keyId 밖의 값을 해석하지 않음). skipSignature 는 Validate 의 에디터 전용 값만 넘깁니다. 빈 서명은 두 경로 모두 거부합니다.
        //== stored 는 메시지만 고릅니다(부팅 재검증 쪽 메시지).
        private static PatchValidationResult VerifySignature(byte[] manifestBytes, byte[] signature, IPatchKeyResolver keys, bool rejectDevKeys, bool skipSignature, bool stored,
                                                             out string json)
        {
            json = null;
            if (manifestBytes == null || manifestBytes.Length == 0)
            {
                return Fail(PatchStatus.InvalidFormat, null, "매니페스트가 비었습니다.");
            }

            json = DecodeUtf8(manifestBytes);
            KeyIdProbe probe = TryParse<KeyIdProbe>(json);
            if (probe == null || string.IsNullOrEmpty(probe.keyId))
            {
                return Fail(PatchStatus.InvalidFormat, null, "keyId 를 읽지 못했습니다.");
            }

            if (skipSignature)
            {
                return Passed;
            }

            if (rejectDevKeys && PatchKeyRing.IsDevKey(probe.keyId))
            {
                return Fail(PatchStatus.DevKeyRejected, null, stored ? $"개발용 키 '{probe.keyId}'" : $"릴리스 빌드는 개발용 키 '{probe.keyId}' 로 서명된 매니페스트를 받지 않습니다.");
            }

            if (keys == null || !keys.TryGetVerifier(probe.keyId, out ISignatureVerifier verifier) || verifier == null)
            {
                return Fail(PatchStatus.UnknownKey, null, $"신뢰하는 공개키에 '{probe.keyId}' 가 없습니다.");
            }

            if (signature == null || signature.Length == 0 || !verifier.Verify(manifestBytes, signature))
            {
                return Fail(PatchStatus.BadSignature, null, "서명이 맞지 않습니다.");
            }

            return Passed;
        }

        //== 채널과 appId. 다른 채널(qa 매니페스트를 live 에 끼우기), 다른 앱(같은 키를 쓰는 다른 게임)의 매니페스트를 거부합니다. stored 는 메시지만 고릅니다.
        private static PatchValidationResult CheckChannelAndApp(PatchManifest manifest, string channel, string appId, bool stored)
        {
            if (!string.Equals(manifest.channel ?? string.Empty, channel ?? string.Empty, StringComparison.Ordinal))
            {
                return Fail(PatchStatus.ChannelMismatch, manifest, stored ? $"채널 '{manifest.channel}' 의 슬롯입니다(지금 '{channel}')." : $"채널이 다릅니다(매니페스트 '{manifest.channel}', 앱 '{channel}').");
            }

            if (!IsSameAppId(manifest.appId, appId))
            {
                return Fail(PatchStatus.AppIdMismatch, manifest, stored ? $"앱 '{manifest.appId}' 의 슬롯입니다(지금 '{appId}')." : $"다른 앱의 매니페스트입니다(매니페스트 '{manifest.appId}', 앱 '{appId}').");
            }

            return Passed;
        }

        //== 최상위 appVersion(값이 있을 때)과 buildId(값이 있고 앱에 빌드 ID 가 있을 때).
        private static PatchValidationResult CheckAppVersionAndBuild(PatchManifest manifest, string appVersion, string localBuildId)
        {
            if (!string.IsNullOrEmpty(manifest.appVersion) && PatchVersion.Compare(manifest.appVersion, appVersion) != 0)
            {
                return Fail(PatchStatus.AppVersionMismatch, manifest, $"앱 버전 {manifest.appVersion} 용 매니페스트입니다(지금 {appVersion}).");
            }

            if (!string.IsNullOrEmpty(manifest.buildId) && !string.IsNullOrEmpty(localBuildId)
                && !string.Equals(manifest.buildId, localBuildId, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(PatchStatus.BuildIdMismatch, manifest, $"빌드 {manifest.buildId} 용 매니페스트입니다(지금 {localBuildId}).");
            }

            return Passed;
        }

        //== 항목 규칙. checkBuildId 가 false 면(부팅 때 앱의 빌드 ID 를 아직 모름) 빌드 ID 는 보지 않습니다.
        private static PatchStatus CheckEntry(PatchEntry entry, string appVersion, string localBuildId, bool checkBuildId)
        {
            if (!string.IsNullOrEmpty(entry.minAppVersion) && PatchVersion.Compare(appVersion, entry.minAppVersion) < 0)
            {
                return PatchStatus.AppVersionMismatch;
            }

            //== 코드 항목은 정확히 그 빌드에서만 맞습니다. 빌드 ID 가 없는 앱(핫픽스 미사용)은 받지 않습니다.
            if (checkBuildId && !string.IsNullOrEmpty(entry.buildId)
                && !string.Equals(entry.buildId, localBuildId ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                return PatchStatus.BuildIdMismatch;
            }

            return PatchStatus.Ok;
        }

        //== appId 는 필수입니다. 매니페스트나 앱 쪽 값이 비었으면 다른 앱으로 봅니다(대소문자 구분 — Android 패키지 이름은 구분).
        private static bool IsSameAppId(string manifestAppId, string appId)
        {
            return !string.IsNullOrEmpty(manifestAppId) && string.Equals(manifestAppId, appId, StringComparison.Ordinal);
        }

        #endregion
    }
}
