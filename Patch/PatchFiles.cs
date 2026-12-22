using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 패치 캐시 경로와 끊김에 안전한 파일 쓰기 도우미입니다.
    /// </summary>
    /// <remarks>
    /// 쓰기는 "임시 파일에 끝까지 쓰고 디스크까지 내림 → 원래 파일과 원자적으로 바꿈(File.Replace)" 순서입니다. 원래 파일이 없으면 이름 바꾸기(File.Move)입니다.
    /// 지우고 나서 옮기는 방식과 달리 원래 파일이 사라지는 순간이 없어, 읽기는 임시 파일(.tmp)을 보지 않습니다. 쓰다 만 임시 파일은 다음 쓰기가 덮어씁니다.
    /// File.Replace 는 같은 볼륨 안의 rename 으로 동작합니다(Windows 는 ReplaceFile, Unix 는 rename. Android·iOS 의 Unity Mono/IL2CPP 구현에서 같은지 확인 필요 — 실패하면 지우고 옮기는 방식으로 물러섭니다).
    /// </remarks>
    public static class PatchFiles
    {
        #region Constants

        /// <summary>persistentDataPath 아래 캐시 폴더 이름.</summary>
        public const string RootFolderName = "cocoalib-patch";

        /// <summary>
        /// 서명 바이트 상한(4KB, RSA-3072 서명은 384 바이트). 받기 상한(PatchClientOptions.MaxSignatureBytes 기본값)과 캐시 묶음 파일(Pack/TryUnpack)이 같은 값을 씁니다.
        /// </summary>
        public const int MaxSignatureBytes = 4 * 1024;

        /// <summary>쓰는 동안의 임시 파일 접미사. 항목 id 로 쓸 수 없습니다.</summary>
        public const string TempSuffix = ".tmp";

        #endregion

        #region Static Fields

        private static string _rootOverride;

        //== persistentDataPath 는 메인 스레드에서만 읽을 수 있어, 처음 메인 스레드에서 읽은 값을 둡니다(다른 스레드에서 처음 읽으면 예외가 나고 저장하지 않음).
        private static string _defaultRoot;

        //== 매니페스트+서명 묶음 파일의 머리(4 바이트).
        private static readonly byte[] PackMagic = { (byte)'C', (byte)'P', (byte)'K', (byte)'1' };

        #endregion

        #region Properties

        /// <summary>
        /// 패치 캐시 루트(persistentDataPath/cocoalib-patch). 메인 스레드에서 처음 읽어야 합니다(persistentDataPath 는 메인 스레드 전용).
        /// 한 번 읽은 값은 저장해 두므로, 그 뒤로는 다른 스레드(해시 계산 등)에서 읽어도 됩니다.
        /// </summary>
        public static string DefaultRoot
        {
            get
            {
                if (_rootOverride != null)
                {
                    return _rootOverride;
                }

                if (_defaultRoot == null)
                {
                    _defaultRoot = Path.Combine(Application.persistentDataPath, RootFolderName);
                }

                return _defaultRoot;
            }
        }

        #endregion

        #region Public API

        /// <summary>파일을 끊김에 안전하게 씁니다. 실패하면 false.</summary>
        public static bool WriteAtomic(string path, byte[] data)
        {
            string temp = path + TempSuffix;
            try
            {
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                using (FileStream stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(data, 0, data.Length);

                    //== 바꾼 뒤 꺼져도 내용이 남도록 디스크까지 내립니다.
                    stream.Flush(true);
                }

                if (!File.Exists(path))
                {
                    File.Move(temp, path);
                    return true;
                }

                try
                {
                    File.Replace(temp, path, null);
                }
                catch (PlatformNotSupportedException)
                {
                    File.Delete(path);
                    File.Move(temp, path);
                }

                return true;
            }
            catch (Exception)
            {
                TryDelete(temp);
                return false;
            }
        }

        /// <summary>
        /// 파일을 읽습니다. 없거나 읽을 수 없으면 null. 원본이 없고 임시 파일만 있으면(지우고 옮기는 대체 경로에서 중간에 꺼짐) 임시 파일을 원본으로 옮겨 복구합니다.
        /// 덜 쓰인 임시 파일이 올라와도 읽는 쪽이 서명·해시·JSON 검사로 거부하므로 안전합니다.
        /// </summary>
        public static byte[] ReadOrNull(string path)
        {
            try
            {
                if (!File.Exists(path) && File.Exists(path + TempSuffix))
                {
                    File.Move(path + TempSuffix, path);
                }

                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 매니페스트 원본과 서명을 한 파일로 묶습니다(머리 "CPK1" + 서명 길이(4 바이트, 리틀 엔디언) + 서명 + 매니페스트).
        /// 둘을 따로 쓰면 그 사이에 앱이 꺼졌을 때 새 매니페스트와 옛 서명이 짝지어 남아 서명 확인이 실패하므로, 한 파일을 <see cref="WriteAtomic"/> 로 한 번에 바꿉니다.
        /// </summary>
        public static byte[] Pack(byte[] manifest, byte[] signature)
        {
            if (manifest == null || signature == null)
            {
                throw new ArgumentNullException(manifest == null ? nameof(manifest) : nameof(signature));
            }

            if (signature.Length > MaxSignatureBytes)
            {
                throw new ArgumentException($"서명이 {MaxSignatureBytes} 바이트를 넘습니다.", nameof(signature));
            }

            byte[] packed = new byte[PackMagic.Length + 4 + signature.Length + manifest.Length];
            Buffer.BlockCopy(PackMagic, 0, packed, 0, PackMagic.Length);
            int length = signature.Length;
            packed[4] = (byte)length;
            packed[5] = (byte)(length >> 8);
            packed[6] = (byte)(length >> 16);
            packed[7] = (byte)(length >> 24);
            Buffer.BlockCopy(signature, 0, packed, 8, signature.Length);
            Buffer.BlockCopy(manifest, 0, packed, 8 + signature.Length, manifest.Length);
            return packed;
        }

        /// <summary>묶음 파일을 매니페스트와 서명으로 풉니다. 형식이 틀리면 false.</summary>
        public static bool TryUnpack(byte[] packed, out byte[] manifest, out byte[] signature)
        {
            manifest = null;
            signature = null;
            if (packed == null || packed.Length < 8)
            {
                return false;
            }

            for (int i = 0; i < PackMagic.Length; i++)
            {
                if (packed[i] != PackMagic[i])
                {
                    return false;
                }
            }

            int length = packed[4] | (packed[5] << 8) | (packed[6] << 16) | (packed[7] << 24);
            if (length <= 0 || length > MaxSignatureBytes || 8 + length >= packed.Length)
            {
                return false;
            }

            signature = new byte[length];
            manifest = new byte[packed.Length - 8 - length];
            Buffer.BlockCopy(packed, 8, signature, 0, length);
            Buffer.BlockCopy(packed, 8 + length, manifest, 0, manifest.Length);
            return true;
        }

        /// <summary>
        /// 무거운 계산(큰 파일 해시)을 스레드 풀에서 돌립니다. WebGL 은 스레드가 없어 Task.Run 이 메인 스레드를 막거나 실패하므로 그 자리에서 계산합니다.
        /// </summary>
        public static Task<T> RunBackground<T>(Func<T> work)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return Task.FromResult(work());
#else
            return Task.Run(work);
#endif
        }

        /// <summary>예외 없이 파일을 지웁니다.</summary>
        public static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                //== 지우지 못한 파일은 다음 정리에서 다시 시도합니다.
            }
        }

        /// <summary>예외 없이 폴더를 통째로 지웁니다.</summary>
        public static bool TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion

        #region Internal API

        //== 테스트가 persistentDataPath 대신 임시 폴더를 쓰게 합니다.
        internal static void OverrideRootForTests(string root)
        {
            _rootOverride = root;
        }

        #endregion
    }
}
