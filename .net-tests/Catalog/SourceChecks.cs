namespace WallstopStudios.DxAudio.Tooling
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;
    using Microsoft.CodeAnalysis.Text;

    /// <summary>Compiles the C# files it is given once per preprocessor configuration and runs the source rules on them.</summary>
    /// <remarks>
    /// Each finding reads <c>path:line:column: [rule] message</c>. Unity and optional-package types do not resolve here, so
    /// <see cref="UnityTypes"/> declares the Unity types and members a rule must see; NUnit resolves through the project's reference. Each
    /// <c>#if</c> branch must be active in one of <see cref="Configurations"/>, or the check names it.
    /// </remarks>
    internal static class SourceChecks
    {
        private const string UnityTypes =
            @"namespace UnityEngine
{
    public class Object
    {
        public string name { get; set; }
    }

    public class Component : Object
    {
        public T GetComponent<T>() => throw null;
        public Component GetComponent(System.Type type) => throw null;
        public Component GetComponent(string type) => throw null;
        public bool TryGetComponent<T>(out T component) => throw null;
    }

    public sealed class GameObject : Object
    {
        public T GetComponent<T>() => throw null;
        public Component GetComponent(System.Type type) => throw null;
        public Component GetComponent(string type) => throw null;
        public bool TryGetComponent<T>(out T component) => throw null;
    }

    public class Behaviour : Component { }

    public class MonoBehaviour : Behaviour
    {
        public Coroutine StartCoroutine(System.Collections.IEnumerator routine) => throw null;
        public Coroutine StartCoroutine(string methodName) => throw null;
        public Coroutine StartCoroutine(string methodName, object value) => throw null;
        public void StopCoroutine(Coroutine routine) { }
        public void StopCoroutine(System.Collections.IEnumerator routine) { }
        public void StopCoroutine(string methodName) { }
        public void StopAllCoroutines() { }
    }

    public class YieldInstruction { }
    public sealed class Coroutine : YieldInstruction { }
    public class ScriptableObject : Object { }
    public class Transform : Component { }
    public class AudioBehaviour : Behaviour { }
    public sealed class AudioSource : AudioBehaviour { }
    public sealed class AudioListener : AudioBehaviour { }
    public sealed class AudioLowPassFilter : Behaviour { }
    public sealed class AudioHighPassFilter : Behaviour { }
    public sealed class AudioChorusFilter : Behaviour { }
    public sealed class AudioDistortionFilter : Behaviour { }
    public sealed class AudioEchoFilter : Behaviour { }
    public sealed class AudioReverbFilter : Behaviour { }
    public sealed class AudioReverbZone : Behaviour { }
    public sealed class AudioClip : Audio.AudioResource { }
    public sealed class Camera : Behaviour { }
    public sealed class GUISkin : ScriptableObject { }
    public class Texture : Object { }
    public sealed class Texture2D : Texture { }
    public class RenderTexture : Texture { }
    public class Collider : Component { }
    public class Collider2D : Behaviour { }
    public class Joint2D : Behaviour { }
    public class Collision { }
    public class Collision2D { }
    public class ControllerColliderHit { }

    // Unity 6000 removed the legacy networking types, but the analyzers still look them up for message signatures.
    public class BitStream { }
    public enum MasterServerEvent { }
    public enum NetworkConnectionError { }
    public enum NetworkDisconnection { }
    public struct NetworkMessageInfo { }
    public struct NetworkPlayer { }

    public sealed class SerializeField : System.Attribute { }
    public sealed class SerializeReference : System.Attribute { }

    public struct Rect
    {
        public float xMin { get; set; }
        public float xMax { get; set; }
        public float yMin { get; set; }
        public float yMax { get; set; }
    }

    // The members with no Unity value type. WUH005 sees a call to UnityEngine.Random only where its member resolves.
    public static class Random
    {
        public static float value => 0f;
        public static int seed { get; set; }
        public static State state { get; set; }
        public static void InitState(int seed) { }
        public static float Range(float minInclusive, float maxInclusive) => minInclusive;
        public static int Range(int minInclusive, int maxExclusive) => minInclusive;

        public struct State { }
    }

    public static class Mathf
    {
        public static int FloorToInt(float f) => 0;
        public static int CeilToInt(float f) => 0;
        public static int RoundToInt(float f) => 0;
        public static float Clamp(float value, float min, float max) => value;
        public static int Clamp(int value, int min, int max) => value;
        public static float Clamp01(float value) => value;
        public static float Max(float a, float b) => a;
        public static int Max(int a, int b) => a;
        public static float Min(float a, float b) => a;
        public static int Min(int a, int b) => a;
        public static bool Approximately(float a, float b) => false;
    }
}

namespace UnityEngine.Audio
{
    public abstract class AudioResource : UnityEngine.Object { }
    public class AudioMixer : UnityEngine.Object { }
    public class AudioMixerGroup : UnityEngine.Object { }
    public class AudioMixerSnapshot : UnityEngine.Object { }
}

namespace UnityEngine.UIElements
{
    public class StyleSheet : UnityEngine.ScriptableObject { }
}

namespace UnityEditor
{
    public class Editor : UnityEngine.ScriptableObject { }
    public class EditorWindow : UnityEngine.ScriptableObject { }
    public class SearchableEditorWindow : EditorWindow { }
    public class SceneView : SearchableEditorWindow { }
    public class ScriptableSingleton<T> : UnityEngine.ScriptableObject { }
    public class SerializedProperty { }
    public class EditorUserBuildSettings : UnityEngine.Object { }
    public class AssetImporter : UnityEngine.Object { }
    public sealed class AudioImporter : AssetImporter { }
    public sealed class TextureImporter : AssetImporter { }
}

namespace UnityEditor.Build.Reporting
{
    public sealed class BuildReport : UnityEngine.Object { }
}

namespace WallstopStudios.UnityHelpers.Core.Random
{
    public readonly struct RandomState
    {
        public ulong State1 => 0UL;
        public ulong State2 => 0UL;
        public uint BitBuffer => 0U;
        public int BitCount => 0;
        public uint ByteBuffer => 0U;
        public int ByteCount => 0;
        public double? Gaussian => null;
        public System.Collections.Generic.IReadOnlyList<byte> PayloadBytes => null;
    }

    public interface IRandom
    {
        RandomState InternalState { get; }
        IRandom Copy();
        double NextDouble();
    }

    public sealed class UnityRandom : IRandom
    {
        public RandomState InternalState => new();
        public IRandom Copy() => this;
        public double NextDouble() => 0d;
    }
}";

        /*
            Plain .NET Debug IL, Android dev player with the optional packages, 2021.3 WebGL player, standalone player with the IL2CPP
            allocation tests, Windows editor with the optional packages and the tests, and 2021.3 Linux editor targeting a standalone player
            with them too. Unity CI installs DxMessaging and Unity Helpers in both editor lanes.
        */
        private static readonly string[][] Configurations =
        {
            new[] { "DEBUG" },
            new[]
            {
                "UNITY_5_3_OR_NEWER",
                "UNITY_ANDROID",
                "UNITY_2022_3_OR_NEWER",
                "DXMESSAGING_PRESENT",
                "WALLSTOP_UNITY_HELPERS_PRESENT",
                "DXAUDIO_PHYSICS_3D",
                "DXAUDIO_PHYSICS_2D",
                "DEBUG",
            },
            new[] { "UNITY_5_3_OR_NEWER", "UNITY_WEBGL" },
            new[] { "UNITY_5_3_OR_NEWER", "UNITY_STANDALONE", "UNITY_INCLUDE_TESTS" },
            new[]
            {
                "UNITY_5_3_OR_NEWER",
                "UNITY_EDITOR",
                "UNITY_EDITOR_WIN",
                "UNITY_2022_3_OR_NEWER",
                "DXMESSAGING_PRESENT",
                "WALLSTOP_UNITY_HELPERS_PRESENT",
                "DXAUDIO_PHYSICS_3D",
                "DXAUDIO_PHYSICS_2D",
                "UNITY_INCLUDE_TESTS",
            },
            new[]
            {
                "UNITY_5_3_OR_NEWER",
                "UNITY_EDITOR",
                "UNITY_EDITOR_LINUX",
                "UNITY_STANDALONE",
                "UNITY_STANDALONE_LINUX",
                "DXMESSAGING_PRESENT",
                "WALLSTOP_UNITY_HELPERS_PRESENT",
                "DXAUDIO_PHYSICS_3D",
                "DXAUDIO_PHYSICS_2D",
                "UNITY_INCLUDE_TESTS",
            },
        };

        // listed names the files to read, relative to root, and the checks read no other. For the package, run_checks.py passes the .cs files that git lists outside the control tree.
        public static int Run(string root, string[] listed, UnityAnalyzers analyzers)
        {
            string[] paths = listed.OrderBy(path => path, StringComparer.Ordinal).ToArray();
            Dictionary<string, SourceText> texts = paths.ToDictionary(path => path, path => SourceText.From(File.ReadAllText(Path.Combine(root, path))), StringComparer.Ordinal);
            MetadataReference[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator)
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
                .ToArray();
            SortedSet<string> findings = new(StringComparer.Ordinal);
            Dictionary<string, bool> branches = new(StringComparer.Ordinal);
            Dictionary<string, string> kept = new(StringComparer.Ordinal);
            foreach (string[] symbols in Configurations)
            {
                bool playerConfiguration = symbols.Contains("UNITY_5_3_OR_NEWER", StringComparer.Ordinal) && !symbols.Contains("UNITY_EDITOR", StringComparer.Ordinal);
                CSharpParseOptions options = new(LanguageVersion.CSharp9, preprocessorSymbols: symbols);
                SyntaxTree[] trees = paths.Select(path => CSharpSyntaxTree.ParseText(texts[path], options, path)).ToArray();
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

                    if (playerConfiguration && InScope(tree, PlayerInterlocked.Scope))
                    {
                        PlayerInterlocked.Check(tree, model, findings);
                    }

                    if (InScope(tree, FloatToIntCasts.Scope))
                    {
                        FloatToIntCasts.Check(tree, model, findings);
                    }

                    HashCodes.Check(tree, model, findings);
                    StructEquality.Check(tree, model, findings);

                    if (InScope(tree, PublicDocCrefs.Scope))
                    {
                        PublicDocCrefs.Check(tree, model, findings);
                    }

                    if (InScope(tree, AssetFactories.Scope))
                    {
                        AssetFactories.Check(tree, model, findings);
                    }

                    StructDefaults.Check(tree, model, findings, kept);
                    UntypedIndexes.Check(tree, model, findings);
                }

                if (symbols.Contains("UNITY_5_3_OR_NEWER", StringComparer.Ordinal))
                {
                    analyzers.Check(root, compilation, symbols, findings);
                }
            }

            analyzers.ReportCoverage(paths, findings);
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

            Console.WriteLine(
                $"Checked {paths.Length} files: no null test on a type parameter that can be a struct, no default that rule 18 replaces, "
                    + "no 64-bit Interlocked on a player path, no unguarded float-to-integer cast, no hash code made outside DxAudioHashCode, "
                    + "no struct comparison without typed equality, no doc link from a member users can reach to one they cannot, no second public asset factory, "
                    + "no index access that Unity 2021.3 gives no type, and no finding from the analyzers Unity loads."
            );
            return 0;
        }

        public static string Location(SyntaxNode node)
        {
            FileLinePositionSpan span = node.GetLocation().GetLineSpan();
            return $"{span.Path}:{span.StartLinePosition.Line + 1}:{span.StartLinePosition.Character + 1}";
        }

        /// <summary>Whether users can reach <paramref name="symbol"/>: it and every type around it are public or protected.</summary>
        public static bool Reachable(ISymbol symbol)
        {
            for (ISymbol current = symbol.OriginalDefinition; current != null && current.Kind != SymbolKind.Namespace; current = current.ContainingSymbol)
            {
                if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool InScope(SyntaxTree tree, string[] scope)
        {
            return scope.Any(directory => tree.FilePath.StartsWith(directory + "/", StringComparison.Ordinal));
        }
    }
}
