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

            AssertEditorSuppliedCompilerPolicy(FindAssembly("WallstopStudios.DxAudio").compilerOptions);
            AssertEditorSuppliedCompilerPolicy(FindAssembly("WallstopStudios.DxAudio.Editor").compilerOptions);
            AssertEditorSuppliedCompilerPolicy(FindAssembly(runtimeExamples).compilerOptions);
            AssertEditorSuppliedCompilerPolicy(FindAssembly(editorExamples).compilerOptions);
            if (expectIntegration)
            {
                _ = FindAssembly("WallstopStudios.DxAudio.Integration.DxMessaging");
            }

            string output = Path.Combine("Temp", "DxAudioPlayerScripts");
            ScriptCompilationSettings settings = new() { target = BuildTarget.StandaloneWindows64, group = BuildTargetGroup.Standalone };
            ScriptCompilationResult result = PlayerBuildInterface.CompilePlayerScripts(settings, output);
            if (result.assemblies == null || !File.Exists(Path.Combine(output, "WallstopStudios.DxAudio.dll")))
            {
                throw new InvalidOperationException("The archive did not compile a standalone player runtime assembly.");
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

        private static void AssertEditorSuppliedCompilerPolicy(ScriptCompilerOptions options)
        {
            if (!string.IsNullOrEmpty(options.RoslynAnalyzerRulesetPath))
            {
                throw new InvalidOperationException($"DxAudio loaded a ruleset from {options.RoslynAnalyzerRulesetPath}.");
            }

            /*
                Unity supplies its own analyzers and source generators even to a
                pristine project. Package analyzers resolve outside the installation.
            */
            string editorContents = Path.GetFullPath(EditorApplication.applicationContentsPath) + Path.DirectorySeparatorChar;
            foreach (string analyzerPath in options.RoslynAnalyzerDllPaths)
            {
                if (!Path.GetFullPath(analyzerPath).StartsWith(editorContents, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"DxAudio loaded an analyzer from {analyzerPath}.");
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
