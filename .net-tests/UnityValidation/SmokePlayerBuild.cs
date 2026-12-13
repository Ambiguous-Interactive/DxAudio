namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.Globalization;
    using System.IO;
    using UnityEditor;
    using UnityEditor.Build;
    using UnityEditor.Build.Reporting;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using UnityEngine.SceneManagement;
#if UNITY_WEBGL
    using WallstopStudios.DxAudio.Samples;
#endif

    /*
        Builds the smoke player for the CI lanes (PLAN.md W-CI, spec map 01). The disposable validation project stages
        this script into Assets/Editor and runs one entry point with the matching -buildTarget. WebGl() writes an
        uncompressed WebGL player that the next step serves with a plain static file server. AndroidArmv7() writes an
        Android ARMv7 IL2CPP APK (#191): ARMv7 is the supported 32-bit player target. The scene is authored in code so
        the repository carries no build-only scene asset. The receipt is the machine-checkable proof the validator
        requires.
    */
    public static class SmokePlayerBuild
    {
        private const string ScenePath = "Assets/SmokePlayer.unity";

        public static void WebGl()
        {
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
            PlayerSettings.WebGL.decompressionFallback = false;
            Build("WebGL", BuildTarget.WebGL, "");
        }

#if UNITY_WEBGL
        private static void WriteReference(string output, string name, bool open)
        {
            if (!DrumGroove.TryRender(open, DrumGroove.Seed, out float[] samples, out string error))
            {
                throw new InvalidOperationException(error);
            }

            // BinaryWriter writes little-endian floats. Keep this reference outside the Web player data.
            using BinaryWriter writer = new(File.Create(Path.Combine(output, name + ".f32")));
            foreach (float sample in samples)
            {
                writer.Write(sample);
            }
        }
#endif

        // Minimal stripping keeps every DxAudio assembly whole, so IL2CPP compiles all of the runtime for armeabi-v7a.
        public static void AndroidArmv7()
        {
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Android, ManagedStrippingLevel.Minimal);
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.wallstopstudios.dxaudio.smoke");
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARMv7;
            EditorUserBuildSettings.buildAppBundle = false;
            Build("Android", BuildTarget.Android, "DxAudioSmoke.apk");
        }

        // A player that is one file, such as an APK, goes inside the output folder; any other player is the folder.
        private static void Build(string kind, BuildTarget target, string playerFile)
        {
            string output = Environment.GetEnvironmentVariable("DXAUDIO_PLAYER_OUTPUT");
            if (string.IsNullOrEmpty(output))
            {
                throw new InvalidOperationException("DXAUDIO_PLAYER_OUTPUT is required to place the player build.");
            }

            Directory.CreateDirectory(output);
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject rig = new GameObject("SmokePlayerRig");
            rig.AddComponent<Camera>();
            rig.AddComponent<AudioListener>();
            rig.AddComponent<SfxPlayer>();
            rig.AddComponent<WebGlSmokePlayer>();
            EditorSceneManager.SaveScene(scene, ScenePath);

            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = target == BuildTarget.WebGL ? new[] { ScenePath, "Assets/Samples/Synthesis/Synthesis.unity" } : new[] { ScenePath },
                locationPathName = string.IsNullOrEmpty(playerFile) ? output : Path.Combine(output, playerFile),
                target = target,
            };

            BuildReport report;
            using (PlayerBuildErrors errors = new PlayerBuildErrors(kind))
            {
                report = BuildPipeline.BuildPlayer(options);
                if (report.summary.result != BuildResult.Succeeded)
                {
                    foreach (BuildStep step in report.steps)
                    {
                        foreach (BuildStepMessage message in step.messages)
                        {
                            errors.Add(message.type, message.content);
                        }
                    }

                    errors.Print();
                    throw new InvalidOperationException($"The {kind} build reported {report.summary.result} with {report.summary.totalErrors} error(s).");
                }
            }

#if UNITY_WEBGL
            if (target == BuildTarget.WebGL)
            {
                WriteReference(output, "tight", false);
                WriteReference(output, "open", true);
            }
#endif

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
    }
}
