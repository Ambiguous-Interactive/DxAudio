namespace WallstopStudios.DxAudio.Tooling
{
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp.Syntax;
    using Microsoft.CodeAnalysis.Operations;

    /// <summary>Checks the structs we compare or hash, including the internal ones that WUH023 leaves out (#518).</summary>
    /// <remarks>
    /// Check the concrete type at an Equals or GetHashCode call or method group, and at EqualityComparer&lt;T&gt;.Default.
    /// Look through boxing and nullable wrappers. A value stored in an object or passed to generic code can lose its concrete type.
    /// C# 9 excludes ref structs from interfaces. UnityTypes supplies external stubs with no file path.
    /// </remarks>
    internal static class StructEquality
    {
        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings)
        {
            foreach (SimpleNameSyntax name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.Identifier.ValueText is not ("Equals" or "GetHashCode" or "Default"))
                {
                    continue;
                }

                ExpressionSyntax use = name.Parent switch
                {
                    MemberAccessExpressionSyntax member when member.Name == name => member,
                    MemberBindingExpressionSyntax binding => binding,
                    _ => name,
                };
                if (use.Parent is InvocationExpressionSyntax call && call.Expression == use)
                {
                    use = call;
                }

                ITypeSymbol type = ComparedType(model.GetOperation(use));
                if (type is INamedTypeSymbol { OriginalDefinition: { SpecialType: SpecialType.System_Nullable_T } } nullable)
                {
                    type = nullable.TypeArguments[0];
                }

                // Tuple expressions have a source location too. Only a struct declaration can carry this contract.
                if (
                    type is not { TypeKind: TypeKind.Struct, IsRefLikeType: false }
                    || !type.DeclaringSyntaxReferences.Any(reference => 0 < reference.SyntaxTree.FilePath.Length && reference.GetSyntax() is StructDeclarationSyntax)
                )
                {
                    continue;
                }

                INamedTypeSymbol equatable = model.Compilation.GetTypeByMetadataName("System.IEquatable`1").Construct(type);
                if (
                    !type.AllInterfaces.Contains(equatable, SymbolEqualityComparer.Default)
                    || !type.GetMembers("Equals").Any(member => member.IsOverride)
                    || !type.GetMembers("GetHashCode").Any(member => member.IsOverride)
                )
                {
                    findings.Add(
                        $"{SourceChecks.Location(use)}: [struct-equality] '{use}' needs value equality on '{type.ToDisplayString()}'. "
                            + $"Implement {equatable.ToDisplayString()} and override Equals(object) and GetHashCode() (#518)."
                    );
                }
            }
        }

        private static ITypeSymbol ComparedType(IOperation operation)
        {
            switch (operation)
            {
                case IInvocationOperation { TargetMethod: { IsStatic: true, ContainingType: { SpecialType: SpecialType.System_Object } } } call:
                    // Object.Equals dispatches to its first parameter, which a named argument can supply last.
                    return Unboxed(call.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)?.Value);
                case IInvocationOperation call:
                    return Receiver(call.TargetMethod, call.Instance);
                case IMethodReferenceOperation reference:
                    return Receiver(reference.Method, reference.Instance);
                case IPropertyReferenceOperation { Property: { Name: "Default", ContainingType: { } owner } }
                    when owner.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.EqualityComparer<T>":
                    return owner.TypeArguments[0];
                default:
                    return null;
            }
        }

        // A struct can implement IEqualityComparer<T>. Its two-argument Equals and one-argument GetHashCode act on other values.
        private static ITypeSymbol Receiver(IMethodSymbol method, IOperation instance)
        {
            if (method is { IsStatic: true, Name: "Equals", Arity: 1 } && method.ContainingType.ToDisplayString() == "System.Nullable")
            {
                return method.TypeArguments[0];
            }

            if (method.Name == "GetHashCode" && method.Parameters.Length == 0)
            {
                return Unboxed(instance);
            }

            if (method.Name == "Equals" && method.Parameters.Length == 1)
            {
                ITypeSymbol parameter = method.Parameters[0].Type;
                if (parameter.SpecialType == SpecialType.System_Object || SymbolEqualityComparer.Default.Equals(parameter, instance?.Type))
                {
                    return Unboxed(instance);
                }
            }

            return null;
        }

        private static ITypeSymbol Unboxed(IOperation value)
        {
            while (value is IConversionOperation { Conversion: { IsUserDefined: false }, Type: { IsReferenceType: true } } conversion)
            {
                value = conversion.Operand;
            }

            return value?.Type;
        }
    }
}
