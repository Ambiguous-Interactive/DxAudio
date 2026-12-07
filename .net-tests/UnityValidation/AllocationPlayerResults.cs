[assembly: UnityEngine.TestRunner.TestRunCallback(typeof(WallstopStudios.DxAudio.Validation.AllocationPlayerResults))]

namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.IO;
    using NUnit.Framework.Interfaces;
    using UnityEngine;
    using UnityEngine.Scripting;
    using UnityEngine.TestRunner;

    /*
        The player half of the IL2CPP allocation lane (#272). The test framework runs the player's tests when the player
        starts and calls this when the run ends. No editor is connected to collect the result or to stop the player, so
        this writes the NUnit result where the validator reads it and quits. The validator judges the result.
    */
    [Preserve]
    public sealed class AllocationPlayerResults : ITestRunCallback
    {
        public void RunStarted(ITest testsToRun) { }

        public void RunFinished(ITestResult testResults)
        {
            if (Application.isEditor)
            {
                return;
            }

            string path = Environment.GetEnvironmentVariable("DXAUDIO_PLAYER_RESULTS");
            if (string.IsNullOrEmpty(path))
            {
                Debug.LogError("DXAUDIO_PLAYER_RESULTS is required to write the allocation results.");
                Application.Quit(2);
                return;
            }

            try
            {
                File.WriteAllText(path, testResults.ToXml(true).OuterXml);
            }
            catch (Exception error)
            {
                Debug.LogError($"DxAudio could not write the allocation results to {path}: {error.Message}");
                Application.Quit(3);
                return;
            }

            Debug.Log($"DxAudio IL2CPP allocation results: {testResults.PassCount} passed, {testResults.FailCount} failed.");
            Application.Quit(0);
        }

        public void TestStarted(ITest test) { }

        public void TestFinished(ITestResult result) { }
    }
}
