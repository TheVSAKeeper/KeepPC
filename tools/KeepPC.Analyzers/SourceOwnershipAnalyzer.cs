using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace KeepPC.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SourceOwnershipAnalyzer : DiagnosticAnalyzer
{
    private const int Limit = 500;
    private static readonly DiagnosticDescriptor Length = new("KPC001", "Limit source file length",
        "File has {0} lines (limit {1}). Extract an independent responsibility.", "Architecture", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor Split = new("KPC002", "Keep handwritten declarations together",
        "Type '{0}' has handwritten declarations in multiple files", "Architecture", DiagnosticSeverity.Error, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Length, Split];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxTreeAction(CheckLength);
        context.RegisterCompilationStartAction(start =>
        {
            var owners = new ConcurrentDictionary<INamedTypeSymbol, SyntaxTree>(SymbolEqualityComparer.Default);
            start.RegisterSyntaxNodeAction(node =>
            {
                var declaration = (TypeDeclarationSyntax)node.Node;
                if (!declaration.Modifiers.Any(SyntaxKind.PartialKeyword)) return;
                var type = node.SemanticModel.GetDeclaredSymbol(declaration, node.CancellationToken);
                if (type != null && owners.GetOrAdd(type, declaration.SyntaxTree) != declaration.SyntaxTree)
                    node.ReportDiagnostic(Diagnostic.Create(Split, declaration.Identifier.GetLocation(), type.Name));
            }, SyntaxKind.ClassDeclaration, SyntaxKind.StructDeclaration, SyntaxKind.InterfaceDeclaration,
               SyntaxKind.RecordDeclaration, SyntaxKind.RecordStructDeclaration);
        });
    }

    private static void CheckLength(SyntaxTreeAnalysisContext context)
    {
        var lines = context.Tree.GetText(context.CancellationToken).Lines;
        int count = lines.Count - (lines[lines.Count - 1].Span.IsEmpty ? 1 : 0);
        if (count > Limit)
            context.ReportDiagnostic(Diagnostic.Create(Length,
                Location.Create(context.Tree, new TextSpan(lines[Limit].Start, 0)), count, Limit));
    }
}
