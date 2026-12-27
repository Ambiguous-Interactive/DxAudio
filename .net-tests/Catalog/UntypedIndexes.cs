namespace WallstopStudios.DxAudio.Tooling
{
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /// <summary>Refuses <c>list[^1]</c> and <c>text[1..]</c>, where the compiler makes the access from a length and an indexer or a slice (#589).</summary>
    /// <remarks>The compiler of Unity 2021.3 gives analyzers no type for such an access, so a rule that needs the type misses the code or throws. An array is fine.</remarks>
    internal static class UntypedIndexes
    {
        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings)
        {
            foreach (SyntaxNode access in tree.GetRoot().DescendantNodes().Where(node => node is ElementAccessExpressionSyntax or ElementBindingExpressionSyntax))
            {
                if (model.GetOperation(access)?.Kind == OperationKind.None)
                {
                    findings.Add(
                        $"{SourceChecks.Location(access)}: [untyped-index] The compiler of Unity 2021.3 gives analyzers no type for this access, so their rules miss it or throw. "
                            + "Write the index or the slice from the length (#589)."
                    );
                }
            }
        }
    }
}
