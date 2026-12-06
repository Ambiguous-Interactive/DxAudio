namespace WallstopStudios.DxAudio.Tooling
{
    using System.Collections.Generic;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;

    /// <summary>Refuses a <c>default</c> that rule 18 in <c>.llm/context.md</c> replaces, in <c>Runtime/</c> (#271).</summary>
    /// <remarks>
    /// Rule 18 makes a struct with <c>new()</c> or <c>new Foo(...)</c>, a primitive with a literal, and a nullable value or a reference
    /// with <c>null</c>, because <c>default</c> hides that a value is made. A <c>default</c> literal or <c>default(T)</c> keeps its form
    /// only for an enum, whose unset value rule 16 makes unnameable, and for a type parameter that can be a struct. The check counts
    /// those, and fails on a type that does not resolve, so an undeclared Unity type cannot pass unseen.
    /// </remarks>
    internal static class StructDefaults
    {
        public static readonly string[] Scope = { "Runtime" };

        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings, IDictionary<string, string> kept)
        {
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                if (!node.IsKind(SyntaxKind.DefaultLiteralExpression) && !node.IsKind(SyntaxKind.DefaultExpression))
                {
                    continue;
                }

                ITypeSymbol type = model.GetTypeInfo(node).Type;
                string location = SourceChecks.Location(node);
                if (type == null || type.TypeKind == TypeKind.Error)
                {
                    findings.Add(
                        $"{location}: [default] '{node}' makes a '{type?.ToDisplayString()}', which does not resolve here. If it is a Unity type, declare it in SourceChecks.UnityTypes."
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
