namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEngine;
    using Object = UnityEngine.Object;

    /// <summary>Checks assets and controls how the Editor and project validation handle findings.</summary>
    public static class DxAudioValidation
    {
        /// <summary>Raised after saving a shared change or changing a personal silence.</summary>
        public static event Action SettingsChanged
        {
            add => DxAudioProblemSettings.Changed += value;
            remove => DxAudioProblemSettings.Changed -= value;
        }

        /// <summary>All authoring and drop rules in ID order.</summary>
        public static IReadOnlyList<Rule> Rules { get; } = Array.AsReadOnly(Array.FindAll((Rule[])Enum.GetValues(typeof(Rule)), rule => (int)rule != 0));

        /// <summary>Returns every finding, including hidden ones. A missing or unsupported asset has no findings.</summary>
        public static List<Finding> FindAsset(Object asset)
        {
            return FindAsset(asset, IsWebGlBuildTarget());
        }

        /// <summary>Checks the asset and any members for this build target, independent of the active target.</summary>
        public static List<Finding> FindAsset(Object asset, BuildTarget target)
        {
            return FindAsset(asset, target == BuildTarget.WebGL);
        }

        /// <summary>Reads the project's effective severity for a rule.</summary>
        public static Severity GetSeverity(Rule rule)
        {
            CheckRule(rule);
            return DxAudioProblemSettings.instance.SeverityFor(rule);
        }

        /// <summary>Saves a shared severity. Passing the rule's default clears its override.</summary>
        public static void SetSeverity(Rule rule, Severity severity)
        {
            CheckRule(rule);
            if ((int)severity < (int)Severity.Error || (int)Severity.Off < (int)severity)
            {
                throw new ArgumentOutOfRangeException(nameof(severity));
            }
            DxAudioProblemSettings settings = DxAudioProblemSettings.instance;
            if (settings.SeverityFor(rule) != severity)
            {
                settings.SetSeverity(rule, severity);
                settings.Persist();
            }
        }

        /// <summary>Restores every severity default. Shared and personal silences stay in effect.</summary>
        public static void ResetSeverities()
        {
            DxAudioProblemSettings.instance.ResetSeverities();
        }

        /// <summary>Whether this user has hidden the rule in the current project.</summary>
        public static bool IsPersonalSilence(Rule rule)
        {
            CheckRule(rule);
            return DxAudioProblemSettings.IsPersonalSilence(rule);
        }

        /// <summary>Hides or restores the rule for this user and project. Build validation is unaffected.</summary>
        public static void SetPersonalSilence(Rule rule, bool hidden)
        {
            if (IsPersonalSilence(rule) != hidden)
            {
                DxAudioProblemSettings.SetPersonalSilence(rule, hidden);
            }
        }

        /// <summary>Returns a snapshot of project silences. Includes entries for assets that no longer exist.</summary>
        public static IReadOnlyList<SharedSilence> GetSharedSilences()
        {
            return DxAudioProblemSettings.instance.GetSharedSilences();
        }

        /// <summary>Every problem with a sound library and its members.</summary>
        public static List<string> Validate(SfxLibrary library)
        {
            return library == null ? new List<string> { "There is no SFX library to check." } : Messages(Find(library));
        }

        /// <summary>Every problem with a sound library and its members for <paramref name="target"/>.</summary>
        public static List<string> Validate(SfxLibrary library, BuildTarget target)
        {
            return library == null ? new List<string> { "There is no SFX library to check." } : Messages(Find(library, target == BuildTarget.WebGL));
        }

        /// <summary>Every problem with a music library and its members.</summary>
        public static List<string> Validate(MusicLibrary library)
        {
            return library == null ? new List<string> { "There is no music library to check." } : Messages(Find(library));
        }

        /// <summary>Every problem with a music library and its members for <paramref name="target"/>.</summary>
        public static List<string> Validate(MusicLibrary library, BuildTarget target)
        {
            return library == null ? new List<string> { "There is no music library to check." } : Messages(Find(library, target == BuildTarget.WebGL));
        }

        /// <summary>Every problem with one cue, for the cue inspector.</summary>
        public static List<string> Validate(SfxCue cue)
        {
            return cue == null ? new List<string> { "There is no cue to check." } : Messages(Find(cue));
        }

        /// <summary>Every problem with one cue for <paramref name="target"/>.</summary>
        public static List<string> Validate(SfxCue cue, BuildTarget target)
        {
            return cue == null ? new List<string> { "There is no cue to check." } : Messages(Find(cue, target == BuildTarget.WebGL));
        }

        /// <summary>Throws if a project library has an active error. Use as a Unity batchmode execute method.</summary>
        public static void ValidateProjectLibraries()
        {
            List<Finding> findings = DxAudioLibraryWindow.FindProjectErrors();
            if (findings.Count == 0)
            {
                return;
            }

            List<string> errors = new(findings.Count);
            foreach (Finding finding in findings)
            {
                errors.Add($"{AssetDatabase.GetAssetPath(finding.Asset)}: {finding.Label}");
            }

            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        /// <summary>Stable ID for the rule.</summary>
        public static string Id(Rule rule)
        {
            return $"DXA{(int)rule}";
        }

        /// <summary>Which part of authoring or playback the rule checks.</summary>
        public static string RuleSource(Rule rule)
        {
            return rule switch
            {
                Rule.NoPlayableTake or Rule.InvalidVariation or Rule.SelfFollow or Rule.LoopOffset or Rule.InvalidRenderRecipe => "Cue",
                Rule.NoTrackClip or Rule.ClipLoadType => "Track",
                Rule.NoLookup or Rule.DuplicateKey or Rule.DuplicateContext or Rule.EmptyLibrarySlot => "Library",
                Rule.MissingChainEffect => "Chain",
                Rule.InvalidGraph => "Graph",
                Rule.WebUnsupportedDsp => "Web",
                Rule.UnplayableDrop or Rule.CapacityDrop or Rule.ThrottledDrop => "Monitor",
                _ => throw new ArgumentOutOfRangeException(nameof(rule)),
            };
        }

        /// <summary>Manual entry with the cause and a fix for this rule.</summary>
        public static string RuleDocumentation(Rule rule)
        {
            CheckRule(rule);
            return $"https://ambiguous-interactive.github.io/DxAudio/editor-tools/#dxa{(int)rule}";
        }

        /// <summary>Severity before project overrides.</summary>
        public static Severity DefaultSeverity(Rule rule)
        {
            switch (rule)
            {
                case Rule.NoPlayableTake:
                case Rule.NoTrackClip:
                case Rule.InvalidVariation:
                case Rule.MissingChainEffect:
                case Rule.InvalidRenderRecipe:
                case Rule.UnplayableDrop:
                    return Severity.Error;
                case Rule.LoopOffset:
                case Rule.ThrottledDrop:
                    return Severity.Info;
                default:
                    return Severity.Warn;
            }
        }

        /// <summary>Short description for the rule.</summary>
        public static string Description(Rule rule)
        {
            return rule switch
            {
                Rule.NoPlayableTake => "Cue has no playable take",
                Rule.NoTrackClip => "Track has no clip",
                Rule.InvalidVariation => "Cue has invalid variation bounds",
                Rule.NoLookup => "Cue has no key or track has no context",
                Rule.DuplicateKey => "Duplicate cue key",
                Rule.DuplicateContext => "Duplicate music context",
                Rule.EmptyLibrarySlot => "Empty library slot",
                Rule.SelfFollow => "Cue follows its own take",
                Rule.ClipLoadType => "Track load type differs from the clip import",
                Rule.LoopOffset => "Continuous loops start at zero",
                Rule.MissingChainEffect => "Chain slot is missing its effect",
                Rule.InvalidGraph => "Graph has a signal path or preparation problem",
                Rule.InvalidRenderRecipe => "Take render recipe is missing its graph or cannot render",
                Rule.WebUnsupportedDsp => "Chain or graph does not run on Web builds",
                Rule.UnplayableDrop => "Drop: NotPlayable or WrongPlayMethod",
                Rule.CapacityDrop => "Drop: NoVoice or LoopLimit",
                Rule.ThrottledDrop => "Drop: Throttled",
                _ => string.Empty,
            };
        }

        /// <summary>Maps a runtime drop to a finding. Returns false when the reason is unknown.</summary>
        public static bool TryFromDrop(SfxCue cue, SfxDropReason reason, out Finding finding)
        {
            Rule rule;
            switch (reason)
            {
                case SfxDropReason.NotPlayable:
                case SfxDropReason.WrongPlayMethod:
                    rule = Rule.UnplayableDrop;
                    break;
                case SfxDropReason.NoVoice:
                case SfxDropReason.LoopLimit:
                    rule = Rule.CapacityDrop;
                    break;
                case SfxDropReason.Throttled:
                    rule = Rule.ThrottledDrop;
                    break;
                default:
                    finding = new();
                    return false;
            }

            finding = new Finding(rule, cue, $"Cue dropped: {reason}.");
            return true;
        }

        internal static List<Finding> Find(SfxLibrary library)
        {
            return Find(library, IsWebGlBuildTarget());
        }

        internal static List<Finding> Find(SfxLibrary library, bool targetIsWebGl)
        {
            List<Finding> findings = new();
            Dictionary<string, SfxCue> firstByKey = new(StringComparer.Ordinal);
            IReadOnlyList<SfxCue> cues = library.Cues;
            for (int index = 0; index < cues.Count; ++index)
            {
                SfxCue cue = cues[index];
                if (cue == null)
                {
                    findings.Add(new Finding(Rule.EmptyLibrarySlot, library, EmptySlot(index, "cue"), index));
                    continue;
                }

                string name = MemberName(cue, index);
                AddCue(findings, cue, name, targetIsWebGl);
                if (string.IsNullOrWhiteSpace(cue.Key))
                {
                    findings.Add(new Finding(Rule.NoLookup, cue, $"{name} has no key, so nothing can look it up in this library."));
                    continue;
                }

                // The runtime index skips an unplayable member when choosing the first match.
                if (!cue.IsPlayable)
                {
                    continue;
                }

                if (firstByKey.TryGetValue(cue.Key, out SfxCue first))
                {
                    findings.Add(new Finding(Rule.DuplicateKey, cue, $"{name} shares the key '{cue.Key}' with '{first.name}'; only the first is reachable."));
                }
                else
                {
                    firstByKey[cue.Key] = cue;
                }
            }

            return findings;
        }

        internal static List<Finding> Find(MusicLibrary library)
        {
            return Find(library, IsWebGlBuildTarget());
        }

        internal static List<Finding> Find(MusicLibrary library, bool targetIsWebGl)
        {
            List<Finding> findings = new();
            Dictionary<string, MusicTrack> firstByContext = new(StringComparer.Ordinal);
            IReadOnlyList<MusicTrack> tracks = library.Tracks;
            for (int index = 0; index < tracks.Count; ++index)
            {
                MusicTrack track = tracks[index];
                if (track == null)
                {
                    findings.Add(new Finding(Rule.EmptyLibrarySlot, library, EmptySlot(index, "track"), index));
                    continue;
                }

                string name = MemberName(track, index);
                AddTrack(findings, track, name, track.Clip, targetIsWebGl);
                if (string.IsNullOrWhiteSpace(track.Context))
                {
                    findings.Add(new Finding(Rule.NoLookup, track, $"{name} names no context, so no lookup reaches it."));
                    continue;
                }

                if (!track.IsPlayable)
                {
                    continue;
                }

                if (firstByContext.TryGetValue(track.Context, out MusicTrack first))
                {
                    findings.Add(new Finding(Rule.DuplicateContext, track, $"{name} shares the context '{track.Context}' with '{first.name}'; only the first is reachable."));
                }
                else
                {
                    firstByContext[track.Context] = track;
                }
            }

            return findings;
        }

        internal static List<Finding> Find(SfxCue cue)
        {
            return Find(cue, IsWebGlBuildTarget());
        }

        internal static List<Finding> Find(SfxCue cue, bool targetIsWebGl)
        {
            List<Finding> findings = new();
            AddCue(findings, cue, "This cue", targetIsWebGl);
            return findings;
        }

        internal static List<Finding> Find(MusicTrack track, AudioClip clip)
        {
            return Find(track, clip, IsWebGlBuildTarget());
        }

        internal static List<Finding> Find(MusicTrack track, AudioClip clip, bool targetIsWebGl)
        {
            List<Finding> findings = new();
            AddTrack(findings, track, "This track", clip, targetIsWebGl);
            return findings;
        }

        internal static List<Finding> Find(DspChainAsset chain)
        {
            List<Finding> findings = new();
            AddChain(findings, chain);
            return findings;
        }

        internal static DspGraph CollectGraph(DspGraphAsset graph, Action<int, int, Finding> report)
        {
            DspGraph prepared = graph.CollectProblems((node, edge, message) => report(node, edge, new Finding(Rule.InvalidGraph, graph, message, node: node, edge: edge)));
            for (int index = 0; index < graph.NodeCount; ++index)
            {
                DspGraphNode node = graph.Nodes[index];
                DspChainAsset chain = node?.Chain;
                if (chain == null)
                {
                    continue;
                }

                foreach (Finding finding in Find(chain))
                {
                    string message = string.IsNullOrWhiteSpace(node.Name) ? finding.Message : $"Node '{node.Name}' · {finding.Message}";
                    report(index, -1, new Finding(finding.Rule, finding.Asset, message, finding.Slot, index));
                }
            }

            return prepared;
        }

        private static void CheckRule(Rule rule)
        {
            if (string.IsNullOrEmpty(Description(rule)))
            {
                throw new ArgumentOutOfRangeException(nameof(rule));
            }
        }

        private static List<Finding> FindAsset(Object asset, bool targetIsWebGl)
        {
            if (asset == null)
            {
                return new List<Finding>();
            }
            switch (asset)
            {
                case SfxLibrary sfx:
                    return Find(sfx, targetIsWebGl);
                case MusicLibrary music:
                    return Find(music, targetIsWebGl);
                case SfxCue cue:
                    return Find(cue, targetIsWebGl);
                case MusicTrack track:
                    return Find(track, track.Clip, targetIsWebGl);
                case DspChainAsset chain:
                    return Find(chain);
                case DspGraphAsset graph:
                    List<Finding> findings = new();
                    CollectGraph(graph, (_, _, finding) => findings.Add(finding));
                    return findings;
                case DspVibeAsset vibe:
                    List<Finding> vibeFindings = new();
                    IReadOnlyList<string> vibeProblems = vibe.FindProblems();
                    int vibeProblemCount = vibeProblems.Count;
                    for (int index = 0; index < vibeProblemCount; ++index)
                    {
                        vibeFindings.Add(new Finding(Rule.InvalidGraph, vibe, vibeProblems[index]));
                    }

                    return vibeFindings;
                default:
                    return new List<Finding>();
            }
        }

        private static bool IsWebGlBuildTarget()
        {
            return EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL || !DxAudioAudioCapabilities.SupportsPerBlockDsp;
        }

        private static void AddCue(List<Finding> findings, SfxCue cue, string name, bool targetIsWebGl)
        {
            if (!cue.IsPlayable)
            {
                findings.Add(new Finding(Rule.NoPlayableTake, cue, $"{name} has no playable take; no take has a clip or a valid render recipe."));
            }

            IReadOnlyList<SfxVariant> variants = cue.Variants;
            for (int index = 0; index < variants.Count; ++index)
            {
                SfxVariant variant = variants[index];
                if (variant != null && variant.Clip == null && variant.HasRecipe && !DspClipSink.TryValidate(variant.Recipe, out string recipeError))
                {
                    findings.Add(new Finding(Rule.InvalidRenderRecipe, cue, $"{name} take {index + 1}: {recipeError}", index));
                }
            }

            if (cue.Variation.HasInvalidBounds)
            {
                findings.Add(new Finding(Rule.InvalidVariation, cue, $"{name} has invalid playback variation bounds. Check the pitch, level, and cutoff ranges."));
            }

            if (cue.FollowsTakeOf == cue)
            {
                findings.Add(new Finding(Rule.SelfFollow, cue, $"{name} follows its own take number, so it never follows anything."));
            }

            if (cue.IsLooping && HasAuthoredStartOffset(cue))
            {
                findings.Add(new Finding(Rule.LoopOffset, cue, $"{name} starts at zero with TryPlayLooping. Use TryPlayDrivenLoop to repeat from each take's offset on a signal."));
            }

            if (!DxAudioAudioCapabilities.SupportsPerBlockDspForPlatform(targetIsWebGl) && (cue.Chain != null || cue.Graph != null))
            {
                string cueName = string.IsNullOrWhiteSpace(cue.name) ? cue.Key : cue.name;
                findings.Add(new Finding(Rule.WebUnsupportedDsp, cue, DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("Cue", cueName)));
            }

            AddGraph(findings, cue.Graph, name);
            AddChain(findings, cue.Chain);
        }

        private static void AddTrack(List<Finding> findings, MusicTrack track, string name, AudioClip clip, bool targetIsWebGl)
        {
            if (clip == null)
            {
                findings.Add(new Finding(Rule.NoTrackClip, track, $"{name} has no clip, so it cannot play."));
            }
            else if (MusicClipImport.TryGetAppliedLoadType(clip, out MusicClipLoadType applied) && applied != track.ResolvedClipLoadType)
            {
                findings.Add(new Finding(Rule.ClipLoadType, track, $"{name} asks for a {track.ResolvedClipLoadType} clip, but the clip is imported as {applied}."));
            }
            else if (
                track.IntroClip != null
                && track.IntroClip != clip
                && MusicClipImport.TryGetAppliedLoadType(track.IntroClip, out MusicClipLoadType appliedIntro)
                && appliedIntro != MusicLoadPolicy.Resolve(track.IntroClip.length, track.ClipLoadType)
            )
            {
                MusicClipLoadType resolvedIntro = MusicLoadPolicy.Resolve(track.IntroClip.length, track.ClipLoadType);
                findings.Add(new Finding(Rule.ClipLoadType, track, $"{name} asks for a {resolvedIntro} intro clip, but the intro clip is imported as {appliedIntro}."));
            }

            if (!DxAudioAudioCapabilities.SupportsPerBlockDspForPlatform(targetIsWebGl) && (track.Chain != null || track.Graph != null))
            {
                string trackName = string.IsNullOrWhiteSpace(track.name) ? track.Context : track.name;
                findings.Add(new Finding(Rule.WebUnsupportedDsp, track, DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("Track", trackName)));
            }

            AddGraph(findings, track.Graph, name);
            AddChain(findings, track.Chain);
        }

        private static void AddGraph(List<Finding> findings, DspGraphAsset graph, string owner)
        {
            if (graph != null)
            {
                string name = string.IsNullOrWhiteSpace(graph.name) ? "an unnamed graph" : $"the graph '{graph.name}'";
                CollectGraph(graph, (_, _, finding) =>
                {
                    string status = finding.Rule == Rule.InvalidGraph ? ", which cannot play" : string.Empty;
                    findings.Add(new Finding(finding.Rule, finding.Asset, $"{owner} names {name}{status}: {finding.Message}", finding.Slot, finding.Node, finding.Edge));
                });
            }
        }

        private static void AddChain(List<Finding> findings, DspChainAsset chain)
        {
            if (chain == null)
            {
                return;
            }

            IReadOnlyList<DspEffectAsset> effects = chain.Effects;
            for (int index = 0; index < effects.Count; ++index)
            {
                if (effects[index] == null)
                {
                    findings.Add(
                        new Finding(Rule.MissingChainEffect, chain, $"Chain '{chain.name}' has no effect in slot {index + 1}. Assign an effect or remove the slot.", index)
                    );
                }
            }
        }

        private static bool HasAuthoredStartOffset(SfxCue cue)
        {
            IReadOnlyList<SfxVariant> variants = cue.Variants;
            for (int index = 0; index < variants.Count; ++index)
            {
                SfxVariant variant = variants[index];
                if (variant != null && 0f < variant.StartTimeSeconds)
                {
                    return true;
                }
            }

            return false;
        }

        private static List<string> Messages(List<Finding> findings)
        {
            List<string> messages = new(findings.Count);
            foreach (Finding finding in findings)
            {
                messages.Add(finding.Message);
            }

            return messages;
        }

        private static string EmptySlot(int index, string member)
        {
            return $"Slot {index + 1} is empty. Remove it or assign a {member}.";
        }

        private static string MemberName(Object asset, int index)
        {
            return string.IsNullOrWhiteSpace(asset.name) ? $"Slot {index + 1}" : $"'{asset.name}'";
        }

        /// <summary>Project treatment of a problem. Only unsilenced errors block validation.</summary>
        public enum Severity
        {
            [Obsolete("Select a severity.", true)]
            Unknown = 0,
            Error = 1,
            Warn = 2,
            Info = 3,
            Off = 4,
        }

        /// <summary>Stable rule numbers used by validation, inspectors and the Mix Monitor.</summary>
        public enum Rule
        {
            [Obsolete("Select a rule.", true)]
            Unknown = 0,
            NoPlayableTake = 101,
            NoTrackClip = 102,
            InvalidVariation = 103,
            NoLookup = 104,
            DuplicateKey = 105,
            DuplicateContext = 106,
            EmptyLibrarySlot = 107,
            SelfFollow = 108,
            ClipLoadType = 109,
            LoopOffset = 110,
            MissingChainEffect = 201,
            InvalidGraph = 202,
            InvalidRenderRecipe = 203,
            WebUnsupportedDsp = 204,
            UnplayableDrop = 301,
            CapacityDrop = 302,
            ThrottledDrop = 303,
        }

        /// <summary>One exception to a rule for an asset or subasset. Saved with the project.</summary>
        public readonly struct SharedSilence : IEquatable<SharedSilence>
        {
            /// <summary>The rule hidden for this asset.</summary>
            public readonly Rule Rule;

            /// <summary>The asset file's GUID, which survives moves.</summary>
            public readonly string Guid;

            /// <summary>The object within that file.</summary>
            public readonly long LocalId;

            /// <summary>The explanation supplied when silencing the rule.</summary>
            public readonly string Reason;

            internal SharedSilence(Rule rule, string guid, long localId, string reason)
            {
                Rule = rule;
                Guid = guid;
                LocalId = localId;
                Reason = reason;
            }

            /// <summary>Restores the finding across the project. Returns false for a missing or changed entry.</summary>
            public bool TryRestore()
            {
                return DxAudioProblemSettings.instance.TryRestore(this);
            }

            public bool Equals(SharedSilence other)
            {
                return Rule == other.Rule
                    && LocalId == other.LocalId
                    && string.Equals(Guid, other.Guid, StringComparison.Ordinal)
                    && string.Equals(Reason, other.Reason, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is SharedSilence other && Equals(other);
            }

            public override int GetHashCode()
            {
                DxAudioHashCode hash = new();
                hash.Add((int)Rule);
                hash.Add(Guid);
                hash.Add(LocalId);
                hash.Add(Reason);
                return hash.ToHashCode();
            }
        }

        /// <summary>One authoring problem or runtime drop. Severity and visibility follow the current settings.</summary>
        public readonly struct Finding : IEquatable<Finding>
        {
            /// <summary>Human-readable rule ID and message.</summary>
            public string Label => $"{Id(Rule)} {Message}";

            /// <summary>Whether this user should see the problem in the Editor.</summary>
            public bool IsVisible => (int)Rule != 0 && DxAudioProblemSettings.instance.IsVisible(this);

            /// <summary>Whether this finding is an error with no shared exception. Ignores personal settings.</summary>
            public bool BlocksValidation => (int)Rule != 0 && DxAudioProblemSettings.instance.BlocksValidation(this);

            /// <summary>Why the project silences this finding, or an empty string.</summary>
            public string SharedReason => DxAudioProblemSettings.instance.SharedReason(this);

            /// <summary>
            /// The serialized field to inspect on <see cref="Asset"/>, or an empty string when no single field applies.
            /// For a list, use <see cref="Slot"/>, <see cref="Node"/> or <see cref="Edge"/> to locate the entry.
            /// </summary>
            public string PropertyPath =>
                Asset == null
                    ? string.Empty
                    : Rule switch
                    {
                        Rule.NoLookup or Rule.DuplicateContext when Asset is MusicTrack => "_context",
                        Rule.NoLookup or Rule.DuplicateKey => "_key",
                        Rule.NoPlayableTake or Rule.LoopOffset or Rule.InvalidRenderRecipe => "_variants",
                        Rule.SelfFollow => "_followsTakeOf",
                        Rule.InvalidVariation => "_variation",
                        Rule.NoTrackClip => "_clip",
                        Rule.ClipLoadType => "_clipLoadType",
                        Rule.EmptyLibrarySlot when Asset is SfxLibrary => "_cues",
                        Rule.EmptyLibrarySlot => "_tracks",
                        Rule.MissingChainEffect => "_effects",
                        Rule.InvalidGraph when Asset is DspGraphAsset && 0 <= Edge => "_edges",
                        Rule.InvalidGraph when Asset is DspGraphAsset && 0 <= Node => "_nodes",
                        _ => string.Empty,
                    };

            /// <summary>Stable rule number for this issue.</summary>
            public readonly Rule Rule;

            /// <summary>Asset responsible for the finding. May be a member, chain or graph.</summary>
            public readonly Object Asset;

            /// <summary>Explanation without the rule ID.</summary>
            public readonly string Message;

            /// <summary>Zero-based missing library member, take or stage, or -1 when absent.</summary>
            public readonly int Slot;

            /// <summary>Zero-based graph node index, or -1 when absent.</summary>
            public readonly int Node;

            /// <summary>Zero-based graph edge index, or -1 when absent.</summary>
            public readonly int Edge;

            internal Finding(Rule rule, Object asset, string message, int slot = -1, int node = -1, int edge = -1)
            {
                Rule = rule;
                Asset = asset;
                Message = message;
                Slot = slot;
                Node = node;
                Edge = edge;
            }

            /// <summary>Saves a reason for silencing this rule on this asset, including during project validation.</summary>
            /// <returns>False for a blank reason or an asset with no persistent identity.</returns>
            public bool TrySilence(string reason)
            {
                DxAudioProblemSettings settings = DxAudioProblemSettings.instance;
                if (!settings.TrySilence(this, reason))
                {
                    return false;
                }
                settings.Persist();
                return true;
            }

            public bool Equals(Finding other)
            {
                return Rule == other.Rule
                    && ReferenceEquals(Asset, other.Asset)
                    && string.Equals(Message, other.Message, StringComparison.Ordinal)
                    && Slot == other.Slot
                    && Node == other.Node
                    && Edge == other.Edge;
            }

            public override bool Equals(object obj)
            {
                return obj is Finding other && Equals(other);
            }

            public override int GetHashCode()
            {
                DxAudioHashCode hash = new();
                hash.Add((int)Rule);
                hash.AddReference(Asset);
                hash.Add(Message);
                hash.Add(Slot);
                hash.Add(Node);
                hash.Add(Edge);
                return hash.ToHashCode();
            }
        }
    }
}
