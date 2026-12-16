namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEngine;
    using static DxAudioValidation;

    [FilePath("ProjectSettings/DxAudioProblems.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class DxAudioProblemSettings : ScriptableSingleton<DxAudioProblemSettings>
    {
        internal const string SettingsPath = "Project/Wallstop Studios/DxAudio/Problems";

        internal static event Action Changed;

        private static readonly Dictionary<Rule, string> PersonalKeys = new();

        [SerializeField]
        private List<Override> _overrides = new();

        [SerializeField]
        private List<Silence> _silences = new();

        internal static bool TryAssetId(Finding finding, out string guid, out long localId)
        {
            guid = string.Empty;
            localId = 0L;
            return finding.Asset != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(finding.Asset, out guid, out localId);
        }

        internal static bool IsPersonalSilence(Rule rule)
        {
            return EditorPrefs.GetBool(PersonalKey(rule));
        }

        internal static void SetPersonalSilence(Rule rule, bool hidden, bool notify = true)
        {
            string key = PersonalKey(rule);
            if (hidden)
            {
                EditorPrefs.SetBool(key, true);
            }
            else
            {
                EditorPrefs.DeleteKey(key);
            }

            if (notify)
            {
                Changed?.Invoke();
            }
        }

        private static string PersonalKey(Rule rule)
        {
            if (!PersonalKeys.TryGetValue(rule, out string key))
            {
                key = $"WallstopStudios.DxAudio.Problems.{Application.dataPath}.{Id(rule)}";
                PersonalKeys.Add(rule, key);
            }
            return key;
        }

        [SettingsProvider]
        private static SettingsProvider CreateProvider()
        {
            return new SettingsProvider(SettingsPath, SettingsScope.Project)
            {
                label = "Problems",
                keywords = new[] { "DxAudio", "audio", "problems", "severity", "rules", "validation", "silence" },
                activateHandler = (_, root) => root.Add(new DxAudioRulesView()),
            };
        }

        internal Severity SeverityFor(Rule rule)
        {
            foreach (Override entry in _overrides)
            {
                if (entry.rule == rule && (int)Severity.Error <= (int)entry.severity && (int)entry.severity <= (int)Severity.Off)
                {
                    return entry.severity;
                }
            }

            return DefaultSeverity(rule);
        }

        internal void SetSeverity(Rule rule, Severity severity)
        {
            _overrides.RemoveAll(entry => entry.rule == rule);
            if (severity != DefaultSeverity(rule))
            {
                _overrides.Add(new Override { rule = rule, severity = severity });
            }
        }

        internal bool BlocksValidation(Finding finding)
        {
            return SeverityFor(finding.Rule) == Severity.Error && !IsSharedSilence(finding);
        }

        internal bool IsVisible(Finding finding)
        {
            return SeverityFor(finding.Rule) != Severity.Off && !IsSharedSilence(finding) && !IsPersonalSilence(finding.Rule);
        }

        internal bool IsSharedSilence(Finding finding)
        {
            return !string.IsNullOrEmpty(SharedReason(finding));
        }

        internal string SharedReason(Finding finding)
        {
            if (0 < _silences.Count && TryAssetId(finding, out string guid, out long localId))
            {
                foreach (Silence entry in _silences)
                {
                    if (entry.Matches(finding.Rule, guid, localId) && !string.IsNullOrWhiteSpace(entry.reason))
                    {
                        return entry.reason;
                    }
                }
            }

            return string.Empty;
        }

        internal bool TrySilence(Finding finding, string reason)
        {
            if (string.IsNullOrWhiteSpace(reason) || finding.Asset == null || !AssetDatabase.Contains(finding.Asset) || !TryAssetId(finding, out string guid, out long localId))
            {
                return false;
            }

            RemoveSilence(finding.Rule, guid, localId);
            _silences.Add(
                new Silence
                {
                    rule = finding.Rule,
                    guid = guid,
                    localId = localId,
                    reason = reason.Trim(),
                }
            );
            return true;
        }

        internal void RemoveSilence(Rule rule, string guid, long localId)
        {
            _silences.RemoveAll(entry => entry.Matches(rule, guid, localId));
        }

        internal void ResetSeverities()
        {
            if (0 < _overrides.Count)
            {
                _overrides.Clear();
                Persist();
            }
        }

        internal SharedSilence[] GetSharedSilences()
        {
            SharedSilence[] result = new SharedSilence[_silences.Count];
            for (int index = 0; index < _silences.Count; ++index)
            {
                Silence entry = _silences[index];
                result[index] = new SharedSilence(entry.rule, entry.guid, entry.localId, entry.reason);
            }
            return result;
        }

        internal bool TryRestore(SharedSilence silence)
        {
            for (int index = 0; index < _silences.Count; ++index)
            {
                Silence entry = _silences[index];
                if (entry.Matches(silence.Rule, silence.Guid, silence.LocalId) && string.Equals(entry.reason, silence.Reason, StringComparison.Ordinal))
                {
                    _silences.RemoveAt(index);
                    Persist();
                    return true;
                }
            }
            return false;
        }

        internal void Persist()
        {
            Save(true);
            Changed?.Invoke();
        }

        [Serializable]
        private struct Override
        {
            public Rule rule;
            public Severity severity;
        }

        [Serializable]
        private struct Silence
        {
            public Rule rule;
            public string guid;
            public long localId;
            public string reason;

            public bool Matches(Rule targetRule, string targetGuid, long targetLocalId)
            {
                return rule == targetRule && string.Equals(guid, targetGuid, StringComparison.Ordinal) && localId == targetLocalId;
            }
        }
    }
}
