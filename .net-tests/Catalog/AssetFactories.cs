namespace WallstopStudios.DxAudio.Tooling
{
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /// <summary>Refuses a static method or operator in <c>Runtime/</c> that users can reach and that gives an asset, except the factory that takes its options struct (#548).</summary>
    /// <remarks>
    /// It gives an asset when a <c>ScriptableObject</c> type is in its result, or in an <c>out</c> or <c>ref</c> parameter: alone, or in an array, a tuple
    /// or a generic type such as a list or a task. The one form that passes is <c>Create(in FooOptions)</c> on <c>Foo</c> or <c>FooAsset</c>. The check cannot
    /// tell a lookup from a factory, so it refuses a static lookup too: make that an instance member, as on a library. It does not read properties and fields.
    /// </remarks>
    internal static class AssetFactories
    {
        public static readonly string[] Scope = { "Runtime" };

        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings)
        {
            INamedTypeSymbol asset = model.Compilation.GetTypeByMetadataName("UnityEngine.ScriptableObject");
            foreach (BaseMethodDeclarationSyntax syntax in tree.GetRoot().DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
            {
                IMethodSymbol method = (IMethodSymbol)model.GetDeclaredSymbol(syntax);
                ITypeSymbol made = Results(method).Select(result => AssetIn(result, asset)).FirstOrDefault(found => found != null);
                if (made == null || !method.IsStatic || !SourceChecks.Reachable(method) || TakesItsOptions(method))
                {
                    continue;
                }

                findings.Add(
                    $"{SourceChecks.Location(syntax)}: [asset-factory] '{method.ToDisplayString()}' gives an asset and is not its one factory. "
                        + $"Create it with '{made.Name}.Create(in {OptionsName(made.Name)} options)', and make a lookup an instance member (#548)."
                );
            }
        }

        private static IEnumerable<ITypeSymbol> Results(IMethodSymbol method)
        {
            return method.Parameters.Where(parameter => parameter.RefKind is RefKind.Out or RefKind.Ref).Select(parameter => parameter.Type).Append(method.ReturnType);
        }

        /// <summary>The asset type that <paramref name="type"/> is or holds, or null.</summary>
        private static ITypeSymbol AssetIn(ITypeSymbol type, INamedTypeSymbol asset)
        {
            return IsAsset(type, asset) ? type
                : type is IArrayTypeSymbol array ? AssetIn(array.ElementType, asset)
                : type is INamedTypeSymbol named ? named.TypeArguments.Select(argument => AssetIn(argument, asset)).FirstOrDefault(found => found != null)
                : null;
        }

        private static bool IsAsset(ITypeSymbol type, INamedTypeSymbol asset)
        {
            for (ITypeSymbol current = type; current != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, asset))
                {
                    return true;
                }
            }

            return type is ITypeParameterSymbol parameter && parameter.ConstraintTypes.Any(constraint => IsAsset(constraint, asset));
        }

        private static bool TakesItsOptions(IMethodSymbol method)
        {
            return method.Name == "Create"
                && method.Arity == 0
                && SymbolEqualityComparer.Default.Equals(method.ReturnType, method.ContainingType)
                && method.Parameters.Length == 1
                && method.Parameters[0].RefKind == RefKind.In
                && method.Parameters[0].Type is { TypeKind: TypeKind.Struct } options
                && options.Name == OptionsName(method.ContainingType.Name);
        }

        private static string OptionsName(string asset)
        {
            const string Suffix = "Asset";
            return (asset.EndsWith(Suffix, System.StringComparison.Ordinal) ? asset.Substring(0, asset.Length - Suffix.Length) : asset) + "Options";
        }
    }
}
