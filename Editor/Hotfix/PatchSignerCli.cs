using System;
using UnityEditor;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// Unity batchmode 에서 부르는 서명 CLI 입니다. 출시용 키(dev- 가 아닌 키)는 이 경로로만 씁니다(오프라인 PC 나 CI).
    /// </summary>
    /// <remarks>
    /// <code>
    /// # 키 만들기(개인키는 ~/.cocoalib/keys 또는 -keyDir 에, 공개키 JSON 은 같은 폴더)
    /// Unity -batchmode -quit -projectPath . -executeMethod Cocoa.Lib.Editor.Hotfix.PatchSignerCli.GenerateKey -keyId live-2027
    ///
    /// # 게시 명세(publish.json)로 서명·게시(개인키는 -keyDir 또는 환경변수 COCOALIB_PATCH_KEY / COCOALIB_PATCH_KEY_ID)
    /// Unity -batchmode -quit -projectPath . -executeMethod Cocoa.Lib.Editor.Hotfix.PatchSignerCli.Publish -spec patch/publish.json -out build/cdn/live -keyId live-2027
    /// </code>
    /// 성공하면 종료 코드 0, 실패하면 1 로 끝냅니다. -quit 과 함께 쓰면 Unity 가 메서드가 끝난 뒤 닫히고, 실패는 EditorApplication.Exit(1) 로 알립니다.
    /// </remarks>
    public static class PatchSignerCli
    {
        #region Public API

        public static void GenerateKey()
        {
            Run(() =>
            {
                string keyId = Require("-keyId");
                string directory = Optional("-keyDir") ?? PatchSigner.DefaultKeyDirectory;
                PatchSigner.KeyPair pair = PatchSigner.GenerateKey(keyId);
                PatchSigner.SaveKey(pair, directory);
                Console.WriteLine($"[Hotfix] 키 '{keyId}' 를 만들었습니다: {directory}");
                Console.WriteLine(UnityEngine.JsonUtility.ToJson(pair.PublicKey, true));
            });
        }

        public static void Publish()
        {
            Run(() =>
            {
                string spec = Require("-spec");
                string output = Require("-out");
                string keyId = Optional("-keyId") ?? Environment.GetEnvironmentVariable(PatchSigner.KeyIdEnvironmentVariable);
                if (string.IsNullOrEmpty(keyId))
                {
                    throw new ArgumentException("-keyId 또는 환경변수 " + PatchSigner.KeyIdEnvironmentVariable + " 가 필요합니다.");
                }

                if (!PatchSigner.TryLoadPrivateKey(keyId, Optional("-keyDir"), out string privateKey, out string source))
                {
                    throw new ArgumentException($"키 '{keyId}' 의 개인키를 찾지 못했습니다.");
                }

                Cocoa.Lib.Patch.PatchManifest manifest = PatchSigner.PublishSpecToFolder(spec, output, keyId, privateKey, DateTime.UtcNow);
                Console.WriteLine($"[Hotfix] sequence {manifest.sequence}, 항목 {manifest.entries.Count} 개를 {output} 에 게시했습니다(키 {keyId}, {source}).");
            });
        }

        #endregion

        #region Private Helpers

        private static void Run(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("[Hotfix] 실패: " + e.Message);
                EditorApplication.Exit(1);
            }
        }

        private static string Require(string name)
        {
            return Optional(name) ?? throw new ArgumentException(name + " 인자가 필요합니다.");
        }

        private static string Optional(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }

            return null;
        }

        #endregion
    }
}
