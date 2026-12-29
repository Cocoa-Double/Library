using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 패치 테스트 공용 도구입니다. 3072 비트 키 생성은 느려서(수백 ms~수 초) 테스트 실행마다 한 번만 만들어 나눠 씁니다.
    /// </summary>
    internal static class PatchTestSupport
    {
        #region Static Fields

        private static PatchSigner.KeyPair _live;
        private static PatchSigner.KeyPair _other;
        private static PatchSigner.KeyPair _dev;

        #endregion

        #region Properties

        /// <summary>신뢰 목록에 넣는 출시용 키.</summary>
        public static PatchSigner.KeyPair LiveKey
        {
            get { return _live ?? (_live = PatchSigner.GenerateKey("live-test")); }
        }

        /// <summary>신뢰 목록에 없는 다른 키(같은 keyId 로 위장하는 데 씀).</summary>
        public static PatchSigner.KeyPair OtherKey
        {
            get { return _other ?? (_other = PatchSigner.GenerateKey("other-test")); }
        }

        /// <summary>개발용 키(dev- 접두사).</summary>
        public static PatchSigner.KeyPair DevKey
        {
            get { return _dev ?? (_dev = PatchSigner.GenerateKey("dev-test")); }
        }

        /// <summary>테스트 앱 식별자(매니페스트 appId, 클라이언트·부팅 옵션의 AppId).</summary>
        public const string AppId = "com.cocoa.test";

        /// <summary>테스트 앱 버전(클라이언트·부팅 옵션의 AppVersion).</summary>
        public const string AppVersion = "1.2.0";

        /// <summary>기준 시각. 만료 계산이 기기 시계에 흔들리지 않게 고정합니다.</summary>
        public static readonly DateTime Now = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

        #endregion

        #region Public API

        /// <summary>live, dev 키를 담은 키 목록.</summary>
        public static PatchKeyRing CreateKeyRing()
        {
            PatchKeyRing ring = new PatchKeyRing();
            Assert(ring.TryRegister(LiveKey.PublicKey));
            Assert(ring.TryRegister(DevKey.PublicKey));
            return ring;
        }

        /// <summary>기본값이 채워진 매니페스트(live 채널, 일주일 뒤 만료).</summary>
        public static PatchManifest CreateManifest(long sequence, string keyId = "live-test")
        {
            return new PatchManifest
            {
                channel = "live",
                appId = AppId,
                sequence = sequence,
                issuedAt = PatchVersion.FormatUtc(Now),
                expiresAt = PatchVersion.FormatUtc(Now.AddDays(7)),
                keyId = keyId
            };
        }

        public static byte[] ToBytes(PatchManifest manifest)
        {
            return AtomicFile.Utf8NoBom.GetBytes(JsonUtility.ToJson(manifest, true));
        }

        public static byte[] Sign(byte[] bytes, PatchSigner.KeyPair key)
        {
            return PatchSigner.Sign(bytes, key.PrivateKeyXml);
        }

        public static PatchValidationContext CreateContext(long lastSequence = -1)
        {
            return new PatchValidationContext
            {
                Channel = "live",
                LastAcceptedSequence = lastSequence,
                UtcNow = Now,
                AppVersion = AppVersion,
                AppId = AppId,
                LocalBuildId = "build-a",
                RejectDevKeys = true
            };
        }

        public static byte[] Utf8(string text)
        {
            return AtomicFile.Utf8NoBom.GetBytes(text);
        }

        /// <summary>테스트마다 새 임시 폴더.</summary>
        public static string CreateTempDirectory()
        {
            string path = Path.Combine(Path.GetTempPath(), "cocoalib-patch-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        public static void DeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch (Exception)
            {
                //== 임시 폴더라 남아도 됩니다.
            }
        }

        /// <summary>부팅 재검증이 테스트의 키·캐시·시각·앱 식별자·앱 버전을 쓰게 합니다(Unity 에디터의 Application.identifier 와 상관없이).</summary>
        public static void UseBootOptions(IPatchKeyResolver keys, string cache)
        {
            PatchBootOptions.Keys = keys;
            PatchBootOptions.CacheRoot = cache;
            PatchBootOptions.UtcNow = () => Now;
            PatchBootOptions.AppId = AppId;
            PatchBootOptions.AppVersion = AppVersion;
        }

        /// <summary>config 파일 하나를 게시용 파일로 만듭니다.</summary>
        public static PatchSigner.PublishFile ConfigFile(string id, params string[] keyValues)
        {
            PatchConfigFile file = new PatchConfigFile();
            for (int i = 0; i + 1 < keyValues.Length; i += 2)
            {
                file.items.Add(new PatchConfigItem(keyValues[i], keyValues[i + 1]));
            }

            return new PatchSigner.PublishFile { Kind = PatchKind.Config, Id = id, Data = Utf8(JsonUtility.ToJson(file)) };
        }

        #endregion

        #region Private Helpers

        private static void Assert(bool condition)
        {
            if (!condition)
            {
                throw new InvalidOperationException("테스트 키 등록 실패");
            }
        }

        #endregion
    }
}
