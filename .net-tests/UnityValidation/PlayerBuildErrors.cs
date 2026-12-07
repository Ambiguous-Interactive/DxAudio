namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /*
        Records the errors that a player build logs, so the validator can print each one however long the log runs on
        after it (#272). A pre-build check, such as a missing module, logs outside the build report's steps and from any
        thread. Each error becomes one bounded line, because a C++ compiler error can run to many lines and kilobytes.
        The WebGL smoke build and the IL2CPP allocation build both stage this file.
    */
    public sealed class PlayerBuildErrors : IDisposable
    {
        private const int MaximumErrors = 20;
        private const int MaximumLength = 1000;

        private readonly string _kind;
        private readonly List<string> _errors = new List<string>();

        public PlayerBuildErrors(string kind)
        {
            _kind = kind;
            Application.logMessageReceivedThreaded += Record;
        }

        public void Add(LogType type, string content)
        {
            if (type != LogType.Error && type != LogType.Exception)
            {
                return;
            }

            string line = content.Replace("\r", " ").Replace("\n", " ").Trim();
            if (MaximumLength < line.Length)
            {
                line = line.Substring(0, MaximumLength) + " ...";
            }

            lock (_errors)
            {
                if (_errors.Count < MaximumErrors && !_errors.Contains(line))
                {
                    _errors.Add(line);
                }
            }
        }

        // One prefixed line per error: the validator prints every line with this prefix when the build fails.
        public void Print()
        {
            lock (_errors)
            {
                foreach (string error in _errors)
                {
                    Debug.Log($"DxAudio {_kind} build error: {error}");
                }
            }
        }

        public void Dispose()
        {
            Application.logMessageReceivedThreaded -= Record;
        }

        private void Record(string condition, string stackTrace, LogType type)
        {
            Add(type, condition);
        }
    }
}
