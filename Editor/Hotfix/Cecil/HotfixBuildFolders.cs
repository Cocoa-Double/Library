using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using Mono.Cecil;
using UnityEngine;

using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>기준 빌드에 보관한 어셈블리 목록(assemblies.json)입니다. 파일 자체는 공용 저장소(store/)에 내용 해시 이름으로 한 번만 둡니다.</summary>
    [Serializable]
    public sealed class HotfixArchiveIndex
    {
        public const string FileName = "assemblies.json";

        public List<HotfixArchiveFile> files = new List<HotfixArchiveFile>();
    }

    [Serializable]
    public sealed class HotfixArchiveFile
    {
        /// <summary>어셈블리 이름(확장자 없음).</summary>
        public string name;

        /// <summary>DLL 의 SHA-256.</summary>
        public string sha256;

        /// <summary>PDB 의 SHA-256. 보관하지 않았으면 빈 문자열.</summary>
        public string pdbSha256;

        /// <summary>주입한 어셈블리인지(아니면 주입한 어셈블리가 참조해 패치 컴파일에 필요한 것).</summary>
        public bool injected;
    }

    /// <summary>
    /// 프로젝트 설정을 주입 규칙으로 바꾸고, 기준 빌드 폴더(HotfixBuilds/{폴더 이름})를 읽고 씁니다.
    /// </summary>
    /// <remarks>
    /// <para><b>기준 빌드 폴더</b></para>
    /// <list type="bullet">
    /// <item>assemblies.json: 그 빌드에서 주입한 어셈블리와, 그것이 (간접으로라도) 참조하는 같은 폴더의 스크립트 어셈블리 목록과 내용 해시. 패치 컴파일에 필요한 것만 둡니다.</item>
    /// <item>hotfix-map.json, injection-report.txt</item>
    /// <item>patch/: 패치 빌더 결과 CocoaHotfixPatch.dll 과 게시 명세 publish.json.</item>
    /// </list>
    /// <para>
    /// DLL·PDB 는 HotfixBuilds/store/{sha256}.dll|.pdb 에 한 번만 두고 빌드끼리 나눠 씁니다(바뀌지 않은 어셈블리는 빌드마다 늘지 않음). 패치 빌더와 Suggest 는
    /// <see cref="GetAssembliesDirectory(string)"/> 로 Library/CocoaHotfix/base/{폴더 이름}/ 에 복원한 사본을 씁니다. 예전 형식(assemblies/ 폴더)도 그대로 읽습니다.
    /// </para>
    /// <para>
    /// 폴더 이름은 빌드 ID 가 어셈블리 하나면 그 ID, 여럿('+' 로 이음)이면 "b-" + 결합 ID 해시 앞 32 자입니다. HotfixBuilds/latest.txt 에 마지막 빌드 ID 를 적습니다.
    /// 출시한 빌드의 폴더와 store/ 는 버전 관리에 넣어 두세요(그 빌드용 패치를 만드는 유일한 기준입니다).
    /// </para>
    /// </remarks>
    public static class HotfixBuildFolders
    {
        #region Constants

        /// <summary>예전 형식의 어셈블리 폴더.</summary>
        public const string AssembliesFolder = "assemblies";
        public const string PublicizedFolder = "publicized";
        public const string PatchFolder = "patch";
        public const string StoreFolder = "store";
        public const string LatestFile = "latest.txt";

        #endregion

        #region Public API - Options

        public static HotfixInjectionOptions ToInjectionOptions(HotfixSettings settings)
        {
            HotfixInjectionOptions options = new HotfixInjectionOptions
            {
                Mode = settings.AutoInjectAll ? HotfixInjectionMode.AssemblyWide : HotfixInjectionMode.Explicit,
                AccessorScope = settings.AccessorScope,
                MinMethodIlBytes = Math.Max(0, settings.MinMethodIlBytes),
                GenerateOriginalCopy = settings.GenerateOriginalCopy
            };

            options.ExtraAssemblies.AddRange(settings.ExtraAssemblies ?? new List<string>());
            options.OptIn.AddRange(settings.OptIn ?? new List<string>());
            if (settings.DeniedNamePatterns != null)
            {
                options.DeniedNamePatterns = new List<string>(settings.DeniedNamePatterns);
            }

            return options;
        }

        /// <summary>지금 프로젝트의 API 호환 수준 이름(hotfix-map 에 기록).</summary>
        public static string CurrentApiCompatibility()
        {
            try
            {
                NamedBuildTarget target = NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget));
                return PlayerSettings.GetApiCompatibilityLevel(target).ToString();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        #endregion

        #region Public API - Build Folders

        public static string BuildsRoot
        {
            get { return HotfixSettings.ProjectPath(HotfixSettings.instance.BuildsFolder); }
        }

        /// <summary>복원한 기준 어셈블리를 두는 Library 아래 폴더.</summary>
        public static string BaseCacheRoot
        {
            get { return HotfixSettings.ProjectPath(Path.Combine("Library", "CocoaHotfix", "base")); }
        }

        /// <summary>빌드 ID 의 폴더 이름. 어셈블리 하나면 ID 그대로, 여럿이면 결합 ID 의 해시.</summary>
        public static string FolderName(string buildId)
        {
            return buildId.IndexOf('+') < 0 && buildId.Length <= 64 ? buildId : "b-" + HotfixIlHash.Hash(buildId).Substring(0, 32);
        }

        public static string GetBuildFolder(string buildId)
        {
            return Path.Combine(BuildsRoot, FolderName(buildId));
        }

        /// <summary>마지막 빌드 ID. 없으면 null.</summary>
        public static string ReadLatestBuildId()
        {
            string path = Path.Combine(BuildsRoot, LatestFile);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }

        /// <summary>주입한 빌드를 프로젝트 설정의 보관 폴더에 보관합니다.</summary>
        public static string Archive(HotfixMap map, string sourceDirectory, IList<HotfixInjectionResult> results, bool includePdb)
        {
            return Archive(BuildsRoot, map, sourceDirectory, results, includePdb);
        }

        /// <summary>
        /// 주입한 빌드를 보관합니다. 주입한 어셈블리와 그 참조(같은 폴더 안)만 저장소에 넣고, 빌드 폴더에 목록·map·보고서를 씁니다. 빌드 폴더 경로를 돌려줍니다.
        /// </summary>
        public static string Archive(string buildsRoot, HotfixMap map, string sourceDirectory, IList<HotfixInjectionResult> results, bool includePdb)
        {
            string folder = Path.Combine(buildsRoot, FolderName(map.buildId));
            string store = Path.Combine(buildsRoot, StoreFolder);
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(store);

            HashSet<string> injected = new HashSet<string>(StringComparer.Ordinal);
            map.assemblies.Clear();
            for (int i = 0; i < results.Count; i++)
            {
                if (!results[i].Skipped)
                {
                    injected.Add(results[i].AssemblyName);
                    map.assemblies.Add(results[i].Map);
                }
            }

            HotfixArchiveIndex index = new HotfixArchiveIndex();
            foreach (string name in CollectWithReferences(sourceDirectory, injected))
            {
                string dll = Path.Combine(sourceDirectory, name + ".dll");
                HotfixArchiveFile file = new HotfixArchiveFile { name = name, injected = injected.Contains(name), sha256 = StoreFile(store, dll, ".dll"), pdbSha256 = string.Empty };
                string pdb = Path.ChangeExtension(dll, ".pdb");
                if (includePdb && File.Exists(pdb))
                {
                    file.pdbSha256 = StoreFile(store, pdb, ".pdb");
                }

                index.files.Add(file);
            }

            if (string.IsNullOrEmpty(map.createdAt))
            {
                map.createdAt = PatchVersion.FormatUtc(DateTime.UtcNow);
            }

            WriteText(Path.Combine(folder, HotfixArchiveIndex.FileName), JsonUtility.ToJson(index, true));
            WriteText(Path.Combine(folder, HotfixMap.FileName), JsonUtility.ToJson(map, true));
            WriteText(Path.Combine(folder, HotfixInjectionReport.FileName), HotfixInjectionReport.Build(results, map.buildId, map.note));
            WriteText(Path.Combine(buildsRoot, LatestFile), map.buildId);
            return folder;
        }

        /// <summary>기준 빌드의 어셈블리 폴더. 예전 형식이면 assemblies/, 아니면 저장소에서 Library 캐시로 복원한 폴더.</summary>
        public static string GetAssembliesDirectory(string buildFolder)
        {
            return GetAssembliesDirectory(buildFolder, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(buildFolder)), StoreFolder), BaseCacheRoot);
        }

        /// <summary>
        /// 기준 빌드의 어셈블리를 cacheRoot/{폴더 이름}/ 에 복원하고 그 경로를 돌려줍니다. 이미 있는 파일은 해시가 같으면 그대로 둡니다.
        /// </summary>
        public static string GetAssembliesDirectory(string buildFolder, string storeRoot, string cacheRoot)
        {
            string legacy = Path.Combine(buildFolder, AssembliesFolder);
            string indexPath = Path.Combine(buildFolder, HotfixArchiveIndex.FileName);
            if (!File.Exists(indexPath) && Directory.Exists(legacy))
            {
                return legacy;
            }

            if (!File.Exists(indexPath))
            {
                throw new FileNotFoundException("기준 빌드의 assemblies.json 이 없습니다. 핫픽스 주입을 켠 빌드의 폴더를 고르세요.", indexPath);
            }

            HotfixArchiveIndex index = JsonUtility.FromJson<HotfixArchiveIndex>(File.ReadAllText(indexPath));
            string target = Path.Combine(cacheRoot, Path.GetFileName(Path.GetFullPath(buildFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            Directory.CreateDirectory(target);
            for (int i = 0; i < index.files.Count; i++)
            {
                HotfixArchiveFile file = index.files[i];
                Restore(storeRoot, file.sha256, ".dll", Path.Combine(target, file.name + ".dll"));
                string pdb = Path.Combine(target, file.name + ".pdb");
                if (!string.IsNullOrEmpty(file.pdbSha256))
                {
                    Restore(storeRoot, file.pdbSha256, ".pdb", pdb);
                }
                else if (File.Exists(pdb))
                {
                    File.Delete(pdb);
                }
            }

            return target;
        }

        public static HotfixMap ReadMap(string buildFolder)
        {
            string path = Path.Combine(buildFolder, HotfixMap.FileName);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("hotfix-map.json 이 없습니다. 핫픽스 주입을 켠 빌드의 폴더를 고르세요.", path);
            }

            return JsonUtility.FromJson<HotfixMap>(File.ReadAllText(path));
        }

        /// <summary>기준 빌드 폴더를 고릅니다(기본은 마지막 빌드). 취소하면 null.</summary>
        public static string PickBuildFolder(string title)
        {
            string latest = ReadLatestBuildId();
            string start = latest != null ? GetBuildFolder(latest) : BuildsRoot;
            Directory.CreateDirectory(BuildsRoot);
            string picked = EditorUtility.OpenFolderPanel(title, start, string.Empty);
            return string.IsNullOrEmpty(picked) ? null : picked;
        }

        #endregion

        #region Private Helpers

        //== 주입한 어셈블리에서 시작해 같은 폴더 안의 참조를 따라갑니다(Unity·System 어셈블리는 폴더에 없으므로 자연히 빠짐).
        private static List<string> CollectWithReferences(string directory, HashSet<string> roots)
        {
            SortedSet<string> found = new SortedSet<string>(StringComparer.Ordinal);
            Stack<string> pending = new Stack<string>(roots);
            while (pending.Count > 0)
            {
                string name = pending.Pop();
                string path = Path.Combine(directory, name + ".dll");
                if (!File.Exists(path) || !found.Add(name))
                {
                    continue;
                }

                using (ModuleDefinition module = ModuleDefinition.ReadModule(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true }))
                {
                    for (int i = 0; i < module.AssemblyReferences.Count; i++)
                    {
                        string reference = module.AssemblyReferences[i].Name;
                        if (!found.Contains(reference))
                        {
                            pending.Push(reference);
                        }
                    }
                }
            }

            return new List<string>(found);
        }

        internal static string StoreFile(string store, string source, string extension)
        {
            string sha = HashUtil.Sha256Hex(File.ReadAllBytes(source));
            string destination = Path.Combine(store, sha + extension);
            if (!File.Exists(destination))
            {
                string temp = destination + ".tmp";
                File.Copy(source, temp, true);
                File.Move(temp, destination);
            }

            return sha;
        }

        internal static void Restore(string store, string sha, string extension, string destination)
        {
            if (File.Exists(destination) && HashUtil.HexEquals(HashUtil.Sha256Hex(File.ReadAllBytes(destination)), sha))
            {
                return;
            }

            string source = Path.Combine(store, sha + extension);
            if (!File.Exists(source))
            {
                throw new FileNotFoundException("기준 빌드 저장소에 파일이 없습니다. HotfixBuilds/store 를 버전 관리에서 받았는지 확인하세요.", source);
            }

            File.Copy(source, destination, true);
        }

        private static void WriteText(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text, AtomicFile.Utf8NoBom);
        }

        #endregion
    }
}
