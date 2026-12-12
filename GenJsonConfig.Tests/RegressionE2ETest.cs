using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using GenJsonConfig.Attributes;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace GenJsonConfig.Tests;

/// <summary>参照順序の検証に使う子モデル。</summary>
[GenerateJsonConfigDto]
public class OrderChild {
	/// <summary>名前。</summary>
	public string Name { get; set; } = "";
}

/// <summary>参照順序の検証に使うルートモデル。First が Second より先に処理される。</summary>
[GenerateJsonConfigDto]
public class OrderRoot {
	/// <summary>先に宣言された子。</summary>
	public OrderChild? First {
		get; set;
	}

	/// <summary>後に宣言された子。</summary>
	public OrderChild? Second {
		get; set;
	}
}

/// <summary>スコープ付きで生成される、破棄を記録するサービス。</summary>
public sealed class ScopedDisposable : IDisposable {
	/// <summary>Dispose されたかどうか。</summary>
	public bool IsDisposed {
		get; private set;
	}

	/// <inheritdoc />
	public void Dispose() {
		this.IsDisposed = true;
	}
}

/// <summary>スコープ付きサービスを受け取る子モデル。</summary>
[GenerateJsonConfigDto]
public class ScopedChild {
	/// <summary>DI で注入されたスコープ付きサービス。</summary>
	[ExcludeProperty]
	public ScopedDisposable Service {
		get;
	}

	/// <summary>名前。</summary>
	public string Name { get; set; } = "";

	/// <summary>
	/// <see cref="ScopedChild"/> を初期化する。
	/// </summary>
	public ScopedChild(ScopedDisposable service) {
		this.Service = service;
	}
}

/// <summary>[JsonConfigCreateScope] を持つ親モデル。</summary>
[GenerateJsonConfigDto]
public class ScopedParent {
	/// <summary>新しいスコープで生成される子。</summary>
	[JsonConfigCreateScope]
	public ScopedChild? Child {
		get; set;
	}
}

/// <summary>基底クラスのプロパティ取り込みの検証に使う抽象基底。</summary>
[GenerateJsonConfigDto]
public abstract class IncludeBase {
	/// <summary>基底クラスのプロパティ。</summary>
	public string? BaseName {
		get; set;
	}
}

/// <summary>基底クラスのプロパティを取り込む派生型。</summary>
[GenerateJsonConfigDto(IncludeBaseProperties = true)]
[JsonConfigDerivedType("Include")]
public class IncludeDerived : IncludeBase {
	/// <summary>派生クラスのプロパティ。</summary>
	public int Own {
		get; set;
	}
}

/// <summary>null 許容のリストを持つモデル。</summary>
[GenerateJsonConfigDto]
public class NullableListModel {
	/// <summary>初期値が null のリスト。</summary>
	public List<int>? Items {
		get; set;
	}
}

/// <summary>
/// レビューで見つかった不具合（issue #5〜#20）の実行時の回帰テスト。
/// </summary>
public class RegressionE2ETest {
	/// <summary>
	/// テストで使う DI コンテナを作成する。
	/// </summary>
	private static ServiceProvider CreateServiceProvider() {
		var services = new ServiceCollection();
		services.AddTransient<OrderRoot>();
		services.AddTransient<OrderChild>();
		services.AddScoped<ScopedDisposable>();
		services.AddTransient<ScopedChild>();
		services.AddTransient<ScopedParent>();
		services.AddTransient<IncludeDerived>();
		services.AddTransient<NullableListModel>();
		return services.BuildServiceProvider();
	}

	/// <summary>
	/// ポリモーフィズムの設定を含むシリアライザオプションを作成する。
	/// </summary>
	private static JsonSerializerOptions CreateOptions() {
		return new JsonSerializerOptions {
			TypeInfoResolver = new DefaultJsonTypeInfoResolver().WithAddedModifier(ForJsonConverterRegistry.ApplyPolymorphism)
		};
	}

	/// <summary>
	/// ___Ref が参照先の ___Id より前のプロパティにあっても、同じインスタンスに復元できることを検証する（#11）。
	/// </summary>
	[Fact]
	public void ForwardReference_IsResolved() {
		using var sp = CreateServiceProvider();
		var json = """{"___Id":"1","First":{"___Ref":"2"},"Second":{"___Id":"2","Name":"shared"}}""";

		var dto = JsonSerializer.Deserialize<OrderRootForJson>(json);
		var model = OrderRootForJson.CreateModel(dto, sp);

		model.ShouldNotBeNull();
		model.Second.ShouldNotBeNull();
		model.Second.Name.ShouldBe("shared");
		model.First.ShouldBeSameAs(model.Second);
	}

	/// <summary>
	/// 存在しない ID への参照は、従来どおり InvalidOperationException になることを検証する（#11）。
	/// </summary>
	[Fact]
	public void MissingReference_Throws() {
		using var sp = CreateServiceProvider();
		var json = """{"___Id":"1","First":{"___Ref":"99"}}""";

		var dto = JsonSerializer.Deserialize<OrderRootForJson>(json);

		var ex = Should.Throw<InvalidOperationException>(() => OrderRootForJson.CreateModel(dto, sp));
		ex.Message.ShouldContain("99");
	}

	/// <summary>
	/// 型が合わない参照は、型名を含む InvalidOperationException になることを検証する（#11）。
	/// </summary>
	[Fact]
	public void TypeMismatchedReference_ThrowsWithTypeNames() {
		using var sp = CreateServiceProvider();
		var json = """{"___Id":"1","First":{"___Ref":"1"}}""";

		var dto = JsonSerializer.Deserialize<OrderRootForJson>(json);

		var ex = Should.Throw<InvalidOperationException>(() => OrderRootForJson.CreateModel(dto, sp));
		ex.Message.ShouldContain(nameof(OrderChild));
		ex.Message.ShouldContain(nameof(OrderRoot));
	}

	/// <summary>
	/// [JsonConfigCreateScope] で作成したスコープが ReferenceResolver に記録され、
	/// 呼び出し側でまとめて Dispose できることを検証する（#13）。
	/// </summary>
	[Fact]
	public void CreatedScopes_AreTrackedAndDisposable() {
		using var sp = CreateServiceProvider();
		var dto = new ScopedParentForJson { Child = new ScopedChildForJson { Name = "c" } };
		var resolver = new ReferenceResolver();

		var model = ScopedParentForJson.CreateModel(dto, sp, resolver);

		model.ShouldNotBeNull();
		model.Child.ShouldNotBeNull();
		resolver.CreatedScopes.Count.ShouldBe(1);
		model.Child.Service.IsDisposed.ShouldBeFalse("既定では Dispose しない（従来どおり）");

		resolver.DisposeCreatedScopes();

		model.Child.Service.IsDisposed.ShouldBeTrue();
		resolver.CreatedScopes.Count.ShouldBe(0);
	}

	/// <summary>
	/// IncludeBaseProperties = true の派生型で、基底クラスのプロパティも保存・復元できることを検証する（#5）。
	/// </summary>
	[Fact]
	public void IncludeBaseProperties_RoundTripsBaseProperty() {
		using var sp = CreateServiceProvider();
		var options = CreateOptions();
		var model = new IncludeDerived { BaseName = "base", Own = 7 };

		var json = JsonSerializer.Serialize<IncludeBaseForJson?>(IncludeBaseForJson.CreateJson(model), options);
		var restored = IncludeBaseForJson.CreateModel(JsonSerializer.Deserialize<IncludeBaseForJson>(json, options), sp);

		var derived = restored.ShouldBeOfType<IncludeDerived>();
		derived.BaseName.ShouldBe("base");
		derived.Own.ShouldBe(7);
	}

	/// <summary>
	/// null のリストに値を復元するとき、新しいインスタンスが作られることを検証する（#18）。
	/// </summary>
	[Fact]
	public void NullList_IsInstantiatedOnRestore() {
		using var sp = CreateServiceProvider();
		var dto = new NullableListModelForJson { Items = [1, 2, 3] };

		var model = NullableListModelForJson.CreateModel(dto, sp);

		model.ShouldNotBeNull();
		model.Items.ShouldBe([1, 2, 3]);
	}

	/// <summary>
	/// null のリストを保存すると、例外にならず null として出力されることを検証する（#18）。
	/// </summary>
	[Fact]
	public void NullList_IsSerializedAsNull() {
		var dto = NullableListModelForJson.CreateJson(new NullableListModel());

		dto.ShouldNotBeNull();
		dto.Items.ShouldBeNull();
	}
}