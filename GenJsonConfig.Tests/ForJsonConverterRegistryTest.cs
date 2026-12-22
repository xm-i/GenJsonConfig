using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Shouldly;
using Xunit;

namespace GenJsonConfig.Tests;

/// <summary>
/// <see cref="ForJsonConverterRegistry"/> の動作を検証するテスト。
/// </summary>
public class ForJsonConverterRegistryTest {
	/// <summary>テスト用の基底モデル。</summary>
	public interface IConcurrentBase {
	}

	/// <summary>テスト用の基底 DTO。</summary>
	public class ConcurrentBaseForJson {
	}

	/// <summary>テスト用の派生モデル（型引数ごとに別の型になる）。</summary>
	public class ConcurrentDerived<T> : IConcurrentBase {
	}

	/// <summary>テスト用の派生 DTO（型引数ごとに別の型になる）。</summary>
	public class ConcurrentDerivedForJson<T> : ConcurrentBaseForJson {
	}

	/// <summary>
	/// 派生型の登録と、ポリモーフィズム設定の適用が別スレッドで同時に行われても例外にならないことを検証する（#15）。
	/// </summary>
	[Fact]
	public void RegisterAndApplyPolymorphism_Concurrently_DoesNotThrow() {
		var registrations = new Action[] {
			() => Register<int>(), () => Register<long>(), () => Register<short>(), () => Register<byte>(),
			() => Register<uint>(), () => Register<ulong>(), () => Register<ushort>(), () => Register<sbyte>(),
			() => Register<float>(), () => Register<double>(), () => Register<decimal>(), () => Register<char>(),
			() => Register<bool>(), () => Register<string>(), () => Register<object>(), () => Register<Guid>(),
		};

		var resolver = new DefaultJsonTypeInfoResolver();
		var options = new JsonSerializerOptions();

		var applyTasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() => {
			for (var i = 0; i < 200; i++) {
				var typeInfo = resolver.GetTypeInfo(typeof(ConcurrentBaseForJson), options);
				ForJsonConverterRegistry.ApplyPolymorphism(typeInfo);
			}
		}));
		var registerTasks = registrations.Select(r => Task.Run(r));

		Should.NotThrow(() => Task.WaitAll([.. applyTasks, .. registerTasks]));
	}

	/// <summary>
	/// 型引数 <typeparamref name="T"/> の派生型を登録する。
	/// </summary>
	private static void Register<T>() {
		ForJsonConverterRegistry.Register<IConcurrentBase, ConcurrentBaseForJson, ConcurrentDerived<T>, ConcurrentDerivedForJson<T>>(
			typeof(T).Name,
			(_, _) => new ConcurrentDerivedForJson<T>());
	}

	/// <summary>登録内容を検証するための基底モデル。</summary>
	public interface IRegistryBase {
	}

	/// <summary>登録内容を検証するための派生モデル。</summary>
	public class RegistryDerived : IRegistryBase {
	}

	/// <summary><see cref="RegistryDerived"/> をさらに継承した、登録しないモデル。</summary>
	public class UnregisteredDerived : RegistryDerived {
	}

	/// <summary>登録内容を検証するための基底 DTO（型引数はテストごとに登録を分けるための目印）。</summary>
	public class RegistryBaseForJson<TTest> {
	}

	/// <summary>登録内容を検証するための派生 DTO（型引数はテストごとに登録を分けるための目印）。</summary>
	public class RegistryDerivedForJson<TTest> : RegistryBaseForJson<TTest> {
		/// <summary>どの登録処理で作られたかを表す値。</summary>
		public string Source { get; set; } = "";
	}

	/// <summary>
	/// 同じ派生型を 2 回登録しても、最初の登録だけが使われ、派生型が重複しないことを検証する。
	/// </summary>
	[Fact]
	public void Register_SameDerivedTypeTwice_KeepsFirst() {
		RegisterDerived<int>("first");
		RegisterDerived<int>("second");

		var dto = ForJsonConverterRegistry.CreateJson<IRegistryBase, RegistryBaseForJson<int>>(new RegistryDerived(), new ReferenceTracker());
		dto.ShouldBeOfType<RegistryDerivedForJson<int>>().Source.ShouldBe("first");

		var typeInfo = new DefaultJsonTypeInfoResolver().GetTypeInfo(typeof(RegistryBaseForJson<int>), new JsonSerializerOptions());
		ForJsonConverterRegistry.ApplyPolymorphism(typeInfo);
		typeInfo.PolymorphismOptions.ShouldNotBeNull();
		typeInfo.PolymorphismOptions.TypeDiscriminatorPropertyName.ShouldBe("___Type");
		typeInfo.PolymorphismOptions.DerivedTypes.ShouldHaveSingleItem().TypeDiscriminator.ShouldBe("first");
	}

	/// <summary>
	/// null のモデルは、登録の有無にかかわらず null になることを検証する。
	/// </summary>
	[Fact]
	public void CreateJson_NullModel_ReturnsNull() {
		ForJsonConverterRegistry.CreateJson<IRegistryBase, RegistryBaseForJson<string>>(null, new ReferenceTracker()).ShouldBeNull();
	}

	/// <summary>
	/// 派生型が 1 つも登録されていない基底型では、基底 DTO の型名を含む例外になることを検証する。
	/// </summary>
	[Fact]
	public void CreateJson_WithoutAnyRegistration_Throws() {
		var ex = Should.Throw<InvalidOperationException>(() =>
			ForJsonConverterRegistry.CreateJson<IRegistryBase, RegistryBaseForJson<long>>(new RegistryDerived(), new ReferenceTracker()));

		ex.Message.ShouldContain("RegistryBaseForJson");
	}

	/// <summary>
	/// 登録していない派生型は、基底側が登録済みでも、黙って値を失わずに例外になることを検証する。
	/// </summary>
	[Fact]
	public void CreateJson_UnregisteredDerivedType_Throws() {
		RegisterDerived<byte>("known");

		var ex = Should.Throw<InvalidOperationException>(() =>
			ForJsonConverterRegistry.CreateJson<IRegistryBase, RegistryBaseForJson<byte>>(new UnregisteredDerived(), new ReferenceTracker()));

		ex.Message.ShouldContain(nameof(UnregisteredDerived));
	}

	/// <summary>
	/// 登録していない型や、オブジェクト以外の型には、ポリモーフィズムの設定を加えないことを検証する。
	/// </summary>
	/// <param name="type">対象の型。</param>
	[Theory]
	[InlineData(typeof(int))]
	[InlineData(typeof(string))]
	[InlineData(typeof(int[]))]
	[InlineData(typeof(Dictionary<string, int>))]
	[InlineData(typeof(RegistryBaseForJson<short>))]
	public void ApplyPolymorphism_UnrelatedType_IsUntouched(Type type) {
		var typeInfo = new DefaultJsonTypeInfoResolver().GetTypeInfo(type, new JsonSerializerOptions());

		ForJsonConverterRegistry.ApplyPolymorphism(typeInfo);

		typeInfo.PolymorphismOptions.ShouldBeNull();
	}

	/// <summary>
	/// <see cref="RegistryDerived"/> を、指定した識別子で登録する。
	/// </summary>
	private static void RegisterDerived<TTest>(string discriminator) {
		ForJsonConverterRegistry.Register<IRegistryBase, RegistryBaseForJson<TTest>, RegistryDerived, RegistryDerivedForJson<TTest>>(
			discriminator,
			(_, _) => new RegistryDerivedForJson<TTest> { Source = discriminator });
	}
}