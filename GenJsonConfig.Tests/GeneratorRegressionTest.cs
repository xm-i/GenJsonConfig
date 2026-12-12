using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Shouldly;

using Xunit;

namespace GenJsonConfig.Tests;

/// <summary>
/// レビューで見つかった不具合（issue #5〜#20）の回帰テスト。
/// 主に「生成コードがコンパイルできること」と「生成内容」を検証する。
/// </summary>
public class GeneratorRegressionTest {

	/// <summary>
	/// 生成結果からヒント名でソースを取り出す。
	/// </summary>
	private static string GetSource(GeneratorDriverRunResult runResult, string hintName) {
		return runResult.Results
			.SelectMany(r => r.GeneratedSources)
			.First(s => s.HintName == hintName)
			.SourceText.ToString();
	}

	/// <summary>
	/// エラー診断の一覧を文字列化する（失敗時のメッセージ用）。
	/// </summary>
	private static string Describe(IEnumerable<Diagnostic> diagnostics) {
		return string.Join(Environment.NewLine, diagnostics.Select(d => d.ToString()));
	}

	#region #6 派生型を具体型で持つプロパティ

	/// <summary>
	/// 派生型を具体型のままプロパティに持っても、生成コードがコンパイルできることを検証する（#6）。
	/// </summary>
	[Fact]
	public async Task DerivedTypeAsConcreteProperty_Compiles() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public interface IBase { }

			[GenerateJsonConfigDto]
			[JsonConfigDerivedType("A")]
			public class A : IBase { public int X { get; set; } }

			[GenerateJsonConfigDto]
			public class Holder { public A? Prop { get; set; } }
			""";

		var (_, diagnostics) = await TestHelper.RunGenerator(source);

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
	}

	/// <summary>
	/// 多段継承（C : B : IBase）で中間の派生型をプロパティに持っても、コンパイルできることを検証する（#6）。
	/// </summary>
	[Fact]
	public async Task MultiLevelDerivedTypeAsProperty_Compiles() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public interface IBase { }

			[GenerateJsonConfigDto]
			[JsonConfigDerivedType("B")]
			public class B : IBase { public int X { get; set; } }

			[GenerateJsonConfigDto]
			[JsonConfigDerivedType("C")]
			public class C : B { public int Y { get; set; } }

			[GenerateJsonConfigDto]
			public class Holder { public B? Prop { get; set; } }
			""";

		var (_, diagnostics) = await TestHelper.RunGenerator(source);

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
	}

	#endregion

	#region #7 同名クラス

	/// <summary>
	/// 別の名前空間にある同名クラスの DTO が、両方とも生成されることを検証する（#7）。
	/// </summary>
	[Fact]
	public async Task SameNameInDifferentNamespaces_BothGenerated() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace A { [GenerateJsonConfigDto] public class Cfg { public int X { get; set; } } }
			namespace B { [GenerateJsonConfigDto] public class Cfg { public int Y { get; set; } } }
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldBeEmpty(Describe(diagnostics));
		var codes = runResult.Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()).ToArray();
		codes.Count(c => c.Contains("namespace A;") && c.Contains("public partial class CfgForJson")).ShouldBe(1);
		codes.Count(c => c.Contains("namespace B;") && c.Contains("public partial class CfgForJson")).ShouldBe(1);
	}

	#endregion

	#region #8 ネスト型・ジェネリック型

	/// <summary>
	/// ネスト型に属性を付けた場合、DTO は生成せず未対応の診断を出すことを検証する（#8）。
	/// </summary>
	[Fact]
	public async Task NestedType_ReportsUnsupportedDiagnostic() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			public class Outer {
				[GenerateJsonConfigDto]
				public class Inner { public int X { get; set; } }
			}
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldContain(d => d.Id == "GJC001" && d.Severity == DiagnosticSeverity.Error);
		diagnostics.Where(d => d.Id != "GJC001").ShouldBeEmpty();
		runResult.Results.SelectMany(r => r.GeneratedSources).ShouldBeEmpty();
	}

	/// <summary>
	/// ジェネリック型に属性を付けた場合、DTO は生成せず未対応の診断を出すことを検証する（#8）。
	/// </summary>
	[Fact]
	public async Task GenericType_ReportsUnsupportedDiagnostic() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public class G<T> { public T? Value { get; set; } }
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldContain(d => d.Id == "GJC001" && d.Severity == DiagnosticSeverity.Error);
		diagnostics.Where(d => d.Id != "GJC001").ShouldBeEmpty();
		runResult.Results.SelectMany(r => r.GeneratedSources).ShouldBeEmpty();
	}

	/// <summary>
	/// 未対応の型をプロパティに持つモデルでも、そのプロパティは通常の型として扱われ、
	/// 生成コードがコンパイルできることを検証する（#8）。
	/// </summary>
	[Fact]
	public async Task PropertyOfUnsupportedType_IsTreatedAsPlainType() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			public class Outer {
				[GenerateJsonConfigDto]
				public class Inner { public int X { get; set; } }
			}

			[GenerateJsonConfigDto]
			public class Holder { public Outer.Inner? In { get; set; } }
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.Where(d => d.Id != "GJC001").ShouldBeEmpty(Describe(diagnostics));
		var code = GetSource(runResult, "HolderForJson.g.cs");
		code.ShouldContain("public global::TestNamespace.Outer.Inner? In");
	}

	#endregion

	#region #9 対象外のプロパティ

	/// <summary>
	/// static・インデクサー・init 専用のプロパティが収集対象から除外され、
	/// 生成コードがコンパイルできることを検証する（#9）。
	/// </summary>
	[Fact]
	public async Task StaticIndexerAndInitOnlyProperties_AreSkipped() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public class Model {
				public static int StaticProp { get; set; }
				public int this[int i] { get => 0; set { } }
				public string? InitProp { get; init; }
				public int Normal { get; set; }
			}
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
		var code = GetSource(runResult, "ModelForJson.g.cs");
		code.ShouldContain("public int? Normal");
		code.ShouldNotContain("StaticProp");
		code.ShouldNotContain("InitProp");
		code.ShouldNotContain("this[");
	}

	/// <summary>
	/// キーワードと同名のプロパティがエスケープされて出力され、コンパイルできることを検証する（#9）。
	/// </summary>
	[Fact]
	public async Task KeywordPropertyName_IsEscaped() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public class Model {
				public int @class { get; set; }
			}
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
		GetSource(runResult, "ModelForJson.g.cs").ShouldContain("public int? @class");
	}

	#endregion

	#region #14 複数の基底

	/// <summary>
	/// 属性付きインターフェースを 2 つ実装する派生型について、
	/// 最初の基底にだけ登録されることを警告し、生成コードはコンパイルできることを検証する（#14）。
	/// DTO は単一継承のため、2 つ目の基底型の DTO を継承できず、両方への登録はできない。
	/// </summary>
	[Fact]
	public async Task DerivedTypeWithTwoBases_ReportsDiagnostic() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto] public interface IA { }
			[GenerateJsonConfigDto] public interface IB { }

			[GenerateJsonConfigDto]
			[JsonConfigDerivedType("X")]
			public class X : IA, IB { public int V { get; set; } }
			""";

		var (_, diagnostics) = await TestHelper.RunGenerator(source);

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
		var warning = diagnostics.Single(d => d.Id == "GJC005");
		warning.Severity.ShouldBe(DiagnosticSeverity.Warning);
		warning.GetMessage().ShouldContain("global::TestNamespace.IB");
	}

	/// <summary>
	/// 同じ基底で型識別子が重複している場合に診断を出すことを検証する（#14）。
	/// </summary>
	[Fact]
	public async Task DuplicateDiscriminator_ReportsDiagnostic() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto] public interface IBase { }
			[GenerateJsonConfigDto][JsonConfigDerivedType("Same")] public class A : IBase { }
			[GenerateJsonConfigDto][JsonConfigDerivedType("Same")] public class B : IBase { }
			""";

		var (_, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldContain(d => d.Id == "GJC002");
	}

	/// <summary>
	/// 属性付きの基底を持たない型に [JsonConfigDerivedType] を付けた場合に警告を出すことを検証する（#14）。
	/// </summary>
	[Fact]
	public async Task DerivedTypeAttributeWithoutBase_ReportsDiagnostic() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto][JsonConfigDerivedType("Lonely")] public class Lonely { }
			""";

		var (_, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldContain(d => d.Id == "GJC003" && d.Severity == DiagnosticSeverity.Warning);
	}

	#endregion

	#region #17 属性名の差し替え

	/// <summary>
	/// <see cref="Generators.DefaultJsonDtoGenerator"/> を継承して TargetAttribute を差し替えても、
	/// ネストしたモデルの変換コードがコンパイルできることを検証する（#17）。
	/// </summary>
	[Fact]
	public async Task CustomTargetAttribute_NestedModel_Compiles() {
		var source = """
			namespace TestNamespace;

			public class MyDtoAttribute : System.Attribute { }

			[MyDto] public class Child { public int X { get; set; } }
			[MyDto] public class Model { public Child? C { get; set; } }
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source, new CustomAttributeGenerator());

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
		GetSource(runResult, "ModelForJson.g.cs").ShouldContain("global::TestNamespace.ChildForJson.CreateJson(model.C, tracker)");
	}

	/// <summary>
	/// TargetAttribute を差し替えたテスト用ジェネレータ。
	/// </summary>
	private sealed class CustomAttributeGenerator : Generators.DefaultJsonDtoGenerator {
		/// <inheritdoc />
		protected override string TargetAttribute {
			get;
		} = "TestNamespace.MyDtoAttribute";
	}

	#endregion

	#region #18 コレクション判定

	/// <summary>
	/// Dictionary 型のプロパティが通常プロパティとして扱われ、コンパイルできることを検証する（#18）。
	/// </summary>
	[Fact]
	public async Task DictionaryProperty_IsTreatedAsPlainProperty() {
		var source = """
			using System.Collections.Generic;
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public class Model {
				public Dictionary<string, int> Dict { get; set; } = new();
			}
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
		var code = GetSource(runResult, "ModelForJson.g.cs");
		code.ShouldContain("public global::System.Collections.Generic.Dictionary<string, int>? Dict");
		code.ShouldContain("model.Dict = e;");
	}

	/// <summary>
	/// setter と引数なしコンストラクタを持つコレクションが null のとき、
	/// 新しいインスタンスを代入してから要素を追加するコードが生成されることを検証する（#18）。
	/// </summary>
	[Fact]
	public async Task NullableCollectionWithSetter_IsInstantiatedWhenNull() {
		var source = """
			using System.Collections.Generic;
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public class Model {
				public List<int>? Items { get; set; }
			}
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
		GetSource(runResult, "ModelForJson.g.cs").ShouldContain("model.Items ??= new global::System.Collections.Generic.List<int>();");
	}

	/// <summary>
	/// null になりうるのに new できないコレクションには警告を出すことを検証する（#18）。
	/// </summary>
	[Fact]
	public async Task NullableCollectionWithoutSetter_ReportsDiagnostic() {
		var source = """
			using System.Collections.Generic;
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public class Model {
				public List<int>? Items { get; }
			}
			""";

		var (_, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldContain(d => d.Id == "GJC004" && d.Severity == DiagnosticSeverity.Warning);
	}

	#endregion

	#region #5 基底クラスのプロパティ（オプトイン）

	/// <summary>
	/// 既定では、基底クラスのプロパティは今までどおり DTO に含まれないことを検証する（#5）。
	/// </summary>
	[Fact]
	public async Task BaseClassProperties_AreNotIncluded_ByDefault() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			public class PlainBase { public int BaseValue { get; set; } }

			[GenerateJsonConfigDto]
			public class Model : PlainBase { public int Own { get; set; } }
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldBeEmpty(Describe(diagnostics));
		var code = GetSource(runResult, "ModelForJson.g.cs");
		code.ShouldContain("public int? Own");
		code.ShouldNotContain("BaseValue");
	}

	/// <summary>
	/// IncludeBaseProperties = true を指定すると、属性のない基底クラスのプロパティも含まれることを検証する（#5）。
	/// </summary>
	[Fact]
	public async Task BaseClassProperties_AreIncluded_WhenOptedIn() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			public class PlainBase { public int BaseValue { get; set; } }

			[GenerateJsonConfigDto(IncludeBaseProperties = true)]
			public class Model : PlainBase { public int Own { get; set; } }
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldBeEmpty(Describe(diagnostics));
		var code = GetSource(runResult, "ModelForJson.g.cs");
		code.ShouldContain("public int? Own");
		code.ShouldContain("public int? BaseValue");
		code.ShouldContain("BaseValue = model.BaseValue,");
		code.ShouldContain("model.BaseValue = e;");
	}

	/// <summary>
	/// IncludeBaseProperties = true の派生型では、抽象基底クラスのプロパティも含まれることを検証する（#5）。
	/// </summary>
	[Fact]
	public async Task AbstractBaseProperties_AreIncluded_WhenOptedIn() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public abstract class Base { public string? BaseName { get; set; } }

			[GenerateJsonConfigDto(IncludeBaseProperties = true)]
			[JsonConfigDerivedType("D")]
			public class D : Base { public int X { get; set; } }
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
		var code = GetSource(runResult, "DForJson.g.cs");
		code.ShouldContain("public string? BaseName");
		code.ShouldContain("public int? X");
	}

	/// <summary>
	/// 派生クラスで override したプロパティが二重に出力されないことを検証する（#5）。
	/// </summary>
	[Fact]
	public async Task OverriddenBaseProperty_IsNotDuplicated_WhenOptedIn() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			public class PlainBase { public virtual int Value { get; set; } }

			[GenerateJsonConfigDto(IncludeBaseProperties = true)]
			public class Model : PlainBase { public override int Value { get; set; } }
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		errors.ShouldBeEmpty(Describe(errors));
		var code = GetSource(runResult, "ModelForJson.g.cs");
		code.Split("public int? Value").Length.ShouldBe(2);
	}

	#endregion

	#region #20 null 許容

	/// <summary>
	/// null 許容の DTO 要素型を持つコレクションで、null 許容の警告が出ないことを検証する（#20）。
	/// </summary>
	[Fact]
	public async Task CollectionOfNullableDtoElement_HasNoNullabilityWarning() {
		var source = """
			using ObservableCollections;
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto] public class Child { public int X { get; set; } }

			[GenerateJsonConfigDto]
			public class Model { public ObservableList<Child?> Items { get; } = new(); }
			""";

		var (_, _, compilation) = TestHelper.RunGeneratorCore(source);

		var warnings = compilation.GetDiagnostics().Where(d => d.Id == "CS8619").ToArray();
		warnings.ShouldBeEmpty(Describe(warnings));
	}

	#endregion

	#region #16 インクリメンタル生成

	/// <summary>
	/// 生成対象と関係のないファイルを追加しても、既存の生成結果が再利用される（再生成されない）ことを検証する（#16）。
	/// </summary>
	[Fact]
	public void UnrelatedEdit_DoesNotRegenerateOutputs() {
		var source = """
			using GenJsonConfig.Attributes;

			namespace TestNamespace;

			[GenerateJsonConfigDto]
			public class Model { public int X { get; set; } }
			""";
		var (_, _, _) = TestHelper.RunGeneratorCore(source);

		var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
			.Split(Path.PathSeparator)
			.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path));
		var compilation = CSharpCompilation.Create(
			"Incremental",
			[CSharpSyntaxTree.ParseText(source)],
			references,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		GeneratorDriver driver = CSharpGeneratorDriver.Create(
			[new Generators.DefaultJsonDtoGenerator().AsSourceGenerator()],
			driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
		driver = driver.RunGenerators(compilation);

		// 生成対象と関係のないファイルを追加して再実行する
		var edited = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("namespace Other; public class Unrelated { }"));
		driver = driver.RunGenerators(edited);

		var result = driver.GetRunResult().Results.Single();
		var outputSteps = result.TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs).ToArray();
		outputSteps.ShouldNotBeEmpty();
		outputSteps.ShouldAllBe(o => o.Reason == IncrementalStepRunReason.Cached || o.Reason == IncrementalStepRunReason.Unchanged);
	}

	#endregion
}