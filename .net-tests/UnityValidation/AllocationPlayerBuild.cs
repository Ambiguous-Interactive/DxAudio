[assembly: UnityEditor.TestTools.TestPlayerBuildModifier(typeof(WallstopStudios.DxAudio.Validation.AllocationPlayerBuild))]
[assembly: UnityEngine.TestTools.PostBuildCleanup(typeof(WallstopStudios.DxAudio.Validation.AllocationPlayerBuild))]

namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using UnityEditor;
    using UnityEditor.TestTools;
    using UnityEngine.TestTools;
    using Debug = UnityEngine.Debug;

    /*
        The editor half of the IL2CPP allocation lane (#272). The validator starts the editor with -runTests and
        -testPlatform StandaloneWindows64, plus a test settings file that selects IL2CPP, so the Unity Test Framework
        builds a development player that holds the player test assemblies. This modifier keeps the framework from
        launching that player or waiting for it, and places it where the validator runs it headless. The framework runs
        the cleanup right after the build; it logs the receipt or the build errors and exits the editor, which would
        otherwise wait for results that only the player's own callback writes.
    */
    public sealed class AllocationPlayerBuild : ITestPlayerBuildModifier, IPostBuildCleanup
    {
        private const string Executable = "DxAudioAllocations.exe";

        // The framework makes a new instance for each callback, so the build's state is static.
        private static string _output;
        private static PlayerBuildErrors _errors;
        private static Stopwatch _elapsed;
        private static int _exitCode;

        // The next editor update runs after every other cleanup step of the framework.
        private static void Exit()
        {
            EditorApplication.update -= Exit;
            EditorApplication.Exit(_exitCode);
        }

        public BuildPlayerOptions ModifyOptions(BuildPlayerOptions playerOptions)
        {
            _output = Environment.GetEnvironmentVariable("DXAUDIO_PLAYER_OUTPUT");
            if (string.IsNullOrEmpty(_output))
            {
                throw new InvalidOperationException("DXAUDIO_PLAYER_OUTPUT is required to place the allocation player.");
            }

            playerOptions.options &= ~(BuildOptions.AutoRunPlayer | BuildOptions.ConnectToHost | BuildOptions.WaitForPlayerConnection);
            playerOptions.options |= BuildOptions.Development;
            playerOptions.locationPathName = Path.Combine(_output, Executable);
            _errors = new PlayerBuildErrors("IL2CPP");
            _elapsed = Stopwatch.StartNew();
            return playerOptions;
        }

        public void Cleanup()
        {
            if (_errors == null)
            {
                return;
            }

            _errors.Dispose();
            if (File.Exists(Path.Combine(_output, "GameAssembly.dll")))
            {
                string seconds = _elapsed.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture);
                Debug.Log($"DxAudio IL2CPP build took {seconds} s.");
                Debug.Log("DxAudio IL2CPP build validation passed.");
                _exitCode = 0;
            }
            else
            {
                _errors.Print();
                Debug.Log($"DxAudio IL2CPP build left no GameAssembly.dll in {_output}.");
                _exitCode = 1;
            }

            _errors = null;
            EditorApplication.update += Exit;
        }
    }
}
