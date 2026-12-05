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
    /// <c>value == null</c>, <c>value != null</c>, <c>value is null</c>, <c>value is not null</c> and <c>case null</c> on such a value box it.
    /// A lone test in Debug IL runs the box, so a struct allocates on each call (#207). A test on the right of
    /// <c>TypeTraits&lt;T&gt;.CanBeNull &amp;&amp;</c> for the same <c>T</c> passes: a struct never reaches the box.
    ///
    /// Unity and optional-package types do not resolve here, so a constraint on one of them counts as a class constraint.
    /// Each <c>#if</c> branch must be active in one of <see cref="Configurations"/>, or the check names it.
    /// </remarks>
    internal static class GenericNullTests
    {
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
                CSharpCompilation compilation = CSharpCompilation.Create("GenericNullTests", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

                foreach (SyntaxTree tree in trees)
                {
                    SyntaxNode treeRoot = tree.GetRoot();
                    foreach (BranchingDirectiveTriviaSyntax branch in treeRoot.DescendantTrivia().Select(trivia => trivia.GetStructure()).OfType<BranchingDirectiveTriviaSyntax>())
                    {
                        string key = $"{Location(branch)}: '{branch.ToString().Trim()}' is inactive in every configuration. Add one to GenericNullTests.Configurations.";
                        branches[key] = (branches.TryGetValue(key, out bool taken) && taken) || branch.BranchTaken;
                    }

                    SemanticModel model = compilation.GetSemanticModel(tree);
                    foreach (SyntaxNode node in treeRoot.DescendantNodes())
                    {
                        if (Tested(node, model) is not ITypeParameterSymbol parameter || CannotBeAStruct(parameter))
                        {
                            continue;
                        }

                        SyntaxNode test = node is ConstantPatternSyntax ? node.Ancestors().First(ancestor => ancestor is not PatternSyntax) : node;
                        if (!Guarded(test, parameter, model))
                        {
                            findings.Add(
                                $"{Location(test)}: '{test}' tests a {parameter.Name} for null, and {parameter.Name} can be a struct, so the test boxes it (#207). "
                                    + $"Put the test on the right of 'TypeTraits<{parameter.Name}>.CanBeNull &&', or constrain {parameter.Name} to a class."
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

        private static ITypeSymbol Tested(SyntaxNode node, SemanticModel model)
        {
            switch (node)
            {
                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression):
                    ExpressionSyntax operand =
                        IsNull(binary.Right) ? binary.Left
                        : IsNull(binary.Left) ? binary.Right
                        : null;
                    return operand == null ? null : model.GetTypeInfo(operand).Type;
                case ConstantPatternSyntax pattern when IsNull(pattern.Expression):
                    return (model.GetOperation(pattern) as IPatternOperation)?.InputType;
                case CaseSwitchLabelSyntax label when IsNull(label.Value):
                    return model.GetTypeInfo(((SwitchStatementSyntax)label.Parent.Parent).Expression).Type;
                default:
                    return null;
            }
        }

        private static bool IsNull(ExpressionSyntax expression)
        {
            return Unwrap(expression).IsKind(SyntaxKind.NullLiteralExpression);
        }

        private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
        {
            return expression is ParenthesizedExpressionSyntax parenthesized ? Unwrap(parenthesized.Expression) : expression;
        }

        private static bool CannotBeAStruct(ITypeParameterSymbol parameter)
        {
            return parameter.IsReferenceType || parameter.ConstraintTypes.Any(constraint => constraint.TypeKind == TypeKind.Error);
        }

        private static bool Guarded(SyntaxNode node, ITypeParameterSymbol parameter, SemanticModel model)
        {
            for (SyntaxNode child = node, parent = node.Parent; parent is ExpressionSyntax; child = parent, parent = parent.Parent)
            {
                if (
                    parent is BinaryExpressionSyntax and
                    && and.IsKind(SyntaxKind.LogicalAndExpression)
                    && and.Right == child
                    && Conjuncts(and.Left).Any(term => IsCanBeNull(term, parameter, model))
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
            return term is BinaryExpressionSyntax and && and.IsKind(SyntaxKind.LogicalAndExpression) ? Conjuncts(and.Left).Concat(Conjuncts(and.Right)) : new[] { term };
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
