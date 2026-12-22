using System;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.Patch;

namespace Cocoa.Lib.Samples.Patch
{
    /// <summary>
    /// 샘플의 ServerData/publish.json 을 개발용 키(dev-sample)로 서명해 프로젝트 루트의 PatchServer/live 에 게시하는 메뉴입니다.
    /// </summary>
    /// <remarks>
    /// 키가 없으면 ~/.cocoalib/keys 에 만들고, 공개키를 샘플 폴더의 Resources/CocoaPatchSamplePublicKey.json 에 써 PatchSampleView 가 신뢰하게 합니다.
    /// 개인키는 프로젝트 밖에만 둡니다. 샘플 전용 키라 실제 게임에 쓰지 마세요.
    /// </remarks>
    public static class PatchSamplePublisher
    {
        private const string KeyId = "dev-sample";

        [MenuItem("Cocoa/Lib/Samples/Patch/로컬 서버 폴더에 게시 (dev 키)")]
        private static void Publish()
        {
            string sampleFolder = FindSampleFolder();
            if (sampleFolder == null)
            {
                Debug.LogError("[Patch 샘플] 샘플 폴더를 찾지 못했습니다.");
                return;
            }

            string keyDirectory = PatchSigner.DefaultKeyDirectory;
            if (!PatchSigner.TryLoadPrivateKey(KeyId, keyDirectory, out string privateKey, out _))
            {
                PatchSigner.KeyPair pair = PatchSigner.GenerateKey(KeyId);
                PatchSigner.SaveKey(pair, keyDirectory);
                privateKey = pair.PrivateKeyXml;
            }

            string publicKeyPath = Path.Combine(keyDirectory, KeyId + PatchSigner.PublicKeySuffix);
            string resources = Path.Combine(sampleFolder, "Resources");
            Directory.CreateDirectory(resources);
            File.Copy(publicKeyPath, Path.Combine(resources, "CocoaPatchSamplePublicKey.json"), true);

            string output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "PatchServer", "live");
            //== 샘플(dev 키)은 appId 를 이 프로젝트의 Application.identifier 로, 처음 게시하는 폴더의 sequence 를 1 로 채웁니다. 출시 명세는 둘 다 직접 적습니다.
            string specPath = Path.Combine(sampleFolder, "ServerData", "publish.json");
            PatchSigner.PublishSpec spec = PatchSigner.ReadSpec(specPath);
            PatchSigner.ApplyDevDefaults(spec, output);
            PatchManifest manifest = PatchSigner.PublishSpecToFolder(spec, Path.GetDirectoryName(specPath), output, KeyId, privateKey, DateTime.UtcNow);
            AssetDatabase.Refresh();
            Debug.Log($"[Patch 샘플] sequence {manifest.sequence} 를 {output} 에 게시했습니다. Play 중이면 '확인·적용' 을 누르세요.");
        }

        private static string FindSampleFolder()
        {
            string[] guids = AssetDatabase.FindAssets("PatchSampleView t:MonoScript");
            if (guids.Length == 0)
            {
                return null;
            }

            string scriptPath = AssetDatabase.GUIDToAssetPath(guids[0]);
            return Path.GetFullPath(Path.GetDirectoryName(scriptPath));
        }
    }
}
