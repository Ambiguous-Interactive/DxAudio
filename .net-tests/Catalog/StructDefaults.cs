namespace WallstopStudios.DxAudio.Tooling
{
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /// <summary>Refuses a <c>default</c> that rule 18 in <c>.llm/context.md</c> replaces, in every <c>.cs</c> file of the repository (#271).</summary>
    /// <remarks>
    /// Rule 18 makes a struct with <c>new()</c> or <c>new Foo(...)</c>, a primitive with a literal, and a nullable value or a reference
    /// with <c>null</c>, because <c>default</c> hides that a value is made. A <c>default</c> literal or <c>default(T)</c> keeps its form
    /// only for an enum, whose unset value rule 16 makes unnameable, and for a type parameter that can be a struct. The check counts
    /// those. It fails on a type that does not resolve, and on a type parameter whose kind rests on a constraint that does not resolve,
    /// so an undeclared Unity type cannot pass unseen.
    /// </remarks>
    internal static class StructDefaults
    {
        public static readonly string[] Scope = { "Runtime", "Editor", "Tests", ".net-tests", "Samples~" };

        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings, IDictionary<string, string> kept)
        {
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                if (!node.IsKind(SyntaxKind.DefaultLiteralExpression) && !node.IsKind(SyntaxKind.DefaultExpression))
                {
                    continue;
                }

                ITypeSymbol type = Target(model, node, model.GetTypeInfo(node).Type);
                string location = SourceChecks.Location(node);
                if (type is null or { TypeKind: TypeKind.Error, Name: "" or "var" })
                {
                    findings.Add(
                        $"{location}: [unnamed-default] '{node}' takes its type from code that does not resolve here, such as an NUnit call or the other branch of a conditional, "
                            + "so the check cannot name it. Write the value it stands for, in that code's type: new Foo(), a literal or null, or default(Foo) for an enum or a type "
                            + "parameter (rule 18, #271)."
                    );
                    continue;
                }

                ITypeSymbol unresolved = Unresolved(type);
                if (unresolved != null)
                {
                    findings.Add(
                        $"{location}: [default] '{node}' needs '{unresolved.ToDisplayString()}', which does not resolve here. "
                            + "Declare it in SourceChecks.UnityTypes as the class, struct, enum or interface it is."
                    );
                    continue;
                }

                if (type.TypeKind == TypeKind.Enum || type is ITypeParameterSymbol { IsReferenceType: false })
                {
                    kept[location] = type.TypeKind == TypeKind.Enum ? "enum" : "type-parameter";
                    continue;
                }

                string name = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                findings.Add($"{location}: [default] '{node}' makes a value of type {name}. Write {Replacement(type, name)} instead (rule 18, #271).");
            }
        }

        /*
            When the code around a default does not resolve, Roslyn types the default as a nameless error type. An assignment or a conditional around it can still give the
            type it makes. Across a conditional whose other branch does not resolve, the default has that branch's type, which only converts to the target. A conversion to a
            non-nullable value type or a type parameter keeps a zero a zero, short of a user-defined conversion. A reference or nullable target can hide a boxed or wrapped
            value, and a deconstruction or an event subscription has type void, so those name nothing.
        */
        private static ITypeSymbol Target(SemanticModel model, SyntaxNode node, ITypeSymbol type)
        {
            bool walked = false;
            for (
                SyntaxNode outer = node.Parent;
                type is { TypeKind: TypeKind.Error, Name: "" } && outer is AssignmentExpressionSyntax or ConditionalExpressionSyntax;
                outer = outer.Parent
            )
            {
                type = model.GetTypeInfo(outer).Type;
                walked = true;
            }

            return
                !walked
                || type
                    is { TypeKind: TypeKind.Error or TypeKind.TypeParameter }
                        or { IsValueType: true, SpecialType: not SpecialType.System_Void, OriginalDefinition: { SpecialType: not SpecialType.System_Nullable_T } }
                ? type
                : null;
        }

        // A type parameter that is neither a class nor a struct rests on its constraints, and in Unity a constraint to an undeclared class makes it a class.
        private static ITypeSymbol Unresolved(ITypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Error)
            {
                return type;
            }

            return type is ITypeParameterSymbol { IsReferenceType: false, IsValueType: false } parameter
                ? parameter.ConstraintTypes.Select(Unresolved).FirstOrDefault(constraint => constraint != null)
                : null;
        }

        private static string Replacement(ITypeSymbol type, string name)
        {
            if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return "null";
            }

            switch (type.SpecialType)
            {
                case SpecialType.System_Boolean:
                    return "false";
                case SpecialType.System_Char:
                    return @"'\0'";
                case SpecialType.System_SByte:
                case SpecialType.System_Byte:
                case SpecialType.System_Int16:
                case SpecialType.System_UInt16:
                case SpecialType.System_Int32:
                    return "0";
                case SpecialType.System_IntPtr:
                    return "0 for an nint, or IntPtr.Zero";
                case SpecialType.System_UIntPtr:
                    return "0 for an nuint, or UIntPtr.Zero";
                case SpecialType.System_UInt32:
                    return "0u";
                case SpecialType.System_Int64:
                    return "0L";
                case SpecialType.System_UInt64:
                    return "0UL";
                case SpecialType.System_Single:
                    return "0f";
                case SpecialType.System_Double:
                    return "0d";
                case SpecialType.System_Decimal:
                    return "0m";
                default:
                    return type.IsTupleType ? "a tuple literal"
                        : type.IsValueType ? $"new() or new {name}(...)"
                        : "null";
            }
        }
    }
}
