namespace WallstopStudios.DxAudio.Tooling
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;
    using Microsoft.CodeAnalysis.Operations;

    /// <summary>Refuses unguarded float-to-integer conversions in <c>Runtime/</c> (#191).</summary>
    /// <remarks>
    /// Converting a <c>float</c> or <c>double</c> NaN or out-of-range value to an integer produces different results across
    /// CoreCLR, Mono x64, Mono ARM64, and IL2CPP (#191, #299). A conversion in <c>Runtime/</c> must either convert a
    /// compile-time finite in-range constant, pass through <c>AudioMath.ClampFinite</c> with in-range bounds, use a shared
    /// bounded <c>AudioMath</c> helper, or be dominated by a local NaN-rejecting range guard on the same local, parameter,
    /// or <c>readonly</c> field.
    /// </remarks>
    internal static class FloatToIntCasts
    {
        // A12a covers non-DSP Runtime directories; A12b widens this to all of Runtime/.
        public static bool InScope(SyntaxTree tree)
        {
            return tree.FilePath.StartsWith("Runtime/", StringComparison.Ordinal) && !tree.FilePath.StartsWith("Runtime/Core/Dsp/", StringComparison.Ordinal);
        }

        public static void Check(SyntaxTree tree, SemanticModel model, ISet<string> findings)
        {
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                if (node is CastExpressionSyntax cast)
                {
                    CheckCast(cast, model, findings);
                    continue;
                }

                if (node is InvocationExpressionSyntax invocation)
                {
                    CheckInvocation(invocation, model, findings);
                    continue;
                }

                if (node is ForEachStatementSyntax forEach)
                {
                    CheckForEach(forEach, model, findings);
                    continue;
                }

                if (
                    node is ExpressionSyntax
                    && model.GetOperation(node) is IMethodReferenceOperation reference
                    && reference.Syntax == node
                    && IsBannedConversionMethod(reference.Method)
                )
                {
                    findings.Add(
                        $"{SourceChecks.Location(node)}: [float-to-int] '{reference.Method.ContainingType.Name}.{reference.Method.Name}' converts a floating-point value to an integer "
                            + "without a NaN and range guard. Use a bounded AudioMath helper instead (#191)."
                    );
                }
            }
        }

        private static void CheckForEach(ForEachStatementSyntax forEach, SemanticModel model, ISet<string> findings)
        {
            ForEachStatementInfo info = model.GetForEachStatementInfo(forEach);
            ITypeSymbol targetType = model.GetTypeInfo(forEach.Type).Type;
            ITypeSymbol elementType = info.ElementType;
            if (!TryGetTargetRange(targetType, out _))
            {
                if (UnwrapNullable(targetType) is { TypeKind: TypeKind.Error } unresolvedTarget && IsFloatingPoint(elementType))
                {
                    string targetDetail = unresolvedTarget.Name is not "" ? $"unresolved type '{unresolvedTarget.ToDisplayString()}'" : "an unresolved type";
                    findings.Add(
                        $"{SourceChecks.Location(forEach)}: [float-to-int] 'foreach' converts {elementType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} elements to {targetDetail}, "
                            + "so the check cannot prove it is not an unguarded float-to-integer conversion (#191)."
                    );
                }

                return;
            }

            if (IsFloatingPoint(elementType))
            {
                findings.Add(
                    $"{SourceChecks.Location(forEach)}: [float-to-int] 'foreach' converts {elementType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} elements "
                        + $"to {targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} without a NaN and range guard. "
                        + "Iterate with the floating-point element type and convert through a bounded AudioMath helper (#191)."
                );
                return;
            }

            ITypeSymbol unwrappedElement = UnwrapNullable(elementType);
            if (unwrappedElement is null or { TypeKind: TypeKind.Error })
            {
                string elementDetail = unwrappedElement is { Name: not "" } ? $"unresolved element type '{unwrappedElement.ToDisplayString()}'" : "an unresolved element type";
                findings.Add(
                    $"{SourceChecks.Location(forEach)}: [float-to-int] 'foreach' converts {elementDetail} to {targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}, "
                        + "so the check cannot prove it is not an unguarded float-to-integer conversion (#191)."
                );
            }
        }

        private static void CheckCast(CastExpressionSyntax cast, SemanticModel model, ISet<string> findings)
        {
            ITypeSymbol targetType = model.GetTypeInfo(cast).Type;
            ITypeSymbol sourceType = model.GetTypeInfo(cast.Expression).Type;
            if (UnwrapNullable(targetType) is INamedTypeSymbol { IsTupleType: true } targetTuple)
            {
                CheckTupleCast(cast, cast.Expression, targetTuple, sourceType, model, findings);
                return;
            }

            CheckScalarCast(cast, cast.Expression, targetType, sourceType, model, findings);
        }

        private static void CheckTupleCast(
            SyntaxNode castNode,
            ExpressionSyntax sourceExpression,
            INamedTypeSymbol targetTuple,
            ITypeSymbol sourceType,
            SemanticModel model,
            ISet<string> findings
        )
        {
            if (Unwrap(sourceExpression) is TupleExpressionSyntax tupleLiteral && tupleLiteral.Arguments.Count == targetTuple.TupleElements.Length)
            {
                for (int index = 0; index < targetTuple.TupleElements.Length; ++index)
                {
                    ExpressionSyntax elementExpression = tupleLiteral.Arguments[index].Expression;
                    ITypeSymbol elementTargetType = targetTuple.TupleElements[index].Type;
                    ITypeSymbol elementSourceType = model.GetTypeInfo(elementExpression).Type;
                    if (UnwrapNullable(elementTargetType) is INamedTypeSymbol { IsTupleType: true } nestedTargetTuple)
                    {
                        CheckTupleCast(castNode, elementExpression, nestedTargetTuple, elementSourceType, model, findings);
                    }
                    else
                    {
                        CheckScalarCast(castNode, elementExpression, elementTargetType, elementSourceType, model, findings);
                    }
                }

                return;
            }

            if (UnwrapNullable(sourceType) is INamedTypeSymbol { IsTupleType: true } sourceTuple && sourceTuple.TupleElements.Length == targetTuple.TupleElements.Length)
            {
                for (int index = 0; index < targetTuple.TupleElements.Length; ++index)
                {
                    ITypeSymbol elementTargetType = targetTuple.TupleElements[index].Type;
                    ITypeSymbol elementSourceType = sourceTuple.TupleElements[index].Type;
                    if (UnwrapNullable(elementTargetType) is INamedTypeSymbol { IsTupleType: true } nestedTargetTuple)
                    {
                        CheckTupleCast(castNode, sourceExpression, nestedTargetTuple, elementSourceType, model, findings);
                        continue;
                    }

                    if (!TryGetTargetRange(elementTargetType, out _))
                    {
                        if (UnwrapNullable(elementTargetType) is { TypeKind: TypeKind.Error } unresolvedTarget && IsFloatingPoint(elementSourceType))
                        {
                            string targetDetail = unresolvedTarget.Name is not "" ? $"unresolved type '{unresolvedTarget.ToDisplayString()}'" : "an unresolved type";
                            findings.Add(
                                $"{SourceChecks.Location(castNode)}: [float-to-int] '{castNode}' converts tuple element {index} from "
                                    + $"{elementSourceType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} to {targetDetail}, "
                                    + "so the check cannot prove it is not an unguarded float-to-integer conversion (#191)."
                            );
                        }

                        continue;
                    }

                    if (IsFloatingPoint(elementSourceType) || UnwrapNullable(elementSourceType) is { TypeKind: TypeKind.Error })
                    {
                        findings.Add(
                            $"{SourceChecks.Location(castNode)}: [float-to-int] '{castNode}' converts tuple element {index} from "
                                + $"{elementSourceType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} to "
                                + $"{elementTargetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} without a local NaN and range guard. "
                                + "Use a bounded AudioMath helper or guard NaN and bounds locally (#191)."
                        );
                    }
                }
            }
        }

        private static void CheckScalarCast(
            SyntaxNode castNode,
            ExpressionSyntax operand,
            ITypeSymbol targetType,
            ITypeSymbol sourceType,
            SemanticModel model,
            ISet<string> findings
        )
        {
            if (!TryGetTargetRange(targetType, out TargetRange range))
            {
                if (UnwrapNullable(targetType) is { TypeKind: TypeKind.Error } unresolvedTarget && IsFloatingPoint(sourceType))
                {
                    string targetDetail = unresolvedTarget.Name is not "" ? $"unresolved type '{unresolvedTarget.ToDisplayString()}'" : "an unresolved type";
                    findings.Add(
                        $"{SourceChecks.Location(castNode)}: [float-to-int] '{castNode}' casts {sourceType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} to {targetDetail}, "
                            + "so the check cannot prove it is not an unguarded float-to-integer conversion (#191)."
                    );
                }

                return;
            }

            if (!IsFloatingPoint(sourceType))
            {
                if (UnwrapNullable(sourceType) is { TypeKind: TypeKind.Error } unresolvedSource)
                {
                    string typeDetail = unresolvedSource.Name is not "" ? $"casts unresolved type '{unresolvedSource.ToDisplayString()}'" : "casts an unresolved expression";
                    findings.Add(
                        $"{SourceChecks.Location(castNode)}: [float-to-int] '{castNode}' {typeDetail} to {targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}, "
                            + "so the check cannot prove it is not an unguarded float-to-integer conversion (#191)."
                    );
                }

                return;
            }

            if (IsGuardedConversion(castNode, operand, sourceType, range, RoundingKind.Truncate, false, model))
            {
                return;
            }

            string sourceName = sourceType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            string targetName = targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            findings.Add(
                $"{SourceChecks.Location(castNode)}: [float-to-int] '{castNode}' converts {sourceName} to {targetName} without a local NaN and range guard. "
                    + "Use a bounded AudioMath helper (TruncateToInt, RoundToInt, FloorToInt, CeilingToInt, TruncateToInt64, RoundToInt64) or guard NaN and bounds locally (#191)."
            );
        }

        private static void CheckInvocation(InvocationExpressionSyntax invocation, SemanticModel model, ISet<string> findings)
        {
            SymbolInfo info = model.GetSymbolInfo(invocation);
            if (info.Symbol is IMethodSymbol method)
            {
                CheckResolvedInvocation(invocation, method, model, findings);
                return;
            }

            if (info.Symbol != null || info.CandidateSymbols.Length == 0 || invocation.ArgumentList.Arguments.Count == 0)
            {
                return;
            }

            IMethodSymbol[] candidates = info.CandidateSymbols.OfType<IMethodSymbol>().Where(IsBannedConversionMethod).ToArray();
            if (candidates.Length == 0)
            {
                return;
            }

            ITypeSymbol argType = model.GetTypeInfo(invocation.ArgumentList.Arguments[0].Expression).Type;
            if (IsFloatingPoint(argType) || UnwrapNullable(argType) is null or { TypeKind: TypeKind.Error })
            {
                findings.Add(
                    $"{SourceChecks.Location(invocation)}: [float-to-int] '{candidates[0].ContainingType.Name}.{candidates[0].Name}' has an unresolved or floating-point argument, "
                        + "so the check cannot prove it is not an unguarded float-to-integer conversion (#191)."
                );
            }
        }

        private static void CheckResolvedInvocation(InvocationExpressionSyntax invocation, IMethodSymbol method, SemanticModel model, ISet<string> findings)
        {
            if (!TryGetBoundArgument(invocation, method, 0, model, out ExpressionSyntax argument))
            {
                return;
            }

            ITypeSymbol argumentType = model.GetTypeInfo(argument).Type;
            if (IsMathfToInt(method, out RoundingKind mathfRounding) && TryGetTargetRange(method.ReturnType, out TargetRange mathfRange))
            {
                if (!IsGuardedConversion(invocation, argument, argumentType, mathfRange, mathfRounding, true, model))
                {
                    findings.Add(
                        $"{SourceChecks.Location(invocation)}: [float-to-int] 'Mathf.{method.Name}' converts float to int without a local NaN and range guard. "
                            + "Use a bounded AudioMath helper or guard NaN and bounds locally (#191)."
                    );
                }

                return;
            }

            if (
                IsConvertFloatToInt(method, out TargetRange convertRange)
                && !IsGuardedConversion(
                    invocation,
                    argument,
                    argumentType,
                    convertRange,
                    RoundingKind.RoundToEven,
                    method.Parameters[0].Type.SpecialType == SpecialType.System_Single,
                    model
                )
            )
            {
                findings.Add(
                    $"{SourceChecks.Location(invocation)}: [float-to-int] 'Convert.{method.Name}' converts {argumentType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} "
                        + $"to {method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} without a local NaN and range guard. "
                        + "Use a bounded AudioMath helper or guard NaN and bounds locally (#191)."
                );
                return;
            }

            if (IsConvertObjectToInt(method, out TargetRange objectRange))
            {
                ExpressionSyntax underlying = UnwrapObjectBox(argument, model);
                ITypeSymbol underlyingType = model.GetTypeInfo(underlying).Type;
                if (IsFloatingPoint(underlyingType))
                {
                    if (!IsGuardedConversion(invocation, underlying, underlyingType, objectRange, RoundingKind.RoundToEven, false, model))
                    {
                        findings.Add(
                            $"{SourceChecks.Location(invocation)}: [float-to-int] 'Convert.{method.Name}' converts boxed {underlyingType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} "
                                + $"to {method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} without a local NaN and range guard. "
                                + "Use a bounded AudioMath helper or guard NaN and bounds locally (#191)."
                        );
                    }

                    return;
                }

                if (
                    (underlyingType is null or { TypeKind: TypeKind.Error } or { SpecialType: SpecialType.System_Object })
                    && !(model.GetConstantValue(underlying) is { HasValue: true, Value: null })
                )
                {
                    findings.Add(
                        $"{SourceChecks.Location(invocation)}: [float-to-int] 'Convert.{method.Name}' converts an object or unresolved value to "
                            + $"{method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}, so the check cannot prove it is not an unguarded float-to-integer conversion (#191)."
                    );
                }
            }
        }

        private static bool IsGuardedConversion(
            SyntaxNode conversionNode,
            ExpressionSyntax operand,
            ITypeSymbol sourceType,
            TargetRange range,
            RoundingKind outerRounding,
            bool parameterIsFloat,
            SemanticModel model
        )
        {
            ExpressionSyntax unwrapped = Unwrap(operand);
            if (TryGetConstantDouble(unwrapped, model, out double constantValue))
            {
                double effective = parameterIsFloat ? (double)(float)constantValue : constantValue;
                return ValueFits(effective, range, outerRounding);
            }

            RoundingKind rounding = outerRounding;
            ExpressionSyntax inner = unwrapped;
            if (outerRounding == RoundingKind.Truncate && TryUnwrapMathRounding(unwrapped, model, out ExpressionSyntax roundedArgument, out RoundingKind innerRounding))
            {
                inner = Unwrap(roundedArgument);
                rounding = innerRounding;
                if (TryGetConstantDouble(inner, model, out double innerConstant))
                {
                    double effective = parameterIsFloat ? (double)(float)innerConstant : innerConstant;
                    return ValueFits(effective, range, rounding);
                }
            }

            if (IsGuardedClampFinite(inner, range, rounding, model))
            {
                return true;
            }

            ISymbol targetSymbol = TrackedSymbol(inner, model);
            if (targetSymbol == null || !IsSafeToTrack(conversionNode, targetSymbol, model))
            {
                return false;
            }

            ITypeSymbol trackedType = UnwrapNullable(model.GetTypeInfo(inner).Type ?? sourceType);
            GuardFacts facts = CollectGuardFacts(conversionNode, targetSymbol, model);
            return facts.ProvesInRange(range, rounding, trackedType?.SpecialType == SpecialType.System_Single, parameterIsFloat);
        }

        private static bool IsGuardedClampFinite(ExpressionSyntax expression, TargetRange range, RoundingKind rounding, SemanticModel model)
        {
            if (
                expression is not InvocationExpressionSyntax call
                || model.GetSymbolInfo(call).Symbol is not IMethodSymbol { Name: "ClampFinite" } method
                || !IsAudioMath(method.ContainingType)
                || method.Parameters.Length != 4
                || !TryGetBoundArgument(call, method, 1, model, out ExpressionSyntax minArg)
                || !TryGetBoundArgument(call, method, 2, model, out ExpressionSyntax maxArg)
                || !TryGetBoundArgument(call, method, 3, model, out ExpressionSyntax fallbackArg)
            )
            {
                return false;
            }

            return TryGetBoundInterval(minArg, true, model, out double minLow, out double minHigh)
                && TryGetBoundInterval(maxArg, true, model, out double maxLow, out double maxHigh)
                && TryGetBoundInterval(fallbackArg, true, model, out double fallbackLow, out double fallbackHigh)
                && ValueFits(minLow, range, rounding)
                && ValueFits(minHigh, range, rounding)
                && ValueFits(maxLow, range, rounding)
                && ValueFits(maxHigh, range, rounding)
                && ValueFits(fallbackLow, range, rounding)
                && ValueFits(fallbackHigh, range, rounding);
        }

        private static bool IsSafeToTrack(SyntaxNode conversionNode, ISymbol targetSymbol, SemanticModel model)
        {
            if (targetSymbol is IFieldSymbol field)
            {
                if (conversionNode.Ancestors().Any(ancestor => ancestor is ConstructorDeclarationSyntax || ancestor.IsKind(SyntaxKind.InitAccessorDeclaration)))
                {
                    return false;
                }

                return field.IsStatic || field.ContainingType.TypeKind != TypeKind.Struct;
            }

            SyntaxNode scope = conversionNode.Ancestors().FirstOrDefault(ancestor => ancestor is MemberDeclarationSyntax);
            if (scope == null)
            {
                return true;
            }

            bool capturedByEnclosingDeferredScope = conversionNode
                .Ancestors()
                .Any(ancestor =>
                    ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or QueryExpressionSyntax
                    && !targetSymbol.DeclaringSyntaxReferences.Any(reference => ancestor.Span.Contains(reference.Span))
                );
            if (capturedByEnclosingDeferredScope && MayModify(scope, targetSymbol, model))
            {
                return false;
            }

            foreach (SyntaxNode node in scope.DescendantNodes())
            {
                if (node is RefExpressionSyntax refExpression && SameSymbol(refExpression.Expression, targetSymbol, model))
                {
                    return false;
                }

                if (
                    node is ArgumentSyntax argument
                    && (argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword))
                    && SameSymbol(argument.Expression, targetSymbol, model)
                )
                {
                    return false;
                }

                if (
                    node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or QueryExpressionSyntax
                    && !targetSymbol.DeclaringSyntaxReferences.Any(reference => node.Span.Contains(reference.Span))
                    && MayModify(node, targetSymbol, model)
                )
                {
                    return false;
                }
            }

            return true;
        }

        private static GuardFacts CollectGuardFacts(SyntaxNode conversionNode, ISymbol targetSymbol, SemanticModel model)
        {
            GuardFacts facts = new();
            SyntaxNode current = conversionNode;
            while (
                current != null
                && current is not MemberDeclarationSyntax
                && current is not AnonymousFunctionExpressionSyntax
                && current is not LocalFunctionStatementSyntax
                && current is not QueryExpressionSyntax
            )
            {
                SyntaxNode parent = current.Parent;
                if (parent == null || parent is LabeledStatementSyntax)
                {
                    break;
                }

                if (parent is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax && MayModify(parent, targetSymbol, model))
                {
                    break;
                }

                switch (parent)
                {
                    case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression) && binary.Right == current:
                        if (MayModify(binary.Left, targetSymbol, model))
                        {
                            return facts;
                        }

                        ExtractFacts(binary.Left, true, targetSymbol, model, facts);
                        break;
                    case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalOrExpression) && binary.Right == current:
                        if (MayModify(binary.Left, targetSymbol, model))
                        {
                            return facts;
                        }

                        ExtractFacts(binary.Left, false, targetSymbol, model, facts);
                        break;
                    case ConditionalExpressionSyntax conditional when conditional.WhenTrue == current:
                        if (MayModify(conditional.Condition, targetSymbol, model))
                        {
                            return facts;
                        }

                        ExtractFacts(conditional.Condition, true, targetSymbol, model, facts);
                        break;
                    case ConditionalExpressionSyntax conditional when conditional.WhenFalse == current:
                        if (MayModify(conditional.Condition, targetSymbol, model))
                        {
                            return facts;
                        }

                        ExtractFacts(conditional.Condition, false, targetSymbol, model, facts);
                        break;
                    case IfStatementSyntax ifStatement when ifStatement.Statement == current:
                        if (MayModify(ifStatement.Condition, targetSymbol, model))
                        {
                            return facts;
                        }

                        ExtractFacts(ifStatement.Condition, true, targetSymbol, model, facts);
                        break;
                    case IfStatementSyntax ifStatement when ifStatement.Else == current:
                        break;
                    case ElseClauseSyntax elseClause when elseClause.Statement == current && elseClause.Parent is IfStatementSyntax parentIf:
                        if (MayModify(parentIf.Condition, targetSymbol, model))
                        {
                            return facts;
                        }

                        ExtractFacts(parentIf.Condition, false, targetSymbol, model, facts);
                        break;
                    case CatchClauseSyntax catchClause when parent.Parent is TryStatementSyntax tryForCatch:
                        if (MayModifyBeforeCatch(tryForCatch, catchClause, targetSymbol, model))
                        {
                            return facts;
                        }

                        break;
                    case FinallyClauseSyntax
                        when parent.Parent is TryStatementSyntax tryForFinally
                            && (
                                MayModify(tryForFinally.Block, targetSymbol, model)
                                || tryForFinally.Catches.Any(clause => MayModify(clause, targetSymbol, model))
                                || AnyEnclosingCatchFilterMayModify(tryForFinally, targetSymbol, model)
                            ):
                        return facts;
                    case TryStatementSyntax:
                        break;
                    case SwitchSectionSyntax section when current is StatementSyntax sectionStatement:
                        if (CollectPrecedingStatementFacts(section.Statements, sectionStatement, targetSymbol, model, facts))
                        {
                            return facts;
                        }

                        break;
                    case SwitchStatementSyntax switchStatement when MayModify(switchStatement, targetSymbol, model):
                        return facts;
                    case BlockSyntax block when current is StatementSyntax statement:
                        if (CollectPrecedingStatementFacts(block.Statements, statement, targetSymbol, model, facts))
                        {
                            return facts;
                        }

                        break;
                    default:
                        if (MayModifySiblingBefore(parent, current, targetSymbol, model))
                        {
                            return facts;
                        }

                        break;
                }

                current = parent;
            }

            return facts;
        }

        private static bool CollectPrecedingStatementFacts(
            SyntaxList<StatementSyntax> statements,
            StatementSyntax currentStatement,
            ISymbol targetSymbol,
            SemanticModel model,
            GuardFacts facts
        )
        {
            if (currentStatement is LabeledStatementSyntax)
            {
                return true;
            }

            int index = statements.IndexOf(currentStatement);
            for (int cursor = index - 1; 0 <= cursor; --cursor)
            {
                StatementSyntax prior = statements[cursor];
                if (HasLabel(prior) || MayModify(prior, targetSymbol, model))
                {
                    return true;
                }

                if (prior is IfStatementSyntax ifStatement && AlwaysExits(ifStatement.Statement) && (ifStatement.Else == null || AlwaysExits(ifStatement.Else.Statement)))
                {
                    ExtractFacts(ifStatement.Condition, false, targetSymbol, model, facts);
                }
            }

            return false;
        }

        private static bool HasLabel(SyntaxNode node)
        {
            return node.DescendantNodesAndSelf().OfType<LabeledStatementSyntax>().Any();
        }

        private static bool AnyEnclosingCatchFilterMayModify(TryStatementSyntax innerTry, ISymbol targetSymbol, SemanticModel model)
        {
            foreach (SyntaxNode ancestor in innerTry.Ancestors())
            {
                if (ancestor is MemberDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                {
                    break;
                }

                if (ancestor is TryStatementSyntax outerTry && outerTry.Catches.Any(clause => clause.Filter != null && MayModify(clause.Filter, targetSymbol, model)))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MayModifyBeforeCatch(TryStatementSyntax tryStatement, CatchClauseSyntax catchClause, ISymbol targetSymbol, SemanticModel model)
        {
            if (MayModify(tryStatement.Block, targetSymbol, model))
            {
                return true;
            }

            foreach (CatchClauseSyntax clause in tryStatement.Catches)
            {
                if (clause.Filter != null && MayModify(clause.Filter, targetSymbol, model))
                {
                    return true;
                }

                if (clause == catchClause)
                {
                    break;
                }
            }

            return false;
        }

        private static bool MayModifySiblingBefore(SyntaxNode parent, SyntaxNode current, ISymbol targetSymbol, SemanticModel model)
        {
            foreach (SyntaxNode child in parent.ChildNodes())
            {
                if (child == current)
                {
                    break;
                }

                if (MayModify(child, targetSymbol, model))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AlwaysExits(StatementSyntax statement)
        {
            return statement switch
            {
                ReturnStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax or ThrowStatementSyntax => true,
                BlockSyntax block => 0 < block.Statements.Count && AlwaysExits(block.Statements[block.Statements.Count - 1]),
                IfStatementSyntax { Else: not null } ifStatement => AlwaysExits(ifStatement.Statement) && AlwaysExits(ifStatement.Else.Statement),
                _ => false,
            };
        }

        private static bool MayModify(SyntaxNode node, ISymbol targetSymbol, SemanticModel model)
        {
            foreach (SyntaxNode descendant in node.DescendantNodesAndSelf())
            {
                switch (descendant)
                {
                    case AssignmentExpressionSyntax assignment
                        when assignment.Left.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Any(target => SameSymbol(target, targetSymbol, model)):
                    case PrefixUnaryExpressionSyntax prefix
                        when (prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression))
                            && SameSymbol(prefix.Operand, targetSymbol, model):
                    case PostfixUnaryExpressionSyntax postfix
                        when (postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression))
                            && SameSymbol(postfix.Operand, targetSymbol, model):
                    case ArgumentSyntax argument
                        when (argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword))
                            && SameSymbol(argument.Expression, targetSymbol, model):
                        return true;
                }
            }

            return false;
        }

        private static void ExtractFacts(ExpressionSyntax condition, bool expected, ISymbol targetSymbol, SemanticModel model, GuardFacts facts)
        {
            ExpressionSyntax expression = Unwrap(condition);
            if (expression is PrefixUnaryExpressionSyntax unary && unary.IsKind(SyntaxKind.LogicalNotExpression))
            {
                ExtractFacts(unary.Operand, !expected, targetSymbol, model, facts);
                return;
            }

            if (expression is BinaryExpressionSyntax binary)
            {
                if (expected && binary.IsKind(SyntaxKind.LogicalAndExpression))
                {
                    ExtractFacts(binary.Left, true, targetSymbol, model, facts);
                    ExtractFacts(binary.Right, true, targetSymbol, model, facts);
                    return;
                }

                if (!expected && binary.IsKind(SyntaxKind.LogicalOrExpression))
                {
                    ExtractFacts(binary.Left, false, targetSymbol, model, facts);
                    ExtractFacts(binary.Right, false, targetSymbol, model, facts);
                    return;
                }

                ExtractComparisonFacts(binary, expected, targetSymbol, model, facts);
                return;
            }

            if (
                expression is InvocationExpressionSyntax call
                && model.GetSymbolInfo(call).Symbol is IMethodSymbol method
                && TryGetBoundArgument(call, method, 0, model, out ExpressionSyntax arg)
                && SameSymbol(arg, targetSymbol, model)
                && ((expected && IsFiniteCheck(method)) || (!expected && IsNaNCheck(method)))
            )
            {
                facts.NotNaN = true;
            }
        }

        private static void ExtractComparisonFacts(BinaryExpressionSyntax binary, bool expected, ISymbol targetSymbol, SemanticModel model, GuardFacts facts)
        {
            SyntaxKind kind = binary.Kind();
            if (
                kind != SyntaxKind.LessThanExpression
                && kind != SyntaxKind.LessThanOrEqualExpression
                && kind != SyntaxKind.GreaterThanExpression
                && kind != SyntaxKind.GreaterThanOrEqualExpression
            )
            {
                return;
            }

            bool leftIsTarget = SameSymbol(binary.Left, targetSymbol, model);
            if (leftIsTarget == SameSymbol(binary.Right, targetSymbol, model))
            {
                return;
            }

            ExpressionSyntax boundExpression = leftIsTarget ? binary.Right : binary.Left;
            bool isLess = leftIsTarget
                ? kind == SyntaxKind.LessThanExpression || kind == SyntaxKind.LessThanOrEqualExpression
                : kind == SyntaxKind.GreaterThanExpression || kind == SyntaxKind.GreaterThanOrEqualExpression;
            bool isStrict = kind == SyntaxKind.LessThanExpression || kind == SyntaxKind.GreaterThanExpression;
            if (!TryGetBoundInterval(boundExpression, IsFloatComparison(binary, model), model, out double boundMin, out double boundMax))
            {
                return;
            }

            if (expected)
            {
                // A true IEEE 754 ordered comparison always proves the operand is not NaN (and not null for Nullable<T>).
                if (isLess)
                {
                    facts.AddUpper(boundMax, isStrict, provesNotNaN: true);
                }
                else
                {
                    facts.AddLower(boundMin, isStrict, provesNotNaN: true);
                }
            }
            else if (isLess)
            {
                // A false IEEE 754 ordered comparison does NOT reject NaN; it applies only once NotNaN is also proven.
                facts.AddLower(boundMin, !isStrict, provesNotNaN: false);
            }
            else
            {
                facts.AddUpper(boundMax, !isStrict, provesNotNaN: false);
            }
        }

        private static bool IsFloatComparison(BinaryExpressionSyntax binary, SemanticModel model)
        {
            ITypeSymbol leftType = UnwrapNullable(model.GetTypeInfo(binary.Left).ConvertedType ?? model.GetTypeInfo(binary.Left).Type);
            ITypeSymbol rightType = UnwrapNullable(model.GetTypeInfo(binary.Right).ConvertedType ?? model.GetTypeInfo(binary.Right).Type);
            return leftType?.SpecialType == SpecialType.System_Single && rightType?.SpecialType == SpecialType.System_Single;
        }

        private static bool TryGetBoundInterval(ExpressionSyntax expression, bool evaluatedInFloat, SemanticModel model, out double minimum, out double maximum)
        {
            if (TryGetConstantDouble(expression, model, out double constant) && !double.IsNaN(constant) && !double.IsInfinity(constant))
            {
                double adjusted = evaluatedInFloat ? (double)(float)constant : constant;
                if (!double.IsInfinity(adjusted))
                {
                    minimum = adjusted;
                    maximum = adjusted;
                    return true;
                }
            }

            ITypeSymbol type = model.GetTypeInfo(Unwrap(expression)).Type;
            if (
                type != null
                && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T
                && type.SpecialType is not (SpecialType.System_IntPtr or SpecialType.System_UIntPtr)
                && TryGetTargetRange(type, out TargetRange range)
            )
            {
                double typeMax = range.ExclusiveMax <= 4294967296d ? range.ExclusiveMax - 1d : range.ExclusiveMax;
                minimum = evaluatedInFloat ? (double)(float)range.InclusiveMin : range.InclusiveMin;
                maximum = evaluatedInFloat ? (double)(float)typeMax : typeMax;
                return true;
            }

            minimum = 0d;
            maximum = 0d;
            return false;
        }

        private static bool TryGetTargetRange(ITypeSymbol type, out TargetRange range)
        {
            type = UnwrapNullable(type);
            if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: not null } enumType)
            {
                type = enumType.EnumUnderlyingType;
            }

            (bool matched, double min, double max) = (type?.SpecialType ?? SpecialType.None) switch
            {
                SpecialType.System_SByte => (true, -128d, 128d),
                SpecialType.System_Byte => (true, 0d, 256d),
                SpecialType.System_Int16 => (true, -32768d, 32768d),
                SpecialType.System_UInt16 or SpecialType.System_Char => (true, 0d, 65536d),
                SpecialType.System_Int32 or SpecialType.System_IntPtr => (true, -2147483648d, 2147483648d),
                SpecialType.System_UInt32 or SpecialType.System_UIntPtr => (true, 0d, 4294967296d),
                SpecialType.System_Int64 => (true, -9223372036854775808d, 9223372036854775808d),
                SpecialType.System_UInt64 => (true, 0d, 18446744073709551616d),
                _ => (false, 0d, 0d),
            };
            range = new TargetRange(min, max);
            return matched;
        }

        private static double ApplyRounding(double value, RoundingKind rounding)
        {
            return rounding switch
            {
                RoundingKind.Floor => Math.Floor(value),
                RoundingKind.Ceiling => Math.Ceiling(value),
                RoundingKind.RoundToEven => Math.Round(value, MidpointRounding.ToEven),
                RoundingKind.RoundAwayFromZero => Math.Round(value, MidpointRounding.AwayFromZero),
                _ => Math.Truncate(value),
            };
        }

        private static bool ValueFits(double value, TargetRange range, RoundingKind rounding)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return false;
            }

            double converted = ApplyRounding(value, rounding);
            return range.InclusiveMin <= converted && converted < range.ExclusiveMax;
        }

        private static bool LowerFits(Bound lower, TargetRange range, RoundingKind rounding, bool sourceIsFloat, bool parameterIsFloat)
        {
            if (double.IsNaN(lower.Value) || double.IsInfinity(lower.Value))
            {
                return false;
            }

            double endpoint = lower.Strict ? (sourceIsFloat ? SmallestFloatStrictlyAbove(lower.Value) : Math.BitIncrement(lower.Value)) : lower.Value;
            if (parameterIsFloat)
            {
                endpoint = (double)(float)endpoint;
            }

            if (double.IsNaN(endpoint) || double.IsInfinity(endpoint))
            {
                return false;
            }

            return range.InclusiveMin <= ApplyRounding(endpoint, rounding);
        }

        private static bool UpperFits(Bound upper, TargetRange range, RoundingKind rounding, bool sourceIsFloat, bool parameterIsFloat)
        {
            if (double.IsNaN(upper.Value) || double.IsInfinity(upper.Value))
            {
                return false;
            }

            double endpoint;
            if (upper.Strict)
            {
                if (range.ExclusiveMax < upper.Value)
                {
                    return false;
                }

                if (!parameterIsFloat && upper.Value == range.ExclusiveMax && (rounding == RoundingKind.Truncate || rounding == RoundingKind.Floor))
                {
                    return true;
                }

                endpoint = sourceIsFloat ? LargestFloatStrictlyBelow(upper.Value) : Math.BitDecrement(upper.Value);
            }
            else
            {
                endpoint = upper.Value;
            }

            if (parameterIsFloat)
            {
                endpoint = (double)(float)endpoint;
            }

            return ValueFits(endpoint, range, rounding);
        }

        private static double SmallestFloatStrictlyAbove(double value)
        {
            float narrowed = (float)value;
            if (float.IsNegativeInfinity(narrowed))
            {
                return float.MinValue;
            }

            return value < (double)narrowed ? (double)narrowed : MathF.BitIncrement(narrowed);
        }

        private static double LargestFloatStrictlyBelow(double value)
        {
            float narrowed = (float)value;
            if (float.IsPositiveInfinity(narrowed))
            {
                return float.MaxValue;
            }

            // When narrowing rounded down, narrowed itself is strictly below value and reachable by a float variable.
            return (double)narrowed < value ? (double)narrowed : MathF.BitDecrement(narrowed);
        }

        private static bool TryUnwrapMathRounding(ExpressionSyntax expression, SemanticModel model, out ExpressionSyntax argument, out RoundingKind rounding)
        {
            if (
                expression is InvocationExpressionSyntax call
                && model.GetSymbolInfo(call).Symbol is IMethodSymbol method
                && IsSystemMath(method.ContainingType)
                && TryGetBoundArgument(call, method, 0, model, out ExpressionSyntax valueArgument)
            )
            {
                switch (method.Name)
                {
                    case "Floor" when method.Parameters.Length == 1:
                        argument = valueArgument;
                        rounding = RoundingKind.Floor;
                        return true;
                    case "Ceiling" when method.Parameters.Length == 1:
                        argument = valueArgument;
                        rounding = RoundingKind.Ceiling;
                        return true;
                    case "Truncate" when method.Parameters.Length == 1:
                        argument = valueArgument;
                        rounding = RoundingKind.Truncate;
                        return true;
                    case "Round" when method.Parameters.Length == 1:
                        argument = valueArgument;
                        rounding = RoundingKind.RoundToEven;
                        return true;
                    case "Round"
                        when method.Parameters.Length == 2
                            && method.Parameters[1].Type.Name == nameof(MidpointRounding)
                            && TryGetBoundArgument(call, method, 1, model, out ExpressionSyntax modeArgument)
                            && TryGetMidpointRoundingKind(modeArgument, model, out RoundingKind modeKind):
                        argument = valueArgument;
                        rounding = modeKind;
                        return true;
                }
            }

            argument = null;
            rounding = default;
            return false;
        }

        private static bool TryGetMidpointRoundingKind(ExpressionSyntax modeArgument, SemanticModel model, out RoundingKind rounding)
        {
            Optional<object> constant = model.GetConstantValue(modeArgument);
            if (!constant.HasValue || constant.Value is not int modeValue)
            {
                rounding = default;
                return false;
            }

            rounding = (MidpointRounding)modeValue switch
            {
                MidpointRounding.ToEven => RoundingKind.RoundToEven,
                MidpointRounding.AwayFromZero => RoundingKind.RoundAwayFromZero,
                MidpointRounding.ToZero => RoundingKind.Truncate,
                MidpointRounding.ToNegativeInfinity => RoundingKind.Floor,
                MidpointRounding.ToPositiveInfinity => RoundingKind.Ceiling,
                _ => default,
            };
            return rounding != default;
        }

        private static bool TryGetBoundArgument(InvocationExpressionSyntax call, IMethodSymbol method, int parameterOrdinal, SemanticModel model, out ExpressionSyntax expression)
        {
            if (parameterOrdinal < 0 || method.Parameters.Length <= parameterOrdinal)
            {
                expression = null;
                return false;
            }

            if (model.GetOperation(call) is IInvocationOperation operation)
            {
                foreach (IArgumentOperation argument in operation.Arguments)
                {
                    if (argument.Parameter?.Ordinal == parameterOrdinal && argument.Syntax is ArgumentSyntax syntax)
                    {
                        expression = syntax.Expression;
                        return true;
                    }
                }
            }

            string parameterName = method.Parameters[parameterOrdinal].Name;
            SeparatedSyntaxList<ArgumentSyntax> arguments = call.ArgumentList.Arguments;
            for (int index = 0; index < arguments.Count; ++index)
            {
                ArgumentSyntax argument = arguments[index];
                if (argument.NameColon != null && argument.NameColon.Name.Identifier.ValueText == parameterName)
                {
                    expression = argument.Expression;
                    return true;
                }
            }

            if (parameterOrdinal < arguments.Count && arguments[parameterOrdinal].NameColon == null)
            {
                for (int prior = 0; prior < parameterOrdinal; ++prior)
                {
                    if (arguments[prior].NameColon != null)
                    {
                        expression = null;
                        return false;
                    }
                }

                expression = arguments[parameterOrdinal].Expression;
                return true;
            }

            expression = null;
            return false;
        }

        private static bool TryGetConstantDouble(ExpressionSyntax expression, SemanticModel model, out double value)
        {
            Optional<object> constant = model.GetConstantValue(expression);
            if (!constant.HasValue || constant.Value == null)
            {
                value = 0d;
                return false;
            }

            (bool matched, double resolved) = constant.Value switch
            {
                float f => (true, (double)f),
                double d => (true, d),
                sbyte sb => (true, (double)sb),
                byte b => (true, (double)b),
                short s => (true, (double)s),
                ushort us => (true, (double)us),
                int i => (true, (double)i),
                uint ui => (true, (double)ui),
                long l => (true, (double)l),
                ulong ul => (true, (double)ul),
                char c => (true, (double)c),
                _ => (false, 0d),
            };
            value = resolved;
            return matched;
        }

        private static ISymbol TrackedSymbol(ExpressionSyntax expression, SemanticModel model)
        {
            ExpressionSyntax unwrapped = Unwrap(expression);
            if (unwrapped is not IdentifierNameSyntax && unwrapped is not MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax })
            {
                return null;
            }

            ISymbol symbol = model.GetSymbolInfo(unwrapped).Symbol;
            return symbol is ILocalSymbol { IsRef: false } or IParameterSymbol { RefKind: RefKind.None } or IFieldSymbol { IsReadOnly: true } ? symbol : null;
        }

        private static bool SameSymbol(ExpressionSyntax expression, ISymbol targetSymbol, SemanticModel model)
        {
            ISymbol symbol = TrackedSymbol(expression, model);
            return symbol != null && SymbolEqualityComparer.Default.Equals(symbol, targetSymbol);
        }

        private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }

            return expression;
        }

        private static ITypeSymbol UnwrapNullable(ITypeSymbol type)
        {
            return type is INamedTypeSymbol { OriginalDefinition: { SpecialType: SpecialType.System_Nullable_T } } nullable ? nullable.TypeArguments[0] : type;
        }

        private static bool IsFloatingPoint(ITypeSymbol type)
        {
            ITypeSymbol underlying = UnwrapNullable(type);
            return underlying != null && (underlying.SpecialType == SpecialType.System_Single || underlying.SpecialType == SpecialType.System_Double);
        }

        private static bool IsSystemMath(INamedTypeSymbol type)
        {
            return type is { Name: "Math" or "MathF", ContainingNamespace: { Name: "System", ContainingNamespace: { IsGlobalNamespace: true } } };
        }

        private static bool IsAudioMath(INamedTypeSymbol type)
        {
            return type is { Name: "AudioMath" } && type.ContainingNamespace.ToDisplayString() == "WallstopStudios.DxAudio";
        }

        private static bool IsFiniteCheck(IMethodSymbol method)
        {
            return method.Name == "IsFinite"
                && (
                    IsAudioMath(method.ContainingType)
                    || method.ContainingType.SpecialType == SpecialType.System_Single
                    || method.ContainingType.SpecialType == SpecialType.System_Double
                );
        }

        private static bool IsNaNCheck(IMethodSymbol method)
        {
            return method.Name == "IsNaN" && (method.ContainingType.SpecialType == SpecialType.System_Single || method.ContainingType.SpecialType == SpecialType.System_Double);
        }

        private static bool IsMathfToInt(IMethodSymbol method, out RoundingKind rounding)
        {
            if (method.ContainingType is { Name: "Mathf", ContainingNamespace: { Name: "UnityEngine", ContainingNamespace: { IsGlobalNamespace: true } } })
            {
                rounding = method.Name switch
                {
                    "FloorToInt" => RoundingKind.Floor,
                    "CeilToInt" => RoundingKind.Ceiling,
                    "RoundToInt" => RoundingKind.RoundToEven,
                    _ => default,
                };
                return rounding != default;
            }

            rounding = default;
            return false;
        }

        private static ExpressionSyntax UnwrapObjectBox(ExpressionSyntax expression, SemanticModel model)
        {
            while (true)
            {
                expression = Unwrap(expression);
                if (expression is CastExpressionSyntax cast && model.GetTypeInfo(cast).Type?.SpecialType == SpecialType.System_Object)
                {
                    expression = cast.Expression;
                    continue;
                }

                if (
                    expression is BinaryExpressionSyntax binary
                    && binary.IsKind(SyntaxKind.AsExpression)
                    && model.GetTypeInfo(binary).Type?.SpecialType == SpecialType.System_Object
                )
                {
                    expression = binary.Left;
                    continue;
                }

                return expression;
            }
        }

        private static bool IsConvertToIntMethod(IMethodSymbol method, out TargetRange range)
        {
            if (
                method.ContainingType is { Name: "Convert", ContainingNamespace: { Name: "System", ContainingNamespace: { IsGlobalNamespace: true } } }
                && (method.Parameters.Length == 1 || (method.Parameters.Length == 2 && method.Parameters[1].Type.Name == nameof(IFormatProvider)))
                && TryGetTargetRange(method.ReturnType, out range)
            )
            {
                return method.Name is "ToSByte" or "ToByte" or "ToInt16" or "ToUInt16" or "ToInt32" or "ToUInt32" or "ToInt64" or "ToUInt64" or "ToChar";
            }

            range = new TargetRange(0d, 0d);
            return false;
        }

        private static bool IsConvertFloatToInt(IMethodSymbol method, out TargetRange range)
        {
            return IsConvertToIntMethod(method, out range) && IsFloatingPoint(method.Parameters[0].Type);
        }

        private static bool IsConvertObjectToInt(IMethodSymbol method, out TargetRange range)
        {
            return IsConvertToIntMethod(method, out range) && method.Parameters[0].Type.SpecialType == SpecialType.System_Object;
        }

        private static bool IsBannedConversionMethod(IMethodSymbol method)
        {
            return IsMathfToInt(method, out _) || IsConvertFloatToInt(method, out _) || IsConvertObjectToInt(method, out _);
        }

        private enum RoundingKind
        {
            [Obsolete("Unset enum value; pass an explicit member.", true)]
            Unknown = 0,
            Truncate = 1,
            Floor = 2,
            Ceiling = 3,
            RoundToEven = 4,
            RoundAwayFromZero = 5,
        }

        private readonly struct Bound
        {
            internal readonly double Value;
            internal readonly bool Strict;

            internal Bound(double value, bool strict)
            {
                Value = value;
                Strict = strict;
            }
        }

        private readonly struct TargetRange
        {
            internal readonly double InclusiveMin;
            internal readonly double ExclusiveMax;

            internal TargetRange(double inclusiveMin, double exclusiveMax)
            {
                InclusiveMin = inclusiveMin;
                ExclusiveMax = exclusiveMax;
            }
        }

        private sealed class GuardFacts
        {
            internal bool NotNaN;
            internal Bound? Lower;
            internal Bound? Upper;
            internal Bound? LowerIfNotNaN;
            internal Bound? UpperIfNotNaN;

            private static Bound TighterLower(Bound? existing, Bound candidate)
            {
                if (!existing.HasValue || existing.Value.Value < candidate.Value)
                {
                    return candidate;
                }

                return candidate.Value < existing.Value.Value ? existing.Value : new Bound(existing.Value.Value, existing.Value.Strict || candidate.Strict);
            }

            private static Bound TighterUpper(Bound? existing, Bound candidate)
            {
                if (!existing.HasValue || candidate.Value < existing.Value.Value)
                {
                    return candidate;
                }

                return existing.Value.Value < candidate.Value ? existing.Value : new Bound(existing.Value.Value, existing.Value.Strict || candidate.Strict);
            }

            internal void AddLower(double value, bool strict, bool provesNotNaN)
            {
                if (provesNotNaN)
                {
                    NotNaN = true;
                    Lower = TighterLower(Lower, new Bound(value, strict));
                }
                else
                {
                    LowerIfNotNaN = TighterLower(LowerIfNotNaN, new Bound(value, strict));
                }
            }

            internal void AddUpper(double value, bool strict, bool provesNotNaN)
            {
                if (provesNotNaN)
                {
                    NotNaN = true;
                    Upper = TighterUpper(Upper, new Bound(value, strict));
                }
                else
                {
                    UpperIfNotNaN = TighterUpper(UpperIfNotNaN, new Bound(value, strict));
                }
            }

            internal bool ProvesInRange(TargetRange range, RoundingKind rounding, bool sourceIsFloat, bool parameterIsFloat)
            {
                if (!NotNaN)
                {
                    return false;
                }

                Bound? lower = LowerIfNotNaN.HasValue ? TighterLower(Lower, LowerIfNotNaN.Value) : Lower;
                Bound? upper = UpperIfNotNaN.HasValue ? TighterUpper(Upper, UpperIfNotNaN.Value) : Upper;
                return lower.HasValue
                    && upper.HasValue
                    && LowerFits(lower.Value, range, rounding, sourceIsFloat, parameterIsFloat)
                    && UpperFits(upper.Value, range, rounding, sourceIsFloat, parameterIsFloat);
            }
        }
    }
}
