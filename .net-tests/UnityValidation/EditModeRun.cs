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
        private const string Results = "DxAudio.EditMode.Results";
        private const string Outcome = "DxAudio.EditMode.Outcome";
        private const string Finished = "DxAudio.EditMode.Finished";
        private const string IdleWorkers = "idleWorkerCount";

        private static int ExitCode
        {
            get => SessionState.GetInt(Outcome, 0);
            set => SessionState.SetInt(Outcome, value);
        }

        // Neither live count is part of the public API. Only the affected CI pin stages this file.
        private static readonly MethodInfo Running = typeof(TestRunnerApi).GetMethod("IsRunActive", StaticMethods, null, Type.EmptyTypes, null);
        private static readonly MethodInfo Workers = typeof(AssetDatabase).GetMethod("GetWorkerStats", StaticMethods);
        private static readonly string[] Counts =
        {
            "connectingWorkerCount",
            "resettingWorkerCount",
            "importingWorkerCount",
            "suspendedWorkerCount",
            IdleWorkers,
            "operationalWorkerCount",
        };

        private readonly string _results;
        private double _finished = SessionState.GetFloat(Finished, -1f);
        private double _quietSince = -1;
        private bool _requestedShutdown;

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

            int category = Array.IndexOf(args, "-testCategory");
            Filter filter = new() { testMode = TestMode.EditMode, categoryNames = category < 0 ? null : new[] { args[category + 1] } };
            // Apply the idle policy in this disposable project. A zero target alone can leave
            // two standby workers in the pool, even after ForceToDesiredWorkerCount.
            EditorUserSettings.standbyImportWorkerCount = 0;
            EditorUserSettings.idleImportWorkerShutdownDelayMilliseconds = 100;
            AssetDatabase.RefreshSettings();
            AssetDatabase.DesiredWorkerCount = 0;
            Debug.Log($"EditMode started with {WorkerCounts()}.");
            SessionState.SetString(Results, args[results + 1]);
            AttachToRun();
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
            string counts = string.Join(", ", Array.ConvertAll(workers.GetType().GetFields(), field => $"{field.Name}={field.GetValue(workers)}"));
            return $"{counts}, standby={EditorUserSettings.standbyImportWorkerCount}, idleDelayMs={EditorUserSettings.idleImportWorkerShutdownDelayMilliseconds}";
        }

        // Unity restores the test job across Play Mode reloads. Reattach only the listener.
        [InitializeOnLoadMethod]
        private static void AttachToRun()
        {
            string path = SessionState.GetString(Results, string.Empty);
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            EditModeRun run = new(path);
            TestRunnerApi.RegisterTestCallback(run);
            if (0 <= run._finished)
            {
                EditorApplication.update += run.CheckShutdown;
            }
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

        private string Busy()
        {
            if ((bool)Running.Invoke(null, null))
            {
                return "test job";
            }

            if (EditorApplication.isUpdating || EditorApplication.isCompiling)
            {
                return "asset refresh or compilation";
            }

            object workers = Workers.Invoke(null, null);
            foreach (string name in Counts)
            {
                FieldInfo count = workers.GetType().GetField(name) ?? throw new MissingFieldException(workers.GetType().FullName, name);
                if ((int)count.GetValue(workers) != 0)
                {
                    if (!_requestedShutdown && string.Equals(name, IdleWorkers, StringComparison.Ordinal))
                    {
                        /*
                            Batch mode can retain idle workers after the test run. Request retirement once
                            and verify the live counts on later updates. If the target stays positive,
                            forcing it would start workers. Leave those workers to the idle timer.
                        */
                        _requestedShutdown = true;
                        AssetDatabase.DesiredWorkerCount = 0;
                        int target = AssetDatabase.DesiredWorkerCount;
                        if (target == 0)
                        {
                            AssetDatabase.ForceToDesiredWorkerCount();
                        }
                        Debug.Log($"EditMode requested zero import workers. Active target: {target}. {WorkerCounts()}.");
                    }

                    return name;
                }
            }

            _requestedShutdown = false;
            return null;
        }

        private void CheckShutdown()
        {
            try
            {
                double now = EditorApplication.timeSinceStartup;
                string busy = Busy();
                if (_finished + TimeoutSeconds <= now)
                {
                    throw new TimeoutException(
                        $"EditMode cleanup did not settle within {TimeoutSeconds} seconds. Last activity: {busy}. Worker target: {AssetDatabase.DesiredWorkerCount}. {WorkerCounts()}."
                    );
                }

                if (busy != null)
                {
                    _quietSince = -1;
                    return;
                }

                if (_quietSince < 0)
                {
                    _quietSince = now;
                    return;
                }

                if (now < _quietSince + QuietSeconds)
                {
                    return;
                }

                Debug.Log($"EditMode cleanup took {now - _finished:F3} seconds.");
                // Keep the test framework prefix so the launcher starts its shutdown timer.
                Debug.Log($"Test run completed. Exiting with code {ExitCode}. No import workers.");
            }
            catch (Exception error)
            {
                Debug.LogException(error);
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
