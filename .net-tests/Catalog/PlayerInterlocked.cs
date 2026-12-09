namespace WallstopStudios.DxAudio.Tooling
{
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;
    using Microsoft.CodeAnalysis.Operations;

    /// <summary>Refuses 64-bit <c>Interlocked</c> calls in <c>Runtime/</c> on Unity player paths (rule 17, #191).</summary>
    /// <remarks>
    /// DxAudio supports 32-bit Android (ARMv7) players, where 64-bit <c>Interlocked</c> takes a process-global lock and can
    /// block the audio callback. Editor-only taps stay under <c>#if UNITY_EDITOR</c> or
    /// <c>#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER</c>; player paths use a 32-bit seqlock or another lock-free protocol.
    /// </remarks>
    internal static class PlayerInterlocked
    {
        public static readonly string[] Scope = { "Runtime" };

        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings)
        {
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                if (node is InvocationExpressionSyntax invocation)
                {
                    CheckInvocation(invocation, model, findings);
                    continue;
                }

                if (node is ExpressionSyntax && model.GetOperation(node) is IMethodReferenceOperation reference && reference.Syntax == node && Is64BitInterlocked(reference.Method))
                {
                    findings.Add(Finding(node, reference.Method.Name, reference.Method.Parameters[0].Type));
                }
            }
        }

        private static void CheckInvocation(InvocationExpressionSyntax invocation, SemanticModel model, ISet<string> findings)
        {
            SymbolInfo info = model.GetSymbolInfo(invocation);
            if (info.Symbol is IMethodSymbol method)
            {
                if (Is64BitInterlocked(method))
                {
                    findings.Add(Finding(invocation, method.Name, method.Parameters[0].Type));
                }

                return;
            }

            if (info.Symbol != null || info.CandidateSymbols.Length == 0)
            {
                return;
            }

            IMethodSymbol[] candidates = info.CandidateSymbols.OfType<IMethodSymbol>().Where(IsInterlocked).ToArray();
            if (candidates.Length == 0 || !candidates.Any(Is64BitInterlocked))
            {
                return;
            }

            ArgumentSyntax targetArgument = invocation.ArgumentList.Arguments.FirstOrDefault(argument => argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword))
                ?? invocation.ArgumentList.Arguments.FirstOrDefault();
            ITypeSymbol targetType = targetArgument != null ? model.GetTypeInfo(targetArgument.Expression).Type : null;
            if (Is64Bit(targetType))
            {
                findings.Add(Finding(invocation, candidates[0].Name, targetType));
                return;
            }

            if (candidates.All(Is64BitInterlocked))
            {
                findings.Add(Finding(invocation, candidates[0].Name, candidates[0].Parameters[0].Type));
                return;
            }

            if (targetType is null or { TypeKind: TypeKind.Error })
            {
                string typeDetail = targetType is { Name: not "" }
                    ? $"uses unresolved type '{targetType.ToDisplayString()}' (declare it in SourceChecks.UnityTypes if it is a Unity reference type)"
                    : "has an unresolved target type";
                findings.Add(
                    $"{SourceChecks.Location(invocation)}: [player-interlocked] 'Interlocked.{candidates[0].Name}' {typeDetail}, "
                        + "so the check cannot prove it is not a 64-bit Interlocked call on a 32-bit player path (rule 17, #191)."
                );
            }
        }

        private static string Finding(SyntaxNode node, string methodName, ITypeSymbol type)
        {
            string typeName = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            return $"{SourceChecks.Location(node)}: [player-interlocked] 'Interlocked.{methodName}' on 64-bit {typeName} runs on a Unity player path "
                + "and takes a process-global lock on 32-bit Android (ARMv7). Guard editor-only taps with '#if UNITY_EDITOR' or "
                + "'#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER', or use a 32-bit seqlock on player paths (rule 17, #191).";
        }

        private static bool Is64BitInterlocked(IMethodSymbol method)
        {
            return IsInterlocked(method) && 0 < method.Parameters.Length && Is64Bit(method.Parameters[0].Type);
        }

        private static bool IsInterlocked(IMethodSymbol method)
        {
            return method.ContainingType
                is { Name: "Interlocked", ContainingNamespace: { Name: "Threading", ContainingNamespace: { Name: "System", ContainingNamespace: { IsGlobalNamespace: true } } } };
        }

        private static bool Is64Bit(ITypeSymbol type)
        {
            return type != null && (type.SpecialType == SpecialType.System_Int64 || type.SpecialType == SpecialType.System_UInt64 || type.SpecialType == SpecialType.System_Double);
        }
    }
}
