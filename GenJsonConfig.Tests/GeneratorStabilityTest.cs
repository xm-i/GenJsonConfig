using System.Globalization;
using GenJsonConfig.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Shouldly;

namespace GenJsonConfig.Tests;

/// <summary>
/// 編集途中のコードや環境の違いに対して、ジェネレータが安定して動作することを検証するテスト。
/// </summary>
public class GeneratorStabilityTest {
	/// <summary>複数の種類のプロパティと継承を含む、検証用のソース。</summary>
	private const string Source = """
		using System.Collections.Generic;
		using GenJsonConfig.Attributes;
		namespace N;
		[GenerateJsonConfigDto] public interface IBase { }
		[GenerateJsonConfigDto][JsonConfigDerivedType("I")] public class Item : IBase { public int Id { get; set; } }
		[GenerateJsonConfigDto] public class Model {
			public IBase? Base { get; set; }
			public List<Item> Items { get; } = new();
			public R3.ReactiveProperty<string> Title { get; } = new("");
		}
		""";

	/// <summary>
	/// 生成されたソースを、ファイル名をキーにして取り出す。
	/// </summary>
	private static Dictionary<string, string> GetSources(GeneratorDriverRunResult result) {
		return result.Results.Single().GeneratedSources.ToDictionary(s => s.HintName, s => s.SourceText.ToString());
	}

	/// <summary>
	/// 同じ入力からは、常に同じコードが生成されることを検証する。
	/// </summary>
	[Fact]
	public void SameInput_GeneratesSameOutput() {
		GetSources(TestHelper.RunGeneratorCore(Source).RunResult)
			.ShouldBe(GetSources(TestHelper.RunGeneratorCore(Source).RunResult));
	}

	/// <summary>
	/// 大文字小文字の変換規則が特殊なカルチャでも、同じコードが生成されることを検証する。
	/// </summary>
	[Fact]
	public void Culture_DoesNotAffectOutput() {
		var original = CultureInfo.CurrentCulture;
		try {
			CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
			var expected = GetSources(TestHelper.RunGeneratorCore(Source).RunResult);

			CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
			GetSources(TestHelper.RunGeneratorCore(Source).RunResult).ShouldBe(expected);
		} finally {
			CultureInfo.CurrentCulture = original;
		}
	}

	/// <summary>
	/// 編集途中の壊れたコードでも、ジェネレータが例外で停止しないことを検証する。
	/// </summary>
	/// <param name="brokenCode">壊れたコード。</param>
	[Theory]
	[InlineData("[GenerateJsonConfigDto] public class")]
	[InlineData("[GenerateJsonConfigDto] public class M { public }")]
	[InlineData("[GenerateJsonConfigDto] public class M { public Missing X { get; set; } }")]
	[InlineData("[GenerateJsonConfigDto] public class M { public System.Collections.Generic.List<Missing> X { get; } }")]
	[InlineData("[GenerateJsonConfigDto] public class M : Missing { public int X { get; set; } }")]
	[InlineData("[GenerateJsonConfigDto] public class M : M { public int X { get; set; } }")]
	[InlineData("[GenerateJsonConfigDto] public class M { public int X { get; set; } public int X { get; set; } }")]
	[InlineData("[GenerateJsonConfigDto(IncludeBaseProperties = )] public class M { }")]
	[InlineData("[GenerateJsonConfigDto][JsonConfigDerivedType] public class M { }")]
	[InlineData("[GenerateJsonConfigDto][JsonConfigDerivedType(null!)] public class M { }")]
	public void IncompleteCode_DoesNotCrashGenerator(string brokenCode) {
		var (runResult, diagnostics, _) = TestHelper.RunGeneratorCore(
			$"using GenJsonConfig.Attributes;\nnamespace N;\n[GenerateJsonConfigDto] public class Valid {{ public int V {{ get; set; }} }}\n{brokenCode}");

		runResult.Results.Single().Exception.ShouldBeNull();
		diagnostics.ShouldNotContain(d => d.Id == "RJG001");
		GetSources(runResult).ShouldContainKey("ValidForJson.g.cs");
	}

	/// <summary>
	/// アダプターの登録が誤っていても、ほかのモデルの生成は続行されることを検証する。
	/// </summary>
	[Fact]
	public void InvalidAdapterRegistration_DoesNotStopOtherModels() {
		var source = """
			using GenJsonConfig.Attributes;
			[assembly: RegisterJsonConfigWrapper(typeof(Box<>), typeof(string))]
			[assembly: RegisterJsonConfigWrapper(null!, null!)]
			public class Box<T> { public T? Value { get; set; } }
			[GenerateJsonConfigDto] public class Broken { public Box<int> B { get; } = new(); }
			[GenerateJsonConfigDto] public class Valid { public int V { get; set; } }
			""";

		var (runResult, diagnostics, _) = TestHelper.RunGeneratorCore(source);

		diagnostics.ShouldHaveSingleItem().Id.ShouldBe("RJG001");
		GetSources(runResult).Keys.ShouldBe(["ValidForJson.g.cs"]);
	}

	/// <summary>
	/// サポートする最も古いコンパイラ（.NET 8 SDK）の既定である C# 12 で、生成コードがコンパイルできることを検証する。
	/// </summary>
	[Fact]
	public void GeneratedCode_CompilesWithCSharp12() {
		var parseOptions = new CSharpParseOptions(LanguageVersion.CSharp12);
		var source = Source.Replace("public R3.ReactiveProperty<string> Title { get; } = new(\"\");", "", StringComparison.Ordinal);
		var compilation = CSharpCompilation.Create(
			"CSharp12",
			[CSharpSyntaxTree.ParseText(source, parseOptions)],
			TestHelper.References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

		CSharpGeneratorDriver.Create([new DefaultJsonDtoGenerator().AsSourceGenerator()], parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

		output.SyntaxTrees.Count().ShouldBe(4);
		output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeEmpty();
	}

	/// <summary>
	/// モデルを変更すると、そのモデルの生成結果だけが変わることを検証する。
	/// </summary>
	[Fact]
	public void EditingModel_UpdatesOnlyThatModel() {
		var before = GetSources(TestHelper.RunGeneratorCore(Source).RunResult);

		var edited = Source.Replace("public int Id { get; set; }", "public long Id { get; set; }", StringComparison.Ordinal);
		var after = GetSources(TestHelper.RunGeneratorCore(edited).RunResult);

		after["ItemForJson.g.cs"].ShouldNotBe(before["ItemForJson.g.cs"]);
		after["ItemForJson.g.cs"].ShouldContain("public long? Id");
		after["IBaseForJson.g.cs"].ShouldBe(before["IBaseForJson.g.cs"]);
		after["ModelForJson.g.cs"].ShouldBe(before["ModelForJson.g.cs"]);
	}

	/// <summary>
	/// 派生型や診断を含む場合でも、関係のない編集では生成結果が再利用され、
	/// 識別子の変更や宣言位置の移動は反映されることを検証する。
	/// </summary>
	[Fact]
	public void IncrementalRun_ReusesOutputs_UntilInputChanges() {
		const string source = """
			using GenJsonConfig.Attributes;
			namespace N;
			[GenerateJsonConfigDto] public interface IBase { }
			[GenerateJsonConfigDto][JsonConfigDerivedType("A")] public class A : IBase { public int X { get; set; } }
			[GenerateJsonConfigDto][JsonConfigDerivedType("Z")] public class NoBase { public System.Collections.Generic.List<int>? Items { get; } }
			public class Outer { [GenerateJsonConfigDto] public class Inner { } }
			""";
		var tree = CSharpSyntaxTree.ParseText(source);
		var compilation = CSharpCompilation.Create(
			"Incremental", [tree], TestHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
		GeneratorDriver driver = CSharpGeneratorDriver.Create(
			[new DefaultJsonDtoGenerator().AsSourceGenerator()],
			driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
		driver = driver.RunGenerators(compilation);
		driver.GetRunResult().Diagnostics.Select(d => d.Id).ShouldBe(["GJC001", "GJC003", "GJC004"], ignoreOrder: true);

		var unrelated = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Unrelated { }"));
		driver = driver.RunGenerators(unrelated);
		GetOutputReasons(driver).ShouldAllBe(r => r == IncrementalStepRunReason.Cached || r == IncrementalStepRunReason.Unchanged);

		var changed = compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(source.Replace("\"A\"", "\"A2\"", StringComparison.Ordinal)));
		driver = driver.RunGenerators(changed);
		GetOutputReasons(driver).ShouldContain(IncrementalStepRunReason.Modified);
		GetSources(driver.GetRunResult())["AForJson.g.cs"].ShouldContain("\"A2\"");

		var moved = compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText("\n\n" + source));
		var expectedLines = driver.GetRunResult().Diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line + 2).ToArray();
		driver = driver.RunGenerators(moved);
		driver.GetRunResult().Diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line).ShouldBe(expectedLines);
	}

	/// <summary>
	/// 直前の実行での、最終出力の再利用状況を取り出す。
	/// </summary>
	private static IncrementalStepRunReason[] GetOutputReasons(GeneratorDriver driver) {
		return [.. driver.GetRunResult().Results.Single().TrackedOutputSteps
			.SelectMany(s => s.Value)
			.SelectMany(s => s.Outputs)
			.Select(o => o.Reason)];
	}
}