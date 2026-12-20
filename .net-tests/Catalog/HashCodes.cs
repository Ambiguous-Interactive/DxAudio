namespace WallstopStudios.DxAudio.Tooling
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /// <summary>Refuses a hash code that does not come from <c>DxAudioHashCode</c> (#490).</summary>
    /// <remarks>
    /// <c>System.HashCode</c> takes a random seed in each process, and on .NET so do a string's and a tuple's own hashes, so a hash made from
    /// any of them changes from run to run. A float's or a double's own hash can split both zeros or two NaNs, an enum's boxes under Mono,
    /// and a hand-written combine such as <c>(hash * 397) ^ field.GetHashCode()</c> skips the helper's rules for all of these. The check
    /// names each use of <c>System.HashCode</c> and each <c>GetHashCode()</c> on a string, tuple, float, double, 64-bit integer, enum,
    /// the builder itself, a nullable one or a type that does not resolve here. In methods ending in <c>Hash</c> or <c>HashCode</c> it also
    /// flags arithmetic and, in methods returning an int, direct calls to <c>RuntimeHelpers.GetHashCode</c>. Elsewhere it flags a combine whose operand calls a hash method.
    /// A bucket index from one finished hash, made with <c>&amp;</c>, <c>%</c> or <c>/</c>, is
    /// not a combine, and neither is building a string. A hash kept in a local and combined later is beyond a syntax check.
    /// </remarks>
    internal static class HashCodes
    {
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
                            + "Build the hash with DxAudioHashCode (#490)."
                    );
                }
                else if (node is InvocationExpressionSyntax invocation && CallName(invocation) == "GetHashCode")
                {
                    CheckHashCall(invocation, model, findings);
                }
                else if (IsCombine(node, model) && !IsCombine(Enclosing(node), model))
                {
                    findings.Add(
                        $"{SourceChecks.Location(node)}: [hash-combine] '{node}' combines hash codes by hand. "
                            + "Add each value to a DxAudioHashCode and return its ToHashCode() (#490)."
                    );
                }
            }
        }

        private static void CheckHashCall(InvocationExpressionSyntax invocation, SemanticModel model, ISet<string> findings)
        {
            ExpressionSyntax receiver = Receiver(invocation);
            ITypeSymbol type = receiver != null ? model.GetTypeInfo(receiver).Type : null;
            if (type is INamedTypeSymbol { OriginalDefinition: { SpecialType: SpecialType.System_Nullable_T } } nullable)
            {
                type = nullable.TypeArguments[0];
            }

            ISymbol symbol = model.GetSymbolInfo(invocation).Symbol;
            string location = SourceChecks.Location(invocation);
            if (type is { Name: "DxAudioHashCode" })
            {
                findings.Add($"{location}: [helper-hash] '{invocation}' boxes the builder and hashes it, not its value. Call ToHashCode() (#490).");
            }
            else if (
                symbol is IMethodSymbol method
                && (
                    method.ContainingType.SpecialType == SpecialType.System_String
                    || (method.Parameters.Length == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_String)
                )
            )
            {
                findings.Add(
                    $"{location}: [string-hash] '{invocation}' hashes a string with a hash that .NET seeds in each process. "
                        + "Add the string to a DxAudioHashCode, which hashes its characters (#490)."
                );
            }
            else if (type is { IsTupleType: true })
            {
                findings.Add($"{location}: [system-hashcode] '{invocation}' hashes a tuple, whose GetHashCode uses System.HashCode. Add each element to a DxAudioHashCode (#490).");
            }
            else if (type is { SpecialType: SpecialType.System_Int64 or SpecialType.System_UInt64 })
            {
                findings.Add($"{location}: [value-hash] '{invocation}' reduces a 64-bit integer to 32 bits. Add the full value to a DxAudioHashCode (#492).");
            }
            else if (
                symbol is IMethodSymbol { IsStatic: true } identity
                && identity.ContainingType.ToDisplayString() == "System.Runtime.CompilerServices.RuntimeHelpers"
                && model.GetEnclosingSymbol(invocation.SpanStart) is IMethodSymbol { ReturnType: { SpecialType: SpecialType.System_Int32 } } owner
                && IsHashName(owner.Name)
            )
            {
                findings.Add($"{location}: [identity-hash] '{invocation}' hashes a reference directly. Use DxAudioHashCode.AddReference (#492).");
            }
            else if (type is { SpecialType: SpecialType.System_Single or SpecialType.System_Double } or { TypeKind: TypeKind.Enum })
            {
                findings.Add(
                    $"{location}: [value-hash] '{invocation}' uses a {type.ToDisplayString()}'s own hash, which can split both zeros or two NaNs, or box an enum under Mono. "
                        + "Add the value to a DxAudioHashCode, with an enum cast to its underlying type (#490)."
                );
            }
            else if (symbol == null && receiver != null)
            {
                findings.Add(
                    $"{location}: [unresolved-hash] '{invocation}' hashes '{Unresolved(receiver, model)}', which does not resolve here, so the check cannot tell whether "
                        + "it is a string. Declare its type in SourceChecks.UnityTypes (#490)."
                );
            }
        }

        private static bool IsSystemHashCode(ISymbol symbol)
        {
            return symbol is INamedTypeSymbol { Name: "HashCode", ContainingNamespace: { Name: "System", ContainingNamespace: { IsGlobalNamespace: true } } };
        }

        private static bool IsCombine(SyntaxNode node, SemanticModel model)
        {
            if (node == null)
            {
                return false;
            }

            bool combines = Combines.Contains(node.Kind());
            if ((!combines && !Indexes.Contains(node.Kind())) || model.GetTypeInfo(node).Type is { SpecialType: SpecialType.System_String })
            {
                return false;
            }

            if (node.Ancestors().OfType<MethodDeclarationSyntax>().Any(method => IsHashName(method.Identifier.ValueText)))
            {
                return true;
            }

            return combines
                && Operands(node).Any(operand => operand.DescendantNodesAndSelf(IsNotIndex).OfType<InvocationExpressionSyntax>().Any(call => IsHashName(CallName(call))));
        }

        // A bucket index made from a finished hash ends the search for a hash call, so an offset added to the index is not a combine.
        private static bool IsNotIndex(SyntaxNode node)
        {
            return !Indexes.Contains(node.Kind());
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

        // GetHashCode, ToHashCode or a method such as GraphHash. Names are read from syntax, so a call on a type that does not resolve here still counts.
        private static bool IsHashName(string name)
        {
            return name.EndsWith("Hash", StringComparison.Ordinal) || name.EndsWith("HashCode", StringComparison.Ordinal);
        }

        private static string CallName(InvocationExpressionSyntax invocation)
        {
            return invocation.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => string.Empty,
            };
        }

        // The value a GetHashCode call hashes: the left of a member access, or the target of a ?. access. A bare call hashes this, which the check skips.
        private static ExpressionSyntax Receiver(InvocationExpressionSyntax invocation)
        {
            return invocation.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Expression,
                MemberBindingExpressionSyntax => invocation.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression,
                _ => null,
            };
        }

        // Names the first part of the receiver whose type does not resolve, such as the undeclared Unity type in 'clip.name'.
        private static string Unresolved(ExpressionSyntax receiver, SemanticModel model)
        {
            ExpressionSyntax current = receiver;
            while (current is MemberAccessExpressionSyntax member && model.GetTypeInfo(member.Expression).Type is { TypeKind: TypeKind.Error })
            {
                current = member.Expression;
            }

            ITypeSymbol type = model.GetTypeInfo(current).Type;
            return type is { Name: not "" } ? type.ToDisplayString() : current.ToString();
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
