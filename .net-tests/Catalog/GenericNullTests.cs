namespace WallstopStudios.DxAudio.Tooling
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;
    using Microsoft.CodeAnalysis.Operations;

    /// <summary>Refuses a null test on a value whose type parameter can be a struct, in <c>Runtime/</c> and <c>Editor/</c> (#240).</summary>
    /// <remarks>
    /// A null test boxes such a value: <c>== null</c>, <c>!= null</c>, a <c>null</c>, <c>{ }</c> or <c>object</c> pattern, <c>is object</c>,
    /// <c>case null</c>, and <c>ReferenceEquals</c> or <c>Equals</c> with <c>null</c>, also through a cast or <c>as</c>. A null is any null constant,
    /// such as <c>default(object)</c>, or a cast or <c>as</c> of one that runs no user-defined conversion. A lone test in Debug IL runs the box,
    /// so a struct allocates on each call (#207). A test on the right of <c>TypeTraits&lt;T&gt;.CanBeNull &amp;&amp;</c> for the same <c>T</c>
    /// passes: a struct never reaches the box.
    ///
    /// Unity and optional-package types do not resolve here. The check declares the unsealed Unity classes in <see cref="UnityClasses"/>,
    /// so a constraint to one is a class constraint by its full name; any other unresolved constraint can be an interface, so it is not.
    /// Each <c>#if</c> branch must be active in one of <see cref="Configurations"/>, or the check names it.
    /// </remarks>
    internal static class GenericNullTests
    {
        private const string UnityClasses =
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

        private static readonly string[][] Configurations =
        {
            Array.Empty<string>(),
            new[] { "UNITY_5_3_OR_NEWER", "UNITY_WEBGL" },
            new[] { "UNITY_5_3_OR_NEWER", "UNITY_EDITOR", "UNITY_2022_3_OR_NEWER" },
        };

        public static int Check(string root)
        {
            string[] paths = new[] { "Runtime", "Editor" }
                .SelectMany(directory => Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            MetadataReference[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator)
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
                .ToArray();
            SortedSet<string> findings = new(StringComparer.Ordinal);
            Dictionary<string, bool> branches = new(StringComparer.Ordinal);

            foreach (string[] symbols in Configurations)
            {
                CSharpParseOptions options = new(LanguageVersion.CSharp9, preprocessorSymbols: symbols);
                SyntaxTree[] trees = paths
                    .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), options, Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')))
                    .ToArray();
                CSharpCompilation compilation = CSharpCompilation.Create(
                    "GenericNullTests",
                    trees.Append(CSharpSyntaxTree.ParseText(UnityClasses, options)),
                    references,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                );

                foreach (SyntaxTree tree in trees)
                {
                    SyntaxNode treeRoot = tree.GetRoot();
                    foreach (BranchingDirectiveTriviaSyntax branch in treeRoot.DescendantTrivia().Select(trivia => trivia.GetStructure()).OfType<BranchingDirectiveTriviaSyntax>())
                    {
                        string key =
                            $"{Location(branch)}: '{branch.ToString().Trim()}' is inactive in every configuration, so the check cannot see it. "
                            + "Add a configuration to GenericNullTests.Configurations, or remove the branch.";
                        branches[key] = (branches.TryGetValue(key, out bool taken) && taken) || branch.BranchTaken;
                    }

                    SemanticModel model = compilation.GetSemanticModel(tree);
                    foreach (SyntaxNode node in treeRoot.DescendantNodes())
                    {
                        SyntaxNode test = node is PatternSyntax ? node.Ancestors().First(ancestor => ancestor is not PatternSyntax) : node;
                        SyntaxNode whole = Whole(test);
                        if (Tested(node, test, model) is ITypeParameterSymbol parameter && !parameter.IsReferenceType && !Guarded(whole, parameter, model))
                        {
                            string unresolved = parameter.ConstraintTypes.FirstOrDefault(constraint => constraint.TypeKind == TypeKind.Error)?.ToDisplayString();
                            findings.Add(
                                $"{Location(whole)}: '{whole}' tests a {parameter.Name} for null, and {parameter.Name} can be a struct, so the test boxes it (#207). "
                                    + $"Put the test on the right of 'TypeTraits<{parameter.Name}>.CanBeNull &&', or constrain {parameter.Name} to a class."
                                    + (unresolved == null ? string.Empty : $" If '{unresolved}' is a Unity class, declare it in GenericNullTests.UnityClasses.")
                            );
                        }
                    }
                }
            }

            findings.UnionWith(branches.Where(branch => !branch.Value).Select(branch => branch.Key));
            foreach (string finding in findings)
            {
                Console.WriteLine(finding);
            }

            if (0 < findings.Count)
            {
                return 1;
            }

            Console.WriteLine($"Checked {paths.Length} files: no null test on a type parameter that can be a struct.");
            return 0;
        }

        private static ITypeSymbol Tested(SyntaxNode node, SyntaxNode test, SemanticModel model)
        {
            switch (node)
            {
                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression):
                    return Other(binary.Left, binary.Right, model);
                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.IsExpression) && (IsObject(binary.Right, model) || IsNull(binary.Right, model)):
                    return TypeOf(binary.Left, model);
                case InvocationExpressionSyntax call
                    when call.ArgumentList.Arguments.Count == 2
                        && model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "ReferenceEquals" or "Equals", IsStatic: true } method
                        && method.ContainingType.SpecialType == SpecialType.System_Object:
                    return Other(call.ArgumentList.Arguments[0].Expression, call.ArgumentList.Arguments[1].Expression, model);
                case PatternSyntax pattern when TestsNull(pattern, model):
                    ITypeSymbol input = (model.GetOperation(pattern) as IPatternOperation)?.InputType;
                    return input is not ITypeParameterSymbol && Value(test) is ExpressionSyntax value ? TypeOf(value, model) : input;
                case CaseSwitchLabelSyntax label when IsNull(label.Value, model):
                    return TypeOf(Value(label), model);
                default:
                    return null;
            }
        }

        private static bool TestsNull(PatternSyntax pattern, SemanticModel model)
        {
            return pattern switch
            {
                ConstantPatternSyntax constant => IsNull(constant.Expression, model),
                RecursivePatternSyntax recursive => recursive.Type == null && recursive.PositionalPatternClause == null && recursive.PropertyPatternClause.Subpatterns.Count == 0,
                TypePatternSyntax type => IsObject(type.Type, model),
                DeclarationPatternSyntax declaration => IsObject(declaration.Type, model),
                _ => false,
            };
        }

        // A null pattern inside a property or positional pattern reports at, and looks for its guard from, the expression that holds it.
        private static SyntaxNode Whole(SyntaxNode test)
        {
            return test is SubpatternSyntax
                ? test.Ancestors().First(ancestor => ancestor is not (PatternSyntax or SubpatternSyntax or PropertyPatternClauseSyntax or PositionalPatternClauseSyntax))
                : test;
        }

        private static ExpressionSyntax Value(SyntaxNode test)
        {
            return test switch
            {
                IsPatternExpressionSyntax isPattern => isPattern.Expression,
                SwitchExpressionArmSyntax arm => ((SwitchExpressionSyntax)arm.Parent).GoverningExpression,
                SwitchLabelSyntax label => ((SwitchStatementSyntax)label.Parent.Parent).Expression,
                _ => null,
            };
        }

        private static ITypeSymbol Other(ExpressionSyntax left, ExpressionSyntax right, SemanticModel model)
        {
            return IsNull(right, model) ? TypeOf(left, model)
                : IsNull(left, model) ? TypeOf(right, model)
                : null;
        }

        private static ITypeSymbol TypeOf(ExpressionSyntax expression, SemanticModel model)
        {
            ITypeSymbol type = model.GetTypeInfo(expression).Type;
            ExpressionSyntax operand = Unwrap(expression) switch
            {
                CastExpressionSyntax cast => cast.Expression,
                BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AsExpression) => binary.Left,
                _ => null,
            };
            return type is ITypeParameterSymbol || operand == null ? type : TypeOf(operand, model);
        }

        private static bool IsObject(SyntaxNode type, SemanticModel model)
        {
            return model.GetTypeInfo(type).Type?.SpecialType == SpecialType.System_Object;
        }

        private static bool IsNull(ExpressionSyntax expression, SemanticModel model)
        {
            return model.GetConstantValue(expression) is { HasValue: true, Value: null }
                || Unwrap(expression) switch
                {
                    CastExpressionSyntax cast when model.GetOperation(cast) is IConversionOperation { Conversion: { IsUserDefined: false } } => IsNull(cast.Expression, model),
                    BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AsExpression) => IsNull(binary.Left, model),
                    _ => false,
                };
        }

        private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
        {
            return expression is ParenthesizedExpressionSyntax parenthesized ? Unwrap(parenthesized.Expression) : expression;
        }

        private static bool Guarded(SyntaxNode node, ITypeParameterSymbol parameter, SemanticModel model)
        {
            for (SyntaxNode child = node, parent = node.Parent; parent is ExpressionSyntax; child = parent, parent = parent.Parent)
            {
                if (
                    parent is BinaryExpressionSyntax conjunction
                    && conjunction.IsKind(SyntaxKind.LogicalAndExpression)
                    && conjunction.Right == child
                    && Conjuncts(conjunction.Left).Any(term => IsCanBeNull(term, parameter, model))
                )
                {
                    return true;
                }
            }

            return false;
        }

        private static IEnumerable<ExpressionSyntax> Conjuncts(ExpressionSyntax expression)
        {
            ExpressionSyntax term = Unwrap(expression);
            return term is BinaryExpressionSyntax conjunction && conjunction.IsKind(SyntaxKind.LogicalAndExpression)
                ? Conjuncts(conjunction.Left).Concat(Conjuncts(conjunction.Right))
                : new[] { term };
        }

        private static bool IsCanBeNull(ExpressionSyntax expression, ITypeParameterSymbol parameter, SemanticModel model)
        {
            return model.GetSymbolInfo(expression).Symbol is IFieldSymbol { Name: "CanBeNull" } field
                && field.ContainingType is { Name: "TypeTraits", Arity: 1 } traits
                && traits.ContainingNamespace.ToDisplayString() == "WallstopStudios.DxAudio"
                && SymbolEqualityComparer.Default.Equals(traits.TypeArguments[0], parameter);
        }

        private static string Location(SyntaxNode node)
        {
            FileLinePositionSpan span = node.GetLocation().GetLineSpan();
            return $"{span.Path}:{span.StartLinePosition.Line + 1}:{span.StartLinePosition.Character + 1}";
        }
    }
}
