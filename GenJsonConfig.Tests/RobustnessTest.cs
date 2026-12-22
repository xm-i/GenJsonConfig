using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using GenJsonConfig.Tests.Robustness;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace GenJsonConfig.Tests;

/// <summary>
/// 保存と復元で値が失われないこと、壊れた入力で黙って誤動作しないことを、実行時の動作で検証するテスト。
/// </summary>
public class RobustnessTest {
	/// <summary>ポリモーフィズムの設定を含むシリアライザオプション。</summary>
	private static readonly JsonSerializerOptions Options = new() {
		TypeInfoResolver = new DefaultJsonTypeInfoResolver().WithAddedModifier(ForJsonConverterRegistry.ApplyPolymorphism)
	};

	/// <summary>
	/// テストで使う DI コンテナを作成する。
	/// </summary>
	private static ServiceProvider CreateServiceProvider() {
		var services = new ServiceCollection();
		services.AddTransient<ValueModel>();
		services.AddTransient<CollectionModel>();
		services.AddTransient<ImmutableModel>();
		services.AddTransient<NullableWrapperModel>();
		services.AddTransient<Node>();
		services.AddTransient<GroupShape>();
		services.AddTransient<CircleShape>();
		services.AddTransient<Dog>();
		services.AddTransient<Puppy>();
		services.AddTransient<Zoo>();
		services.AddTransient<BaseSettings>();
		services.AddTransient<ExtendedSettings>();
		services.AddTransient<HidingDerived>();
		services.AddTransient<InternalSettings>();
		return services.BuildServiceProvider();
	}

	/// <summary>
	/// ノードを JSON 文字列に保存する。
	/// </summary>
	private static string Save(Node node) {
		return JsonSerializer.Serialize(NodeForJson.CreateJson(node), Options);
	}

	/// <summary>
	/// JSON 文字列からノードを復元する。
	/// </summary>
	private static Node Load(string json) {
		using var sp = CreateServiceProvider();
		return NodeForJson.CreateModel(JsonSerializer.Deserialize<NodeForJson>(json, Options), sp).ShouldNotBeNull();
	}

	/// <summary>
	/// 値のモデルを保存して復元する。
	/// </summary>
	private static ValueModel RoundTrip(ValueModel model) {
		using var sp = CreateServiceProvider();
		var json = JsonSerializer.Serialize(ValueModelForJson.CreateJson(model), Options);
		return ValueModelForJson.CreateModel(JsonSerializer.Deserialize<ValueModelForJson>(json, Options), sp).ShouldNotBeNull();
	}

	#region 値の保存と復元

	/// <summary>
	/// 特殊な文字を含む文字列が、そのまま復元されることを検証する。
	/// </summary>
	/// <param name="text">保存する文字列。</param>
	[Theory]
	[InlineData("")]
	[InlineData(" \t\r\n")]
	[InlineData("\"quoted\" \\ / {json}")]
	[InlineData("日本語と絵文字😀")]
	[InlineData("\0\u0001\u001f\u2028")]
	[InlineData("___Id")]
	[InlineData("null")]
	public void Text_RoundTrips(string text) {
		RoundTrip(new ValueModel { Text = text }).Text.ShouldBe(text);
	}

	/// <summary>
	/// 型の既定値（0、false、空など）が、モデルの初期値に戻らずに復元されることを検証する。
	/// </summary>
	[Fact]
	public void ZeroValues_AreNotReplacedByModelDefaults() {
		var restored = RoundTrip(new ValueModel {
			Text = "",
			Integer = 0,
			Floating = 0,
			Decimal = 0,
			Flag = false,
			Level = Level.None,
			Date = default,
			Span = TimeSpan.Zero,
			Optional = 0,
		});

		restored.Text.ShouldBe("");
		restored.Integer.ShouldBe(0);
		restored.Floating.ShouldBe(0);
		restored.Decimal.ShouldBe(0);
		restored.Flag.ShouldBeFalse();
		restored.Level.ShouldBe(Level.None);
		restored.Date.ShouldBe(default);
		restored.Span.ShouldBe(TimeSpan.Zero);
		restored.Optional.ShouldBe(0);
	}

	/// <summary>
	/// 各型の最小値と最大値が、精度を失わずに復元されることを検証する。
	/// </summary>
	/// <param name="useMaximum">最大値を使うかどうか。</param>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ExtremeValues_RoundTrip(bool useMaximum) {
		var model = new ValueModel {
			Integer = useMaximum ? long.MaxValue : long.MinValue,
			Floating = useMaximum ? double.MaxValue : double.Epsilon,
			Decimal = useMaximum ? decimal.MaxValue : decimal.MinValue,
			Level = useMaximum ? Level.Max : Level.Negative,
			Id = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef"),
			Date = useMaximum ? DateTimeOffset.MaxValue : DateTimeOffset.MinValue,
			Span = useMaximum ? TimeSpan.MaxValue : TimeSpan.MinValue,
			Optional = useMaximum ? int.MaxValue : int.MinValue,
			Bytes = [0, 127, 128, 255],
		};

		RoundTrip(model).ShouldBeEquivalentTo(model);
	}

	/// <summary>
	/// 小数点や日付の書式が異なるカルチャでも、同じ JSON が出力され、復元できることを検証する。
	/// </summary>
	/// <param name="cultureName">カルチャ名。</param>
	[Theory]
	[InlineData("de-DE")]
	[InlineData("tr-TR")]
	[InlineData("ar-SA")]
	[InlineData("ja-JP")]
	public void Culture_DoesNotAffectSavedJson(string cultureName) {
		var model = new ValueModel { Floating = 1234.5, Decimal = -0.25m, Text = "Iıİi" };
		var original = CultureInfo.CurrentCulture;
		try {
			CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
			var expected = JsonSerializer.Serialize(ValueModelForJson.CreateJson(model), Options);

			CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
			JsonSerializer.Serialize(ValueModelForJson.CreateJson(model), Options).ShouldBe(expected);
			RoundTrip(model).ShouldBeEquivalentTo(model);
		} finally {
			CultureInfo.CurrentCulture = original;
		}
	}

	/// <summary>
	/// JSON で null または未指定の項目は、モデルの初期値が残ることを検証する。
	/// </summary>
	/// <param name="json">復元する JSON。</param>
	[Theory]
	[InlineData("{}")]
	[InlineData("""{"Text":null,"Integer":null,"Flag":null,"Optional":null,"Bytes":null}""")]
	public void NullOrMissingValues_KeepModelDefaults(string json) {
		using var sp = CreateServiceProvider();

		var restored = ValueModelForJson.CreateModel(JsonSerializer.Deserialize<ValueModelForJson>(json, Options), sp);

		restored.ShouldBeEquivalentTo(new ValueModel());
	}

	#endregion

	#region コレクション

	/// <summary>
	/// 初期要素を持つコレクションを復元しても、初期要素が混ざらないことを検証する。
	/// </summary>
	[Fact]
	public void Collections_ReplaceInitialItems() {
		using var sp = CreateServiceProvider();
		var model = new CollectionModel();
		model.Numbers.Clear();
		model.Numbers.AddRange([3, 3, 1]);
		model.Names.Clear();
		model.Map = new() {
			["a b"] = 2,
			[""] = 3
		};
		model.Nullable.AddRange(["x", null, ""]);
		model.Nested.AddRange([[1, 2], [], [3]]);

		var json = JsonSerializer.Serialize(CollectionModelForJson.CreateJson(model), Options);
		var restored = CollectionModelForJson.CreateModel(JsonSerializer.Deserialize<CollectionModelForJson>(json, Options), sp);

		restored.ShouldNotBeNull();
		restored.Numbers.ShouldBe([3, 3, 1]);
		restored.Names.ShouldBeEmpty();
		restored.Map.ShouldBe(model.Map);
		restored.Nullable.ShouldBe(["x", null, ""]);
		restored.Nested.ShouldBe([[1, 2], [], [3]]);
	}

	/// <summary>
	/// JSON にないコレクションは初期要素が残り、空の配列なら空になることを検証する。
	/// </summary>
	[Fact]
	public void Collections_MissingKeepsDefaults_EmptyClears() {
		using var sp = CreateServiceProvider();

		var restored = CollectionModelForJson.CreateModel(
			JsonSerializer.Deserialize<CollectionModelForJson>("""{"Names":[]}""", Options), sp);

		restored.ShouldNotBeNull();
		restored.Numbers.ShouldBe([1, 2, 3]);
		restored.Names.ShouldBeEmpty();
		restored.Map.ShouldContainKeyAndValue("initial", 1);
	}

	/// <summary>
	/// 保存後にモデルのコレクションを変更しても、作成済みの DTO に影響しないことを検証する。
	/// </summary>
	[Fact]
	public void Dto_IsSnapshotOfCollection() {
		var model = new CollectionModel();
		var dto = CollectionModelForJson.CreateJson(model);

		model.Numbers.Add(4);

		dto.Numbers.ShouldBe([1, 2, 3]);
	}

	/// <summary>
	/// 多数の要素でも、順序と参照の同一性が保たれることを検証する。
	/// </summary>
	[Fact]
	public void LargeCollection_PreservesOrderAndIdentity() {
		const int count = 5000;
		var shared = new Node { Name = "shared" };
		var root = new Node();
		for (var i = 0; i < count; i++) {
			root.Children.Add(new Node { Name = i.ToString(CultureInfo.InvariantCulture), Next = shared });
		}

		var restored = Load(Save(root));

		restored.Children.Count.ShouldBe(count);
		restored.Children.Select(c => c!.Name).ShouldBe(root.Children.Select(c => c!.Name));
		restored.Children.Select(c => c!.Next).Distinct().ShouldHaveSingleItem()!.Name.ShouldBe("shared");
	}

	#endregion

	#region 不変コレクションと null のラッパー型

	/// <summary>
	/// 不変コレクションのモデルを保存して復元する。
	/// </summary>
	private static ImmutableModel RoundTrip(ImmutableModel model) {
		using var sp = CreateServiceProvider();
		var json = JsonSerializer.Serialize(ImmutableModelForJson.CreateJson(model), Options);
		return ImmutableModelForJson.CreateModel(JsonSerializer.Deserialize<ImmutableModelForJson>(json, Options), sp).ShouldNotBeNull();
	}

	/// <summary>
	/// 不変コレクションの要素が、順序、参照の同一性、比較方法を保って復元されることを検証する（#25）。
	/// </summary>
	[Fact]
	public void ImmutableCollections_RoundTrip() {
		var shared = new Node { Name = "shared" };
		var model = new ImmutableModel {
			List = [3, 1, 3],
			Array = [shared, new Node { Name = "other" }],
			Set = ImmutableHashSet.Create("a", "b"),
			Sorted = [2, 1],
			Interface = ImmutableList.Create<Node?>(shared, null),
		};

		var restored = RoundTrip(model);

		restored.List.ShouldBe([3, 1, 3]);
		restored.Array.Select(n => n.Name).ShouldBe(["shared", "other"]);
		restored.Set.ShouldBe(["a", "b"], ignoreOrder: true);
		restored.Set.Contains("A").ShouldBeTrue("モデルの初期値が持つ比較方法を引き継ぐ");
		restored.Sorted.ShouldBe([1, 2]);
		restored.Interface.Count.ShouldBe(2);
		restored.Interface[0].ShouldBeSameAs(restored.Array[0]);
		restored.Interface[1].ShouldBeNull();
	}

	/// <summary>
	/// 初期化していない不変配列や null の集合があっても保存でき、空のコレクションは空のまま復元されることを検証する（#25）。
	/// </summary>
	[Fact]
	public void ImmutableCollections_DefaultAndEmpty_AreHandled() {
		var restored = RoundTrip(new ImmutableModel { List = [] });

		restored.List.ShouldBeEmpty();
		restored.Array.IsDefault.ShouldBeTrue();
		restored.Sorted.ShouldBeNull();
	}

	/// <summary>
	/// 直す前の版で保存された JSON からも、不変コレクションを復元できることを検証する（#25）。
	/// </summary>
	[Fact]
	public void ImmutableCollections_SavedByPreviousVersion_AreRestored() {
		using var sp = CreateServiceProvider();
		const string json = """{"___Id":"1","___Ref":null,"List":[1,2],"Array":[{"___Id":"2","Name":"n"}],"Set":["x"]}""";

		var restored = ImmutableModelForJson.CreateModel(JsonSerializer.Deserialize<ImmutableModelForJson>(json, Options), sp);

		restored.ShouldNotBeNull();
		restored.List.ShouldBe([1, 2]);
		restored.Array.ShouldHaveSingleItem().Name.ShouldBe("n");
		restored.Set.ShouldBe(["x"]);
	}

	/// <summary>
	/// ラッパー型のプロパティが null でも保存でき、値があれば新しいインスタンスに復元されることを検証する（#26）。
	/// </summary>
	[Fact]
	public void NullWrapper_IsSavedAsNull_AndInstantiatedOnRestore() {
		using var sp = CreateServiceProvider();

		var empty = NullableWrapperModelForJson.CreateJson(new NullableWrapperModel { Text = null });
		empty.Value.ShouldBeNull();
		empty.Child.ShouldBeNull();
		empty.Text.ShouldBeNull();
		var restoredEmpty = NullableWrapperModelForJson.CreateModel(empty, sp);
		restoredEmpty.Value.ShouldBeNull();
		restoredEmpty.Text.ShouldNotBeNull().Value.ShouldBe("default");

		var filled = NullableWrapperModelForJson.CreateJson(new NullableWrapperModel {
			Value = new(0),
			Child = new(new Node { Name = "child" }),
			Text = new("text"),
		});
		var restored = NullableWrapperModelForJson.CreateModel(filled, sp);
		restored.Value.ShouldNotBeNull().Value.ShouldBe(0);
		restored.Child.ShouldNotBeNull().Value.ShouldNotBeNull().Name.ShouldBe("child");
		restored.Text.ShouldNotBeNull().Value.ShouldBe("text");
	}

	#endregion

	#region 参照

	/// <summary>
	/// 自分自身への参照が、どの種類のプロパティからでも同じインスタンスに復元されることを検証する。
	/// </summary>
	[Fact]
	public void SelfReference_ThroughEveryPropertyKind_PreservesIdentity() {
		var node = new Node { Name = "self" };
		node.Next = node;
		node.Current.Value = node;
		node.Children.Add(node);
		node.Children.Add(null);
		var group = new GroupShape { Owner = node };
		group.Items.Add(group);
		node.Shape = group;

		var restored = Load(Save(node));

		restored.Name.ShouldBe("self");
		restored.Next.ShouldBeSameAs(restored);
		restored.Current.Value.ShouldBeSameAs(restored);
		restored.Children.Count.ShouldBe(2);
		restored.Children[0].ShouldBeSameAs(restored);
		restored.Children[1].ShouldBeNull();
		var restoredGroup = restored.Shape.ShouldBeOfType<GroupShape>();
		restoredGroup.Owner.ShouldBeSameAs(restored);
		restoredGroup.Items.ShouldHaveSingleItem().ShouldBeSameAs(restoredGroup);
	}

	/// <summary>
	/// 参照先が、後ろにあるどの種類のプロパティの中にあっても解決できることを検証する。
	/// </summary>
	/// <param name="json">Next が後方の ID 9 を参照する JSON。</param>
	[Theory]
	[InlineData("""{"___Id":"1","Next":{"___Ref":"9"},"Current":{"___Id":"9","Name":"target"}}""")]
	[InlineData("""{"___Id":"1","Next":{"___Ref":"9"},"Children":[null,{"___Id":"2","Next":{"___Id":"9","Name":"target"}}]}""")]
	[InlineData("""{"___Id":"1","Next":{"___Ref":"9"},"Shape":{"___Type":"group\"\\\n図形","___Id":"3","Owner":{"___Id":"9","Name":"target"}}}""")]
	public void ForwardReference_IntoAnyPropertyKind_IsResolvedToSameInstance(string json) {
		var restored = Load(json);

		restored.Next.ShouldNotBeNull().Name.ShouldBe("target");
		var actual = restored.Current.Value
			?? restored.Children.OfType<Node>().Select(c => c.Next).FirstOrDefault()
			?? restored.Shape.ShouldBeOfType<GroupShape>().Owner;
		actual.ShouldBeSameAs(restored.Next);
	}

	/// <summary>
	/// 互いに前方参照し合う場合でも、無限再帰にならずに復元できることを検証する。
	/// </summary>
	[Fact]
	public void MutualForwardReferences_DoNotRecurseForever() {
		var restored = Load("""
			{"___Id":"1","Next":{"___Ref":"2"},"Children":[
				{"___Id":"2","Name":"two","Next":{"___Ref":"3"}},
				{"___Id":"3","Name":"three","Next":{"___Ref":"2"}}
			]}
			""");

		restored.Next.ShouldBeSameAs(restored.Children[0]);
		restored.Children[0]!.Next.ShouldBeSameAs(restored.Children[1]);
		restored.Children[1]!.Next.ShouldBeSameAs(restored.Children[0]);
	}

	/// <summary>
	/// 等しい値を持つ別のインスタンスが、1 つにまとめられないことを検証する。
	/// </summary>
	[Fact]
	public void EqualButDistinctInstances_StayDistinct() {
		var root = new Node { Next = new Node { Name = "same" } };
		root.Current.Value = new Node { Name = "same" };

		var restored = Load(Save(root));

		restored.Next.ShouldNotBeNull();
		restored.Current.Value.ShouldNotBeNull();
		restored.Next.ShouldNotBeSameAs(restored.Current.Value);
	}

	/// <summary>
	/// 復元したモデルをもう一度保存すると、同じ JSON になることを検証する。
	/// </summary>
	[Fact]
	public void SaveLoadSave_IsStable() {
		var shared = new Node { Name = "shared", Shape = new CircleShape { Radius = 0.1 } };
		var root = new Node { Name = "root", Next = shared, Shape = shared.Shape };
		root.Children.AddRange([shared, root, null, new Node()]);

		var first = Save(root);
		var second = Save(Load(first));

		second.ShouldBe(first);
	}

	#endregion

	#region 保存形式の互換性

	/// <summary>
	/// 保存形式が変わっていないことを検証する。
	/// このテストが失敗した場合、利用者が保存済みのファイルを読み込めなくなる可能性がある。
	/// </summary>
	[Fact]
	public void SavedFormat_IsUnchanged() {
		const string expected = """
			{"___Id":"1","___Ref":null,"Name":"root","Next":{"___Id":"2","___Ref":null,"Name":"child","Next":{"___Id":null,"___Ref":"1","Name":null,"Next":null,"Current":null,"Children":null,"Shape":null},"Current":null,"Children":[],"Shape":null},"Current":null,"Children":[],"Shape":{"___Type":"circle","Radius":2.5,"___Id":"3","___Ref":null}}
			""";
		var root = new Node { Name = "root", Shape = new CircleShape { Radius = 2.5 } };
		root.Next = new Node { Name = "child", Next = root };

		Save(root).ShouldBe(expected);
		Save(Load(expected)).ShouldBe(expected);
	}

	/// <summary>
	/// 知らない項目がある（新しい版で保存された）JSON でも、知っている項目を復元できることを検証する。
	/// </summary>
	[Fact]
	public void UnknownProperties_AreIgnored() {
		var restored = Load("""{"Future":{"a":[1,2]},"Name":"known","Next":{"Name":"child","Other":1}}""");

		restored.Name.ShouldBe("known");
		restored.Next.ShouldNotBeNull().Name.ShouldBe("child");
	}

	/// <summary>
	/// ID のない（手で書かれた）JSON でも復元できることを検証する。
	/// </summary>
	[Fact]
	public void JsonWithoutIds_IsRestored() {
		var restored = Load("""{"Children":[{"Name":"a"},{"Name":"b"}]}""");

		restored.Children.Select(c => c!.Name).ShouldBe(["a", "b"]);
	}

	#endregion

	#region 不正な入力

	/// <summary>
	/// 壊れた JSON や型の合わない値は、黙って無視されずに例外になることを検証する。
	/// </summary>
	/// <param name="json">不正な JSON。</param>
	[Theory]
	[InlineData("")]
	[InlineData("{")]
	[InlineData("[]")]
	[InlineData("""{"Name":1}""")]
	[InlineData("""{"Children":{}}""")]
	[InlineData("""{"Shape":{"___Type":"unknown"}}""")]
	public void InvalidJson_ThrowsJsonException(string json) {
		Should.Throw<JsonException>(() => Load(json));
	}

	/// <summary>
	/// 参照先がない、または型の合わない参照は、参照の ID を含む例外になることを検証する。
	/// </summary>
	/// <param name="json">不正な参照を含む JSON。</param>
	[Theory]
	[InlineData("""{"___Ref":"77"}""")]
	[InlineData("""{"Next":{"___Ref":"77"}}""")]
	[InlineData("""{"Children":[{"___Ref":"77"}]}""")]
	[InlineData("""{"___Id":"77","Shape":{"___Type":"circle","___Ref":"77"}}""")]
	[InlineData("""{"Next":{"___Ref":"77"},"Shape":{"___Type":"circle","___Id":"77"}}""")]
	public void InvalidReference_ThrowsWithId(string json) {
		Should.Throw<InvalidOperationException>(() => Load(json)).Message.ShouldContain("77");
	}

	/// <summary>
	/// 型識別子のないポリモーフィックな値は、例外になることを検証する。
	/// </summary>
	[Fact]
	public void PolymorphicValueWithoutDiscriminator_Throws() {
		Should.Throw<InvalidOperationException>(() => Load("""{"Shape":{"Radius":1}}"""));
	}

	/// <summary>
	/// 識別子を付け忘れた派生型を保存すると、型名を含む例外になることを検証する。
	/// </summary>
	[Fact]
	public void DerivedTypeWithoutDiscriminator_ThrowsOnSave() {
		var ex = Should.Throw<InvalidOperationException>(() => Save(new Node { Shape = new ForgottenShape() }));

		ex.Message.ShouldContain(nameof(ForgottenShape));
	}

	/// <summary>
	/// モデルが DI に登録されていない場合、型名を含む例外になることを検証する。
	/// </summary>
	[Fact]
	public void ModelNotRegisteredInContainer_Throws() {
		using var sp = new ServiceCollection().BuildServiceProvider();

		var ex = Should.Throw<InvalidOperationException>(() => ValueModelForJson.CreateModel(new ValueModelForJson(), sp));

		ex.Message.ShouldContain(nameof(ValueModel));
	}

	#endregion

	#region 継承

	/// <summary>
	/// 抽象クラスから多段に継承した型が、実際の型と値を保ったまま復元されることを検証する。
	/// </summary>
	[Fact]
	public void MultiLevelInheritance_PreservesActualTypeAndIdentity() {
		using var sp = CreateServiceProvider();
		var puppy = new Puppy { Name = "ポチ", Months = 3 };
		var zoo = new Zoo { Favorite = puppy };
		zoo.Animals.AddRange([new Dog { Name = "ハチ" }, puppy]);

		var json = JsonSerializer.Serialize(ZooForJson.CreateJson(zoo), Options);
		var restored = ZooForJson.CreateModel(JsonSerializer.Deserialize<ZooForJson>(json, Options), sp);

		restored.ShouldNotBeNull();
		restored.Animals.Count.ShouldBe(2);
		restored.Animals[0].ShouldBeOfType<Dog>().Name.ShouldBe("ハチ");
		var restoredPuppy = restored.Animals[1].ShouldBeOfType<Puppy>();
		restoredPuppy.Name.ShouldBe("ポチ");
		restoredPuppy.Months.ShouldBe(3);
		restored.Favorite.ShouldBeSameAs(restoredPuppy);
	}

	/// <summary>
	/// 具象クラスを継承した型が、基底の値と参照も含めて単独で保存・復元できることを検証する。
	/// </summary>
	[Fact]
	public void ConcreteInheritance_RoundTrips() {
		using var sp = CreateServiceProvider();
		var model = new ExtendedSettings { Common = "common", Extra = 8 };
		model.Link = model;

		var json = JsonSerializer.Serialize(ExtendedSettingsForJson.CreateJson(model), Options);
		var restored = ExtendedSettingsForJson.CreateModel(JsonSerializer.Deserialize<ExtendedSettingsForJson>(json, Options), sp);

		restored.ShouldNotBeNull();
		restored.Common.ShouldBe("common");
		restored.Extra.ShouldBe(8);
		restored.Link.ShouldBeSameAs(restored);
	}

	/// <summary>
	/// 具象クラスを継承した型の中にある、前方参照を解決できることを検証する。
	/// </summary>
	[Fact]
	public void ConcreteInheritance_ResolvesForwardReference() {
		using var sp = CreateServiceProvider();
		var dto = new BaseSettingsForJson {
			Link = new ExtendedSettingsForJson { ___Id = "5", Extra = 1, Link = new ExtendedSettingsForJson { ___Ref = "5" } }
		};

		var restored = BaseSettingsForJson.CreateModel(dto, sp);

		restored.Link.ShouldNotBeNull();
		restored.Link.Link.ShouldBeSameAs(restored.Link);
	}

	/// <summary>
	/// 基底と型の違うプロパティが、派生側の値で保存・復元されることを検証する。
	/// </summary>
	[Fact]
	public void PropertyHidingBaseWithDifferentType_RoundTrips() {
		using var sp = CreateServiceProvider();
		var model = new HidingDerived { Value = "text" };

		var json = JsonSerializer.Serialize(HidingDerivedForJson.CreateJson(model), Options);
		var restored = HidingDerivedForJson.CreateModel(JsonSerializer.Deserialize<HidingDerivedForJson>(json, Options), sp);

		restored.ShouldNotBeNull().Value.ShouldBe("text");
	}

	/// <summary>
	/// internal なモデルの DTO が internal で生成され、保存・復元できることを検証する。
	/// </summary>
	[Fact]
	public void InternalModel_RoundTrips() {
		using var sp = CreateServiceProvider();

		var json = JsonSerializer.Serialize(InternalSettingsForJson.CreateJson(new InternalSettings { Value = 4 }), Options);
		var restored = InternalSettingsForJson.CreateModel(JsonSerializer.Deserialize<InternalSettingsForJson>(json, Options), sp);

		typeof(InternalSettingsForJson).IsPublic.ShouldBeFalse();
		restored.ShouldNotBeNull().Value.ShouldBe(4);
	}

	#endregion

	#region 並列実行

	/// <summary>
	/// 複数のスレッドで同時に保存・復元しても、結果が混ざらないことを検証する。
	/// </summary>
	[Fact]
	public void ParallelSaveAndLoad_AreIndependent() {
		Parallel.For(0, 200, i => {
			var name = i.ToString(CultureInfo.InvariantCulture);
			var node = new Node { Name = name, Shape = new CircleShape { Radius = i } };
			node.Next = node;

			var restored = Load(Save(node));

			restored.Name.ShouldBe(name);
			restored.Next.ShouldBeSameAs(restored);
			restored.Shape.ShouldBeOfType<CircleShape>().Radius.ShouldBe(i);
		});
	}

	#endregion
}