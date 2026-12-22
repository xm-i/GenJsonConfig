using System.Collections.Immutable;
using GenJsonConfig.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GenJsonConfig.Tests;

/// <summary>
/// ジェネレータのテストで使用する共通ヘルパー。
/// </summary>
public static class TestHelper {
	/// <summary>
	/// テスト用コンパイルに含める ReactiveProperty のラッパー登録ソース。
	/// </summary>
	private const string RegistrationSource = """
		using R3;
		using GenJsonConfig;
		using GenJsonConfig.Attributes;

		[assembly: RegisterJsonConfigWrapper(typeof(ReactiveProperty<>), typeof(ReactivePropertyAdapter<>))]

		public class ReactivePropertyAdapter<T> : IJsonConfigWrapper<ReactiveProperty<T>, T> {
			public T Get(ReactiveProperty<T> wrapper) => wrapper.Value;
			public void Set(ReactiveProperty<T> wrapper, T value) => wrapper.Value = value;
		}
		""";

	/// <summary>
	/// テスト用コンパイルの参照。実行中ランタイムの全アセンブリ（TPA）には、テストで使う外部ライブラリも含まれる。
	/// 読み込みが重いため、全テストで共有する。
	/// </summary>
	public static ImmutableArray<MetadataReference> References {
		get;
	} = [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
		.Split(Path.PathSeparator)
		.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))];

	/// <summary>
	/// 指定したソースに対してジェネレータを実行する。
	/// 返却する診断には、ジェネレータ自身の診断に加えて、
	/// 生成後のコンパイルで発生したエラー（生成コードがコンパイルできるか）も含まれる。
	/// </summary>
	/// <param name="source">テスト対象のソースコード。</param>
	/// <param name="generator">使用するジェネレータ。省略時は <see cref="DefaultJsonDtoGenerator"/>。</param>
	public static Task<(GeneratorDriverRunResult RunResult, ImmutableArray<Diagnostic> Diagnostics)> RunGenerator(string source, IIncrementalGenerator? generator = null) {
		var (runResult, generatorDiagnostics, outputCompilation) = RunGeneratorCore(source, generator);
		// 生成されたソースツリー上のエラーのみを対象にする（テスト入力側の不備とは区別する）
		var generatedTrees = runResult.GeneratedTrees.ToHashSet();
		var compileErrors = outputCompilation.GetDiagnostics()
			.Where(d => d.Severity == DiagnosticSeverity.Error
				&& d.Location.SourceTree is { } tree
				&& generatedTrees.Contains(tree));
		return Task.FromResult((runResult, generatorDiagnostics.AddRange(compileErrors)));
	}

	/// <summary>
	/// 指定したソースに対してジェネレータを実行し、生成後のコンパイルも返す。
	/// </summary>
	/// <param name="source">テスト対象のソースコード。</param>
	/// <param name="generator">使用するジェネレータ。省略時は <see cref="DefaultJsonDtoGenerator"/>。</param>
	public static (GeneratorDriverRunResult RunResult, ImmutableArray<Diagnostic> GeneratorDiagnostics, Compilation OutputCompilation) RunGeneratorCore(string source, IIncrementalGenerator? generator = null) {
		var compilation = CSharpCompilation.Create(
			"Tests",
			new[] { CSharpSyntaxTree.ParseText(source), CSharpSyntaxTree.ParseText(RegistrationSource) },
			References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

		var driver = CSharpGeneratorDriver.Create(generator ?? new DefaultJsonDtoGenerator());
		driver = (CSharpGeneratorDriver)driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);

		return (driver.GetRunResult(), diagnostics, outputCompilation);
	}
}