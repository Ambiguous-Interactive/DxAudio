namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.IO;
    using UnityEditor;
    using UnityEditor.Build.Player;
    using UnityEditor.Compilation;
    using UnityEditor.PackageManager;

    public static class ArchiveSmoke
    {
        public static void Run()
        {
            Compile(false);
            UnityEngine.Debug.Log("DxAudio archive and player script validation passed.");
        }

        public static void RunWithIntegration()
        {
            Compile(true);
            UnityEngine.Debug.Log("DxAudio integration player script validation passed.");
        }

        private static void Compile(bool expectIntegration)
        {
            const string runtimeExamples = "WallstopStudios.DxAudio.Documentation.Validation";
            const string editorExamples = "WallstopStudios.DxAudio.Documentation.Editor.Validation";
            UnityEditor.PackageManager.PackageInfo package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(SfxPlayer).Assembly);
            if (package == null || package.source != PackageSource.LocalTarball || package.dependencies.Length != 0)
            {
                throw new InvalidOperationException("Expected an installed, dependency-free DxAudio tarball.");
            }

            AssertConsumerCompilerPolicy("WallstopStudios.DxAudio");
            AssertConsumerCompilerPolicy("WallstopStudios.DxAudio.Components");
            AssertConsumerCompilerPolicy("WallstopStudios.DxAudio.Editor");
            AssertConsumerCompilerPolicy(runtimeExamples, expectIntegration);
            AssertConsumerCompilerPolicy(editorExamples);
            if (expectIntegration)
            {
                AssertConsumerCompilerPolicy("WallstopStudios.DxAudio.Integration.DxMessaging", true);
            }

            string output = Path.Combine("Temp", "DxAudioPlayerScripts");
            ScriptCompilationSettings settings = new() { target = BuildTarget.StandaloneWindows64, group = BuildTargetGroup.Standalone };
            ScriptCompilationResult result = PlayerBuildInterface.CompilePlayerScripts(settings, output);
            if (
                result.assemblies == null
                || !File.Exists(Path.Combine(output, "WallstopStudios.DxAudio.dll"))
                || !File.Exists(Path.Combine(output, "WallstopStudios.DxAudio.Components.dll"))
            )
            {
                throw new InvalidOperationException("The archive did not compile standalone player runtime assemblies.");
            }

            FileInfo examples = new(Path.Combine(output, runtimeExamples + ".dll"));
            if (!examples.Exists || examples.Length == 0)
            {
                throw new InvalidOperationException("The standalone player did not compile the runtime examples.");
            }

            if (File.Exists(Path.Combine(output, editorExamples + ".dll")) || File.Exists(Path.Combine(output, "WallstopStudios.DxAudio.Editor.dll")))
            {
                throw new InvalidOperationException("The standalone player included Editor code.");
            }

            bool compiledIntegration = File.Exists(Path.Combine(output, "WallstopStudios.DxAudio.Integration.DxMessaging.dll"));
            if (compiledIntegration != expectIntegration)
            {
                throw new InvalidOperationException("The compiled player assemblies do not match the expected DxMessaging state.");
            }
        }

        private static void AssertConsumerCompilerPolicy(string name, bool referencesMessaging = false)
        {
            ScriptCompilerOptions options = FindAssembly(name).compilerOptions;
            if (!string.IsNullOrEmpty(options.RoslynAnalyzerRulesetPath))
            {
                throw new InvalidOperationException($"{name} loaded a ruleset from {options.RoslynAnalyzerRulesetPath}.");
            }

            // Unity adds the referenced package's tools alongside its own compiler tools.
            const string messaging = "Packages/com.wallstop-studios.dxmessaging/Runtime/Analyzers/WallstopStudios.DxMessaging.";
            string analyzer = Path.GetFullPath(messaging + "Analyzer.dll");
            string generator = Path.GetFullPath(messaging + "SourceGenerators.dll");
            string editorContents = Path.GetFullPath(EditorApplication.applicationContentsPath) + Path.DirectorySeparatorChar;
            foreach (string analyzerPath in options.RoslynAnalyzerDllPaths)
            {
                string path = Path.GetFullPath(analyzerPath);
                if (referencesMessaging && (string.Equals(path, analyzer, StringComparison.Ordinal) || string.Equals(path, generator, StringComparison.Ordinal)))
                {
                    continue;
                }

                if (!path.StartsWith(editorContents, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"{name} loaded an analyzer from {analyzerPath}.");
                }
            }
        }

        private static Assembly FindAssembly(string expected)
        {
            foreach (Assembly assembly in CompilationPipeline.GetAssemblies())
            {
                if (string.Equals(assembly.name, expected, StringComparison.Ordinal))
                {
                    return assembly;
                }
            }

            throw new InvalidOperationException($"Expected editor compilation to include {expected}.");
        }
    }
}
