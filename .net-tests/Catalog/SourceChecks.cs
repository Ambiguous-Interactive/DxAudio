namespace WallstopStudios.DxAudio.Tooling
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /// <summary>Compiles the repository's C# sources once per preprocessor configuration and runs each source rule on the trees in its scope.</summary>
    /// <remarks>
    /// Each finding reads <c>path:line:column: [rule] message</c>. Unity, NUnit and optional-package types do not resolve here, so
    /// <see cref="UnityTypes"/> declares the Unity types a rule must see. Each <c>#if</c> branch must be active in one of
    /// <see cref="Configurations"/>, or the check names it.
    /// </remarks>
    internal static class SourceChecks
    {
        private const string UnityTypes =
            @"namespace UnityEngine
{
    public class Object { }
    public class Component : Object { }
    public class Behaviour : Component { }
    public class MonoBehaviour : Behaviour { }
    public class ScriptableObject : Object { }
    public class Transform : Component { }
}

namespace UnityEngine.Audio
{
    public class AudioMixerGroup : UnityEngine.Object { }
}

namespace UnityEditor
{
    public class Editor : UnityEngine.ScriptableObject { }
    public class EditorWindow : UnityEngine.ScriptableObject { }
}";

        // run_checks.py copies this tree to the root of its control run.
        private const string ControlTree = ".net-tests/Catalog/Controls/";

        // Plain .NET in Debug IL (the second .net-tests pass), a WebGL player, and a Windows editor with DxMessaging.
        private static readonly string[][] Configurations =
        {
            new[] { "DEBUG" },
            new[] { "UNITY_5_3_OR_NEWER", "UNITY_WEBGL" },
            new[] { "UNITY_5_3_OR_NEWER", "UNITY_EDITOR", "UNITY_EDITOR_WIN", "UNITY_2022_3_OR_NEWER", "DXMESSAGING_PRESENT" },
        };

        // listed is the set of files the run must read. For the package, run_checks.py passes the .cs files that git lists outside the control tree.
        public static int Run(string root, string[] listed)
        {
            string[] paths = GenericNullTests
                .Scope.Union(StructDefaults.Scope)
                .SelectMany(directory => Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
                .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'))
                .Where(path => !path.StartsWith(ControlTree, StringComparison.Ordinal) && !path.Split('/').Any(part => part is "bin" or "obj"))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            MetadataReference[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator)
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
                .ToArray();
            SortedSet<string> findings = new(StringComparer.Ordinal);
            Dictionary<string, bool> branches = new(StringComparer.Ordinal);
            Dictionary<string, string> kept = new(StringComparer.Ordinal);
            findings.UnionWith(
                listed
                    .Except(paths, StringComparer.Ordinal)
                    .Select(path =>
                        $"{path}:1:1: [skipped] git lists this file, but the source checks skip it. Add its directory to StructDefaults.Scope, or ignore it in .gitignore if it is build output."
                    )
            );
            findings.UnionWith(
                paths
                    .Except(listed, StringComparer.Ordinal)
                    .Select(path =>
                        $"{path}:1:1: [unlisted] the source checks read this file, but git does not list it: it is ignored, or in a nested repository or a linked folder. Skip it in SourceChecks.Run, or let git list it."
                    )
            );

            foreach (string[] symbols in Configurations)
            {
                CSharpParseOptions options = new(LanguageVersion.CSharp9, preprocessorSymbols: symbols);
                SyntaxTree[] trees = paths.Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, path)), options, path)).ToArray();
                CSharpCompilation compilation = CSharpCompilation.Create(
                    "SourceChecks",
                    trees.Append(CSharpSyntaxTree.ParseText(UnityTypes, options)),
                    references,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                );

                foreach (SyntaxTree tree in trees)
                {
                    foreach (
                        BranchingDirectiveTriviaSyntax branch in tree.GetRoot().DescendantTrivia().Select(trivia => trivia.GetStructure()).OfType<BranchingDirectiveTriviaSyntax>()
                    )
                    {
                        string key =
                            $"{Location(branch)}: [branch] '{branch.ToString().Trim()}' is inactive in every configuration, so the source checks cannot see it. "
                            + "Add a configuration to SourceChecks.Configurations, or remove the branch.";
                        branches[key] = (branches.TryGetValue(key, out bool taken) && taken) || branch.BranchTaken;
                    }

                    SemanticModel model = compilation.GetSemanticModel(tree);
                    if (InScope(tree, GenericNullTests.Scope))
                    {
                        GenericNullTests.Check(tree, model, findings);
                    }

                    if (InScope(tree, StructDefaults.Scope))
                    {
                        StructDefaults.Check(tree, model, findings, kept);
                    }
                }
            }

            findings.UnionWith(branches.Where(branch => !branch.Value).Select(branch => branch.Key));
            foreach (string finding in findings)
            {
                Console.WriteLine(finding);
            }

            int enums = kept.Values.Count(kind => kind == "enum");
            Console.WriteLine($"Kept default for {enums} enum and {kept.Count - enums} type-parameter values, as rule 18 allows.");
            if (0 < findings.Count)
            {
                return 1;
            }

            Console.WriteLine($"Checked {paths.Length} files: no null test on a type parameter that can be a struct, and no default that rule 18 replaces.");
            return 0;
        }

        public static string Location(SyntaxNode node)
        {
            FileLinePositionSpan span = node.GetLocation().GetLineSpan();
            return $"{span.Path}:{span.StartLinePosition.Line + 1}:{span.StartLinePosition.Character + 1}";
        }

        private static bool InScope(SyntaxTree tree, string[] scope)
        {
            return scope.Any(directory => tree.FilePath.StartsWith(directory + "/", StringComparison.Ordinal));
        }
    }
}
