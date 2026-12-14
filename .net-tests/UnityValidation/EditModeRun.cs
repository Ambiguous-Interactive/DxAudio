namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.Reflection;
    using UnityEditor;
    using UnityEditor.TestTools.TestRunner.Api;
    using UnityEngine;

    /// <summary>
    /// The normal command line runner calls Exit as soon as the test job ends. On 6000.5.2f1 that can
    /// kill an import worker during asset database teardown and corrupt the heap (UUM-135237).
    /// Keep pumping editor updates until the test runner and the worker manager are both idle.
    /// </summary>
    internal sealed class EditModeRun : IErrorCallbacks
    {
        private const BindingFlags StaticMethods = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const double QuietSeconds = 0.5;
        private const double TimeoutSeconds = 30;
        private const string Preparing = "DxAudio.EditMode.Preparing";
        private const string Results = "DxAudio.EditMode.Results";
        private const string Outcome = "DxAudio.EditMode.Outcome";
        private const string Finished = "DxAudio.EditMode.Finished";

        private static int ExitCode
        {
            get => SessionState.GetInt(Outcome, 0);
            set => SessionState.SetInt(Outcome, value);
        }

        // Neither live count is part of the public API. Only the affected CI pin stages this file.
        private static readonly MethodInfo Running = typeof(TestRunnerApi).GetMethod("IsRunActive", StaticMethods, null, Type.EmptyTypes, null);
        private static readonly MethodInfo Workers = typeof(AssetDatabase).GetMethod("GetWorkerStats", StaticMethods);
        private static readonly string[] BusyCounts = { "connectingWorkerCount", "resettingWorkerCount", "importingWorkerCount", "suspendedWorkerCount" };

        private readonly string _results;
        private double _finished = SessionState.GetFloat(Finished, -1f);
        private double _quietSince = -1;
        private int _standby = -1;

        private EditModeRun(string results)
        {
            _results = results;
        }

        public static void Run()
        {
            string[] args = Environment.GetCommandLineArgs();
            int results = Array.IndexOf(args, "-testResults");
            if (!Application.isBatchMode || results < 0 || args.Length <= results + 1 || Running == null || Workers == null)
            {
                throw new InvalidOperationException("EditMode needs a batch result path and the test and import worker status APIs.");
            }

            Debug.Log($"EditMode started with {WorkerCounts()}.");
            SessionState.SetString(Results, args[results + 1]);
            SessionState.SetFloat(Preparing, (float)EditorApplication.timeSinceStartup);
            AttachToRun();
        }

        // The first worker can still be resetting when -executeMethod runs, even for the entire shorter suite.
        private static void StartWhenReady()
        {
            try
            {
                if (Busy(out int idle) != null)
                {
                    return;
                }

                double elapsed = Math.Max(0d, EditorApplication.timeSinceStartup - SessionState.GetFloat(Preparing, -1f));
                EditorApplication.update -= StartWhenReady;
                SessionState.EraseFloat(Preparing);
                AttachToRun();
                Debug.Log($"EditMode ready after {elapsed:F3} seconds. Standby: {idle}.");
                ExecuteTests();
            }
            catch (Exception error)
            {
                Debug.LogError($"EditMode startup failed: {error}");
                EditorApplication.Exit(3);
            }
        }

        private static void ExecuteTests()
        {
            string[] args = Environment.GetCommandLineArgs();
            int category = Array.IndexOf(args, "-testCategory");
            Filter filter = new() { testMode = TestMode.EditMode, categoryNames = category < 0 ? null : new[] { args[category + 1] } };
            TestRunnerApi api = ScriptableObject.CreateInstance<TestRunnerApi>();
            try
            {
                _ = api.Execute(new ExecutionSettings(filter));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(api);
            }
        }

        private static string WorkerCounts()
        {
            object workers = Workers.Invoke(null, null);
            return string.Join(", ", Array.ConvertAll(workers.GetType().GetFields(), field => $"{field.Name}={field.GetValue(workers)}"));
        }

        private static int Count(object workers, string name)
        {
            FieldInfo count = workers.GetType().GetField(name) ?? throw new MissingFieldException(workers.GetType().FullName, name);
            return (int)count.GetValue(workers);
        }

        // Resume startup after an import. Once Unity owns the job, restore only its listener across Play Mode reloads.
        [InitializeOnLoadMethod]
        private static void AttachToRun()
        {
            string path = SessionState.GetString(Results, string.Empty);
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            if (0 <= SessionState.GetFloat(Preparing, -1f))
            {
                EditorApplication.update += StartWhenReady;
                return;
            }

            EditModeRun run = new(path);
            TestRunnerApi.RegisterTestCallback(run);
            if (0 <= run._finished)
            {
                EditorApplication.update += run.CheckShutdown;
            }
        }

        private static string Busy(out int idle)
        {
            idle = 0;
            if ((bool)Running.Invoke(null, null))
            {
                return "test job";
            }

            if (EditorApplication.isUpdating || EditorApplication.isCompiling)
            {
                return "asset refresh or compilation";
            }

            object workers = Workers.Invoke(null, null);
            foreach (string name in BusyCounts)
            {
                if (Count(workers, name) != 0)
                {
                    return name;
                }
            }

            // Unity can keep extra idle workers. The launcher verifies their exits before the editor exits.
            idle = Count(workers, "idleWorkerCount");
            if (idle < 0 || idle != Count(workers, "operationalWorkerCount"))
            {
                return "worker transition";
            }
            return null;
        }

        public void RunStarted(ITestAdaptor testsToRun) { }

        public void TestStarted(ITestAdaptor test) { }

        public void TestFinished(ITestResultAdaptor result)
        {
            if (!result.Test.IsSuite && result.TestStatus is TestStatus.Failed or TestStatus.Inconclusive)
            {
                ExitCode = 2;
            }
        }

        public void RunFinished(ITestResultAdaptor result)
        {
            try
            {
                TestRunnerApi.SaveResultToFile(result, _results);
                if (result.PassCount == 0 || result.FailCount != 0 || result.TestStatus != TestStatus.Passed)
                {
                    ExitCode = 2;
                }
                AwaitShutdown();
            }
            catch (Exception error)
            {
                OnError(error.ToString());
            }
        }

        public void OnError(string message)
        {
            Debug.LogError(message);
            ExitCode = 3;
            AwaitShutdown();
        }

        private void AwaitShutdown()
        {
            if (_finished < 0)
            {
                _finished = EditorApplication.timeSinceStartup;
                SessionState.SetFloat(Finished, (float)_finished);
                EditorApplication.update += CheckShutdown;
            }
        }

        private void CheckShutdown()
        {
            try
            {
                double now = EditorApplication.timeSinceStartup;
                string busy = Busy(out int idle);
                if (_finished + TimeoutSeconds <= now)
                {
                    busy ??= "waiting for a stable idle count";
                    throw new TimeoutException(
                        $"EditMode cleanup did not settle within {TimeoutSeconds} seconds. Last activity: {busy}. Worker target: {AssetDatabase.DesiredWorkerCount}. {WorkerCounts()}."
                    );
                }

                if (busy != null)
                {
                    _quietSince = -1;
                    return;
                }

                if (_quietSince < 0 || _standby != idle)
                {
                    _standby = idle;
                    _quietSince = now;
                    return;
                }

                if (now < _quietSince + QuietSeconds)
                {
                    return;
                }

                Debug.Log($"EditMode cleanup took {now - _finished:F3} seconds. Standby: {idle}.");
                // Keep the test framework prefix so the launcher starts its shutdown timer.
                Debug.Log($"Test run completed. Exiting with code {ExitCode}. Import workers idle. Standby: {idle}.");
            }
            catch (Exception error)
            {
                Debug.LogError($"EditMode cleanup failed: {error}");
                ExitCode = 3;
            }

            EditorApplication.update -= CheckShutdown;
            TestRunnerApi.UnregisterTestCallback(this);
            int code = ExitCode;
            SessionState.EraseString(Results);
            SessionState.EraseInt(Outcome);
            SessionState.EraseFloat(Finished);
            EditorApplication.Exit(code);
        }
    }
}
