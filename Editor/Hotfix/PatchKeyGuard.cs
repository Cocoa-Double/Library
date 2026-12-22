using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 빌드 전에 프로젝트(Assets, 임베디드·로컬 패키지 — CocoaLib 자신은 제외)에 패치 서명 개인키가 있으면 빌드를 실패시킵니다. 이 폴더의 파일은 빌드에 들어가거나(Resources, StreamingAssets) 저장소에 올라가기 쉽기 때문입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>언제</b>: 핫픽스 주입을 켰거나(HotfixSettings.Enabled) 프로젝트에 PatchTrustStore 에셋이 있을 때만 검사합니다(패치를 쓰지 않는 프로젝트의 빌드를 느리게 하거나 막지 않게).
    /// 설정의 "개인키 검사 제외 경로"(프로젝트 루트 기준, 폴더 또는 파일)는 건너뜁니다 — 서드파티 SDK 의 테스트 인증서처럼 일부러 둔 파일용입니다.
    /// 폴더를 훑다가 경로 하나를 읽지 못해도(권한, 깨진 링크) 그 경로만 건너뛰고 계속합니다.
    /// </para>
    /// <para>
    /// 찾는 것: 이름이 *.private.xml 인 파일, RSA 개인키 XML(&lt;RSAKeyValue&gt; 와 &lt;D&gt;, &lt;P&gt; 가 모두 있음 — .cs 의 문자열 상수 포함), PEM 개인키 머리글(BEGIN … PRIVATE KEY),
    /// 머리글 없는 PKCS#8·PKCS#1 개인키 Base64 의 고정 부분, 그리고 바이너리 DER 개인키(PKCS#1·PKCS#8·PKCS#12 의 머리 바이트 — .der .key .p8 .p12 .pfx 와 그 밖의 파일)입니다.
    /// 글자 파일은 파일 크기 상한(4MB)까지 전체를 바이트 그대로 ASCII 로 찾아 디코딩 비용이 없고(UTF-16 BOM 파일은 글자로 풀어서), (경로·크기·수정 시각)이 같은 파일은 다시 읽지 않습니다.
    /// .meta 는 건너뛰고, 목록에 없는 확장자(이미지·오디오·모델 등)는 앞 몇 바이트로 DER 개인키 머리만 봅니다.
    /// </para>
    /// <para>개인키는 ~/.cocoalib/keys 또는 CI 의 환경변수 COCOALIB_PATCH_KEY 에 두세요.</para>
    /// </remarks>
    public sealed class PatchKeyGuard : IPreprocessBuildWithReport
    {
        #region Constants

        //== 글자 파일은 이 크기까지 전체를 봅니다. 더 큰 파일은 앞부분만 봅니다.
        public const int MaxScanBytes = 4 * 1024 * 1024;

        //== 목록에 없는 파일은 DER 머리만 봅니다.
        private const int HeaderBytes = 32;

        private static readonly string[] ScannedExtensions =
        {
            ".xml", ".pem", ".key", ".txt", ".json", ".bytes", ".cs", ".asset", ".yaml", ".yml", ".cfg", ".ini", ".env", ".p8", ".der",
            ".unity", ".prefab", ".md", ".csv", ".p12", ".pfx", ""
        };

        //== 표식은 조각을 이어 만듭니다. 이 소스 파일 자체가 표식을 그대로 담으면, 패키지를 임베디드·로컬로 둔 프로젝트에서 이 파일이 개인키로 잡히기 때문입니다.
        //== PKCS#8 개인키의 rsaEncryption OID + OCTET STRING(공개키 SPKI 는 BIT STRING 이라 끝이 다름), PKCS#1 RSAPrivateKey 의 version 0 + modulus 머리
        //== ("IBAAKCA" — 앞 글자는 전체 길이에 따라 A·w·g 등으로 바뀌므로 빼고, Base64 연속 구간 조건으로 우연한 일치를 거름).
        private static readonly string[] Base64Markers = { "BgkqhkiG9w0B" + "AQEFAASC", "IBAA" + "KCA" };
        private static readonly string XmlRoot = "<RSAKey" + "Value>";
        private static readonly string XmlPrivateExponent = "<" + "D>";
        private static readonly string XmlPrime = "<" + "P>";
        private static readonly string PemPrivate = "PRIVATE " + "KEY-----";

        #endregion

        #region Static Fields

        private struct CacheEntry
        {
            public long Length;
            public DateTime WriteTime;
            public bool Suspicious;
        }

        private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);

        #endregion

        #region IPreprocessBuildWithReport

        public int callbackOrder
        {
            get { return -1000; }
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            if (!IsPatchUsed())
            {
                return;
            }

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            List<string> roots = ProjectRoots(projectRoot);
            List<string> excluded = new List<string>();
            string self = OwnPackageRoot();
            if (self != null)
            {
                excluded.Add(self);
            }

            List<string> configured = HotfixSettings.instance.KeyGuardExcludedPaths;
            for (int i = 0; configured != null && i < configured.Count; i++)
            {
                if (!string.IsNullOrEmpty(configured[i]))
                {
                    excluded.Add(Path.IsPathRooted(configured[i]) ? configured[i] : Path.Combine(projectRoot, configured[i]));
                }
            }

            for (int i = 0; i < roots.Count; i++)
            {
                string found = FindPrivateKey(roots[i], excluded);
                if (found != null)
                {
                    throw new BuildFailedException($"[Hotfix] 프로젝트 안에 패치 서명 개인키로 보이는 파일이 있어 빌드를 멈춥니다: {found}. 개인키는 프로젝트 밖(~/.cocoalib/keys 또는 환경변수 {PatchSigner.KeyEnvironmentVariable})에 두세요. "
                                                   + "일부러 둔 파일(서드파티 테스트 인증서, Android 서명용 .keystore 등)이면 Project Settings > Cocoa Lib > Hotfix 의 '개인키 검사 제외 경로' 에 적으세요.");
                }
            }
        }

        /// <summary>패치를 쓰는 프로젝트인지: 핫픽스 주입을 켰거나 PatchTrustStore 에셋이 있음.</summary>
        public static bool IsPatchUsed()
        {
            if (HotfixSettings.instance.Enabled)
            {
                return true;
            }

            try
            {
                return UnityEditor.AssetDatabase.FindAssets("t:" + nameof(Cocoa.Lib.Patch.PatchTrustStore)).Length > 0;
            }
            catch (Exception)
            {
                //== 찾지 못하면 안전한 쪽(검사함)으로.
                return true;
            }
        }

        #endregion

        #region Public API

        /// <summary>검사할 폴더: Assets, Packages(임베디드 패키지), Packages/manifest.json 의 file: 로컬 패키지.</summary>
        public static List<string> ProjectRoots(string projectRoot)
        {
            List<string> roots = new List<string> { Path.Combine(projectRoot, "Assets"), Path.Combine(projectRoot, "Packages") };
            string manifest = Path.Combine(projectRoot, "Packages", "manifest.json");
            if (File.Exists(manifest))
            {
                foreach (Match match in Regex.Matches(File.ReadAllText(manifest), "\"file:([^\"]+)\""))
                {
                    string path = match.Groups[1].Value;
                    string full = Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(projectRoot, "Packages", path));
                    if (Directory.Exists(full) && !roots.Contains(full))
                    {
                        roots.Add(full);
                    }
                }
            }

            return roots;
        }

        /// <summary>이 패키지(CocoaLib) 자신의 폴더. 임베디드·로컬 패키지로 둘 때 자기 소스·테스트를 검사하지 않으려고 씁니다. 모르면 null.</summary>
        public static string OwnPackageRoot()
        {
            try
            {
                UnityEditor.PackageManager.PackageInfo info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PatchKeyGuard).Assembly);
                return info != null && !string.IsNullOrEmpty(info.resolvedPath) ? Path.GetFullPath(info.resolvedPath) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>폴더 아래에서 개인키로 보이는 첫 파일. 없으면 null.</summary>
        public static string FindPrivateKey(string root)
        {
            return FindPrivateKey(root, (IList<string>)null);
        }

        /// <summary>폴더 아래에서 개인키로 보이는 첫 파일(excludedRoot 아래는 건너뜀). 없으면 null.</summary>
        public static string FindPrivateKey(string root, string excludedRoot)
        {
            return FindPrivateKey(root, string.IsNullOrEmpty(excludedRoot) ? null : new[] { excludedRoot });
        }

        /// <summary>폴더 아래에서 개인키로 보이는 첫 파일(excluded 의 폴더 아래나 같은 파일은 건너뜀). 없으면 null. 경로 하나를 읽지 못해도 건너뛰고 계속합니다.</summary>
        public static string FindPrivateKey(string root, IList<string> excluded)
        {
            List<string> skip = NormalizeExcluded(excluded);
            if (!Directory.Exists(root) || IsExcluded(Path.GetFullPath(root), skip))
            {
                return null;
            }

            byte[] buffer = null;
            Stack<string> pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                string[] files;
                string[] directories;
                try
                {
                    files = Directory.GetFiles(directory);
                    directories = Directory.GetDirectories(directory);
                }
                catch (Exception)
                {
                    //== 읽을 수 없는 폴더(권한, 깨진 링크)는 건너뜁니다.
                    continue;
                }

                for (int i = 0; i < files.Length; i++)
                {
                    string path = files[i];
                    if (skip.Count > 0 && IsExcluded(SafeFullPath(path), skip))
                    {
                        continue;
                    }

                    if (CheckFile(path, ref buffer))
                    {
                        return path;
                    }
                }

                for (int i = directories.Length - 1; i >= 0; i--)
                {
                    if (skip.Count == 0 || !IsExcluded(SafeFullPath(directories[i]), skip))
                    {
                        pending.Push(directories[i]);
                    }
                }
            }

            return null;
        }

        /// <summary>RSA 개인키 XML, PEM 개인키, 머리글 없는 개인키 Base64 인지.</summary>
        public static bool LooksLikePrivateKey(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
            return LooksLikePrivateKey(bytes, bytes.Length);
        }

        /// <summary>
        /// 바이트 앞부분(count 바이트)에서 개인키 표식을 찾습니다. UTF-16 BOM 이 있으면 글자로 풀어 봅니다. 바이너리 DER 개인키 머리도 봅니다.
        /// 소스 코드(.cs)도 같은 규칙입니다: RSA XML 은 &lt;RSAKeyValue&gt;·&lt;D&gt;·&lt;P&gt; 가 모두 있을 때 잡습니다(문자열 상수에 넣은 키). 셋이 함께 있는 문서 주석은 드뭅니다.
        /// </summary>
        public static bool LooksLikePrivateKey(byte[] data, int count)
        {
            if (data == null || count <= 0)
            {
                return false;
            }

            if (LooksLikeDerPrivateKey(data, count))
            {
                return true;
            }

            if (count >= 2 && ((data[0] == 0xFF && data[1] == 0xFE) || (data[0] == 0xFE && data[1] == 0xFF)))
            {
                System.Text.Encoding encoding = data[0] == 0xFF ? System.Text.Encoding.Unicode : System.Text.Encoding.BigEndianUnicode;
                byte[] narrow = System.Text.Encoding.UTF8.GetBytes(encoding.GetString(data, 2, (count - 2) & ~1));
                data = narrow;
                count = narrow.Length;
            }

            if (IndexOf(data, count, XmlRoot) >= 0 && IndexOf(data, count, XmlPrivateExponent) >= 0 && IndexOf(data, count, XmlPrime) >= 0)
            {
                return true;
            }

            if (IndexOf(data, count, PemPrivate) >= 0)
            {
                return true;
            }

            for (int i = 0; i < Base64Markers.Length; i++)
            {
                int index = IndexOf(data, count, Base64Markers[i]);

                //== 우연한 일치를 줄이려고 표식 앞뒤가 Base64 글자로 이어진(긴 Base64 덩어리 안) 경우만 봅니다.
                if (index >= 4 && IsBase64Run(data, count, index - 4, Base64Markers[i].Length + 24))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 바이너리 DER 개인키의 머리인지: SEQUENCE 안에 PKCS#1 RSAPrivateKey(version 0 + INTEGER), PKCS#8 PrivateKeyInfo(version 0 + AlgorithmIdentifier SEQUENCE),
        /// SEC1 ECPrivateKey(version 1 + OCTET STRING), PKCS#12(version 3 + SEQUENCE). 공개키(SPKI)는 SEQUENCE 다음이 바로 SEQUENCE 라 걸리지 않습니다.
        /// </summary>
        public static bool LooksLikeDerPrivateKey(byte[] data, int count)
        {
            if (data == null || count < 8 || data[0] != 0x30)
            {
                return false;
            }

            //== 바깥 SEQUENCE 의 길이 바이트 수(짧은 형식 1, 긴 형식 0x81~0x84).
            int offset;
            byte length = data[1];
            if (length < 0x80)
            {
                offset = 2;
            }
            else if (length >= 0x81 && length <= 0x84)
            {
                offset = 2 + (length - 0x80);
            }
            else
            {
                return false;
            }

            if (offset + 4 > count || data[offset] != 0x02 || data[offset + 1] != 0x01)
            {
                return false;
            }

            byte version = data[offset + 2];
            byte next = data[offset + 3];
            switch (version)
            {
                case 0x00:
                    //== PKCS#1(다음이 modulus INTEGER) 또는 PKCS#8(다음이 AlgorithmIdentifier SEQUENCE).
                    return next == 0x02 || next == 0x30;
                case 0x01:
                    //== SEC1 EC 개인키(다음이 privateKey OCTET STRING).
                    return next == 0x04;
                case 0x03:
                    //== PKCS#12(.p12/.pfx, 다음이 authSafe ContentInfo SEQUENCE). 인증서만 든 파일도 있지만 대개 개인키를 담습니다.
                    return next == 0x30;
                default:
                    return false;
            }
        }

        #endregion

        #region Private Helpers

        //== 파일 하나를 봅니다. 개인키로 보이면 true. 결과는 (경로·크기·수정 시각) 캐시에 둡니다.
        private static bool CheckFile(string path, ref byte[] buffer)
        {
            string name = Path.GetFileName(path);
            if (name.EndsWith(PatchSigner.PrivateKeySuffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension == ".meta")
            {
                return false;
            }

            bool scanned = Array.IndexOf(ScannedExtensions, extension) >= 0;
            try
            {
                FileInfo info = new FileInfo(path);
                if (Cache.TryGetValue(path, out CacheEntry cached) && cached.Length == info.Length && cached.WriteTime == info.LastWriteTimeUtc)
                {
                    return cached.Suspicious;
                }

                int limit = scanned ? (int)Math.Min(info.Length, MaxScanBytes) : (int)Math.Min(info.Length, HeaderBytes);
                if (buffer == null || buffer.Length < limit)
                {
                    buffer = new byte[Math.Max(limit, 64 * 1024)];
                }

                int read;
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    read = ReadUpTo(stream, buffer, limit);
                }

                bool suspicious = scanned ? LooksLikePrivateKey(buffer, read) : LooksLikeDerPrivateKey(buffer, read);
                Cache[path] = new CacheEntry { Length = info.Length, WriteTime = info.LastWriteTimeUtc, Suspicious = suspicious };
                return suspicious;
            }
            catch (Exception)
            {
                //== 읽을 수 없는 파일은 건너뜁니다.
                return false;
            }
        }

        private static List<string> NormalizeExcluded(IList<string> excluded)
        {
            List<string> result = new List<string>();
            for (int i = 0; excluded != null && i < excluded.Count; i++)
            {
                if (!string.IsNullOrEmpty(excluded[i]))
                {
                    result.Add(SafeFullPath(excluded[i]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }

            return result;
        }

        //== 경로 비교 방식. Windows·macOS 는 기본 파일 시스템이 대소문자를 가리지 않아 OrdinalIgnoreCase, 그 밖(Linux)은 Ordinal.
        private static StringComparison PathComparison
        {
            get
            {
                PlatformID platform = Environment.OSVersion.Platform;
                bool ignoreCase = platform == PlatformID.Win32NT || platform == PlatformID.MacOSX
                                  || (platform == PlatformID.Unix && Directory.Exists("/System/Library/CoreServices"));
                return ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            }
        }

        //== 제외 경로와 같거나 그 아래인지(폴더·파일 모두). Windows·macOS 는 대소문자를 가리지 않습니다.
        private static bool IsExcluded(string fullPath, List<string> excluded)
        {
            for (int i = 0; i < excluded.Count; i++)
            {
                string root = excluded[i];
                if (string.Equals(fullPath, root, PathComparison)
                    || (fullPath.StartsWith(root, PathComparison) && fullPath.Length > root.Length
                        && (fullPath[root.Length] == Path.DirectorySeparatorChar || fullPath[root.Length] == Path.AltDirectorySeparatorChar)))
                {
                    return true;
                }
            }

            return false;
        }

        private static string SafeFullPath(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception)
            {
                return path;
            }
        }

        private static int ReadUpTo(Stream stream, byte[] buffer, int limit)
        {
            int total = 0;
            while (total < limit)
            {
                int read = stream.Read(buffer, total, limit - total);
                if (read <= 0)
                {
                    break;
                }

                total += read;
            }

            return total;
        }

        private static int IndexOf(byte[] data, int count, string ascii)
        {
            int last = count - ascii.Length;
            for (int i = 0; i <= last; i++)
            {
                int k = 0;
                while (k < ascii.Length && data[i + k] == (byte)ascii[k])
                {
                    k++;
                }

                if (k == ascii.Length)
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool IsBase64Run(byte[] data, int count, int start, int length)
        {
            if (start + length > count)
            {
                return false;
            }

            for (int i = start; i < start + length; i++)
            {
                byte c = data[i];
                bool base64 = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '+' || c == '/';
                if (!base64)
                {
                    return false;
                }
            }

            return true;
        }

        #endregion
    }
}
