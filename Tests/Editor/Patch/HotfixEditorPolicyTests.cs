using System.IO;
using NUnit.Framework;

using Cocoa.Lib.Editor.Hotfix;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>자동 주입 경고문(한·영 원문)과 개인키 빌드 가드, 게시 명세의 sequence 자동 증가를 확인합니다.</summary>
    public sealed class HotfixEditorPolicyTests
    {
        [Test]
        public void WarningDialog_HasBothLanguages()
        {
            Assert.AreEqual("모든 함수에 핫픽스 자동 주입을 켭니다", HotfixWarningDialog.TitleKo);
            Assert.AreEqual("Enable automatic hotfix injection for all methods", HotfixWarningDialog.TitleEn);
            StringAssert.Contains("서명 키가 유출되면 앱 동작이 원격으로 바뀔 수 있습니다.", HotfixWarningDialog.MessageKo);
            StringAssert.Contains("If your signing key leaks, your app's behavior could be changed remotely.", HotfixWarningDialog.MessageEn);
            Assert.AreEqual("켜기", HotfixWarningDialog.OkKo);
            Assert.AreEqual("Enable", HotfixWarningDialog.OkEn);
        }

        [Test]
        public void KeyGuard_DetectsPrivateKeys()
        {
            PatchSigner.KeyPair key = PatchTestSupport.DevKey;
            Assert.IsTrue(PatchKeyGuard.LooksLikePrivateKey(key.PrivateKeyXml));
            Assert.IsFalse(PatchKeyGuard.LooksLikePrivateKey(UnityEngine.JsonUtility.ToJson(key.PublicKey)), "공개키는 괜찮음");
            Assert.IsTrue(PatchKeyGuard.LooksLikePrivateKey("-----BEGIN RSA PRIVATE " + "KEY-----\nabc"));

            string folder = PatchTestSupport.CreateTempDirectory();
            try
            {
                File.WriteAllText(Path.Combine(folder, "notes.txt"), "hello");
                Assert.IsNull(PatchKeyGuard.FindPrivateKey(folder));
                File.WriteAllText(Path.Combine(folder, "oops.xml"), key.PrivateKeyXml);
                Assert.IsNotNull(PatchKeyGuard.FindPrivateKey(folder));
            }
            finally
            {
                PatchTestSupport.DeleteDirectory(folder);
            }
        }

        [Test]
        public void KeyGuard_HeaderlessBase64_MetaSkipped()
        {
            string tail = new string('Q', 80);
            string pkcs8 = "MIIG/QIBADANBgkqhkiG9w0B" + "AQEFAASCBucwggbjAgEAAoIBgQC" + tail;
            string pkcs1 = "MIIG5AIBAA" + "KCAYEA" + tail;
            string spki = "MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEA" + tail;
            Assert.IsTrue(PatchKeyGuard.LooksLikePrivateKey(pkcs8), "PKCS#8 Base64");
            Assert.IsTrue(PatchKeyGuard.LooksLikePrivateKey(pkcs1), "PKCS#1 Base64");
            Assert.IsFalse(PatchKeyGuard.LooksLikePrivateKey(spki), "공개키 SPKI 는 괜찮음");

            string folder = PatchTestSupport.CreateTempDirectory();
            try
            {
                File.WriteAllText(Path.Combine(folder, "Keys.cs.meta"), "const string K = \"" + pkcs8 + "\";");
                Assert.IsNull(PatchKeyGuard.FindPrivateKey(folder), ".meta 는 건너뜀");
                File.WriteAllText(Path.Combine(folder, "Secrets.cs"), "const string K = \"" + pkcs1 + "\";");
                StringAssert.Contains("Secrets.cs", PatchKeyGuard.FindPrivateKey(folder));
                File.Delete(Path.Combine(folder, "Secrets.cs"));
                File.WriteAllText(Path.Combine(folder, "id_rsa"), "-----BEGIN PRIVATE " + "KEY-----\n" + pkcs8);
                StringAssert.Contains("id_rsa", PatchKeyGuard.FindPrivateKey(folder), "확장자 없는 파일도 봄");
            }
            finally
            {
                PatchTestSupport.DeleteDirectory(folder);
            }
        }

        [Test]
        public void KeyGuard_ExcludedRoot_Utf16_AndSourceCodeTags()
        {
            PatchSigner.KeyPair key = PatchTestSupport.DevKey;
            string folder = PatchTestSupport.CreateTempDirectory();
            try
            {
                //== 패키지 자신의 폴더(임베디드·로컬 패키지)는 건너뜁니다.
                string package = Path.Combine(folder, "Packages", "com.cocoa.lib");
                Directory.CreateDirectory(package);
                File.WriteAllText(Path.Combine(package, "oops.xml"), key.PrivateKeyXml);
                Assert.IsNotNull(PatchKeyGuard.FindPrivateKey(folder));
                Assert.IsNull(PatchKeyGuard.FindPrivateKey(folder, package));

                //== UTF-16(BOM) 으로 저장한 개인키 XML 도 찾습니다.
                string utf16 = Path.Combine(folder, "Assets");
                Directory.CreateDirectory(utf16);
                File.WriteAllText(Path.Combine(utf16, "key.txt"), key.PrivateKeyXml, System.Text.Encoding.Unicode);
                StringAssert.Contains("key.txt", PatchKeyGuard.FindPrivateKey(utf16));
            }
            finally
            {
                PatchTestSupport.DeleteDirectory(folder);
            }

            //== 소스 코드도 RSA XML 의 세 표식(RSAKeyValue, D, P)이 모두 있으면 잡습니다(문자열 상수에 넣은 키). 태그 하나만 든 문서 주석은 잡지 않습니다.
            byte[] xml = System.Text.Encoding.UTF8.GetBytes(key.PrivateKeyXml);
            Assert.IsTrue(PatchKeyGuard.LooksLikePrivateKey(xml, xml.Length));
            byte[] source = System.Text.Encoding.UTF8.GetBytes("public static class K { public const string Key = \"" + key.PrivateKeyXml + "\"; }");
            Assert.IsTrue(PatchKeyGuard.LooksLikePrivateKey(source, source.Length), ".cs 문자열 상수 안의 XML 키");
            byte[] comment = System.Text.Encoding.UTF8.GetBytes("/// <summary>" + "<RSAKey" + "Value> 형식의 공개키를 받습니다.</summary>");
            Assert.IsFalse(PatchKeyGuard.LooksLikePrivateKey(comment, comment.Length), "태그 하나뿐인 문서 주석");
        }

        [Test]
        public void KeyGuard_MoreFormats_WholeFile_ExcludedPaths()
        {
            PatchSigner.KeyPair key = PatchTestSupport.DevKey;
            string folder = PatchTestSupport.CreateTempDirectory();
            try
            {
                //== 머리글 없는 PKCS#1 Base64 는 길이에 따라 "MIIG4w", "MIIG4g", "MIIG5A" 로 시작합니다. 앞 글자가 바뀌어도 잡습니다.
                string tail = new string('Q', 80);
                Assert.IsTrue(PatchKeyGuard.LooksLikePrivateKey("MIIG4wIBAA" + "KCAYEA" + tail), "PKCS#1(4w)");
                Assert.IsTrue(PatchKeyGuard.LooksLikePrivateKey("MIIG4gIBAA" + "KCAYEA" + tail), "PKCS#1(4g)");

                //== 바이너리 DER 개인키(PKCS#1, PKCS#8, PKCS#12)는 확장자와 상관없이 머리 바이트로 잡고, 공개키 SPKI·인증서(SEQUENCE 안이 바로 SEQUENCE)는 잡지 않습니다.
                byte[] pkcs1 = { 0x30, 0x82, 0x06, 0xE3, 0x02, 0x01, 0x00, 0x02, 0x82, 0x01, 0x81, 0x00 };
                byte[] pkcs8 = { 0x30, 0x82, 0x06, 0xFD, 0x02, 0x01, 0x00, 0x30, 0x0D, 0x06, 0x09, 0x2A };
                byte[] pkcs12 = { 0x30, 0x82, 0x0A, 0x01, 0x02, 0x01, 0x03, 0x30, 0x82, 0x09, 0xC7, 0x06 };
                byte[] spki = { 0x30, 0x82, 0x01, 0xA2, 0x30, 0x0D, 0x06, 0x09, 0x2A, 0x86, 0x48, 0x86 };
                Assert.IsTrue(PatchKeyGuard.LooksLikeDerPrivateKey(pkcs1, pkcs1.Length));
                Assert.IsTrue(PatchKeyGuard.LooksLikeDerPrivateKey(pkcs8, pkcs8.Length));
                Assert.IsTrue(PatchKeyGuard.LooksLikeDerPrivateKey(pkcs12, pkcs12.Length));
                Assert.IsFalse(PatchKeyGuard.LooksLikeDerPrivateKey(spki, spki.Length), "공개키");
                File.WriteAllBytes(Path.Combine(folder, "signing.bin"), pkcs1);
                StringAssert.Contains("signing.bin", PatchKeyGuard.FindPrivateKey(folder), "목록에 없는 확장자도 DER 머리를 봄");
                File.Delete(Path.Combine(folder, "signing.bin"));

                //== 앞 64KB 뒤에 숨긴 키도 파일 크기 상한(4MB)까지 전체를 봅니다. 새로 다룬 확장자(.prefab, .md 등)도 봅니다.
                File.WriteAllText(Path.Combine(folder, "Level.prefab"), new string(' ', 200 * 1024) + key.PrivateKeyXml);
                StringAssert.Contains("Level.prefab", PatchKeyGuard.FindPrivateKey(folder));

                //== 설정의 제외 경로(파일·폴더)는 건너뜁니다(서드파티 테스트 인증서 등).
                Assert.IsNull(PatchKeyGuard.FindPrivateKey(folder, new[] { Path.Combine(folder, "Level.prefab") }), "파일 제외");
                string sdk = Path.Combine(folder, "ThirdParty");
                Directory.CreateDirectory(sdk);
                File.Move(Path.Combine(folder, "Level.prefab"), Path.Combine(sdk, "test-cert.md"));
                Assert.IsNull(PatchKeyGuard.FindPrivateKey(folder, new[] { sdk }), "폴더 제외");
                Assert.IsNotNull(PatchKeyGuard.FindPrivateKey(folder, new[] { Path.Combine(folder, "Third") }), "이름 앞부분만 같은 경로는 제외 아님");
            }
            finally
            {
                PatchTestSupport.DeleteDirectory(folder);
            }
        }

        [Test]
        public void KeyGuard_RunsOnlyWhenPatchUsed()
        {
            //== 핫픽스 주입을 켰거나 Trust Store 에셋이 있을 때만 빌드마다 검사합니다(패치를 쓰지 않는 프로젝트는 건너뜀).
            HotfixSettings settings = HotfixSettings.instance;
            bool saved = settings.Enabled;
            try
            {
                settings.Enabled = true;
                Assert.IsTrue(PatchKeyGuard.IsPatchUsed());
                settings.Enabled = false;
                bool hasTrustStore = UnityEditor.AssetDatabase.FindAssets("t:" + nameof(Cocoa.Lib.Patch.PatchTrustStore)).Length > 0;
                Assert.AreEqual(hasTrustStore, PatchKeyGuard.IsPatchUsed());
            }
            finally
            {
                settings.Enabled = saved;
            }
        }

        [Test]
        public void Signer_CodeEntry_NeedsValidatorAndBuildId()
        {
            System.Func<byte[], string, System.Collections.Generic.IList<string>> saved = PatchSigner.CodeEntryValidator;
            try
            {
                Cocoa.Lib.Patch.PatchManifest manifest = PatchTestSupport.CreateManifest(1);
                PatchSigner.PublishFile dll = new PatchSigner.PublishFile { Kind = Cocoa.Lib.Patch.PatchKind.Code, Id = "CocoaHotfixPatch.dll", Data = new byte[] { 1 }, BuildId = "b" };

                PatchSigner.CodeEntryValidator = null;
                Assert.Throws<System.InvalidOperationException>(() => PatchSigner.AddEntries(manifest, new[] { dll }), "검사기가 없으면 code 서명 거부");

                PatchSigner.CodeEntryValidator = (data, buildId) => new System.Collections.Generic.List<string> { "금지 호출" };
                Assert.Throws<System.InvalidOperationException>(() => PatchSigner.AddEntries(manifest, new[] { dll }));

                PatchSigner.CodeEntryValidator = (data, buildId) => new System.Collections.Generic.List<string>();
                PatchSigner.PublishFile noBuild = new PatchSigner.PublishFile { Kind = Cocoa.Lib.Patch.PatchKind.Code, Id = "CocoaHotfixPatch.dll", Data = new byte[] { 1 } };
                Assert.Throws<System.ArgumentException>(() => PatchSigner.AddEntries(manifest, new[] { noBuild }), "code 항목은 buildId 필수");

                PatchSigner.AddEntries(manifest, new[] { dll });
                Assert.AreEqual(1, manifest.entries.Count);
            }
            finally
            {
                PatchSigner.CodeEntryValidator = saved;
            }
        }

        [Test]
        public void Signer_EnvironmentKey_OnlyForMatchingReleaseKeyId()
        {
            string folder = PatchTestSupport.CreateTempDirectory();
            try
            {
                System.Environment.SetEnvironmentVariable(PatchSigner.KeyEnvironmentVariable, PatchTestSupport.LiveKey.PrivateKeyXml);
                System.Environment.SetEnvironmentVariable(PatchSigner.KeyIdEnvironmentVariable, "live-test");
                Assert.IsTrue(PatchSigner.TryLoadPrivateKey("live-test", folder, out _, out string source));
                StringAssert.Contains(PatchSigner.KeyEnvironmentVariable, source);
                Assert.IsFalse(PatchSigner.TryLoadPrivateKey("live-other", folder, out _, out _), "다른 keyId 에는 쓰지 않음");

                System.Environment.SetEnvironmentVariable(PatchSigner.KeyIdEnvironmentVariable, "dev-test");
                Assert.IsFalse(PatchSigner.TryLoadPrivateKey("dev-test", folder, out _, out _), "dev- 요청에는 환경변수 키를 쓰지 않음");

                System.Environment.SetEnvironmentVariable(PatchSigner.KeyIdEnvironmentVariable, null);
                Assert.IsFalse(PatchSigner.TryLoadPrivateKey("live-test", folder, out _, out _), "KEY_ID 가 없으면 쓰지 않음");

                PatchSigner.SaveKey(PatchSigner.GenerateKey("dev-perm"), folder);
                string privatePath = Path.Combine(folder, "dev-perm" + PatchSigner.PrivateKeySuffix);
                Assert.IsTrue(PatchSigner.TryLoadPrivateKey("dev-perm", folder, out string xml, out _));
                Assert.IsTrue(PatchKeyGuard.LooksLikePrivateKey(xml));
                System.PlatformID platform = System.Environment.OSVersion.Platform;
                if (platform == System.PlatformID.Unix || platform == System.PlatformID.MacOSX)
                {
                    Assert.AreEqual("600", ReadMode(privatePath), "개인키는 소유자만 읽고 씀");
                }
            }
            finally
            {
                System.Environment.SetEnvironmentVariable(PatchSigner.KeyEnvironmentVariable, null);
                System.Environment.SetEnvironmentVariable(PatchSigner.KeyIdEnvironmentVariable, null);
                PatchTestSupport.DeleteDirectory(folder);
            }
        }

        [Test]
        public void PublishSpec_SequenceRules_AppIdRequired_ExpiryLimit()
        {
            string folder = PatchTestSupport.CreateTempDirectory();
            try
            {
                File.WriteAllText(Path.Combine(folder, "main.json"), "{\"items\":[]}");
                string spec = Path.Combine(folder, "publish.json");
                string output = Path.Combine(folder, "out");
                string key = PatchTestSupport.LiveKey.PrivateKeyXml;

                //== appId 는 필수입니다.
                WriteSpec(spec, "\"sequence\":1");
                Assert.Throws<System.ArgumentException>(() => PatchSigner.PublishSpecToFolder(spec, output, "live-test", key, PatchTestSupport.Now), "appId 없음");

                //== 출력 폴더에 이전 매니페스트가 없으면 sequence 0(자동)은 쓸 수 없습니다(새 폴더에서 1 부터 다시 시작하는 사고 방지).
                WriteSpec(spec, "\"appId\":\"" + PatchTestSupport.AppId + "\",\"sequence\":0");
                StringAssert.Contains("이전 매니페스트가 없어", Assert.Throws<System.ArgumentException>(() => PatchSigner.PublishSpecToFolder(spec, output, "live-test", key, PatchTestSupport.Now)).Message);

                WriteSpec(spec, "\"appId\":\"" + PatchTestSupport.AppId + "\",\"sequence\":7");
                Cocoa.Lib.Patch.PatchManifest first = PatchSigner.PublishSpecToFolder(spec, output, "live-test", key, PatchTestSupport.Now);
                Assert.AreEqual(7L, first.sequence);
                Assert.AreEqual(PatchTestSupport.AppId, first.appId);

                //== 같은 번호(다른 내용)나 더 작은 번호는 거부합니다.
                Assert.Throws<System.ArgumentException>(() => PatchSigner.PublishSpecToFolder(spec, output, "live-test", key, PatchTestSupport.Now), "같은 sequence 다시 서명");

                //== 0 이면 게시본 + 1.
                WriteSpec(spec, "\"appId\":\"" + PatchTestSupport.AppId + "\",\"sequence\":0");
                Cocoa.Lib.Patch.PatchManifest second = PatchSigner.PublishSpecToFolder(spec, output, "live-test", key, PatchTestSupport.Now);
                Assert.AreEqual(8L, second.sequence);
                Assert.AreEqual(1, second.entries.Count);
                Assert.IsTrue(File.Exists(Path.Combine(output, "config", "8", "main")));

                //== 만료 365 일 초과는 거부합니다(90 일 초과는 경고).
                WriteSpec(spec, "\"appId\":\"" + PatchTestSupport.AppId + "\",\"sequence\":0,\"expiresInDays\":400");
                Assert.Throws<System.ArgumentException>(() => PatchSigner.PublishSpecToFolder(spec, output, "live-test", key, PatchTestSupport.Now));

                //== 개발용 기본값: 새 폴더의 첫 sequence 는 1, appId 는 플레이어가 기본으로 쓰는 값(Windows·Linux 대상이면 "회사 이름.제품 이름").
                PatchSigner.PublishSpec dev = new PatchSigner.PublishSpec();
                PatchSigner.ApplyDevDefaults(dev, Path.Combine(folder, "fresh"));
                Assert.AreEqual(1L, dev.sequence);
                Assert.AreEqual(Cocoa.Lib.Patch.PatchBootOptions.PlatformDefaultAppId, dev.appId);
                Assert.IsFalse(string.IsNullOrEmpty(dev.appId));
            }
            finally
            {
                PatchTestSupport.DeleteDirectory(folder);
            }
        }

        private static void WriteSpec(string path, string fields)
        {
            File.WriteAllText(path, "{\"channel\":\"live\"," + fields + ",\"files\":[{\"kind\":\"config\",\"id\":\"main\",\"path\":\"main.json\"}]}");
        }

        private static string ReadMode(string path)
        {
            System.Diagnostics.ProcessStartInfo info = new System.Diagnostics.ProcessStartInfo("stat", (System.Environment.OSVersion.Platform == System.PlatformID.MacOSX ? "-f %Lp " : "-c %a ") + "\"" + path + "\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true
            };

            using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(info))
            {
                string output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();
                return output;
            }
        }
    }
}
