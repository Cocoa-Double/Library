using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Compilation;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 패치 소스(.cs)를 Unity 에 들어 있는 Roslyn 컴파일러로 DLL 로 만듭니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// UnityEditor.Compilation.AssemblyBuilder 는 Unity 6 에서 쓰지 않기를 권하는(Obsolete 경고) API 이고, 결과를 Unity 의 컴파일 파이프라인 안에서 만들기 때문에 쓰지 않습니다(확인 필요: 6.0~6.3 의 정확한 상태).
    /// 대신 에디터가 스크립트를 컴파일할 때 쓰는 것과 같은 Roslyn(Data/DotNetSdkRoslyn/csc.dll)을 Unity 에 들어 있는 .NET 런타임(Data/NetCoreRuntime/dotnet)으로 직접 실행합니다.
    /// 외부 프로세스라 에디터 도메인 리로드가 일어나지 않고, 컴파일 오류는 결과 로그로 돌려줍니다. 두 경로는 Unity 6 의 에디터 설치 구조 기준이며 버전에 따라 확인 필요입니다.
    /// </para>
    /// <para>
    /// 참조는 대상 어셈블리를 컴파일할 때와 같은 목록(CompilationPipeline 의 compiledAssemblyReferences 와 다른 어셈블리의 출력)을 쓰되, 기준 빌드에 보관한 DLL 과 publicize 한 DLL 로 바꿔 넣습니다.
    /// 정의 기호도 대상 어셈블리의 것을 쓰고(플레이어 기준 빌드면 플레이어 기호), DEVELOPMENT_BUILD 는 기준 빌드의 development 여부에 맞춥니다.
    /// 시스템 참조는 CompilationPipeline.GetSystemAssemblyDirectories(프로젝트의 API 호환 수준)의 DLL 을 더합니다.
    /// </para>
    /// </remarks>
    public static class HotfixPatchCompiler
    {
        #region Constants

        private const int TimeoutMilliseconds = 180000;

        #endregion

        #region Public API

        public static string RoslynPath
        {
            get { return Path.Combine(EditorApplication.applicationContentsPath, "DotNetSdkRoslyn", "csc.dll"); }
        }

        public static string DotnetPath
        {
            get
            {
                string name = Environment.OSVersion.Platform == PlatformID.Win32NT ? "dotnet.exe" : "dotnet";
                return Path.Combine(EditorApplication.applicationContentsPath, "NetCoreRuntime", name);
            }
        }

        /// <summary>컴파일합니다. 성공하면 true, 출력은 log.</summary>
        public static bool Compile(IList<string> sources, IList<string> references, IEnumerable<string> defines, string outputDll, out string log)
        {
            if (!File.Exists(RoslynPath) || !File.Exists(DotnetPath))
            {
                log = $"Unity 의 Roslyn 을 찾지 못했습니다: {RoslynPath}, {DotnetPath}";
                return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(outputDll));
            StringBuilder rsp = new StringBuilder();
            rsp.AppendLine("-nologo").AppendLine("-utf8output").AppendLine("-target:library").AppendLine("-nostdlib+").AppendLine("-noconfig").AppendLine("-langversion:9.0")
                .AppendLine("-deterministic").AppendLine("-optimize+").AppendLine("-debug:portable").AppendLine("-nowarn:1701,1702")
                .AppendLine("-out:" + Quote(outputDll)).AppendLine("-pdb:" + Quote(Path.ChangeExtension(outputDll, ".pdb")));

            List<string> defineList = new List<string>(defines ?? new string[0]);
            if (defineList.Count > 0)
            {
                rsp.AppendLine("-define:" + string.Join(";", defineList));
            }

            for (int i = 0; i < references.Count; i++)
            {
                rsp.AppendLine("-reference:" + Quote(references[i]));
            }

            for (int i = 0; i < sources.Count; i++)
            {
                rsp.AppendLine(Quote(sources[i]));
            }

            string rspPath = Path.ChangeExtension(outputDll, ".rsp");
            File.WriteAllText(rspPath, rsp.ToString(), AtomicFile.Utf8NoBom);

            ProcessStartInfo info = new ProcessStartInfo(DotnetPath, Quote(RoslynPath) + " @" + Quote(rspPath))
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            //== 표준 출력·오류를 비동기로 읽습니다. ReadToEnd 를 차례로 부르면 한쪽 버퍼가 차서 컴파일러가 멈추거나, 시간 제한이 읽기가 끝난 뒤에야 걸립니다.
            StringBuilder output = new StringBuilder();
            using (Process process = new Process { StartInfo = info })
            {
                process.OutputDataReceived += (sender, e) => Append(output, e.Data);
                process.ErrorDataReceived += (sender, e) => Append(output, e.Data);
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(TimeoutMilliseconds))
                {
                    try
                    {
                        process.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                        //== 그사이 끝났습니다.
                    }

                    log = "컴파일 시간 초과(" + (TimeoutMilliseconds / 1000) + "초)\n" + Snapshot(output);
                    return false;
                }

                //== 시간 제한 있는 WaitForExit 는 비동기 읽기가 끝나기를 기다리지 않으므로 한 번 더 기다립니다.
                process.WaitForExit();
                log = Snapshot(output);
                return process.ExitCode == 0 && File.Exists(outputDll);
            }
        }

        /// <summary>
        /// 컴파일 참조 목록을 만듭니다. 대상 어셈블리 종류(플레이어/에디터)의 모든 컴파일 참조와 어셈블리 출력을 모으고, 이름이 같은 것은 overrides 의 경로로 바꿉니다.
        /// </summary>
        /// <param name="development">기준 빌드가 development 빌드였는지(DEVELOPMENT_BUILD 정의를 맞춤). null 이면 지금 설정 그대로.</param>
        /// <param name="apiCompatibility">기준 빌드의 API 호환 수준 이름(hotfix-map 의 apiCompatibility). 비우면 지금 프로젝트 설정.</param>
        public static List<string> CollectReferences(AssembliesType type, IDictionary<string, string> overrides, bool? development, string apiCompatibility, out HashSet<string> defines)
        {
            Dictionary<string, string> byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            defines = new HashSet<string>(StringComparer.Ordinal);
            UnityEditor.Compilation.Assembly[] assemblies = CompilationPipeline.GetAssemblies(type);
            for (int i = 0; i < assemblies.Length; i++)
            {
                UnityEditor.Compilation.Assembly assembly = assemblies[i];
                Add(byName, assembly.outputPath);
                for (int k = 0; k < assembly.compiledAssemblyReferences.Length; k++)
                {
                    Add(byName, assembly.compiledAssemblyReferences[k]);
                }

                for (int k = 0; k < assembly.defines.Length; k++)
                {
                    defines.Add(assembly.defines[k]);
                }
            }

            if (overrides != null)
            {
                foreach (KeyValuePair<string, string> pair in overrides)
                {
                    byName[pair.Key] = pair.Value;
                }
            }

            if (development.HasValue)
            {
                if (development.Value)
                {
                    defines.Add("DEVELOPMENT_BUILD");
                }
                else
                {
                    defines.Remove("DEVELOPMENT_BUILD");
                }
            }

            //== 프로젝트의 API 호환 수준에 맞는 시스템 어셈블리(netstandard, 호환 shim 등)를 더합니다. 이름이 겹치면 위에서 모은 것을 씁니다.
            try
            {
                string[] directories = SystemDirectories(apiCompatibility);
                for (int i = 0; directories != null && i < directories.Length; i++)
                {
                    if (!Directory.Exists(directories[i]))
                    {
                        continue;
                    }

                    foreach (string dll in Directory.GetFiles(directories[i], "*.dll"))
                    {
                        string name = Path.GetFileNameWithoutExtension(dll);
                        if (!byName.ContainsKey(name))
                        {
                            byName[name] = dll;
                        }
                    }
                }
            }
            catch (Exception)
            {
                //== 이 에디터에서 다룰 수 없는 빌드 대상입니다. 아래의 netstandard 기본값으로 갑니다.
            }

            //== -nostdlib+ 로 컴파일하므로 코어 라이브러리가 목록에 있어야 합니다. compiledAssemblyReferences 에 빠져 있으면 Unity 에 들어 있는 .NET Standard 2.1 참조를 더합니다
            //== (API 호환 수준이 .NET Framework 인 프로젝트는 확인 필요).
            if (!byName.ContainsKey("netstandard") && !byName.ContainsKey("mscorlib"))
            {
                string netstandard = Path.Combine(EditorApplication.applicationContentsPath, "NetStandard", "ref", "2.1.0", "netstandard.dll");
                if (File.Exists(netstandard))
                {
                    byName["netstandard"] = netstandard;
                }
            }

            List<string> result = new List<string>();
            foreach (KeyValuePair<string, string> pair in byName)
            {
                if (File.Exists(pair.Value))
                {
                    result.Add(Path.GetFullPath(pair.Value));
                }
            }

            return result;
        }

        #endregion

        #region Private Helpers

        /// <summary>API 호환 수준(이름, 비우면 지금 설정)의 시스템 어셈블리 폴더.</summary>
        public static string[] SystemDirectories(string apiCompatibility)
        {
            ApiCompatibilityLevel level;
            if (string.IsNullOrEmpty(apiCompatibility) || !Enum.TryParse(apiCompatibility, out level))
            {
                NamedBuildTarget target = NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget));
                level = PlayerSettings.GetApiCompatibilityLevel(target);
            }

            return CompilationPipeline.GetSystemAssemblyDirectories(level) ?? new string[0];
        }

        /// <summary>패치의 호출 대상을 찾는 데 쓸 폴더: Unity 엔진 관리 DLL, NetStandard 참조, 시스템 폴더, 이 프로젝트의 스크립트 어셈블리.</summary>
        public static List<string> ResolverDirectories(string apiCompatibility)
        {
            List<string> result = new List<string>();
            string contents = EditorApplication.applicationContentsPath;
            string[] candidates =
            {
                Path.Combine(contents, "Managed"), Path.Combine(contents, "Managed", "UnityEngine"),
                Path.Combine(contents, "NetStandard", "ref", "2.1.0"), Path.Combine(contents, "NetStandard", "compat", "2.1.0", "shims", "netfx"),
                Path.GetFullPath("Library/ScriptAssemblies")
            };
            result.AddRange(candidates);
            try
            {
                result.AddRange(SystemDirectories(apiCompatibility));
            }
            catch (Exception)
            {
                //== 이 에디터에서 다룰 수 없는 빌드 대상입니다.
            }

            return result.FindAll(Directory.Exists);
        }

        private static void Append(StringBuilder output, string line)
        {
            if (line == null)
            {
                return;
            }

            lock (output)
            {
                output.Append(line).Append('\n');
            }
        }

        private static string Snapshot(StringBuilder output)
        {
            lock (output)
            {
                return output.ToString();
            }
        }

        private static void Add(Dictionary<string, string> byName, string path)
        {
            if (!string.IsNullOrEmpty(path))
            {
                byName[Path.GetFileNameWithoutExtension(path)] = path;
            }
        }

        private static string Quote(string path)
        {
            return "\"" + path + "\"";
        }

        #endregion
    }
}
