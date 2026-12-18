namespace WallstopStudios.DxAudio.Tooling
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Immutable;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using System.Text.Json;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.Diagnostics;

    /// <summary>Runs the pinned WUH and NUnit analyzers that Unity loads over the C# that Unity compiles, under the ruleset Unity uses (#476).</summary>
    /// <remarks>
    /// Unity compiles <c>Runtime</c>, <c>Editor</c>, <c>Tests</c> and the samples with these analyzers and <c>UnityHelpers.ruleset</c>, so a
    /// finding there fails the licensed run before the editor starts, while the .NET projects compile only Core and a few Editor files. Unity
    /// types resolve here only as <see cref="SourceChecks"/> declares them, so the compiler's own errors are ignored. A rule that needs an
    /// undeclared Unity type or member can miss a finding that Unity reports or, as WUH019 did for <c>Rect</c>, report one that Unity does not:
    /// declare that type or member.
    /// </remarks>
    internal sealed class UnityAnalyzers
    {
        // scripts/unity/prepare-package.py copies this file into every assembly that Unity compiles.
        private const string Suppressions = ".net-tests/WuhSuppressions.cs";

        public static readonly string[] Scope = { "Runtime", "Editor", "Tests", "Samples~" };

        // Unity 2021.3 needs the older NUnit analyzer, so Unity loads this one, not the one the .NET tests use.
        private static readonly string[] Names = { "WallstopStudios.UnityHelpers.Analyzers.dll", "nunit.analyzers.dll" };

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

        private readonly HashSet<string> _checked = new(StringComparer.Ordinal);
        private readonly ImmutableArray<DiagnosticAnalyzer> _analyzers;
        private readonly ReportDiagnostic _general;
        private readonly ImmutableDictionary<string, ReportDiagnostic> _specific;

        private UnityAnalyzers(ImmutableArray<DiagnosticAnalyzer> analyzers, ReportDiagnostic general, ImmutableDictionary<string, ReportDiagnostic> specific)
        {
            _analyzers = analyzers;
            _general = general;
            _specific = specific;
        }

        public static UnityAnalyzers Load(string directory, string ruleset)
        {
            ImmutableArray<DiagnosticAnalyzer>.Builder analyzers = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
            foreach (string name in Names)
            {
                Assembly assembly = Assembly.LoadFrom(Path.Combine(directory, name));
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException error)
                {
                    // Code fixes need Roslyn's workspace layer, which the checks do not load; analyzers do not.
                    types = error.Types.Where(type => type != null).ToArray();
                }

                int before = analyzers.Count;
                foreach (Type type in types)
                {
                    DiagnosticAnalyzerAttribute target = type.GetCustomAttribute<DiagnosticAnalyzerAttribute>();
                    if (!type.IsAbstract && target != null && target.Languages.Contains(LanguageNames.CSharp))
                    {
                        analyzers.Add((DiagnosticAnalyzer)Activator.CreateInstance(type));
                    }
                }

                if (analyzers.Count == before)
                {
                    throw new InvalidOperationException($"{name} holds no C# analyzer, so the Unity analyzer pass would check nothing.");
                }
            }

            RuleSet rules = RuleSet.LoadEffectiveRuleSetFromFile(ruleset);
            return new UnityAnalyzers(analyzers.ToImmutable(), rules.GeneralDiagnosticOption, rules.SpecificDiagnosticOptions);
        }

        private static bool InScope(string path)
        {
            return Scope.Any(directory => path.StartsWith(directory + "/", StringComparison.Ordinal));
        }

        /*
            Unity compiles a file only into the assembly of the nearest assembly definition above it, and only on that definition's
            platforms and when its define constraints hold. A file with no definition, such as a sample, compiles everywhere.
        */
        private static bool Compiles(string root, string path, string[] symbols)
        {
            JsonElement? definition = Definition(root, Path.GetDirectoryName(path) ?? "");
            if (definition == null)
            {
                return true;
            }

            bool Defined(string platform)
            {
                if (!PlatformSymbols.TryGetValue(platform, out string symbol))
                {
                    throw new InvalidOperationException($"The Unity analyzer pass has no symbol for the assembly definition platform '{platform}'. Add it to PlatformSymbols.");
                }

                return symbols.Contains(symbol, StringComparer.Ordinal);
            }

            string[] included = Strings(definition.Value, "includePlatforms");
            string[] excluded = Strings(definition.Value, "excludePlatforms");
            return (included.Length == 0 || included.Any(Defined))
                && !excluded.Any(Defined)
                && Strings(definition.Value, "defineConstraints")
                    .All(constraint =>
                        constraint
                            .Split("||")
                            .Select(term => term.Trim())
                            .Any(term => term.StartsWith('!') ? !symbols.Contains(term.Substring(1), StringComparer.Ordinal) : symbols.Contains(term, StringComparer.Ordinal))
                    );
        }

        private static JsonElement? Definition(string root, string directory)
        {
            while (true)
            {
                string folder = Path.Combine(root, directory);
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

        // Runs the analyzers over what Unity's compile of the configuration that symbols name holds: its files, the Unity types and the suppressions.
        public void Check(string root, CSharpCompilation compilation, string[] symbols, ISet<string> findings)
        {
            SyntaxTree[] compiled = compilation
                .SyntaxTrees.Where(tree => tree.FilePath.Length == 0 || tree.FilePath == Suppressions || (InScope(tree.FilePath) && Compiles(root, tree.FilePath, symbols)))
                .ToArray();
            _checked.UnionWith(compiled.Select(tree => tree.FilePath));

            // Unity's csc.rsp passes -warn:9999 and its ruleset makes every warning an error.
            CSharpCompilationOptions options = compilation.Options.WithWarningLevel(9999).WithGeneralDiagnosticOption(_general).WithSpecificDiagnosticOptions(_specific);

            // An analyzer that throws reports no finding of its own, so its exception is one: Unity fails on it too.
            CompilationWithAnalyzersOptions run = new(
                new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty),
                (error, analyzer, _) =>
                {
                    lock (findings)
                    {
                        findings.Add($"{analyzer.GetType().FullName}: [analyzer-exception] {error.GetType().Name}: {error.Message}");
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

        // A file that no configuration compiles is never checked, so it is a finding: its assembly needs a symbol that no configuration defines.
        public void ReportUnchecked(IEnumerable<string> paths, ISet<string> findings)
        {
            foreach (string path in paths.Where(path => InScope(path) && !_checked.Contains(path)))
            {
                findings.Add(
                    $"{path}:1:1: [unity-unchecked] No configuration in SourceChecks.Configurations compiles this file's assembly, so Unity's analyzers never check it here. "
                        + "Add the symbols that its assembly definition needs to a configuration (#476)."
                );
            }
        }
    }
}
