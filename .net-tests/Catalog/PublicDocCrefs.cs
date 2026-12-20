namespace WallstopStudios.DxAudio.Tooling
{
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /// <summary>Refuses a <c>cref</c> in the docs of a member that users can reach to one they cannot, in <c>Runtime/</c> and <c>Editor/</c> (#509).</summary>
    /// <remarks>
    /// IntelliSense shows these docs to users, so each link must name a public or protected member of a public or protected type. A member's
    /// docs are the comment on its declaration, and an <c>inheritdoc</c> cref counts, because the text it copies is shown too. A cref that
    /// names overloads passes when one of them is reachable. A cref that does not resolve passes: here a Unity member that
    /// <c>SourceChecks.UnityTypes</c> omits does not resolve either, and no build generates docs, so CS1574 never runs (#512).
    /// </remarks>
    internal static class PublicDocCrefs
    {
        public static readonly string[] Scope = { "Runtime", "Editor" };

        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings)
        {
            foreach (XmlCrefAttributeSyntax attribute in tree.GetRoot().DescendantNodes(descendIntoTrivia: true).OfType<XmlCrefAttributeSyntax>())
            {
                ISymbol owner = Owner(attribute, model);
                if (owner == null || !Reachable(owner))
                {
                    continue;
                }

                SymbolInfo info = model.GetSymbolInfo(attribute.Cref);
                ISymbol[] targets = info.Symbol != null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray();
                if (0 < targets.Length && !targets.Any(Reachable))
                {
                    findings.Add(
                        $"{SourceChecks.Location(attribute)}: [doc-cref] The docs of '{owner.ToDisplayString()}' cite '{attribute.Cref}', which users cannot reach (#509). "
                            + "Name what they can reach, or describe it in words."
                    );
                }
            }
        }

        // The declared member whose doc comment holds the cref: the comment must lead the member's first token.
        private static ISymbol Owner(XmlCrefAttributeSyntax attribute, SemanticModel model)
        {
            DocumentationCommentTriviaSyntax comment = attribute.FirstAncestorOrSelf<DocumentationCommentTriviaSyntax>();
            SyntaxToken token = comment.ParentTrivia.Token;
            MemberDeclarationSyntax member = token.Parent?.FirstAncestorOrSelf<MemberDeclarationSyntax>();
            if (member == null || member.GetFirstToken() != token)
            {
                return null;
            }

            return member is BaseFieldDeclarationSyntax field ? model.GetDeclaredSymbol(field.Declaration.Variables.First()) : model.GetDeclaredSymbol(member);
        }

        private static bool Reachable(ISymbol symbol)
        {
            for (ISymbol current = symbol.OriginalDefinition; current != null && current.Kind != SymbolKind.Namespace; current = current.ContainingSymbol)
            {
                if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
