using System;
using System.IO;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 패치 캐시 경로와 매니페스트·서명 묶음 파일 형식입니다.
    /// </summary>
    /// <remarks>
    /// 캐시 파일 쓰기·읽기는 <see cref="AtomicFile"/>(임시 파일 + 디스크 내림 + File.Replace, 읽을 때 남은 임시 파일 복구), 무거운 해시는 <see cref="BackgroundWork"/> 를 씁니다.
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

        /// <summary>쓰는 동안의 임시 파일 접미사(<see cref="AtomicFile.TempSuffix"/>). 항목 id 로 쓸 수 없습니다.</summary>
        public const string TempSuffix = AtomicFile.TempSuffix;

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

        /// <summary>
        /// 매니페스트 원본과 서명을 한 파일로 묶습니다(머리 "CPK1" + 서명 길이(4 바이트, 리틀 엔디언) + 서명 + 매니페스트).
        /// 둘을 따로 쓰면 그 사이에 앱이 꺼졌을 때 새 매니페스트와 옛 서명이 짝지어 남아 서명 확인이 실패하므로, 한 파일을 <see cref="AtomicFile.TryWriteAllBytes"/> 로 한 번에 바꿉니다.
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
