namespace WallstopStudios.DxAudio.Tooling
{
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;
    using Microsoft.CodeAnalysis.Operations;

    /// <summary>Checks the structs we compare or hash, including the internal ones that WUH023 leaves out (#518).</summary>
    /// <remarks>
    /// Check the concrete type at an Equals or GetHashCode call or method group, and at EqualityComparer&lt;T&gt;.Default.
    /// Include default dictionary and set keys, dictionary value searches and common collection lookups.
    /// A comparer must rule out null at the call, for example by construction or with a non-null fallback.
    /// Accept a local initialized with new when the compiler finds no other writes.
    /// For parameters, use a fallback at the call. The rule does not interpret guards in earlier statements.
    /// Follow boxing, nullable wrappers and branches in the expression. A value stored in an object or passed to generic code can lose its concrete type.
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

                IOperation operation = model.GetOperation(use);
                if (operation == null || IsNameOnly(operation))
                {
                    continue;
                }

                foreach (ITypeSymbol type in ComparedTypes(operation))
                {
                    CheckType(type, node, model.Compilation, findings);
                }
            }
        }

        private static bool IsNameOnly(IOperation operation)
        {
            for (IOperation parent = operation.Parent; parent != null; parent = parent.Parent)
            {
                if (parent is INameOfOperation)
                {
                    return true;
                }
            }

            return false;
        }

        private static void CheckType(ITypeSymbol type, SyntaxNode node, Compilation compilation, ISet<string> findings)
        {
            // A base call bypasses even a complete set of overrides on the enclosing struct.
            if (type?.SpecialType == SpecialType.System_ValueType && node.Parent is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax })
            {
                findings.Add(
                    $"{SourceChecks.Location(node)}: [struct-equality] 'base.{node}' calls System.ValueType directly. Compare or hash the struct's fields instead (#518)."
                );
                return;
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
                return;
            }

            INamedTypeSymbol equatable = compilation.GetTypeByMetadataName("System.IEquatable`1").Construct(type);
            if (
                !type.AllInterfaces.Contains(equatable, SymbolEqualityComparer.Default)
                || !type.GetMembers("Equals").Any(member => member.IsOverride)
                || !type.GetMembers("GetHashCode").Any(member => member.IsOverride)
            )
            {
                findings.Add(
                    $"{SourceChecks.Location(node)}: [struct-equality] '{type.ToDisplayString()}' needs value equality here. "
                        + $"Implement {equatable.ToDisplayString()} and override Equals(object) and GetHashCode() (#518)."
                        + (node is BaseObjectCreationExpressionSyntax ? " For a custom comparer, rule out null at this call with a fallback or ?? throw." : string.Empty)
                );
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
            return name is "Contains" or "ContainsValue" or "IndexOf" or "LastIndexOf" or "Remove" or "Find" or "FindLast";
        }

        private static IEnumerable<ITypeSymbol> ComparedTypes(IOperation operation)
        {
            switch (operation)
            {
                case IObjectCreationOperation { Type: INamedTypeSymbol { MetadataName: "Dictionary`2" or "HashSet`1" } collection } creation
                    when collection.ContainingNamespace.ToDisplayString() == "System.Collections.Generic":
                    return creation.Arguments.Any(SuppliesComparer) ? Enumerable.Empty<ITypeSymbol>() : new[] { collection.TypeArguments[0] };
                case IInvocationOperation { TargetMethod: { Name: "Equals", IsStatic: true, ContainingType: { SpecialType: SpecialType.System_Object } } } call:
                    // Object.Equals dispatches to its first parameter.
                    return FirstArgumentTypes(call);
                case IInvocationOperation { TargetMethod: { Name: "IndexOf" or "LastIndexOf", Arity: 0, ContainingType: { SpecialType: SpecialType.System_Array } } } call:
                    // The non-generic overload compares the elements of its first argument.
                    return FirstArgumentTypes(call).OfType<IArrayTypeSymbol>().Select(array => array.ElementType);
                case IInvocationOperation call:
                    return ComparedTypes(call.TargetMethod, call.Instance);
                case IMethodReferenceOperation reference:
                    return ComparedTypes(reference.Method, reference.Instance);
                case IPropertyReferenceOperation { Property: { Name: "Default", ContainingType: { } owner } }
                    when owner.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.EqualityComparer<T>":
                    return new[] { owner.TypeArguments[0] };
                default:
                    return Enumerable.Empty<ITypeSymbol>();
            }
        }

        // Named arguments can supply the first parameter last.
        private static IEnumerable<ITypeSymbol> FirstArgumentTypes(IInvocationOperation call)
        {
            return Unboxed(call.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)?.Value);
        }

        // A struct can implement IEqualityComparer<T>. Its two-argument Equals and one-argument GetHashCode act on other values.
        private static IEnumerable<ITypeSymbol> ComparedTypes(IMethodSymbol method, IOperation instance)
        {
            if (IsLookup(method.Name))
            {
                INamedTypeSymbol owner = method.ContainingType;
                if (owner.SpecialType == SpecialType.System_Array && method.Arity == 1 && method.Name is "IndexOf" or "LastIndexOf")
                {
                    return new[] { method.TypeArguments[0] };
                }

                if (owner.ContainingNamespace.ToDisplayString() == "System.Collections.Generic" && owner.MetadataName == "Dictionary`2" && method.Name == "ContainsValue")
                {
                    return new[] { owner.TypeArguments[1] };
                }

                // List.Find takes a predicate and LinkedList.Remove can take a node. Neither compares elements.
                if (
                    owner.OriginalDefinition.ToDisplayString()
                        is "System.Collections.Generic.List<T>"
                            or "System.Collections.Generic.LinkedList<T>"
                            or "System.Collections.Generic.Queue<T>"
                            or "System.Collections.Generic.Stack<T>"
                            or "System.Collections.ObjectModel.ReadOnlyCollection<T>"
                            or "System.Collections.ObjectModel.Collection<T>"
                    && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, owner.TypeArguments[0])
                )
                {
                    return new[] { owner.TypeArguments[0] };
                }
            }

            if (method is { IsStatic: true, Name: "Equals", Arity: 1 } && method.ContainingType.ToDisplayString() == "System.Nullable")
            {
                return new[] { method.TypeArguments[0] };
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

            return Enumerable.Empty<ITypeSymbol>();
        }

        private static IEnumerable<ITypeSymbol> Unboxed(IOperation value)
        {
            return Results(value).Select(result => result.Type);
        }

        private static bool SuppliesComparer(IArgumentOperation argument)
        {
            if (argument.Parameter?.Type.MetadataName != "IEqualityComparer`1")
            {
                return false;
            }

            return Results(argument.Value, checkNull: true).All(result => NonNull(result, argument));
        }

        private static bool NonNull(IOperation result, IArgumentOperation argument)
        {
            if (result is IInstanceReferenceOperation or IThrowOperation)
            {
                return true;
            }

            if (result is IObjectCreationOperation or ITypeParameterObjectCreationOperation || result.Type is { IsValueType: true })
            {
                return CannotBoxToNull(result.Type, argument);
            }

            // A reference can be set to null after construction, including through a ref alias or a closure.
            if (
                result is not ILocalReferenceOperation reference
                || reference.Local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax variable
                || variable.Initializer?.Value is not BaseObjectCreationExpressionSyntax creation
                || variable.Parent?.Parent is not LocalDeclarationStatementSyntax declaration
                || declaration.Declaration.Variables.Count != 1
            )
            {
                return false;
            }

            SemanticModel model = reference.SemanticModel;
            DataFlowAnalysis flow = model.AnalyzeDataFlow(declaration);
            return flow.Succeeded
                && !flow.WrittenOutside.Contains(reference.Local, SymbolEqualityComparer.Default)
                && !flow.CapturedInside.Contains(reference.Local, SymbolEqualityComparer.Default)
                && !model.GetConversion(creation).IsUserDefined
                && CannotBoxToNull(model.GetTypeInfo(creation).Type, argument);
        }

        // new T() can box to null. An implicit conversion to the comparer interface rules out nullable T.
        private static bool CannotBoxToNull(ITypeSymbol type, IArgumentOperation argument)
        {
            return type != null
                && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T
                && (type.IsReferenceType || type.IsValueType || argument.SemanticModel.Compilation.HasImplicitConversion(type, argument.Parameter.Type));
        }

        // Follow the possible results of this expression, not values stored elsewhere.
        private static IEnumerable<IOperation> Results(IOperation value, bool checkNull = false)
        {
            // For ?. the instance is a placeholder. Its syntax points back to the receiver, including any boxing cast.
            if (value is IConditionalAccessInstanceOperation)
            {
                value = value.SemanticModel.GetOperation(value.Syntax);
            }

            return value switch
            {
                null => Enumerable.Empty<IOperation>(),
                IConversionOperation cast when cast.Type is { IsReferenceType: true } && !cast.Conversion.IsUserDefined && (!checkNull || !cast.IsTryCast) => Results(
                    cast.Operand,
                    checkNull
                ),
                ISimpleAssignmentOperation assignment => Results(assignment.Value, checkNull),
                ICoalesceAssignmentOperation assignment => Results(assignment.Value, checkNull),
                IConditionalOperation choice => Results(choice.WhenTrue, checkNull).Concat(Results(choice.WhenFalse, checkNull)),
                // Only the fallback of ?? can return null. Both sides can supply a value for comparison.
                ICoalesceOperation { ValueConversion: { IsUserDefined: false } } fallback when checkNull => Results(fallback.WhenNull, checkNull: true),
                ICoalesceOperation { ValueConversion: { IsUserDefined: false } } fallback => Results(fallback.Value).Concat(Results(fallback.WhenNull)),
                ISwitchExpressionOperation choice => choice.Arms.SelectMany(arm => Results(arm.Value, checkNull)),
                _ => new[] { value },
            };
        }
    }
}
