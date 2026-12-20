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
    /// Include default dictionary and set keys, dictionary value searches, and array and list lookups.
    /// Look through boxing and nullable wrappers. A value stored in an object or passed to generic code can lose its concrete type.
    /// C# 9 excludes ref structs from interfaces. UnityTypes supplies external stubs with no file path.
    /// </remarks>
    internal static class StructEquality
    {
        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings)
        {
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                ExpressionSyntax use = Comparison(node);
                if (use == null)
                {
                    continue;
                }

                ITypeSymbol type = ComparedType(model.GetOperation(use));
                // A base call bypasses even a complete set of overrides on the enclosing struct.
                if (type?.SpecialType == SpecialType.System_ValueType && node.Parent is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax })
                {
                    findings.Add($"{SourceChecks.Location(use)}: [struct-equality] '{use}' calls System.ValueType directly. Compare or hash the struct's fields instead (#518).");
                    continue;
                }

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

        private static ExpressionSyntax Comparison(SyntaxNode node)
        {
            if (node is BaseObjectCreationExpressionSyntax creation)
            {
                return creation;
            }

            if (node is not SimpleNameSyntax name || (name.Identifier.ValueText is not ("Equals" or "GetHashCode" or "Default") && !IsLookup(name.Identifier.ValueText)))
            {
                return null;
            }

            ExpressionSyntax use = name.Parent switch
            {
                MemberAccessExpressionSyntax member when member.Name == name => member,
                MemberBindingExpressionSyntax binding => binding,
                _ => name,
            };
            return use.Parent is InvocationExpressionSyntax call && call.Expression == use ? call : use;
        }

        private static bool IsLookup(string name)
        {
            return name is "Contains" or "ContainsValue" or "IndexOf" or "LastIndexOf" or "Remove";
        }

        private static ITypeSymbol ComparedType(IOperation operation)
        {
            switch (operation)
            {
                case IObjectCreationOperation { Type: INamedTypeSymbol { MetadataName: "Dictionary`2" or "HashSet`1" } collection } creation
                    when collection.ContainingNamespace.ToDisplayString() == "System.Collections.Generic":
                    // A supplied comparer owns key equality. A missing or null comparer selects the default.
                    bool custom = creation.Arguments.Any(argument =>
                        argument.Parameter?.Type.MetadataName == "IEqualityComparer`1" && argument.Value.ConstantValue is not { HasValue: true, Value: null }
                    );
                    return custom ? null : collection.TypeArguments[0];
                case IInvocationOperation { TargetMethod: { Name: "Equals", IsStatic: true, ContainingType: { SpecialType: SpecialType.System_Object } } } call:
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
            if (IsLookup(method.Name))
            {
                INamedTypeSymbol owner = method.ContainingType;
                if (owner.SpecialType == SpecialType.System_Array && method.Arity == 1)
                {
                    return method.TypeArguments[0];
                }

                if (owner.ContainingNamespace.ToDisplayString() == "System.Collections.Generic")
                {
                    return owner.MetadataName switch
                    {
                        "List`1" => owner.TypeArguments[0],
                        "Dictionary`2" when method.Name == "ContainsValue" => owner.TypeArguments[1],
                        _ => null,
                    };
                }
            }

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
            // For ?. the instance is a placeholder. Its syntax points back to the receiver, including any boxing cast.
            if (value is IConditionalAccessInstanceOperation)
            {
                value = value.SemanticModel.GetOperation(value.Syntax);
            }

            while (value is IConversionOperation { Conversion: { IsUserDefined: false }, Type: { IsReferenceType: true } } conversion)
            {
                value = conversion.Operand;
            }

            return value?.Type;
        }
    }
}
