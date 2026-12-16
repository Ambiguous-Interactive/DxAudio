namespace WallstopStudios.DxAudio.Editor
{
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using static DxAudioValidation;

    /// <summary>The project rule table and the exceptions behind its counts.</summary>
    internal sealed class DxAudioRulesView : VisualElement
    {
        private readonly List<RuleRow> _rows = new();
        private readonly ScrollView _rules = new();
        private readonly ScrollView _silences = new();
        private readonly Label _changed = new();
        private readonly Button _reset = new(ResetSeverities) { text = "Reset severities" };
        private readonly Button _manage;
        private bool _managing;

        internal DxAudioRulesView()
        {
            DxAudioEditorTheme.Apply(this);
            AddToClassList("dxa-rules");
            VisualElement heading = Group("dxa-rules-heading");
            heading.Add(Text("DxAudio · Problems", "dxa-rules-title"));
            heading.Add(Text("Saved to ProjectSettings/DxAudioProblems.asset", "dxa-rules-file"));
            Add(heading);

            VisualElement columns = Group("dxa-rule-row");
            columns.AddToClassList("dxa-rule-header");
            columns.Add(Text("Rule", "dxa-rule-id"));
            columns.Add(Text("What it catches", "dxa-rule-description"));
            columns.Add(Text("Where", "dxa-rule-source"));
            columns.Add(Text("Severity", "dxa-rule-options"));
            columns.Add(Text("Silenced", "dxa-rule-count"));
            _rules.Add(columns);
            foreach (Rule rule in Rules)
            {
                RuleRow row = new(rule);
                _rows.Add(row);
                _rules.Add(row);
            }
            Add(_rules);
            Add(_silences);

            VisualElement footer = Group("dxa-rules-footer");
            _changed.AddToClassList("dxa-rule-summary");
            footer.Add(_changed);
            footer.Add(_reset);
            _manage = new Button(() =>
            {
                _managing = !_managing;
                Refresh();
            });
            footer.Add(_manage);
            Add(footer);

            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                SettingsChanged += Refresh;
                Refresh();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => SettingsChanged -= Refresh);
        }

        private static VisualElement Group(string role)
        {
            VisualElement group = new();
            group.AddToClassList(role);
            return group;
        }

        private static Label Text(string text, string role)
        {
            Label label = new(text) { enableRichText = false };
            label.AddToClassList(role);
            return label;
        }

        private void Refresh()
        {
            _rules.style.display = _managing ? DisplayStyle.None : DisplayStyle.Flex;
            _silences.style.display = _managing ? DisplayStyle.Flex : DisplayStyle.None;
            _silences.Clear();
            IReadOnlyList<SharedSilence> shared = GetSharedSilences();
            int total = shared.Count;
            if (_managing)
            {
                _silences.Add(Text("Shared with the project", "dxa-rules-title"));
                if (shared.Count == 0)
                {
                    _silences.Add(Text("No shared silences.", "dxa-rule-summary"));
                }
            }

            Dictionary<Rule, int> counts = new();
            foreach (SharedSilence entry in shared)
            {
                counts[entry.Rule] = counts.TryGetValue(entry.Rule, out int count) ? count + 1 : 1;
                if (_managing)
                {
                    string path = AssetDatabase.GUIDToAssetPath(entry.Guid);
                    string file = string.IsNullOrEmpty(path) ? entry.Guid : path;
                    AddSilence(entry.Rule, $"{file} ({entry.LocalId})\n{entry.Reason}", new Button(() => entry.TryRestore()) { text = "Restore" });
                }
            }

            if (_managing)
            {
                _silences.Add(Text("Only for me", "dxa-rules-title"));
            }
            List<string> changed = new();
            foreach (RuleRow row in _rows)
            {
                Rule rule = row.Rule;
                bool hidden = IsPersonalSilence(rule);
                if (hidden)
                {
                    ++total;
                    if (_managing)
                    {
                        AddSilence(rule, Description(rule), new Button(() => SetPersonalSilence(rule, false)) { text = "Show again" });
                    }
                }
                if (row.UpdateRule(counts.TryGetValue(rule, out int count) ? count : 0, hidden))
                {
                    changed.Add(Id(rule));
                }
            }

            if (_managing && total == shared.Count)
            {
                _silences.Add(Text("No personal silences.", "dxa-rule-summary"));
            }
            _reset.style.display = _managing ? DisplayStyle.None : DisplayStyle.Flex;
            _reset.SetEnabled(0 < changed.Count);
            _changed.text =
                _managing ? "Personal silences keep validation active. Shared silences apply to one asset."
                : changed.Count == 0 ? "All severities use their defaults."
                : $"Changed from default · {string.Join(", ", changed)}";
            _manage.text = _managing ? "Back to rules" : $"Manage silences ({total})";
        }

        private void AddSilence(Rule rule, string details, Button restore)
        {
            VisualElement row = Group("dxa-rule-row");
            row.Add(Text(Id(rule), "dxa-rule-id"));
            row.Add(Text(details, "dxa-rule-description"));
            row.Add(restore);
            _silences.Add(row);
        }

        private sealed class RuleRow : VisualElement
        {
            internal Rule Rule { get; }

            private readonly Label _count = Text(string.Empty, "dxa-rule-count");
            private readonly VisualElement _options = Group("dxa-rule-options");

            internal RuleRow(Rule rule)
            {
                Rule = rule;
                AddToClassList("dxa-rule-row");
                Button link = new(() => Application.OpenURL(RuleDocumentation(rule))) { text = Id(rule), tooltip = "Read about this rule in the manual" };
                link.AddToClassList("dxa-rule-id");
                Add(link);
                Add(Text(Description(rule), "dxa-rule-description"));
                Add(Text(RuleSource(rule), "dxa-rule-source"));
                Add(_options);
                Add(_count);
                for (Severity choice = Severity.Error; choice <= Severity.Off; ++choice)
                {
                    Severity value = choice;
                    Button option = new(() => SetSeverity(rule, value)) { text = value.ToString(), tooltip = $"{Id(rule)} · {value}" };
                    option.AddToClassList($"dxa-rule-{value}");
                    _options.Add(option);
                }
            }

            internal bool UpdateRule(int shared, bool hidden)
            {
                _count.text = (shared + (hidden ? 1 : 0)).ToString();
                _count.tooltip = hidden ? $"{shared} shared and 1 personal" : $"{shared} shared";
                Severity severity = GetSeverity(Rule);
                for (int index = 0; index < _options.childCount; ++index)
                {
                    _options.ElementAt(index).EnableInClassList("dxa-selected", index + 1 == (int)severity);
                }
                return severity != DefaultSeverity(Rule);
            }
        }
    }
}
