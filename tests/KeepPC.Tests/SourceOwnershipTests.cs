using System.Collections.Immutable;
using KeepPC.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace KeepPC.Tests;

public sealed class SourceOwnershipTests
{
    private static readonly PortableExecutableReference Runtime = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string first, string second = "", string path = "Other.cs")
    {
        var compilation = CSharpCompilation.Create("Example",
            [CSharpSyntaxTree.ParseText(first, path: "Example.cs"), CSharpSyntaxTree.ParseText(second, path: path)],
            [Runtime]);
        return compilation.WithAnalyzers([new SourceOwnershipAnalyzer()]).GetAnalyzerDiagnosticsAsync();
    }

    [Test]
    [Arguments(500, "", 0)]
    [Arguments(500, "\r\n", 0)]
    [Arguments(501, "\n", 1)]
    [Arguments(501, "", 1)]
    public async Task CountsPhysicalLines(int count, string suffix, int expected)
    {
        var diagnostics = await AnalyzeAsync(new string('\n', count - 1) + "// end" + suffix);
        await Assert.That(diagnostics.Count(d => d.Id == "KPC001")).IsEqualTo(expected);
    }

    [Test]
    [Arguments("namespace A; partial record R<T> { }", "Other.cs", 1)]
    [Arguments("namespace B; partial record R<T> { }", "Other.cs", 0)]
    [Arguments("namespace A; partial record R { }", "Other.cs", 0)]
    [Arguments("namespace A; partial record R<T> { }", "Other.g.cs", 0)]
    public async Task OnlyHandwrittenPartsOfSameTypeConflict(string second, string path, int expected)
    {
        var diagnostics = await AnalyzeAsync("namespace A; partial record R<T> { }", second, path);
        await Assert.That(diagnostics.Count(d => d.Id == "KPC002")).IsEqualTo(expected);
    }
}
