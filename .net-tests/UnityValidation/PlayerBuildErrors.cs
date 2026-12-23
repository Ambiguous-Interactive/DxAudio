namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;
    using UnityEngine;

    /*
        Records the errors that a player build logs, so the validator can print each one however long the log runs on
        after it (#272). A pre-build check, such as a missing module, logs outside the build report's steps and from any
        thread. Each error becomes one bounded line, because a C++ compiler error can run to many lines and kilobytes.
        An IL2CPP error starts with its command line and states the cause after dozens of options. So the options go, and
        a line that is still too long keeps both of its ends.
        The WebGL smoke build and the IL2CPP allocation build both stage this file.
    */
    public sealed class PlayerBuildErrors : IDisposable
    {
        private const int MaximumErrors = 20;
        private const int MaximumEndLength = 1000;

        private static readonly Regex CommandOption = new Regex(@"\s--(?:""[^""]*""|[^\s""])+");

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

            string line = CommandOption.Replace(content, "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (2 * MaximumEndLength < line.Length)
            {
                line = line.Substring(0, MaximumEndLength) + " ... " + line.Substring(line.Length - MaximumEndLength);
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
