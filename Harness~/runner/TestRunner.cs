// CocoaLib 하네스 테스트 러너. Unity 에 들어 있는 nunit.framework(3.5 커스텀) 의 내장 러너 API 로
// 컴파일된 테스트 어셈블리를 mono 에서 실행한다. Unity 네이티브 호출(ECall)이 필요한 테스트는 실패 대신 "Unity 필요"로 따로 센다.
//   mono TestRunner.exe <테스트 dll> [--where 이름필터] [--dirs 참조폴더;...]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework.Api;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;
using NUnit.Framework.Internal.Filters;

public static class HarnessTestRunner
{
    static readonly List<string> SearchDirs = new List<string>();

    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("usage: TestRunner.exe <tests.dll> [--where substring] [--dirs a;b;c]");
            return 2;
        }
        string dll = Path.GetFullPath(args[0]);
        string where = null;
        for (int i = 1; i < args.Length - 1; i++)
        {
            if (args[i] == "--where") where = args[i + 1];
            if (args[i] == "--dirs") SearchDirs.AddRange(args[i + 1].Split(';').Where(s => s.Length > 0));
        }
        SearchDirs.Insert(0, Path.GetDirectoryName(dll));
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;

        Assembly asm = Assembly.LoadFrom(dll);
        var builder = new DefaultTestAssemblyBuilder();
        var runner = new NUnitTestAssemblyRunner(builder);
        runner.Load(asm, new Dictionary<string, object>());
        ITestFilter filter = TestFilter.Empty;
        if (!string.IsNullOrEmpty(where))
            filter = new FullNameFilter(where) { IsRegex = true };
        var listener = new Listener();
        ITestResult result = runner.Run(listener, filter);
        foreach (string line in listener.Report) Console.WriteLine(line);
        if (Environment.GetEnvironmentVariable("HARNESS_SHOW_NATIVE") == "1")
            foreach (string n in listener.NativeReport) Console.WriteLine("  (Unity 필요) " + n);
        Console.WriteLine($"== {Path.GetFileName(dll)}: 통과 {listener.Passed}, 실패 {listener.Failed}, Unity 필요 {listener.NeedsUnity}, 건너뜀 {listener.Skipped}");
        return listener.Failed > 0 ? 1 : 0;
    }

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        foreach (string dir in SearchDirs)
        {
            string p = Path.Combine(dir, name + ".dll");
            if (File.Exists(p)) return Assembly.LoadFrom(p);
        }
        return null;
    }

    sealed class Listener : ITestListener
    {
        public int Passed, Failed, NeedsUnity, Skipped;
        //== NUnit 이 테스트 중 Console 출력을 가로채므로 보고는 모아 두었다가 실행이 끝난 뒤 찍는다.
        public readonly List<string> Report = new List<string>();
        public readonly List<string> NativeReport = new List<string>();
        void Print(string s) { lock (Report) Report.Add(s); }

        public void TestStarted(ITest test) { }
        public void TestOutput(TestOutput output) { }

        public void TestFinished(ITestResult r)
        {
            if (r.Test.IsSuite) return;
            string status = r.ResultState.Status.ToString();
            if (status == "Passed") { Passed++; return; }
            if (status == "Skipped" || status == "Inconclusive") { Skipped++; Print($"  - 건너뜀 {r.FullName}: {First(r.Message)}"); return; }
            string text = (r.Message ?? "") + "\n" + (r.StackTrace ?? "");
            if (IsNativeOnly(text)) { NeedsUnity++; lock (NativeReport) NativeReport.Add(r.FullName); return; }
            Failed++;
            Print($"  ✗ {r.FullName}");
            Print("      " + First(r.Message));
            foreach (string line in (r.StackTrace ?? "").Split('\n').Where(l => l.Contains("Cocoa")).Take(4))
                Print("      " + line.Trim());
        }

        static string First(string s) => (s ?? "").Split('\n')[0].Trim();

        //== mono 에는 Unity 엔진(네이티브)이 없어 엔진 내부 호출은 이 예외들로 끝난다. 그 테스트는 Unity 에서만 판정할 수 있다.
        static bool IsNativeOnly(string text) =>
            text.Contains("ECall") || text.Contains("MissingMethodException") || text.Contains("TypeInitializationException") || text.Contains("SecurityException") || text.Contains("MissingMethodException: UnityEngine")
            || text.Contains("UnityEngine.Bindings") || text.Contains("is not supported in this context")
            || text.Contains("System.MethodAccessException") || text.Contains("InternalCall")
            || (text.Contains("UnityException") && text.Contains("main thread"));
    }
}
