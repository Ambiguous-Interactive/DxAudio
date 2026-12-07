namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using UnityEditor;
    using UnityEditor.Build;
    using UnityEditor.Build.Reporting;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using UnityEngine.SceneManagement;

    /*
        Builds the smoke player for the CI lanes (PLAN.md W-CI, spec map 01; #272). The disposable validation project
        stages this script into Assets/Editor and runs one entry point with its -buildTarget. WebGl() builds the
        uncompressed WebGL player that the next step serves with a plain static file server. Il2Cpp() builds a Windows
        x64 IL2CPP development player, the kind an allocation lane can run. The scene is authored in code so the
        repository carries no build-only scene asset. The receipt is the machine-checkable proof the validator requires.
    */
    public static class SmokePlayerBuild
    {
        private const string ScenePath = "Assets/SmokePlayer.unity";

        public static void WebGl()
        {
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
            PlayerSettings.WebGL.decompressionFallback = false;
            Build("WebGL", string.Empty, BuildTarget.WebGL, BuildOptions.None);
        }

        public static void Il2Cpp()
        {
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
            Build("IL2CPP", "DxAudioSmoke.exe", BuildTarget.StandaloneWindows64, BuildOptions.Development);
        }

        // A WebGL build names its output folder; a Windows build names the executable in that folder.
        private static void Build(string kind, string executable, BuildTarget target, BuildOptions buildOptions)
        {
            string output = Environment.GetEnvironmentVariable("DXAUDIO_PLAYER_OUTPUT");
            if (string.IsNullOrEmpty(output))
            {
                throw new InvalidOperationException("DXAUDIO_PLAYER_OUTPUT is required to place the player build.");
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject rig = new GameObject("SmokePlayerRig");
            rig.AddComponent<Camera>();
            rig.AddComponent<AudioListener>();
            rig.AddComponent<SfxPlayer>();
            rig.AddComponent<WebGlSmokePlayer>();
            EditorSceneManager.SaveScene(scene, ScenePath);

            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = string.IsNullOrEmpty(executable) ? output : Path.Combine(output, executable),
                target = target,
                options = buildOptions,
            };
            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                // The first errors name a missing module or toolchain, so they go in the exception the log tail shows.
                throw new InvalidOperationException($"The {kind} build reported {report.summary.result} with {report.summary.totalErrors} error(s).{FirstErrors(report)}");
            }

            long totalBytes = 0;
            int fileCount = 0;
            foreach (string file in Directory.GetFiles(output, "*", SearchOption.AllDirectories))
            {
                ++fileCount;
                totalBytes += new FileInfo(file).Length;
            }

            string seconds = report.summary.totalTime.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture);
            Debug.Log($"DxAudio {kind} build inventory: {fileCount} file(s), {totalBytes} byte(s) in {output}");
            Debug.Log($"DxAudio {kind} build took {seconds} s.");
            Debug.Log($"DxAudio {kind} build validation passed.");
        }

        private static string FirstErrors(BuildReport report)
        {
            StringBuilder errors = new StringBuilder();
            int count = 0;
            foreach (BuildStep step in report.steps)
            {
                foreach (BuildStepMessage message in step.messages)
                {
                    if ((message.type == LogType.Error || message.type == LogType.Exception) && count < 5)
                    {
                        ++count;
                        errors.Append(Environment.NewLine).Append("  ").Append(message.content);
                    }
                }
            }

            return errors.ToString();
        }
    }
}
