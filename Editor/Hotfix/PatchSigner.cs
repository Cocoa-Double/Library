using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 패치 서명 엔진입니다. 키 만들기, 매니페스트 서명, 폴더 게시를 합니다. UnityEditor API 를 쓰지 않아(직렬화만 UnityEngine.JsonUtility) batchmode CLI, 에디터 메뉴, 테스트가 같은 코드를 씁니다.
    /// </summary>
    /// <remarks>
    /// <para><b>키 보관</b></para>
    /// <para>
    /// 개인키는 프로젝트 밖에 둡니다. 기본 위치는 사용자 홈의 ~/.cocoalib/keys/{keyId}.private.xml 이고, CI 에서는 환경변수 COCOALIB_PATCH_KEY(개인키 XML 내용 또는 파일 경로)와
    /// COCOALIB_PATCH_KEY_ID 를 씁니다. 저장소에 올라가는 프로젝트 폴더 안(특히 Assets 아래)에 개인키가 있으면 PatchKeyGuard 가 빌드를 실패시킵니다.
    /// 공개키는 {keyId}.public.json 으로 함께 쓰며, 그 내용을 PatchTrustStore 에 붙여 넣습니다.
    /// </para>
    /// <para><b>알고리즘</b></para>
    /// <para>
    /// RSA 3072 비트, PKCS#1 v1.5 패딩, SHA-256. 클라이언트의 RsaSignatureVerifier 와 같은 조합입니다. 서명은 매니페스트 파일 바이트 전체에 대한 원시 서명 바이트이며 .sig 파일에 그대로 씁니다.
    /// 서명할 바이트와 올릴 바이트가 같아야 하므로, 게시는 매니페스트를 한 번 직렬화한 바이트로 서명하고 그 바이트를 그대로 씁니다.
    /// </para>
    /// <para><b>dev- 키</b></para>
    /// <para>
    /// 에디터 메뉴는 이름이 dev- 로 시작하는 키로만 서명합니다. 릴리스 빌드는 dev- 키 서명을 거부하므로, 개발자 PC 의 메뉴로 만든 패치가 실수로 출시 빌드에 먹히지 않습니다.
    /// 출시용 키(dev- 가 아닌 키)는 CLI(-executeMethod Cocoa.Lib.Editor.Hotfix.PatchSignerCli.Publish)로 오프라인 PC 나 CI 에서만 씁니다.
    /// </para>
    /// </remarks>
    public static class PatchSigner
    {
        #region Constants

        /// <summary>새 키의 길이(비트).</summary>
        public const int DefaultKeyBits = 3072;

        /// <summary>만료까지 이 일수를 넘으면 경고합니다. 유출된 매니페스트가 오래 쓰이지 않게 짧게 두세요.</summary>
        public const int ExpiryWarningDays = 90;

        /// <summary>만료까지 이 일수를 넘으면 서명을 거부합니다.</summary>
        public const int MaxExpiryDays = 365;

        /// <summary>개인키 XML 내용 또는 파일 경로를 담는 환경변수.</summary>
        public const string KeyEnvironmentVariable = "COCOALIB_PATCH_KEY";

        /// <summary>개인키의 keyId 를 담는 환경변수.</summary>
        public const string KeyIdEnvironmentVariable = "COCOALIB_PATCH_KEY_ID";

        public const string PrivateKeySuffix = ".private.xml";
        public const string PublicKeySuffix = ".public.json";

        #endregion

        #region Static Fields

        /// <summary>
        /// code 항목(.dll) 검사기: 패치 DLL 바이트와 그 항목의 buildId 를 받아 문제 목록(비면 통과)을 돌려줍니다(buildId 로 기준 빌드를 찾아 호출 대상을 확인). Mono.Cecil 이 있을 때 HotfixCodeEntryCheck 가 에디터 로드 때 등록합니다.
        /// 등록돼 있지 않으면 code 항목 .dll 을 서명하지 않습니다(재작성기를 거치지 않은 DLL 이나 금지 호출이 든 DLL 을 막기 위해).
        /// </summary>
        public static Func<byte[], string, IList<string>> CodeEntryValidator;

        /// <summary>AOT 메타데이터 code 항목 id 의 접두사(런타임 HotfixNames.AotMetadataPrefix 와 같은 값).</summary>
        public const string AotMetadataPrefix = "aotmeta.";

        /// <summary>
        /// AOT 메타데이터 code 항목("aotmeta.{어셈블리}") 검사기: (어셈블리 이름, 바이트, buildId) → 문제 목록(비면 통과). Mono.Cecil 이 있을 때 HotfixCodeEntryCheck 가 등록하며,
        /// 바이트가 그 기준 빌드에 보관한 잘라낸 AOT DLL(또는 그것을 메타데이터만 남긴 결과)과 해시가 같은지 봅니다. 등록돼 있지 않으면 aotmeta 항목을 서명하지 않습니다.
        /// 보충 메타데이터의 제네릭 메서드 본문은 인터프리터가 실행하므로 임의 DLL 을 받으면 안 되기 때문입니다.
        /// </summary>
        public static Func<string, byte[], string, IList<string>> AotMetadataValidator;

        #endregion

        #region Nested Types

        /// <summary>만든 키 한 쌍.</summary>
        public sealed class KeyPair
        {
            public string KeyId;
            public string PrivateKeyXml;
            public PatchPublicKey PublicKey;
        }

        /// <summary>
        /// 게시 명세(publish.json)입니다. CLI 와 에디터 메뉴가 이 파일 하나로 매니페스트를 만듭니다. 파일 경로는 명세 파일 위치 기준입니다.
        /// </summary>
        /// <remarks>
        /// <code>
        /// {
        ///   "channel": "live", "appId": "com.company.game", "sequence": 0, "expiresInDays": 14,
        ///   "killSwitch": { "disableCodeHotfix": false, "disableDataPatch": false, "disabledFeatures": [] },
        ///   "config": [ { "key": "event_on", "value": "true" } ],
        ///   "files": [ { "kind": "config", "id": "main", "path": "config/main.json" } ]
        /// }
        /// </code>
        /// <para>
        /// 매니페스트는 채널 전체의 스냅숏입니다. 명세에 없는 항목·설정·킬 스위치는 게시하는 순간 철회되므로, 명세에는 그 채널에 계속 둘 모든 것을 적습니다.
        /// appId 는 필수입니다(Application.identifier). sequence 가 0 이하이면 출력 폴더에 이미 있는 매니페스트의 sequence + 1 을 씁니다. 출력 폴더에 이전 매니페스트가 없으면
        /// (새 폴더, 다른 PC) sequence 를 명세에 직접 적어야 합니다(이미 게시한 번호보다 크게). 출력 폴더의 매니페스트보다 크지 않은 sequence 는 거부합니다(같은 번호로 다른 내용 금지).
        /// expiresInDays 는 90 일을 넘으면 경고, 365 일을 넘으면 거부합니다.
        /// </para>
        /// </remarks>
        [Serializable]
        public sealed class PublishSpec
        {
            public string channel = "live";
            public string appId = string.Empty;
            public long sequence;
            public int expiresInDays = 14;
            public string appVersion = string.Empty;
            public string buildId = string.Empty;
            public PatchKillSwitchData killSwitch = new PatchKillSwitchData();
            public List<PatchConfigItem> config = new List<PatchConfigItem>();
            public List<PublishSpecFile> files = new List<PublishSpecFile>();
        }

        /// <summary>게시 명세의 파일 하나.</summary>
        [Serializable]
        public sealed class PublishSpecFile
        {
            public string kind;
            public string id;
            public string path;
            public string buildId = string.Empty;
            public string minAppVersion = string.Empty;
        }

        /// <summary>게시할 파일 하나.</summary>
        public sealed class PublishFile
        {
            public string Kind;
            public string Id;
            public byte[] Data;
            public string BuildId;
            public string MinAppVersion;
        }

        #endregion

        #region Public API - Keys

        /// <summary>기본 키 폴더(~/.cocoalib/keys).</summary>
        public static string DefaultKeyDirectory
        {
            get
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrEmpty(home))
                {
                    home = Environment.GetEnvironmentVariable("HOME") ?? ".";
                }

                return Path.Combine(Path.Combine(home, ".cocoalib"), "keys");
            }
        }

        /// <summary>새 RSA 키를 만듭니다.</summary>
        public static KeyPair GenerateKey(string keyId, int bits = DefaultKeyBits)
        {
            if (!PatchManifestValidator.IsSafeId(keyId))
            {
                throw new ArgumentException($"keyId '{keyId}' 에는 영문, 숫자, '-', '_', '.' 만 씁니다.", nameof(keyId));
            }

            if (bits < RsaSignatureVerifier.MinKeyBits)
            {
                throw new ArgumentException($"{RsaSignatureVerifier.MinKeyBits} 비트 이상이어야 합니다.", nameof(bits));
            }

            //== 키 생성은 크기를 생성자로 받는 RSACryptoServiceProvider 로 합니다. RSA.Create() 뒤 KeySize 를 바꾸는 방법은 런타임에 따라 이미 만든 키 크기를 무시하기도 합니다.
            using (RSA rsa = new RSACryptoServiceProvider(bits))
            {
                RSAParameters parameters = rsa.ExportParameters(false);
                if (parameters.Modulus.Length * 8 < bits)
                {
                    throw new CryptographicException($"{bits} 비트 키를 만들지 못했습니다({parameters.Modulus.Length * 8} 비트).");
                }

                return new KeyPair
                {
                    KeyId = keyId,
                    PrivateKeyXml = rsa.ToXmlString(true),
                    PublicKey = new PatchPublicKey
                    {
                        keyId = keyId,
                        modulus = Convert.ToBase64String(parameters.Modulus),
                        exponent = Convert.ToBase64String(parameters.Exponent)
                    }
                };
            }
        }

        /// <summary>키를 폴더에 씁니다. 같은 이름이 있으면 덮어쓰지 않고 예외를 던집니다.</summary>
        public static void SaveKey(KeyPair pair, string directory)
        {
            Directory.CreateDirectory(directory);
            string privatePath = Path.Combine(directory, pair.KeyId + PrivateKeySuffix);
            string publicPath = Path.Combine(directory, pair.KeyId + PublicKeySuffix);
            if (File.Exists(privatePath) || File.Exists(publicPath))
            {
                throw new IOException($"키 '{pair.KeyId}' 가 이미 있습니다: {privatePath}");
            }

            //== 내용을 쓰기 전에 빈 파일을 만들고 소유자만 읽고 쓰게(600) 바꿉니다. Windows 는 사용자 프로필 폴더의 기본 ACL 을 따릅니다.
            File.WriteAllText(privatePath, string.Empty);
            RestrictToOwner(privatePath);
            File.WriteAllText(privatePath, pair.PrivateKeyXml, AtomicFile.Utf8NoBom);
            File.WriteAllText(publicPath, UnityEngine.JsonUtility.ToJson(pair.PublicKey, true), AtomicFile.Utf8NoBom);
        }

        /// <summary>Unix(macOS·Linux)에서 파일 권한을 600 으로 바꿉니다. 실패하면 false(경고만 남기고 계속).</summary>
        public static bool RestrictToOwner(string path)
        {
            PlatformID platform = Environment.OSVersion.Platform;
            if (platform != PlatformID.Unix && platform != PlatformID.MacOSX)
            {
                return true;
            }

            try
            {
                using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/chmod", "600 \"" + path + "\"")
                       {
                           UseShellExecute = false,
                           CreateNoWindow = true
                       }))
                {
                    if (process == null || !process.WaitForExit(10000))
                    {
                        return false;
                    }

                    return process.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 키 폴더 또는 환경변수에서 개인키 XML 을 읽습니다. 환경변수 키는 COCOALIB_PATCH_KEY_ID 가 요청한 keyId 와 정확히 같을 때만 쓰고(다른 키 이름으로 출시 키가 쓰이지 않게),
        /// dev- 키 요청에는 쓰지 않습니다(CI 의 출시 키가 개발용 서명에 섞이지 않게).
        /// </summary>
        public static bool TryLoadPrivateKey(string keyId, string directory, out string privateKeyXml, out string source)
        {
            string fromEnv = Environment.GetEnvironmentVariable(KeyEnvironmentVariable);
            string envKeyId = Environment.GetEnvironmentVariable(KeyIdEnvironmentVariable);
            bool isDevKey = keyId != null && keyId.StartsWith(PatchKeyRing.DevKeyPrefix, StringComparison.Ordinal);
            if (!string.IsNullOrEmpty(fromEnv) && !string.IsNullOrEmpty(envKeyId) && envKeyId == keyId && !isDevKey)
            {
                privateKeyXml = fromEnv.TrimStart().StartsWith("<", StringComparison.Ordinal) ? fromEnv : File.ReadAllText(fromEnv);
                source = "환경변수 " + KeyEnvironmentVariable;
                return true;
            }

            string path = Path.Combine(directory ?? DefaultKeyDirectory, keyId + PrivateKeySuffix);
            if (File.Exists(path))
            {
                privateKeyXml = File.ReadAllText(path);
                source = path;
                return true;
            }

            privateKeyXml = null;
            source = null;
            return false;
        }

        /// <summary>키 폴더에 있는 keyId 목록(개인키가 있는 것만).</summary>
        public static List<string> ListKeyIds(string directory)
        {
            List<string> ids = new List<string>();
            if (!Directory.Exists(directory))
            {
                return ids;
            }

            string[] files = Directory.GetFiles(directory, "*" + PrivateKeySuffix);
            for (int i = 0; i < files.Length; i++)
            {
                string name = Path.GetFileName(files[i]);
                ids.Add(name.Substring(0, name.Length - PrivateKeySuffix.Length));
            }

            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        #endregion

        #region Public API - Sign / Publish

        /// <summary>바이트 전체에 대한 RSA PKCS#1 v1.5 SHA-256 서명을 만듭니다.</summary>
        public static byte[] Sign(byte[] data, string privateKeyXml)
        {
            using (RSA rsa = CreateRsa())
            {
                rsa.FromXmlString(privateKeyXml);
                if (rsa.KeySize < RsaSignatureVerifier.MinKeyBits)
                {
                    throw new CryptographicException($"키가 {rsa.KeySize} 비트입니다. {RsaSignatureVerifier.MinKeyBits} 비트 이상만 씁니다.");
                }

                return rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
        }

        /// <summary>파일 목록으로 매니페스트 항목을 채웁니다. url 은 "{kind}/{sequence}/{id}" 상대 경로입니다.</summary>
        public static void AddEntries(PatchManifest manifest, IList<PublishFile> files)
        {
            for (int i = 0; i < files.Count; i++)
            {
                PublishFile file = files[i];
                if (!PatchManifestValidator.IsSafeId(file.Id) || !PatchManifestValidator.IsSafeId(file.Kind))
                {
                    throw new ArgumentException($"쓸 수 없는 kind/id: {file.Kind}/{file.Id}");
                }

                if (file.Kind == PatchKind.Code)
                {
                    CheckCodeEntry(file);
                }

                manifest.entries.Add(new PatchEntry
                {
                    kind = file.Kind,
                    id = file.Id,
                    url = file.Kind + "/" + manifest.sequence + "/" + file.Id,
                    sha256 = HashUtil.Sha256Hex(file.Data),
                    size = file.Data.LongLength,
                    buildId = file.BuildId ?? string.Empty,
                    minAppVersion = file.MinAppVersion ?? string.Empty
                });
            }
        }

        /// <summary>
        /// 매니페스트를 직렬화해 서명하고, 매니페스트·서명·파일을 폴더에 씁니다(정적 CDN 에 그대로 올릴 수 있는 구조). 쓴 매니페스트 바이트를 돌려줍니다.
        /// </summary>
        public static byte[] PublishToFolder(string folder, PatchManifest manifest, IList<PublishFile> files, string privateKeyXml)
        {
            if (string.IsNullOrEmpty(manifest.keyId))
            {
                throw new ArgumentException("manifest.keyId 가 비었습니다.");
            }

            if (string.IsNullOrEmpty(manifest.expiresAt))
            {
                throw new ArgumentException("manifest.expiresAt 이 비었습니다. 만료가 없는 매니페스트는 클라이언트가 거부합니다.");
            }

            if (string.IsNullOrEmpty(manifest.appId))
            {
                throw new ArgumentException("manifest.appId 가 비었습니다. 대상 앱 식별자(Application.identifier)는 필수입니다(같은 키를 쓰는 다른 앱의 매니페스트 재사용 방지).");
            }

            CheckExpiry(manifest);

            byte[] manifestBytes = AtomicFile.Utf8NoBom.GetBytes(UnityEngine.JsonUtility.ToJson(manifest, true));
            byte[] signature = Sign(manifestBytes, privateKeyXml);

            Directory.CreateDirectory(folder);
            for (int i = 0; i < manifest.entries.Count; i++)
            {
                PatchEntry entry = manifest.entries[i];
                PublishFile file = Find(files, entry.kind, entry.id);
                if (file == null)
                {
                    continue;
                }

                string path = Path.Combine(folder, entry.url.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, file.Data);
            }

            //== 파일을 먼저 올리고 매니페스트를 나중에 써야, 매니페스트만 보이고 파일이 아직 없는 순간이 생기지 않습니다.
            File.WriteAllBytes(Path.Combine(folder, PatchManifest.SignatureFileName), signature);
            File.WriteAllBytes(Path.Combine(folder, PatchManifest.FileName), manifestBytes);
            return manifestBytes;
        }

        /// <summary>게시 명세 파일을 읽어 서명하고 폴더에 게시합니다. 쓴 매니페스트를 돌려줍니다.</summary>
        public static PatchManifest PublishSpecToFolder(string specPath, string outFolder, string keyId, string privateKeyXml, DateTime utcNow)
        {
            return PublishSpecToFolder(ReadSpec(specPath), Path.GetDirectoryName(Path.GetFullPath(specPath)), outFolder, keyId, privateKeyXml, utcNow);
        }

        /// <summary>게시 명세 파일을 읽습니다.</summary>
        public static PublishSpec ReadSpec(string specPath)
        {
            PublishSpec spec = UnityEngine.JsonUtility.FromJson<PublishSpec>(File.ReadAllText(specPath));
            spec.files = spec.files ?? new List<PublishSpecFile>();
            return spec;
        }

        /// <summary>읽어 둔 명세로 서명하고 폴더에 게시합니다(파일 경로는 baseDirectory 기준). 쓴 매니페스트를 돌려줍니다.</summary>
        public static PatchManifest PublishSpecToFolder(PublishSpec spec, string baseDirectory, string outFolder, string keyId, string privateKeyXml, DateTime utcNow)
        {
            if (string.IsNullOrEmpty(spec.appId))
            {
                throw new ArgumentException("publish.json 에 appId(대상 앱의 Application.identifier)가 없습니다.");
            }

            if (spec.expiresInDays > MaxExpiryDays)
            {
                throw new ArgumentException($"expiresInDays {spec.expiresInDays} 일은 상한 {MaxExpiryDays} 일을 넘습니다.");
            }

            long sequence = ResolveSequence(spec.sequence, outFolder);
            PatchManifest manifest = new PatchManifest
            {
                channel = spec.channel,
                appId = spec.appId,
                sequence = sequence,
                issuedAt = PatchVersion.FormatUtc(utcNow),
                expiresAt = PatchVersion.FormatUtc(utcNow.AddDays(spec.expiresInDays > 0 ? spec.expiresInDays : 14)),
                appVersion = spec.appVersion ?? string.Empty,
                buildId = spec.buildId ?? string.Empty,
                keyId = keyId,
                killSwitch = spec.killSwitch ?? new PatchKillSwitchData(),
                config = spec.config ?? new List<PatchConfigItem>()
            };

            List<PublishFile> files = new List<PublishFile>();
            for (int i = 0; i < spec.files.Count; i++)
            {
                PublishSpecFile file = spec.files[i];
                files.Add(new PublishFile
                {
                    Kind = file.kind,
                    Id = file.id,
                    Data = File.ReadAllBytes(Path.Combine(baseDirectory, file.path)),
                    BuildId = file.buildId,
                    MinAppVersion = file.minAppVersion
                });
            }

            AddEntries(manifest, files);
            PublishToFolder(outFolder, manifest, files, privateKeyXml);
            return manifest;
        }

        /// <summary>
        /// 개발용(dev- 키, 로컬 폴더) 게시의 편의 기본값: appId 가 비면 이 프로젝트의 Application.identifier, 출력 폴더가 처음이고 sequence 가 0 이하이면 1.
        /// 출시용 게시(CLI)에는 쓰지 않습니다 — 출시 명세는 appId 와 첫 sequence 를 직접 적습니다.
        /// </summary>
        public static void ApplyDevDefaults(PublishSpec spec, string outFolder)
        {
            if (string.IsNullOrEmpty(spec.appId))
            {
                spec.appId = PatchBootOptions.PlatformDefaultAppId;
            }

            if (spec.sequence <= 0 && PublishedSequence(outFolder) < 0)
            {
                spec.sequence = 1;
            }
        }

        /// <summary>출력 폴더에 이미 게시된 매니페스트의 sequence. 없거나 읽을 수 없으면 -1.</summary>
        public static long PublishedSequence(string outFolder)
        {
            string path = Path.Combine(outFolder, PatchManifest.FileName);
            if (!File.Exists(path))
            {
                return -1;
            }

            try
            {
                PatchManifest existing = UnityEngine.JsonUtility.FromJson<PatchManifest>(File.ReadAllText(path));
                return existing != null ? existing.sequence : -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        /// <summary>
        /// 이번에 쓸 sequence. 명세 값이 0 이하이면 출력 폴더의 게시본 + 1 이고, 게시본이 없으면 오류입니다(새 폴더·다른 PC 에서 1 부터 다시 시작해 클라이언트가 거부하는 일을 막음).
        /// 명세 값이 있으면 게시본보다 커야 합니다(같은 번호로 다른 내용을 서명하지 않음).
        /// </summary>
        public static long ResolveSequence(long specSequence, string outFolder)
        {
            long published = PublishedSequence(outFolder);
            if (specSequence <= 0)
            {
                if (published < 0)
                {
                    throw new ArgumentException($"출력 폴더({outFolder})에 이전 매니페스트가 없어 sequence 를 정할 수 없습니다. 이미 게시한 번호보다 큰 sequence 를 publish.json 에 적으세요.");
                }

                return published + 1;
            }

            if (published >= 0 && specSequence <= published)
            {
                throw new ArgumentException($"sequence {specSequence} 는 출력 폴더에 이미 게시된 {published} 보다 커야 합니다(같은 번호로 다른 내용을 서명하면 클라이언트가 거부합니다).");
            }

            return specSequence;
        }

        #endregion

        #region Private Helpers

        //== code 항목은 빌드 ID 가 있어야 하고, .dll 은 서명 직전에 다시 검사합니다(패치 빌더 결과인지, 금지 호출이 없는지).
        //== AOT 메타데이터 항목은 그 기준 빌드의 보관본과 같은 바이트인지 봅니다.
        private static void CheckCodeEntry(PublishFile file)
        {
            if (string.IsNullOrEmpty(file.BuildId))
            {
                throw new ArgumentException($"code 항목 {file.Id} 에 buildId 가 없습니다. 패치 빌더가 만든 publish.json 을 쓰세요.");
            }

            if (file.Id.StartsWith(AotMetadataPrefix, StringComparison.Ordinal))
            {
                Func<string, byte[], string, IList<string>> metadataValidator = AotMetadataValidator;
                if (metadataValidator == null)
                {
                    throw new InvalidOperationException($"AOT 메타데이터 {file.Id} 를 검사할 수 없어 서명하지 않습니다. Mono.Cecil 을 설치하세요(Project Settings > Cocoa Lib > Hotfix).");
                }

                IList<string> metadataProblems = metadataValidator(file.Id.Substring(AotMetadataPrefix.Length), file.Data, file.BuildId);
                if (metadataProblems != null && metadataProblems.Count > 0)
                {
                    throw new InvalidOperationException($"AOT 메타데이터 {file.Id} 검사 실패:\n- " + string.Join("\n- ", metadataProblems));
                }

                return;
            }

            if (!file.Id.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Func<byte[], string, IList<string>> validator = CodeEntryValidator;
            if (validator == null)
            {
                throw new InvalidOperationException($"code 항목 {file.Id} 를 검사할 수 없어 서명하지 않습니다. Mono.Cecil 을 설치하세요(Project Settings > Cocoa Lib > Hotfix).");
            }

            IList<string> problems = validator(file.Data, file.BuildId);
            if (problems != null && problems.Count > 0)
            {
                throw new InvalidOperationException($"code 항목 {file.Id} 검사 실패:\n- " + string.Join("\n- ", problems));
            }
        }

        //== 만료 기간: 90 일 넘으면 경고, 365 일 넘으면 거부. 유출된 매니페스트가 쓰일 수 있는 기간을 제한합니다.
        private static void CheckExpiry(PatchManifest manifest)
        {
            if (!PatchVersion.TryParseUtc(manifest.expiresAt, out DateTime expiresAt))
            {
                throw new ArgumentException($"manifest.expiresAt '{manifest.expiresAt}' 을 읽을 수 없습니다.");
            }

            DateTime issuedAt = PatchVersion.TryParseUtc(manifest.issuedAt, out DateTime issued) ? issued : DateTime.UtcNow;
            double days = (expiresAt - issuedAt).TotalDays;
            if (days > MaxExpiryDays)
            {
                throw new ArgumentException($"만료까지 {days:0} 일입니다. {MaxExpiryDays} 일을 넘는 매니페스트는 서명하지 않습니다.");
            }

            if (days > ExpiryWarningDays)
            {
                UnityEngine.Debug.LogWarning($"[Patch] 만료까지 {days:0} 일입니다({ExpiryWarningDays} 일 초과). 유출된 매니페스트가 오래 쓰일 수 있으니 짧게 두고 자주 다시 서명하세요.");
            }
        }

        //== 런타임 쪽과 같이 이름 조회가 실패하면 직접 만든 구현을 씁니다.
        private static RSA CreateRsa()
        {
            return RSA.Create() ?? new RSACryptoServiceProvider();
        }

        private static PublishFile Find(IList<PublishFile> files, string kind, string id)
        {
            for (int i = 0; i < files.Count; i++)
            {
                if (files[i].Kind == kind && files[i].Id == id)
                {
                    return files[i];
                }
            }

            return null;
        }

        #endregion
    }
}
