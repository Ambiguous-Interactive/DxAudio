namespace WallstopStudios.DxAudio.Tooling
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /// <summary>Refuses a hash code that does not come from <c>DxAudioHashCode</c> (#484).</summary>
    /// <remarks>
    /// <c>System.HashCode</c> takes a random seed in each process, and on .NET so does a string's own hash, so a hash made from either
    /// changes from run to run. A hand-written combine, such as <c>(hash * 397) ^ field.GetHashCode()</c>, skips the helper's rules for
    /// floats, strings and destroyed Unity objects. The check names each use of <c>System.HashCode</c>, each direct hash of a string, all
    /// arithmetic in a <c>GetHashCode</c> method, and elsewhere a combine whose operand is a call named <c>...Hash</c> or <c>...HashCode</c>.
    /// A hash kept in a local and combined later is beyond a syntax check.
    /// A bucket index from one finished hash, made with <c>&amp;</c>, <c>%</c> or <c>/</c>, is not a combine.
    /// </remarks>
    internal static class HashCodes
    {
        public static readonly string[] Scope = { "Runtime/Assets", "Runtime/Integrations", "Runtime/Players" };

        private static readonly SyntaxKind[] Combines =
        {
            SyntaxKind.MultiplyExpression,
            SyntaxKind.AddExpression,
            SyntaxKind.SubtractExpression,
            SyntaxKind.ExclusiveOrExpression,
            SyntaxKind.BitwiseOrExpression,
            SyntaxKind.LeftShiftExpression,
            SyntaxKind.RightShiftExpression,
            SyntaxKind.MultiplyAssignmentExpression,
            SyntaxKind.AddAssignmentExpression,
            SyntaxKind.SubtractAssignmentExpression,
            SyntaxKind.ExclusiveOrAssignmentExpression,
            SyntaxKind.OrAssignmentExpression,
            SyntaxKind.LeftShiftAssignmentExpression,
            SyntaxKind.RightShiftAssignmentExpression,
        };

        private static readonly SyntaxKind[] Indexes =
        {
            SyntaxKind.BitwiseAndExpression,
            SyntaxKind.ModuloExpression,
            SyntaxKind.DivideExpression,
            SyntaxKind.AndAssignmentExpression,
            SyntaxKind.ModuloAssignmentExpression,
            SyntaxKind.DivideAssignmentExpression,
        };

        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings)
        {
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                if (node is SimpleNameSyntax name && IsSystemHashCode(model.GetSymbolInfo(name).Symbol))
                {
                    findings.Add(
                        $"{SourceChecks.Location(node)}: [system-hashcode] '{name}' is System.HashCode, which takes a random seed in each process. "
                            + "Build the hash with DxAudioHashCode (#484)."
                    );
                }
                else if (node is InvocationExpressionSyntax invocation && IsStringHash(model.GetSymbolInfo(invocation).Symbol))
                {
                    findings.Add(
                        $"{SourceChecks.Location(node)}: [string-hash] '{invocation}' hashes a string with a hash that .NET seeds in each process. "
                            + "Add the string to a DxAudioHashCode, which hashes its characters (#484)."
                    );
                }
                else if (IsCombine(node) && !IsCombine(Enclosing(node)))
                {
                    findings.Add(
                        $"{SourceChecks.Location(node)}: [hash-combine] '{node}' combines hash codes by hand. "
                            + "Add each value to a DxAudioHashCode and return its ToHashCode() (#484)."
                    );
                }
            }
        }

        private static bool IsSystemHashCode(ISymbol symbol)
        {
            return symbol is INamedTypeSymbol { Name: "HashCode", ContainingNamespace: { Name: "System", ContainingNamespace: { IsGlobalNamespace: true } } };
        }

        // A string's own GetHashCode, or a comparer's GetHashCode(string), such as StringComparer.Ordinal's.
        private static bool IsStringHash(ISymbol symbol)
        {
            return symbol is IMethodSymbol { Name: "GetHashCode" } method
                && (
                    method.ContainingType.SpecialType == SpecialType.System_String
                    || (method.Parameters.Length == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_String)
                );
        }

        private static bool IsCombine(SyntaxNode node)
        {
            if (node == null)
            {
                return false;
            }

            bool combines = Combines.Contains(node.Kind());
            if (!combines && !Indexes.Contains(node.Kind()))
            {
                return false;
            }

            if (node.Ancestors().OfType<MethodDeclarationSyntax>().Any(method => method.Identifier.ValueText == "GetHashCode"))
            {
                return true;
            }

            return combines && Operands(node).Any(IsHashCall);
        }

        private static IEnumerable<ExpressionSyntax> Operands(SyntaxNode node)
        {
            return node switch
            {
                BinaryExpressionSyntax binary => new[] { binary.Left, binary.Right },
                AssignmentExpressionSyntax assignment => new[] { assignment.Left, assignment.Right },
                _ => Enumerable.Empty<ExpressionSyntax>(),
            };
        }

        /* A call whose name ends in Hash or HashCode, such as GetHashCode or a local GraphHash. It reads the name, so a call on a Unity type that does not resolve here still counts. */
        private static bool IsHashCall(ExpressionSyntax operand)
        {
            ExpressionSyntax expression = Unwrapped(operand);
            string name = expression is InvocationExpressionSyntax invocation
                ? invocation.Expression switch
                {
                    MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                    SimpleNameSyntax simple => simple.Identifier.ValueText,
                    _ => string.Empty,
                }
                : string.Empty;
            return name.EndsWith("Hash", StringComparison.Ordinal) || name.EndsWith("HashCode", StringComparison.Ordinal);
        }

        private static ExpressionSyntax Unwrapped(ExpressionSyntax expression)
        {
            while (true)
            {
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax parenthesized:
                        expression = parenthesized.Expression;
                        break;
                    case CastExpressionSyntax cast:
                        expression = cast.Expression;
                        break;
                    case CheckedExpressionSyntax checkedExpression:
                        expression = checkedExpression.Expression;
                        break;
                    default:
                        return expression;
                }
            }
        }

        // The arithmetic that holds this node, through parentheses, casts and checked or unchecked, so only the outer combine is named.
        private static SyntaxNode Enclosing(SyntaxNode node)
        {
            SyntaxNode parent = node.Parent;
            while (parent is ParenthesizedExpressionSyntax or CastExpressionSyntax or CheckedExpressionSyntax)
            {
                parent = parent.Parent;
            }

            return parent;
        }
    }
}
