namespace WallstopStudios.DxAudio.Tooling
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Immutable;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using System.Reflection.Metadata;
    using System.Reflection.Metadata.Ecma335;
    using System.Reflection.PortableExecutable;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;
    using Microsoft.CodeAnalysis.Diagnostics;

    /// <summary>Runs the pinned WUH and NUnit analyzers that Unity loads over the C# that Unity compiles, under the ruleset Unity uses (#476).</summary>
    /// <remarks>
    /// Unity compiles <c>Runtime</c>, <c>Editor</c>, <c>Tests</c>, the samples and the validation scripts that <c>prepare-package.py</c> copies
    /// into <c>Tests/Editor</c> with these analyzers and <c>UnityHelpers.ruleset</c>, so a finding there fails the licensed run before the editor
    /// starts, while the .NET projects compile only Core and a few Editor files. Unity types resolve here only as <see cref="SourceChecks"/>
    /// declares them, so the compiler's own errors are ignored. Every Unity type that an analyzer names must be declared, and every <c>#if</c>
    /// branch that a Unity configuration takes must be taken where the analyzers check its file, or the pass names it. A rule can still miss a
    /// member that the declarations leave out or, as WUH019 did for <c>Rect</c>, report a finding that Unity does not: declare that member.
    /// </remarks>
    internal sealed class UnityAnalyzers
    {
        // scripts/unity/prepare-package.py copies this file into every assembly that Unity compiles.
        private const string Suppressions = ".net-tests/WuhSuppressions.cs";

        public static readonly string[] Scope = { "Runtime", "Editor", "Tests", "Samples~" };

        // Unity 2021.3 needs the older NUnit analyzer, so Unity loads this one, not the one the .NET tests use.
        private static readonly string[] Names = { "WallstopStudios.UnityHelpers.Analyzers.dll", "nunit.analyzers.dll" };

        // prepare-package.py copies these validation scripts into Tests/Editor, where Unity compiles them with the tests; run_checks.py holds the two lists equal.
        private static readonly Dictionary<string, string> Copies = new(StringComparer.Ordinal)
        {
            [".net-tests/UnityValidation/AnalyzerActivation.cs"] = "Tests/Editor",
            [".net-tests/UnityValidation/EditModeRun.cs"] = "Tests/Editor",
            [".net-tests/UnityValidation/GraphSignalFixture.cs"] = "Tests/Editor",
            [".net-tests/UnityValidation/MixMonitorFixture.cs"] = "Tests/Editor",
        };

        // The IL2CPP allocation lane drops these tests' platforms and builds them into a standalone player; run_checks.py holds them to ALLOCATION_SUITE.
        private static readonly HashSet<string> PlayerTests = new(StringComparer.Ordinal)
        {
            "Tests/Editor/Core/AllocationCounter.cs",
            "Tests/Editor/Core/StructKeyAllocationTests.cs",
            "Tests/Editor/Core/MusicDuckStackTests.cs",
            "Tests/Editor/Core/Dsp/DspWarmCacheTests.cs",
            "Tests/Editor/Core/Dsp/DspClockPatternLoopTests.cs",
            "Tests/Editor/Core/Dsp/DspLiveVoiceCoreTests.cs",
            "Tests/Editor/Core/Dsp/CrossPlatformFixtureCatalog.cs",
            "Tests/Editor/Core/Dsp/CrossPlatformFixtureReferences.cs",
            "Tests/Editor/Core/Dsp/CrossPlatformTierTests.cs",
            "Tests/Editor/Unity/AllocationTests.cs",
            "Tests/Editor/Unity/MadeObjects.cs",
        };

        // The symbol that marks each assembly definition platform in a SourceChecks configuration.
        private static readonly Dictionary<string, string> PlatformSymbols = new(StringComparer.Ordinal)
        {
            ["Editor"] = "UNITY_EDITOR",
            ["Android"] = "UNITY_ANDROID",
            ["WebGL"] = "UNITY_WEBGL",
            ["LinuxStandalone64"] = "UNITY_STANDALONE",
            ["macOSStandalone"] = "UNITY_STANDALONE",
            ["WindowsStandalone64"] = "UNITY_STANDALONE",
        };

        // Symbols that vary among one platform's Unity compiles; a branch one of them selects must be taken where the analyzers check its file.
        private static readonly string[] Varying =
        {
            "UNITY_2022_3_OR_NEWER",
            "UNITY_EDITOR_WIN",
            "UNITY_STANDALONE",
            "UNITY_WEBGL",
            "UNITY_ANDROID",
            "DXMESSAGING_PRESENT",
            "WALLSTOP_UNITY_HELPERS_PRESENT",
            "DXAUDIO_PHYSICS_3D",
            "DXAUDIO_PHYSICS_2D",
            "DEBUG",
            "UNITY_INCLUDE_TESTS",
        };

        // A type name that an analyzer holds as a string is one its rules look up.
        private static readonly Regex UnityName = new(@"^Unity(Engine|Editor)(\.[A-Za-z_][A-Za-z0-9_]*)+$", RegexOptions.CultureInvariant);

        // Only the text of Roslyn's report names the place that an analyzer failed on. The start of the code comes before it and can look like a place, so the last one counts.
        private static readonly Regex FailedOn = new(
            @"SyntaxTree: (?<path>.+?)\r?\nSyntaxNode: [\s\S]*\]@\[\d+\.\.\d+\) \((?<line>\d+),(?<column>\d+)\)-\(",
            RegexOptions.CultureInvariant
        );

        private readonly HashSet<string> _checked = new(StringComparer.Ordinal);
        private readonly Dictionary<string, JsonElement?> _definitions = new(StringComparer.Ordinal);

        // Each #if branch of a file the analyzers check: whether a Unity compile of the file can take it, and whether a configuration that they check takes it.
        private readonly Dictionary<string, (string Path, bool Reachable, bool Checked)> _branches = new(StringComparer.Ordinal);
        private readonly ImmutableArray<DiagnosticAnalyzer> _analyzers;
        private readonly ReportDiagnostic _general;
        private readonly ImmutableDictionary<string, ReportDiagnostic> _specific;
        private readonly string[] _unityNames;

        private UnityAnalyzers(ImmutableArray<DiagnosticAnalyzer> analyzers, ReportDiagnostic general, ImmutableDictionary<string, ReportDiagnostic> specific, string[] unityNames)
        {
            _analyzers = analyzers;
            _general = general;
            _specific = specific;
            _unityNames = unityNames;
        }

        public static UnityAnalyzers Load(string directory, string ruleset)
        {
            ImmutableArray<DiagnosticAnalyzer>.Builder analyzers = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
            SortedSet<string> unityNames = new(StringComparer.Ordinal);
            foreach (string name in Names)
            {
                string path = Path.Combine(directory, name);
                Type[] types;
                try
                {
                    types = Assembly.LoadFrom(path).GetTypes();
                }
                catch (ReflectionTypeLoadException error)
                {
                    // Code fixes need Roslyn's workspace layer, which the checks do not load; analyzers do not. The metadata check below finds an analyzer that failed.
                    types = error.Types.Where(type => type != null).ToArray();
                }

                HashSet<string> loaded = new(StringComparer.Ordinal);
                foreach (Type type in types)
                {
                    DiagnosticAnalyzerAttribute target = type.GetCustomAttribute<DiagnosticAnalyzerAttribute>();
                    if (!type.IsAbstract && target != null)
                    {
                        loaded.Add(type.FullName);
                        if (target.Languages.Contains(LanguageNames.CSharp))
                        {
                            analyzers.Add((DiagnosticAnalyzer)Activator.CreateInstance(type));
                        }
                    }
                }

                using FileStream stream = File.OpenRead(path);
                using PEReader image = new(stream);
                MetadataReader metadata = image.GetMetadataReader();
                string[] failed = DeclaredAnalyzers(metadata).Where(type => !loaded.Contains(type)).ToArray();
                if (loaded.Count == 0 || 0 < failed.Length)
                {
                    throw new InvalidOperationException(
                        $"{name} declares analyzers that did not load, so the Unity analyzer pass would skip their rules: {(0 < failed.Length ? string.Join(", ", failed) : "it loaded none")}."
                    );
                }

                unityNames.UnionWith(UserStrings(metadata).Where(value => UnityName.IsMatch(value)));
            }

            RuleSet rules = RuleSet.LoadEffectiveRuleSetFromFile(ruleset);
            return new UnityAnalyzers(analyzers.ToImmutable(), rules.GeneralDiagnosticOption, rules.SpecificDiagnosticOptions, unityNames.ToArray());
        }

        private static IEnumerable<string> DeclaredAnalyzers(MetadataReader metadata)
        {
            foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
            {
                TypeDefinition type = metadata.GetTypeDefinition(handle);
                if (
                    (type.Attributes & TypeAttributes.Abstract) == 0
                    && type.GetCustomAttributes().Any(attribute => IsAnalyzerAttribute(metadata, metadata.GetCustomAttribute(attribute)))
                )
                {
                    yield return FullName(metadata, type);
                }
            }
        }

        private static bool IsAnalyzerAttribute(MetadataReader metadata, CustomAttribute attribute)
        {
            EntityHandle owner = attribute.Constructor.Kind switch
            {
                HandleKind.MemberReference => metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
                HandleKind.MethodDefinition => metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
                _ => new EntityHandle(),
            };
            return owner.Kind switch
            {
                HandleKind.TypeReference => metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)owner).Name) == nameof(DiagnosticAnalyzerAttribute),
                HandleKind.TypeDefinition => metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)owner).Name) == nameof(DiagnosticAnalyzerAttribute),
                _ => false,
            };
        }

        private static string FullName(MetadataReader metadata, TypeDefinition type)
        {
            string name = metadata.GetString(type.Name);
            if (!type.GetDeclaringType().IsNil)
            {
                return FullName(metadata, metadata.GetTypeDefinition(type.GetDeclaringType())) + "+" + name;
            }

            string space = metadata.GetString(type.Namespace);
            return space.Length == 0 ? name : space + "." + name;
        }

        private static IEnumerable<string> UserStrings(MetadataReader metadata)
        {
            if (metadata.GetHeapSize(HeapIndex.UserString) <= 1)
            {
                yield break;
            }

            for (UserStringHandle handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
            {
                yield return metadata.GetUserString(handle);
            }
        }

        private static bool InScope(string path)
        {
            return Copies.ContainsKey(path) || Scope.Any(directory => path.StartsWith(directory + "/", StringComparison.Ordinal));
        }

        /*
            Unity compiles a file only into the assembly of the nearest assembly definition above it, and only on that definition's
            platforms and when its define constraints hold. A file with no definition, such as a sample, compiles everywhere.
        */
        private static bool Compiles(JsonElement? definition, string[] symbols, bool anyPlatform)
        {
            if (definition == null)
            {
                return true;
            }

            // The editor compiles for the Editor platform whatever its build target, and a player never does.
            bool editor = symbols.Contains("UNITY_EDITOR", StringComparer.Ordinal);
            bool Defined(string platform)
            {
                if (!PlatformSymbols.TryGetValue(platform, out string symbol))
                {
                    throw new InvalidOperationException($"The Unity analyzer pass has no symbol for the assembly definition platform '{platform}'. Add it to PlatformSymbols.");
                }

                return platform == "Editor" ? editor : !editor && symbols.Contains(symbol, StringComparer.Ordinal);
            }

            string[] included = Strings(definition.Value, "includePlatforms");
            string[] excluded = Strings(definition.Value, "excludePlatforms");
            return (anyPlatform || ((included.Length == 0 || included.Any(Defined)) && !excluded.Any(Defined)))
                && Strings(definition.Value, "defineConstraints")
                    .All(constraint =>
                        constraint
                            .Split("||")
                            .Select(term => term.Trim())
                            .Any(term => term.StartsWith('!') ? !symbols.Contains(term.Substring(1), StringComparer.Ordinal) : symbols.Contains(term, StringComparer.Ordinal))
                    );
        }

        private static JsonElement? FindDefinition(string root, string directory)
        {
            while (true)
            {
                string folder = Path.Combine(root, directory);
                if (Directory.Exists(folder) && 0 < Directory.GetFiles(folder, "*.asmref").Length)
                {
                    throw new InvalidOperationException(
                        $"{directory} holds an assembly definition reference, which the Unity analyzer pass does not follow. Teach UnityAnalyzers.FindDefinition to."
                    );
                }

                string definition = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.asmdef").SingleOrDefault() : null;
                if (definition != null)
                {
                    using JsonDocument document = JsonDocument.Parse(
                        File.ReadAllText(definition),
                        new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }
                    );
                    return document.RootElement.Clone();
                }

                if (directory.Length == 0)
                {
                    return null;
                }

                directory = Path.GetDirectoryName(directory) ?? "";
            }
        }

        private static string[] Strings(JsonElement definition, string name)
        {
            return definition.TryGetProperty(name, out JsonElement values) ? values.EnumerateArray().Select(value => value.GetString()).ToArray() : Array.Empty<string>();
        }

        // A name resolves as a type, as a type nested in the type its last dot follows, or as a namespace.
        private static bool Resolves(CSharpCompilation compilation, string name)
        {
            int dot = name.LastIndexOf('.');
            if (compilation.GetTypeByMetadataName(name) != null || (0 < dot && compilation.GetTypeByMetadataName(name.Substring(0, dot) + "+" + name.Substring(dot + 1)) != null))
            {
                return true;
            }

            INamespaceSymbol space = compilation.GlobalNamespace;
            foreach (string part in name.Split('.'))
            {
                space = space?.GetNamespaceMembers().FirstOrDefault(member => member.Name == part);
            }

            return space != null;
        }

        // Roslyn counts lines and columns from 0.
        private static int Position(Group number)
        {
            return int.Parse(number.Value, CultureInfo.InvariantCulture) + 1;
        }

        // Runs the analyzers over what Unity's compile of the configuration that symbols name holds: its files, the Unity types and the suppressions.
        public void Check(string root, CSharpCompilation compilation, string[] symbols, ISet<string> findings)
        {
            foreach (string name in _unityNames.Where(name => !Resolves(compilation, name)))
            {
                findings.Add(
                    $"SourceChecks.UnityTypes: [unity-stub] The analyzers look up {name}, which SourceChecks.UnityTypes does not declare, so the rules that need it see nothing. "
                        + "Declare it with its Unity base type (#476)."
                );
            }

            SyntaxTree[] compiled = compilation
                .SyntaxTrees.Where(tree =>
                    tree.FilePath.Length == 0
                    || tree.FilePath == Suppressions
                    || (InScope(tree.FilePath) && Compiles(Definition(root, tree.FilePath), symbols, PlayerTests.Contains(tree.FilePath)))
                )
                .ToArray();
            foreach (SyntaxTree tree in compiled.Where(tree => InScope(tree.FilePath)))
            {
                _checked.Add(tree.FilePath);
                if (!tree.GetRoot().ContainsDirectives)
                {
                    continue;
                }

                Branches(tree, true);
                foreach (string symbol in Varying)
                {
                    string[] varied = symbols.Contains(symbol, StringComparer.Ordinal) ? symbols.Where(defined => defined != symbol).ToArray() : symbols.Append(symbol).ToArray();
                    if (Compiles(Definition(root, tree.FilePath), varied, PlayerTests.Contains(tree.FilePath)))
                    {
                        Branches(CSharpSyntaxTree.ParseText(tree.GetText(), ((CSharpParseOptions)tree.Options).WithPreprocessorSymbols(varied), tree.FilePath), false);
                    }
                }
            }

            // Unity's csc.rsp passes -warn:9999 and its ruleset makes every warning an error.
            CSharpCompilationOptions options = compilation.Options.WithWarningLevel(9999).WithGeneralDiagnosticOption(_general).WithSpecificDiagnosticOptions(_specific);

            // An analyzer that throws reports no finding of its own, so its exception is one: Unity fails on it too.
            CompilationWithAnalyzersOptions run = new(
                new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty),
                (error, analyzer, report) =>
                {
                    string text = report.GetMessage(CultureInfo.InvariantCulture);
                    Match code = FailedOn.Match(text);
                    string finding = code.Success
                        ? $"{code.Groups["path"].Value}:{Position(code.Groups["line"])}:{Position(code.Groups["column"])}: [analyzer-exception] "
                            + $"{analyzer.GetType().FullName} threw {error.GetType().Name}. Unity 2021.3 fails on it too: {error.Message}"
                        : $"Analyzer: [analyzer-exception] {string.Join(" ", text.Split('\n', StringSplitOptions.TrimEntries))}";
                    lock (findings)
                    {
                        findings.Add(finding);
                    }
                },
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false
            );
            CompilationWithAnalyzers analysis = compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(compiled).WithOptions(options).WithAnalyzers(_analyzers, run);
            foreach (Diagnostic diagnostic in analysis.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult())
            {
                FileLinePositionSpan span = diagnostic.Location.GetLineSpan();
                if (diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Location.IsInSource && InScope(span.Path))
                {
                    findings.Add($"{span.Path}:{span.StartLinePosition.Line + 1}:{span.StartLinePosition.Character + 1}: [{diagnostic.Id}] {diagnostic.GetMessage()}");
                }
            }
        }

        // A file or a branch that no configuration compiles is never checked, so it is a finding: it needs a symbol that no configuration defines.
        public void ReportCoverage(IEnumerable<string> paths, ISet<string> findings)
        {
            foreach (string path in paths.Where(path => InScope(path) && !_checked.Contains(path)))
            {
                findings.Add(
                    $"{path}:1:1: [unity-unchecked] No configuration in SourceChecks.Configurations compiles this file's assembly, so Unity's analyzers never check it here. "
                        + "Add the symbols that its assembly definition needs to a configuration (#476)."
                );
            }

            findings.UnionWith(_branches.Where(branch => branch.Value.Reachable && !branch.Value.Checked).Select(branch => branch.Key));
        }

        private void Branches(SyntaxTree tree, bool configured)
        {
            foreach (BranchingDirectiveTriviaSyntax branch in tree.GetRoot().DescendantTrivia().Select(trivia => trivia.GetStructure()).OfType<BranchingDirectiveTriviaSyntax>())
            {
                string key =
                    $"{SourceChecks.Location(branch)}: [unity-branch] '{branch.ToString().Trim()}' is taken in a Unity compile of this file that no configuration matches, so Unity's analyzers never check it here. "
                    + "Add a configuration to SourceChecks.Configurations that takes it, or remove the branch (#476).";
                _branches.TryGetValue(key, out (string Path, bool Reachable, bool Checked) seen);
                _branches[key] = (tree.FilePath, seen.Reachable || branch.BranchTaken, seen.Checked || (configured && branch.BranchTaken));
            }
        }

        // The assembly definition that governs path, read once for each folder: a process checks one root.
        private JsonElement? Definition(string root, string path)
        {
            string directory = Copies.TryGetValue(path, out string folder) ? folder : Path.GetDirectoryName(path) ?? "";
            if (!_definitions.TryGetValue(directory, out JsonElement? definition))
            {
                definition = FindDefinition(root, directory);
                _definitions[directory] = definition;
            }

            return definition;
        }
    }
}
