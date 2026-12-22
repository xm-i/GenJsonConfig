using Microsoft.CodeAnalysis;
using Shouldly;

namespace GenJsonConfig.Tests;

/// <summary>
/// 利用者が書きうる様々なモデルについて、生成コードがエラーも警告もなくコンパイルできることを検証するテスト。
/// </summary>
public class GeneratedCodeCompilationTest {
	/// <summary>
	/// 検証するモデル定義。キーはケース名、値は名前空間 <c>N</c> の中身。
	/// </summary>
	private static readonly Dictionary<string, string> Sources = new() {
		["具象クラスの継承"] = """
			[GenerateJsonConfigDto] public class B { public int X { get; set; } }
			[GenerateJsonConfigDto] public class C : B { public int Y { get; set; } }
			[GenerateJsonConfigDto] public class D : C { public int Z { get; set; } }
			[GenerateJsonConfigDto] public class Holder { public B? B { get; set; } public C? C { get; set; } public D? D { get; set; } }
			""",
		["抽象クラスからの多段継承"] = """
			[GenerateJsonConfigDto] public abstract class A { }
			[GenerateJsonConfigDto][JsonConfigDerivedType("B")] public class B : A { public int X { get; set; } }
			[GenerateJsonConfigDto][JsonConfigDerivedType("C")] public class C : B { public int Y { get; set; } }
			[GenerateJsonConfigDto] public class Holder { public A? A { get; set; } public B? B { get; set; } public C? C { get; set; } }
			""",
		["属性のない型をはさんだ継承"] = """
			[GenerateJsonConfigDto] public abstract class A { }
			public class Middle : A { public int M { get; set; } }
			[GenerateJsonConfigDto][JsonConfigDerivedType("C")] public class C : Middle { public int Y { get; set; } }
			""",
		["基底と型が違うプロパティの隠蔽"] = """
			[GenerateJsonConfigDto] public interface I { }
			[GenerateJsonConfigDto][JsonConfigDerivedType("B")] public class B : I { public int X { get; set; } }
			[GenerateJsonConfigDto][JsonConfigDerivedType("C")] public class C : B { public new string X { get; set; } = ""; }
			""",
		["ジェネリックな基底クラスの取り込み"] = """
			public class GenericBase<T> { public T? Value { get; set; } public System.Collections.Generic.List<T> Items { get; } = new(); }
			[GenerateJsonConfigDto(IncludeBaseProperties = true)] public class M : GenericBase<int> { }
			""",
		["internal なモデル"] = """
			internal enum Mode { One, Two }
			[GenerateJsonConfigDto] internal class Child { public Mode Mode { get; set; } }
			[GenerateJsonConfigDto] internal class M { public Child? Child { get; set; } public Mode Mode { get; set; } }
			""",
		["internal なポリモーフィック型"] = """
			[GenerateJsonConfigDto] internal interface I { }
			[GenerateJsonConfigDto][JsonConfigDerivedType("C")] internal class C : I { public int Y { get; set; } }
			""",
		["internal な基底を持つ public な派生型"] = """
			[GenerateJsonConfigDto] internal interface I { }
			[GenerateJsonConfigDto][JsonConfigDerivedType("C")] public class C : I { public int Y { get; set; } }
			""",
		["特殊文字を含む識別子"] = """
			[GenerateJsonConfigDto] public interface I { }
			[GenerateJsonConfigDto][JsonConfigDerivedType("a\"b\\c\n{0}日本語")] public class C : I { public int Y { get; set; } }
			""",
		["getter が公開されていないプロパティ"] = """
			[GenerateJsonConfigDto] public class M {
				private int _value;
				public int SetOnly { set { this._value = value; } }
				public int PrivateGet { private get; set; }
				public System.Collections.Generic.List<int> PrivateGetList { private get; set; } = new();
				public R3.ReactiveProperty<int> PrivateGetRp { private get; set; } = new();
				public int Normal { get; set; }
			}
			""",
		["大文字小文字だけが違うモデル"] = """
			[GenerateJsonConfigDto] public class Foo { public int X { get; set; } }
			[GenerateJsonConfigDto] public class foo { public int Y { get; set; } }
			""",
		["要素型と合わない Add を持つ型"] = """
			public class Odd : System.Collections.Generic.IEnumerable<int> {
				public void Clear() { }
				public void Add(string s) { }
				public System.Collections.Generic.IEnumerator<int> GetEnumerator() { yield break; }
				System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return this.GetEnumerator(); }
			}
			[GenerateJsonConfigDto] public class M { public Odd P { get; set; } = new(); }
			""",
		["様々なコレクション"] = """
			[GenerateJsonConfigDto] public class Child { public int A { get; set; } }
			[GenerateJsonConfigDto] public class M {
				public System.Collections.Generic.HashSet<int> HashSet { get; } = new();
				public System.Collections.Generic.IList<string> IList { get; } = new System.Collections.Generic.List<string>();
				public System.Collections.Generic.ICollection<Child> ICollection { get; } = new System.Collections.Generic.List<Child>();
				public System.Collections.Generic.IDictionary<string, int> IDictionary { get; } = new System.Collections.Generic.Dictionary<string, int>();
				public System.Collections.ObjectModel.ObservableCollection<Child?> NullableElements { get; } = new();
				public System.Collections.Generic.SortedSet<int>? NullableSet { get; set; }
				public System.Collections.Generic.List<Child>? NullableChildren { get; set; }
				public Child[] Array { get; set; } = [];
				public int[][] Jagged { get; set; } = [];
				public System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int?>> Nested { get; set; } = new();
			}
			""",
		["不変コレクション"] = """
			[GenerateJsonConfigDto] public class Child { public int A { get; set; } }
			[GenerateJsonConfigDto] public class M {
				public System.Collections.Immutable.ImmutableList<int> List { get; set; } = [];
				public System.Collections.Immutable.ImmutableArray<Child> Array { get; set; }
				public System.Collections.Immutable.ImmutableHashSet<string>? NullableSet { get; set; }
				public System.Collections.Immutable.ImmutableSortedSet<int> Sorted { get; set; } = [];
				public System.Collections.Immutable.IImmutableList<Child?> Interface { get; set; } = System.Collections.Immutable.ImmutableList<Child?>.Empty;
				public System.Collections.Immutable.ImmutableDictionary<string, int> Map { get; set; } = System.Collections.Immutable.ImmutableDictionary<string, int>.Empty;
				public System.Collections.Immutable.ImmutableList<int> GetOnly { get; } = [];
			}
			""",
		["Nullable が無効な不変コレクションとラッパー型"] = """
			#nullable disable
			[GenerateJsonConfigDto] public class M {
				public System.Collections.Immutable.ImmutableList<string> List { get; set; }
				public System.Collections.Immutable.ImmutableArray<int> Array { get; set; }
				public R3.ReactiveProperty<int> Rp { get; set; }
				public R3.ReactiveProperty<string> GetOnlyRp { get; }
			}
			""",
		["null 許容のラッパー型"] = """
			[GenerateJsonConfigDto] public class Child { public int A { get; set; } }
			[GenerateJsonConfigDto] public class M {
				public R3.ReactiveProperty<int>? Value { get; set; }
				public R3.ReactiveProperty<string?>? Text { get; set; }
				public R3.ReactiveProperty<Child>? Child { get; set; }
			}
			""",
		["Clear と Add が自分自身を返す書き換え可能なコレクション"] = """
			public class Fluent : System.Collections.Generic.IEnumerable<int> {
				public Fluent Clear() { return this; }
				public Fluent Add(int value) { return this; }
				public System.Collections.Generic.IEnumerator<int> GetEnumerator() { yield break; }
				System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return this.GetEnumerator(); }
			}
			[GenerateJsonConfigDto] public class M { public Fluent A { get; } = new(); public Fluent B { get; set; } = new(); }
			""",
		["Nullable が無効なモデル"] = """
			#nullable disable
			[GenerateJsonConfigDto] public class Child { public string S { get; set; } }
			[GenerateJsonConfigDto] public class M {
				public string X { get; set; }
				public System.Collections.Generic.List<Child> Children { get; set; }
				public System.Collections.Generic.List<string> GetOnly { get; }
				public Child Child { get; set; }
			}
			""",
		["タプルと null 許容値型"] = """
			[GenerateJsonConfigDto] public class M {
				public (int A, string? B) Tuple { get; set; }
				public (int, int)? NullableTuple { get; set; }
				public System.DateTimeOffset? Date { get; set; }
				public System.DayOfWeek Day { get; set; }
			}
			""",
		["日本語の型名とプロパティ名"] = """
			[GenerateJsonConfigDto] public class 設定 { public string 名前 { get; set; } = ""; }
			""",
		["キーワードや生成コードの変数名と同じ名前"] = """
			[GenerateJsonConfigDto] public class @class {
				public string @event { get; set; } = "";
				public System.Collections.Generic.List<int> @new { get; } = new();
				public R3.ReactiveProperty<@class> @static { get; } = new();
				public string json { get; set; } = "";
				public string model { get; set; } = "";
				public string e { get; set; } = "";
				public string id { get; set; } = "";
				public string sp { get; set; } = "";
				public string resolver { get; set; } = "";
				public string tracker { get; set; } = "";
				public string created { get; set; } = "";
				public string x { get; set; } = "";
			}
			""",
		["partial で分割されたモデル"] = """
			[GenerateJsonConfigDto] public partial class M { public int X { get; set; } }
			public partial class M { public int Y { get; set; } }
			""",
		["required プロパティ"] = """
			[GenerateJsonConfigDto] public class M { public required string X { get; set; } }
			""",
		["自分自身を参照するモデル"] = """
			[GenerateJsonConfigDto] public class Node {
				public Node? Next { get; set; }
				public System.Collections.Generic.List<Node> Children { get; } = new();
				public R3.ReactiveProperty<Node?> Current { get; } = new();
			}
			""",
	};

	/// <summary>ケース名の一覧。</summary>
	public static TheoryData<string> CaseNames {
		get {
			return [.. Sources.Keys];
		}
	}

	/// <summary>
	/// 生成コードを含めたコンパイルに、エラーも警告もないことを検証する。
	/// </summary>
	/// <param name="caseName">ケース名。</param>
	[Theory]
	[MemberData(nameof(CaseNames))]
	public void GeneratedCode_CompilesWithoutErrorsOrWarnings(string caseName) {
		var source = $"using GenJsonConfig.Attributes;\nnamespace N;\n{Sources[caseName]}";

		var (runResult, generatorDiagnostics, compilation) = TestHelper.RunGeneratorCore(source);

		generatorDiagnostics.ShouldBeEmpty();
		runResult.GeneratedTrees.ShouldNotBeEmpty();
		var generatedTrees = runResult.GeneratedTrees.ToHashSet();
		var problems = compilation.GetDiagnostics()
			.Where(d => d.Severity == DiagnosticSeverity.Error
				|| (d.Severity == DiagnosticSeverity.Warning && d.Location.SourceTree is { } tree && generatedTrees.Contains(tree)))
			.Select(d => d.ToString());
		problems.ShouldBeEmpty();
	}

	/// <summary>
	/// インターフェースと抽象クラスの両方に属性がある場合、DTO の継承元と同じ抽象クラスに登録し、
	/// 保存できないほうを警告 GJC005 で知らせることを検証する。
	/// </summary>
	/// <param name="declaration">派生型 C と基底型の宣言。</param>
	[Theory]
	[InlineData("""
		[GenerateJsonConfigDto] public interface I { }
		[GenerateJsonConfigDto] public abstract class A { }
		[GenerateJsonConfigDto][JsonConfigDerivedType("C")] public class C : A, I { public int Y { get; set; } }
		""")]
	[InlineData("""
		[GenerateJsonConfigDto] public interface I { }
		[GenerateJsonConfigDto] public abstract class A : I { }
		[GenerateJsonConfigDto][JsonConfigDerivedType("C")] public class C : A { public int Y { get; set; } }
		""")]
	public async Task InterfaceAndAbstractClass_RegistersToAbstractClass_WithWarning(string declaration) {
		var (_, diagnostics) = await TestHelper.RunGenerator($"using GenJsonConfig.Attributes;\nnamespace N;\n{declaration}");

		var diagnostic = diagnostics.ShouldHaveSingleItem();
		diagnostic.Id.ShouldBe("GJC005");
		diagnostic.GetMessage().ShouldContain("登録されるのは 'global::N.A' だけです");
	}

	/// <summary>
	/// 基底が具象クラスだけの派生型に識別子を付けた場合、無視されることを警告 GJC003 で知らせることを検証する。
	/// </summary>
	[Fact]
	public async Task DiscriminatorWithConcreteBaseOnly_ReportsWarning() {
		var source = """
			using GenJsonConfig.Attributes;
			namespace N;
			[GenerateJsonConfigDto] public class B { public int X { get; set; } }
			[GenerateJsonConfigDto][JsonConfigDerivedType("C")] public class C : B { public int Y { get; set; } }
			""";

		var (_, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldHaveSingleItem().Id.ShouldBe("GJC003");
	}

	/// <summary>
	/// 大文字小文字だけが違う同名のモデルでも、両方の DTO が別のファイル名で生成されることを検証する。
	/// </summary>
	[Fact]
	public async Task ModelsDifferingOnlyInCase_GenerateDistinctFiles() {
		var source = $"using GenJsonConfig.Attributes;\nnamespace N;\n{Sources["大文字小文字だけが違うモデル"]}";

		var (runResult, _) = await TestHelper.RunGenerator(source);

		var hintNames = runResult.Results.Single().GeneratedSources.Select(s => s.HintName).ToArray();
		hintNames.Length.ShouldBe(2);
		hintNames.Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(2);
	}

	/// <summary>
	/// null のときに新しいインスタンスを代入できないラッパー型を、警告 GJC004 で知らせることを検証する。
	/// </summary>
	[Fact]
	public async Task NullableWrapperWithoutSetter_ReportsWarning() {
		var source = """
			using GenJsonConfig.Attributes;
			namespace N;
			[GenerateJsonConfigDto] public class M { public R3.ReactiveProperty<int>? X { get; } }
			""";

		var (_, diagnostics) = await TestHelper.RunGenerator(source);

		var diagnostic = diagnostics.ShouldHaveSingleItem();
		diagnostic.Id.ShouldBe("GJC004");
		diagnostic.GetMessage().ShouldContain("M.X");
	}

	/// <summary>
	/// getter のみの不変コレクションは復元できないため、DTO に含まれないことを検証する。
	/// 値を書き換えられる getter のみのコレクションは、引き続き含まれる。
	/// </summary>
	[Fact]
	public async Task GetOnlyImmutableCollection_IsNotIncluded() {
		var source = """
			using GenJsonConfig.Attributes;
			namespace N;
			[GenerateJsonConfigDto] public class M {
				public System.Collections.Immutable.ImmutableList<int> Frozen { get; } = [];
				public System.Collections.Generic.List<int> Mutable { get; } = [];
			}
			""";

		var (runResult, diagnostics) = await TestHelper.RunGenerator(source);

		diagnostics.ShouldBeEmpty();
		var code = runResult.Results.Single().GeneratedSources.Single().SourceText.ToString();
		code.ShouldNotContain("Frozen");
		code.ShouldContain("public int[]? Mutable");
	}
}