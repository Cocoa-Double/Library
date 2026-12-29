using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Patch;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 에디터 메뉴의 키 만들기와 게시입니다. 메뉴는 개발용 키(dev-)로만 서명합니다. 출시용 키는 PatchSignerCli 를 쓰세요.
    /// </summary>
    /// <remarks>
    /// 릴리스 빌드는 dev- 키 서명을 거부하므로, 개발자 PC 의 메뉴로 만든 패치가 실수로 출시 빌드에 적용되지 않습니다(Development Build 와 에디터에서만 받아들임).
    /// 개발용 키를 만들면 공개키 JSON 이 클립보드에 복사됩니다. PatchTrustStore 에셋(Resources/CocoaPatchTrustStore)에 붙여 넣으세요.
    /// </remarks>
    public static class PatchSignerMenu
    {
        #region Constants

        private const string GenerateMenu = HotfixSettings.MenuRoot + "서명 키/개발용 키 만들기 (dev-)";
        private const string PublishMenu = HotfixSettings.MenuRoot + "게시 명세로 폴더에 게시 (dev 키)";
        private const string TrustStoreMenu = HotfixSettings.MenuRoot + "서명 키/개발용 공개키를 Trust Store 에 넣기";

        #endregion

        #region Menu Items

        [MenuItem(GenerateMenu, false, 320)]
        private static void GenerateDevKey()
        {
            string user = new StringBuilder(Environment.UserName ?? "user").Replace(' ', '-').ToString();
            string keyId = PatchKeyRing.DevKeyPrefix + Sanitize(user) + "-" + DateTime.UtcNow.ToString("yyyyMMdd");
            if (PatchSigner.ListKeyIds(PatchSigner.DefaultKeyDirectory).Contains(keyId))
            {
                keyId += "-" + DateTime.UtcNow.ToString("HHmmss");
            }

            PatchSigner.KeyPair pair = PatchSigner.GenerateKey(keyId);
            PatchSigner.SaveKey(pair, PatchSigner.DefaultKeyDirectory);
            EditorGUIUtility.systemCopyBuffer = JsonUtility.ToJson(pair.PublicKey, true);
            HotfixSettings settings = HotfixSettings.instance;
            if (string.IsNullOrEmpty(settings.DevKeyId))
            {
                settings.DevKeyId = keyId;
                settings.SaveSettings();
            }

            EditorUtility.DisplayDialog("개발용 키", $"키 '{keyId}' 를 만들었습니다.\n\n개인키: {PatchSigner.DefaultKeyDirectory}\n공개키 JSON 을 클립보드에 복사했습니다.\n\n'{TrustStoreMenu}' 로 Resources/CocoaPatchTrustStore 에 넣을 수 있습니다.", "확인");
        }

        [MenuItem(TrustStoreMenu, false, 321)]
        private static void AddDevKeysToTrustStore()
        {
            const string folder = "Assets/Resources";
            string path = folder + "/" + PatchKeyRing.DefaultResourceName + ".asset";
            PatchTrustStore store = AssetDatabase.LoadAssetAtPath<PatchTrustStore>(path);
            if (store == null)
            {
                //== 에셋 데이터베이스가 폴더를 알도록(.meta 생성, 임포트) AssetDatabase 로 만듭니다.
                if (!AssetDatabase.IsValidFolder(folder))
                {
                    AssetDatabase.CreateFolder("Assets", "Resources");
                }

                store = ScriptableObject.CreateInstance<PatchTrustStore>();
                AssetDatabase.CreateAsset(store, path);
            }

            SerializedObject serialized = new SerializedObject(store);
            SerializedProperty keys = serialized.FindProperty("_keys");
            int added = 0;
            List<string> ids = PatchSigner.ListKeyIds(PatchSigner.DefaultKeyDirectory);
            for (int i = 0; i < ids.Count; i++)
            {
                if (!PatchKeyRing.IsDevKey(ids[i]) || Contains(keys, ids[i]))
                {
                    continue;
                }

                string publicPath = Path.Combine(PatchSigner.DefaultKeyDirectory, ids[i] + PatchSigner.PublicKeySuffix);
                if (!File.Exists(publicPath))
                {
                    continue;
                }

                PatchPublicKey key = JsonUtility.FromJson<PatchPublicKey>(File.ReadAllText(publicPath));
                keys.InsertArrayElementAtIndex(keys.arraySize);
                SerializedProperty element = keys.GetArrayElementAtIndex(keys.arraySize - 1);
                element.FindPropertyRelative("keyId").stringValue = key.keyId;
                element.FindPropertyRelative("modulus").stringValue = key.modulus;
                element.FindPropertyRelative("exponent").stringValue = key.exponent;
                added++;
            }

            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            EditorGUIUtility.PingObject(store);
            Debug.Log($"[Hotfix] {path} 에 개발용 공개키 {added} 개를 넣었습니다. 개발용 키는 에디터와 Development Build 에서만 받아들여집니다.");
        }

        [MenuItem(PublishMenu, false, 330)]
        private static void PublishWithDevKey()
        {
            string spec = EditorUtility.OpenFilePanel("게시 명세(publish.json)", Application.dataPath, "json");
            if (string.IsNullOrEmpty(spec))
            {
                return;
            }

            string output = EditorUtility.OpenFolderPanel("게시할 폴더(정적 서버 루트의 채널 폴더)", Path.GetDirectoryName(spec), string.Empty);
            if (string.IsNullOrEmpty(output))
            {
                return;
            }

            try
            {
                PatchManifest manifest = PublishDev(spec, output);
                Debug.Log($"[Hotfix] sequence {manifest.sequence}, 항목 {manifest.entries.Count} 개를 {output} 에 게시했습니다(키 {manifest.keyId}).");
                EditorUtility.RevealInFinder(Path.Combine(output, PatchManifest.FileName));
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog("게시 실패", e.Message, "확인");
            }
        }

        #endregion

        #region Public API

        /// <summary>개발용 키로 게시합니다. dev- 가 아닌 키는 거부합니다.</summary>
        public static PatchManifest PublishDev(string specPath, string outputFolder)
        {
            string keyId = ResolveDevKeyId();
            if (!PatchKeyRing.IsDevKey(keyId))
            {
                throw new InvalidOperationException($"에디터 메뉴는 dev- 키로만 서명합니다('{keyId}'). 출시용 키는 PatchSignerCli 로 서명하세요.");
            }

            //== 메뉴에서는 환경변수의 키를 쓰지 않습니다(CI 의 출시용 키가 섞이지 않게). 키 폴더의 dev- 키만 읽습니다.
            string path = Path.Combine(PatchSigner.DefaultKeyDirectory, keyId + PatchSigner.PrivateKeySuffix);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"개발용 키 '{keyId}' 가 없습니다. '{GenerateMenu}' 로 만드세요.", path);
            }

            //== 개발용 게시는 appId(이 프로젝트)와 새 폴더의 첫 sequence(1)를 채워 줍니다. 출시용 CLI 는 명세에 직접 적어야 합니다.
            PatchSigner.PublishSpec spec = PatchSigner.ReadSpec(specPath);
            PatchSigner.ApplyDevDefaults(spec, outputFolder);
            return PatchSigner.PublishSpecToFolder(spec, Path.GetDirectoryName(Path.GetFullPath(specPath)), outputFolder, keyId, File.ReadAllText(path), DateTime.UtcNow);
        }

        #endregion

        #region Private Helpers

        private static string ResolveDevKeyId()
        {
            string configured = HotfixSettings.instance.DevKeyId;
            if (!string.IsNullOrEmpty(configured))
            {
                return configured;
            }

            List<string> ids = PatchSigner.ListKeyIds(PatchSigner.DefaultKeyDirectory);
            for (int i = 0; i < ids.Count; i++)
            {
                if (PatchKeyRing.IsDevKey(ids[i]))
                {
                    return ids[i];
                }
            }

            throw new InvalidOperationException($"개발용 키가 없습니다. '{GenerateMenu}' 로 만드세요.");
        }

        private static bool Contains(SerializedProperty keys, string keyId)
        {
            for (int i = 0; i < keys.arraySize; i++)
            {
                if (keys.GetArrayElementAtIndex(i).FindPropertyRelative("keyId").stringValue == keyId)
                {
                    return true;
                }
            }

            return false;
        }

        private static string Sanitize(string text)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                char c = char.ToLowerInvariant(text[i]);
                builder.Append((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' ? c : '_');
            }

            return builder.Length > 0 ? builder.ToString() : "user";
        }

        #endregion
    }
}
