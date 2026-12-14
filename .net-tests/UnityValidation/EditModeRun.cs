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

        // Neither live count is part of the public API. Only the affected CI pin stages this file.
        private static readonly MethodInfo Running = typeof(TestRunnerApi).GetMethod("IsRunActive", StaticMethods, null, Type.EmptyTypes, null);
        private static readonly MethodInfo Workers = typeof(AssetDatabase).GetMethod("GetWorkerStats", StaticMethods);
        private static readonly string[] Counts =
        {
            "connectingWorkerCount",
            "resettingWorkerCount",
            "importingWorkerCount",
            "idleWorkerCount",
            "operationalWorkerCount",
            "suspendedWorkerCount",
        };

        private readonly TestRunnerApi _api = ScriptableObject.CreateInstance<TestRunnerApi>();
        private readonly string _results;
        private int _exitCode;
        private double _finished = -1;
        private double _quietSince = -1;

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
            EditModeRun run = new(args[results + 1]);
            run._api.RegisterCallbacks(run);
            _ = run._api.Execute(new ExecutionSettings(filter));
        }

        private static string Busy()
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
                    return name;
                }
            }

            return null;
        }

        public void RunStarted(ITestAdaptor testsToRun) { }

        public void TestStarted(ITestAdaptor test) { }

        public void TestFinished(ITestResultAdaptor result)
        {
            if (!result.Test.IsSuite && result.TestStatus is TestStatus.Failed or TestStatus.Inconclusive)
            {
                _exitCode = 2;
            }
        }

        public void RunFinished(ITestResultAdaptor result)
        {
            try
            {
                TestRunnerApi.SaveResultToFile(result, _results);
                if (result.PassCount == 0 || result.FailCount != 0 || result.TestStatus != TestStatus.Passed)
                {
                    _exitCode = 2;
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
            _exitCode = 3;
            AwaitShutdown();
        }

        private void AwaitShutdown()
        {
            if (_finished < 0)
            {
                _finished = EditorApplication.timeSinceStartup;
                EditorApplication.update += CheckShutdown;
            }
        }

        private void CheckShutdown()
        {
            try
            {
                double now = EditorApplication.timeSinceStartup;
                string busy = Busy();
                if (_finished + TimeoutSeconds <= now)
                {
                    throw new TimeoutException($"EditMode cleanup did not settle within {TimeoutSeconds} seconds. Last activity: {busy}.");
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
                Debug.Log("DxAudio EditMode test job finished with no import workers.");
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                _exitCode = 3;
            }

            EditorApplication.update -= CheckShutdown;
            _api.UnregisterCallbacks(this);
            UnityEngine.Object.DestroyImmediate(_api);
            EditorApplication.Exit(_exitCode);
        }
    }
}
