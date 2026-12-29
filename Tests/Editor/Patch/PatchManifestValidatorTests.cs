using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using NUnit.Framework;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 매니페스트 관문 검증(서명 → 스키마·채널 → 만료 → sequence → buildId → 파일 해시)과 RSA-3072 서명 왕복을 확인합니다.
    /// 변조 바이트, 다른 키, 옛 sequence, 만료, 다른 buildId, 해시 불일치, 중단된 다운로드가 모두 거부돼야 합니다.
    /// </summary>
    public sealed class PatchManifestValidatorTests
    {
        #region Fields

        private PatchKeyRing _keys;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _keys = PatchTestSupport.CreateKeyRing();
        }

        #endregion

        #region Tests - Signature

        [Test]
        public void Rsa_SignAndVerify_RoundTrip()
        {
            byte[] data = PatchTestSupport.Utf8("hello patch");
            byte[] signature = PatchTestSupport.Sign(data, PatchTestSupport.LiveKey);
            Assert.AreEqual(384, signature.Length, "3072 비트 키의 서명은 384 바이트");

            RsaSignatureVerifier verifier = RsaSignatureVerifier.FromBase64(PatchTestSupport.LiveKey.PublicKey.modulus, PatchTestSupport.LiveKey.PublicKey.exponent);
            Assert.AreEqual(3072, verifier.KeyBits);
            Assert.IsTrue(verifier.Verify(data, signature));

            byte[] tampered = (byte[])data.Clone();
            tampered[0] ^= 1;
            Assert.IsFalse(verifier.Verify(tampered, signature));
            Assert.IsFalse(verifier.Verify(data, PatchTestSupport.Sign(data, PatchTestSupport.OtherKey)));
            Assert.IsFalse(verifier.Verify(data, new byte[10]), "길이가 틀린 서명도 예외 없이 false");
        }

        [Test]
        public void RsaVerifier_RejectsShortKey()
        {
            using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider(2048))
            {
                RSAParameters parameters = rsa.ExportParameters(false);
                Assert.Throws<System.ArgumentException>(() => new RsaSignatureVerifier(parameters.Modulus, parameters.Exponent));
            }
        }

        [Test]
        public void Validate_SignedManifest_Ok()
        {
            PatchValidationResult result = Validate(PatchTestSupport.CreateManifest(5), PatchTestSupport.LiveKey, PatchTestSupport.CreateContext());
            Assert.AreEqual(PatchStatus.Ok, result.Status, result.Message);
            Assert.AreEqual(5L, result.Manifest.sequence);
        }

        [Test]
        public void Validate_TamperedByte_BadSignature()
        {
            byte[] bytes = PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5));
            byte[] signature = PatchTestSupport.Sign(bytes, PatchTestSupport.LiveKey);

            //== 끝에 공백 한 글자만 더해도(JSON 의미는 같아도) 서명은 바이트 전체에 걸려 있어 거부됩니다.
            byte[] tampered = new byte[bytes.Length + 1];
            System.Array.Copy(bytes, tampered, bytes.Length);
            tampered[bytes.Length] = (byte)' ';
            PatchValidationResult result = PatchManifestValidator.Validate(tampered, signature, _keys, PatchTestSupport.CreateContext());
            Assert.AreEqual(PatchStatus.BadSignature, result.Status);
            Assert.IsNull(result.Manifest, "서명이 틀리면 내용을 해석하지 않음");
        }

        [Test]
        public void Validate_TamperedValue_BadSignature()
        {
            //== sequence 를 올려 옛 패치를 새 것처럼 보이게 고친 경우.
            byte[] bytes = PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5));
            byte[] signature = PatchTestSupport.Sign(bytes, PatchTestSupport.LiveKey);
            string json = System.Text.Encoding.UTF8.GetString(bytes);
            byte[] tampered = PatchTestSupport.Utf8(json.Replace("\"sequence\":5", "\"sequence\":9").Replace("\"sequence\": 5", "\"sequence\": 9"));
            Assert.AreNotEqual(json, System.Text.Encoding.UTF8.GetString(tampered));
            Assert.AreEqual(PatchStatus.BadSignature, PatchManifestValidator.Validate(tampered, signature, _keys, PatchTestSupport.CreateContext()).Status);
        }

        [Test]
        public void Validate_SignedWithOtherKey_BadSignature()
        {
            //== keyId 는 live-test 라고 적었지만 다른 키로 서명한 경우.
            PatchValidationResult result = Validate(PatchTestSupport.CreateManifest(5), PatchTestSupport.OtherKey, PatchTestSupport.CreateContext());
            Assert.AreEqual(PatchStatus.BadSignature, result.Status);
        }

        [Test]
        public void Validate_UnknownKeyId_UnknownKey()
        {
            PatchValidationResult result = Validate(PatchTestSupport.CreateManifest(5, "other-test"), PatchTestSupport.OtherKey, PatchTestSupport.CreateContext());
            Assert.AreEqual(PatchStatus.UnknownKey, result.Status);
        }

        [Test]
        public void Validate_DevKeyInReleaseBuild_Rejected()
        {
            PatchValidationResult result = Validate(PatchTestSupport.CreateManifest(5, "dev-test"), PatchTestSupport.DevKey, PatchTestSupport.CreateContext());
            Assert.AreEqual(PatchStatus.DevKeyRejected, result.Status);
        }

        [Test]
        public void Validate_DevKeyInDevelopmentBuild_Accepted()
        {
            PatchValidationContext context = PatchTestSupport.CreateContext();
            context.RejectDevKeys = false;
            Assert.AreEqual(PatchStatus.Ok, Validate(PatchTestSupport.CreateManifest(5, "dev-test"), PatchTestSupport.DevKey, context).Status);
        }

        [Test]
        public void Validate_MissingSignature_BadSignature()
        {
            byte[] bytes = PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5));
            Assert.AreEqual(PatchStatus.BadSignature, PatchManifestValidator.Validate(bytes, new byte[0], _keys, PatchTestSupport.CreateContext()).Status);
        }

        [Test]
        public void Validate_GarbageBytes_InvalidFormat()
        {
            Assert.AreEqual(PatchStatus.InvalidFormat, PatchManifestValidator.Validate(PatchTestSupport.Utf8("not json"), new byte[1], _keys, PatchTestSupport.CreateContext()).Status);
            Assert.AreEqual(PatchStatus.InvalidFormat, PatchManifestValidator.Validate(new byte[0], new byte[1], _keys, PatchTestSupport.CreateContext()).Status);
        }

        [Test]
        public void Validate_SkipSignature_OnlyThroughInternalFlag()
        {
            PatchValidationContext context = PatchTestSupport.CreateContext();
            context.SkipSignature = true;
            byte[] bytes = PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5));
            Assert.AreEqual(PatchStatus.Ok, PatchManifestValidator.Validate(bytes, null, null, context).Status);
        }

        #endregion

        #region Tests - Fields

        [Test]
        public void Validate_SchemaMismatch()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.schema = 2;
            Assert.AreEqual(PatchStatus.SchemaMismatch, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status);
        }

        [Test]
        public void Validate_ChannelMismatch()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.channel = "qa";
            Assert.AreEqual(PatchStatus.ChannelMismatch, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status);
        }

        [Test]
        public void Validate_Expired()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.expiresAt = PatchVersion.FormatUtc(PatchTestSupport.Now.AddSeconds(-1));
            Assert.AreEqual(PatchStatus.Expired, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status);

            manifest.expiresAt = PatchVersion.FormatUtc(PatchTestSupport.Now);
            Assert.AreEqual(PatchStatus.Expired, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status, "만료 시각과 같으면 만료");
        }

        [Test]
        public void Validate_MissingExpiry_Rejected()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.expiresAt = string.Empty;
            Assert.AreEqual(PatchStatus.Expired, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status);
        }

        [Test]
        public void Validate_OldSequence_Rejected_SameSequence_OnlyWhenSameBytes()
        {
            Assert.AreEqual(PatchStatus.OldSequence, Validate(PatchTestSupport.CreateManifest(4), PatchTestSupport.LiveKey, PatchTestSupport.CreateContext(5)).Status);
            Assert.AreEqual(PatchStatus.Ok, Validate(PatchTestSupport.CreateManifest(6), PatchTestSupport.LiveKey, PatchTestSupport.CreateContext(5)).Status);

            //== 같은 sequence 는 마지막으로 받아들인 매니페스트와 바이트가 같을 때만(같은 파일을 다시 받음) 받아들입니다.
            byte[] accepted = PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5));
            PatchValidationContext context = PatchTestSupport.CreateContext(5);
            context.LastAcceptedManifestSha256 = HashUtil.Sha256Hex(accepted);
            Assert.AreEqual(PatchStatus.Ok, PatchManifestValidator.Validate(accepted, PatchTestSupport.Sign(accepted, PatchTestSupport.LiveKey), _keys, context).Status);

            //== 같은 번호로 내용만 다른 매니페스트(서명 도구가 같은 sequence 를 다시 쓴 경우)는 옛 것으로 되돌아가지 못하게 거부합니다.
            PatchManifest other = PatchTestSupport.CreateManifest(5);
            other.config.Add(new PatchConfigItem("banner", "old"));
            PatchValidationResult result = Validate(other, PatchTestSupport.LiveKey, context);
            Assert.AreEqual(PatchStatus.OldSequence, result.Status);
            StringAssert.Contains("내용이 다릅니다", result.Message);

            //== 마지막 사본의 해시를 모르면(이전 버전 state, 채널을 바꾼 뒤 등) 같은 번호는 받습니다(서명이 맞는 같은 서버 매니페스트에 갇히지 않게).
            Assert.AreEqual(PatchStatus.Ok, Validate(PatchTestSupport.CreateManifest(5), PatchTestSupport.LiveKey, PatchTestSupport.CreateContext(5)).Status);
        }

        [Test]
        public void Validate_AppVersionMismatch()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.appVersion = "1.3.0";
            Assert.AreEqual(PatchStatus.AppVersionMismatch, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status);
            manifest.appVersion = "1.2";
            Assert.AreEqual(PatchStatus.Ok, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status, "1.2 == 1.2.0");
        }

        [Test]
        public void Validate_OtherBuildId_Rejected()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.buildId = "build-b";
            Assert.AreEqual(PatchStatus.BuildIdMismatch, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status);
        }

        [Test]
        public void Validate_UnsafeEntryId_InvalidFormat()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.entries.Add(new PatchEntry { kind = "config", id = "../escape", url = "x", sha256 = "00", size = 1 });
            Assert.AreEqual(PatchStatus.InvalidFormat, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status);
        }

        [Test]
        public void Validate_ReservedOrMalformedEntries_InvalidFormat()
        {
            string sha = new string('a', 64);
            PatchEntry[] bad =
            {
                new PatchEntry { kind = "config", id = "slot.json", url = "x", sha256 = sha, size = 1 },
                new PatchEntry { kind = "config", id = "main.tmp", url = "x", sha256 = sha, size = 1 },
                new PatchEntry { kind = "blobs", id = "main", url = "x", sha256 = sha, size = 1 },
                new PatchEntry { kind = "config", id = "main", url = "x", sha256 = "00", size = 1 },
                new PatchEntry { kind = PatchKind.Code, id = "patch.dll", url = "x", sha256 = sha, size = 1, buildId = string.Empty }
            };

            for (int i = 0; i < bad.Length; i++)
            {
                PatchManifest manifest = PatchTestSupport.CreateManifest(5);
                manifest.entries.Add(bad[i]);
                Assert.AreEqual(PatchStatus.InvalidFormat, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status, bad[i].kind + "/" + bad[i].id);
            }
        }

        [Test]
        public void VerifyStored_ChannelBuildIdExpiryGraceAndSequence()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.buildId = "build-a";
            byte[] bytes = PatchTestSupport.ToBytes(manifest);
            byte[] signature = PatchTestSupport.Sign(bytes, PatchTestSupport.LiveKey);

            Assert.AreEqual(PatchStatus.Ok, Stored(bytes, signature, check => { }));
            Assert.AreEqual(PatchStatus.ChannelMismatch, Stored(bytes, signature, check => check.Channel = "beta"));
            Assert.AreEqual(PatchStatus.BuildIdMismatch, Stored(bytes, signature, check => check.LocalBuildId = "build-b"));
            Assert.AreEqual(PatchStatus.OldSequence, Stored(bytes, signature, check => check.MinSequence = 6), "마지막으로 받은 것보다 옛 슬롯");
            Assert.AreEqual(PatchStatus.Ok, Stored(bytes, signature, check => check.MinSequence = 5));

            //== 만료(7일 뒤) + 유예 30일 안이면 부팅 때는 받아들이고, 유예까지 지나면 거부합니다.
            Assert.AreEqual(PatchStatus.Ok, Stored(bytes, signature, check => check.UtcNow = PatchTestSupport.Now.AddDays(20)));
            Assert.AreEqual(PatchStatus.Expired, Stored(bytes, signature, check => check.UtcNow = PatchTestSupport.Now.AddDays(40)));
            Assert.AreEqual(PatchStatus.Expired, Stored(bytes, signature, check =>
            {
                check.UtcNow = PatchTestSupport.Now.AddDays(8);
                check.ExpiryGraceDays = 0;
            }));

            byte[] tampered = PatchTestSupport.Utf8(System.Text.Encoding.UTF8.GetString(bytes).Replace("\"sequence\": 5", "\"sequence\": 9").Replace("\"sequence\":5", "\"sequence\":9"));
            Assert.AreNotEqual(System.Text.Encoding.UTF8.GetString(bytes), System.Text.Encoding.UTF8.GetString(tampered));
            Assert.AreEqual(PatchStatus.BadSignature, Stored(tampered, signature, check => { }));
        }

        [Test]
        public void VerifyStored_SignatureRules_NoSkipAndDevKeyAndEmptySignature()
        {
            byte[] bytes = PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5));
            byte[] signature = PatchTestSupport.Sign(bytes, PatchTestSupport.LiveKey);

            //== 부팅 재검증에는 서명 끄기가 없습니다. 서명이 없거나 비었거나 다른 키면 거부합니다.
            Assert.AreEqual(PatchStatus.BadSignature, Stored(bytes, null, check => { }));
            Assert.AreEqual(PatchStatus.BadSignature, Stored(bytes, new byte[0], check => { }));
            Assert.AreEqual(PatchStatus.BadSignature, Stored(bytes, PatchTestSupport.Sign(bytes, PatchTestSupport.OtherKey), check => { }));
            Assert.AreEqual(PatchStatus.InvalidFormat, Stored(new byte[0], signature, check => { }));

            byte[] devBytes = PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5, "dev-test"));
            byte[] devSignature = PatchTestSupport.Sign(devBytes, PatchTestSupport.DevKey);
            Assert.AreEqual(PatchStatus.DevKeyRejected, Stored(devBytes, devSignature, check => { }));
            Assert.AreEqual(PatchStatus.Ok, Stored(devBytes, devSignature, check => check.RejectDevKeys = false));

            byte[] unknownBytes = PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5, "other-test"));
            Assert.AreEqual(PatchStatus.UnknownKey, Stored(unknownBytes, PatchTestSupport.Sign(unknownBytes, PatchTestSupport.OtherKey), check => { }));
        }

        [Test]
        public void Validate_SkipSignature_StillChecksFieldsAndSkipsOnlySignature()
        {
            //== 에디터 전용 서명 끄기도 keyId 읽기와 그 뒤의 필드 검사는 그대로 합니다.
            PatchValidationContext context = PatchTestSupport.CreateContext();
            context.SkipSignature = true;
            PatchManifest other = PatchTestSupport.CreateManifest(5);
            other.channel = "beta";
            Assert.AreEqual(PatchStatus.ChannelMismatch, PatchManifestValidator.Validate(PatchTestSupport.ToBytes(other), null, null, context).Status);
            Assert.AreEqual(PatchStatus.InvalidFormat, PatchManifestValidator.Validate(PatchTestSupport.Utf8("{}"), null, null, context).Status, "keyId 없음");

            //== 서명 끄기에서는 dev- 키 거부도 서명 단계라 보지 않습니다(이전과 같음).
            Assert.AreEqual(PatchStatus.Ok, PatchManifestValidator.Validate(PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5, "dev-test")), null, null, context).Status);
        }

        [Test]
        public void AppId_RequiredAndMatched_OnCheckAndBoot()
        {
            PatchManifest other = PatchTestSupport.CreateManifest(5);
            other.appId = "com.other.game";
            Assert.AreEqual(PatchStatus.AppIdMismatch, Validate(other, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status, "다른 앱");
            PatchManifest missing = PatchTestSupport.CreateManifest(5);
            missing.appId = null;
            Assert.AreEqual(PatchStatus.AppIdMismatch, Validate(missing, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status, "appId 없음");

            byte[] bytes = PatchTestSupport.ToBytes(other);
            byte[] signature = PatchTestSupport.Sign(bytes, PatchTestSupport.LiveKey);
            Assert.AreEqual(PatchStatus.AppIdMismatch, Stored(bytes, signature, check => { }), "부팅 재검증도 appId 를 봄");
        }

        [Test]
        public void VerifyStored_AppVersionAndEntryRulesReapplied()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.appVersion = PatchTestSupport.AppVersion;
            manifest.entries.Add(Entry("config", "main", string.Empty, string.Empty));
            manifest.entries.Add(Entry("config", "late", string.Empty, "1.3.0"));
            manifest.entries.Add(Entry("code", "patch.dll", "build-a", string.Empty));
            byte[] bytes = PatchTestSupport.ToBytes(manifest);
            byte[] signature = PatchTestSupport.Sign(bytes, PatchTestSupport.LiveKey);

            //== 앱을 업데이트하면(appVersion 다름) 옛 버전용 매니페스트를 올리지 않습니다.
            Assert.AreEqual(PatchStatus.AppVersionMismatch, Stored(bytes, signature, check => check.AppVersion = "1.3.0"));

            //== 같은 버전이면 받아들이되, 항목 규칙을 다시 적용해 맞지 않는 항목은 뺍니다.
            PatchStoredCheck boot = new PatchStoredCheck { Channel = "live", AppId = PatchTestSupport.AppId, AppVersion = PatchTestSupport.AppVersion, LocalBuildId = "build-b", UtcNow = PatchTestSupport.Now };
            PatchValidationResult result = PatchManifestValidator.VerifyStored(bytes, signature, _keys, boot);
            Assert.AreEqual(PatchStatus.Ok, result.Status);
            Assert.IsNotNull(PatchSlotVerifier.FindSigned(result.Manifest, "config", "main"));
            Assert.IsNull(PatchSlotVerifier.FindSigned(result.Manifest, "config", "late"), "최소 앱 버전 미달");
            Assert.IsNull(PatchSlotVerifier.FindSigned(result.Manifest, "code", "patch.dll"), "다른 빌드의 코드 항목");

            //== 앱의 빌드 ID 를 모르는 부팅 경로(데이터 슬롯, LocalBuildId null)는 buildId 를 보지 않습니다.
            boot.LocalBuildId = null;
            Assert.IsNotNull(PatchSlotVerifier.FindSigned(PatchManifestValidator.VerifyStored(bytes, signature, _keys, boot).Manifest, "code", "patch.dll"));
        }

        [Test]
        public void Validate_DuplicateEntry_InvalidFormat()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(5);
            manifest.entries.Add(Entry("config", "main", string.Empty, string.Empty));
            manifest.entries.Add(Entry("config", "main", string.Empty, string.Empty));
            PatchValidationResult result = Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext());
            Assert.AreEqual(PatchStatus.InvalidFormat, result.Status);
            StringAssert.Contains("겹칩니다", result.Message);

            //== 종류가 다르면 같은 id 도 됩니다.
            manifest.entries[1].kind = "table";
            Assert.AreEqual(PatchStatus.Ok, Validate(manifest, PatchTestSupport.LiveKey, PatchTestSupport.CreateContext()).Status);
        }

        [Test]
        public void NormalizeUtc_SameRuleForCheckAndBoot()
        {
            DateTime utc = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
            Assert.AreEqual(utc, PatchManifestValidator.NormalizeUtc(utc));
            Assert.AreEqual(utc.Ticks, PatchManifestValidator.NormalizeUtc(new DateTime(utc.Ticks, DateTimeKind.Unspecified)).Ticks, "Unspecified 는 UTC 값으로 봄");
            Assert.AreEqual(DateTimeKind.Utc, PatchManifestValidator.NormalizeUtc(new DateTime(utc.Ticks, DateTimeKind.Unspecified)).Kind);
            DateTime local = utc.ToLocalTime();
            Assert.AreEqual(utc, PatchManifestValidator.NormalizeUtc(local), "Local 은 UTC 로 바꿈");

            //== 부팅 재검증도 같은 규칙: Unspecified 로 준 시각을 만료와 비교할 때 UTC 로 봅니다.
            byte[] bytes = PatchTestSupport.ToBytes(PatchTestSupport.CreateManifest(5));
            byte[] signature = PatchTestSupport.Sign(bytes, PatchTestSupport.LiveKey);
            Assert.AreEqual(PatchStatus.Expired, Stored(bytes, signature, check =>
            {
                check.UtcNow = new DateTime(PatchTestSupport.Now.AddDays(8).Ticks, DateTimeKind.Unspecified);
                check.ExpiryGraceDays = 0;
            }));
        }

        [Test]
        public void CheckEntry_FiltersByMinAppVersionAndBuildId()
        {
            PatchValidationContext context = PatchTestSupport.CreateContext();
            Assert.AreEqual(PatchStatus.Ok, PatchManifestValidator.CheckEntry(new PatchEntry { minAppVersion = "1.2.0" }, context));
            Assert.AreEqual(PatchStatus.AppVersionMismatch, PatchManifestValidator.CheckEntry(new PatchEntry { minAppVersion = "1.10" }, context));
            Assert.AreEqual(PatchStatus.Ok, PatchManifestValidator.CheckEntry(new PatchEntry { buildId = "BUILD-A" }, context));
            Assert.AreEqual(PatchStatus.BuildIdMismatch, PatchManifestValidator.CheckEntry(new PatchEntry { buildId = "build-b" }, context));

            context.LocalBuildId = string.Empty;
            Assert.AreEqual(PatchStatus.BuildIdMismatch, PatchManifestValidator.CheckEntry(new PatchEntry { buildId = "build-a" }, context), "빌드 ID 가 없는 앱은 코드 항목을 받지 않음");
        }

        #endregion

        #region Tests - Files

        [Test]
        public void VerifyFile_InterruptedDownload_SizeMismatch()
        {
            byte[] data = PatchTestSupport.Utf8("0123456789");
            PatchEntry entry = new PatchEntry { size = data.Length, sha256 = HashUtil.Sha256Hex(data) };
            byte[] truncated = new byte[6];
            System.Array.Copy(data, truncated, 6);
            Assert.AreEqual(PatchStatus.SizeMismatch, PatchManifestValidator.VerifyFile(entry, truncated));
            Assert.AreEqual(PatchStatus.Ok, PatchManifestValidator.VerifyFile(entry, data));
        }

        [Test]
        public void VerifyFile_SameSizeOtherBytes_HashMismatch()
        {
            byte[] data = PatchTestSupport.Utf8("0123456789");
            PatchEntry entry = new PatchEntry { size = data.Length, sha256 = HashUtil.Sha256Hex(data) };
            byte[] other = PatchTestSupport.Utf8("0123456780");
            Assert.AreEqual(PatchStatus.HashMismatch, PatchManifestValidator.VerifyFile(entry, other));
        }

        [Test]
        public void Sha256Hex_KnownVector()
        {
            Assert.AreEqual("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", HashUtil.Sha256Hex(PatchTestSupport.Utf8("abc")));
        }

        [Test]
        public void PatchVersion_ComparesNumerically()
        {
            Assert.IsTrue(PatchVersion.Compare("1.10", "1.9") > 0);
            Assert.AreEqual(0, PatchVersion.Compare("1.2", "1.2.0"));
            Assert.IsTrue(PatchVersion.Compare("1.2.3-beta", "1.2.4") < 0);
        }

        [Test]
        public void IsSafeId_RejectsPathTricks()
        {
            Assert.IsTrue(PatchManifestValidator.IsSafeId("item_table.v2"));
            Assert.IsFalse(PatchManifestValidator.IsSafeId(".."));
            Assert.IsFalse(PatchManifestValidator.IsSafeId("a/b"));
            Assert.IsFalse(PatchManifestValidator.IsSafeId("a\\b"));
            Assert.IsFalse(PatchManifestValidator.IsSafeId(string.Empty));
        }

        #endregion

        #region Private Helpers

        private PatchStatus Stored(byte[] bytes, byte[] signature, System.Action<PatchStoredCheck> configure)
        {
            PatchStoredCheck check = new PatchStoredCheck
            {
                Channel = "live", AppId = PatchTestSupport.AppId, AppVersion = PatchTestSupport.AppVersion, LocalBuildId = "build-a", UtcNow = PatchTestSupport.Now, RejectDevKeys = true
            };
            configure(check);
            return PatchManifestValidator.VerifyStored(bytes, signature, _keys, check).Status;
        }

        private static PatchEntry Entry(string kind, string id, string buildId, string minAppVersion)
        {
            return new PatchEntry { kind = kind, id = id, url = kind + "/1/" + id, sha256 = new string('a', 64), size = 1, buildId = buildId, minAppVersion = minAppVersion };
        }

        private PatchValidationResult Validate(PatchManifest manifest, PatchSigner.KeyPair signer, PatchValidationContext context)
        {
            byte[] bytes = PatchTestSupport.ToBytes(manifest);
            return PatchManifestValidator.Validate(bytes, PatchTestSupport.Sign(bytes, signer), _keys, context);
        }

        #endregion
    }
}
