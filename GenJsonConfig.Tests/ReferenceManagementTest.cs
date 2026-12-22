using Shouldly;

namespace GenJsonConfig.Tests;

/// <summary>
/// <see cref="ReferenceTracker"/> と <see cref="ReferenceResolver"/> を単体で検証するテスト。
/// </summary>
public class ReferenceManagementTest {
	/// <summary>復元処理を必要としないテストで渡す、何も解決しないサービスプロバイダー。</summary>
	private sealed class EmptyServiceProvider : IServiceProvider {
		/// <inheritdoc />
		public object? GetService(Type serviceType) {
			return null;
		}
	}

	/// <summary>常に等しいと判定される型。参照で区別されることの検証に使う。</summary>
	private sealed class AlwaysEqual {
		/// <inheritdoc />
		public override bool Equals(object? obj) {
			return obj is AlwaysEqual;
		}

		/// <inheritdoc />
		public override int GetHashCode() {
			return 1;
		}
	}

	/// <summary>走査された回数を数える DTO。</summary>
	/// <param name="collect">走査時の処理。</param>
	private sealed class IndexableDto(Action<ReferenceResolver> collect) : IReferenceIndexable {
		/// <summary>走査された回数。</summary>
		public int CollectCount {
			get; private set;
		}

		/// <inheritdoc />
		public void CollectReferences(ReferenceResolver resolver) {
			this.CollectCount++;
			collect(resolver);
		}
	}

	/// <summary>破棄の順序を記録するスコープ。</summary>
	/// <param name="name">名前。</param>
	/// <param name="log">記録先。</param>
	private sealed class RecordingScope(string name, List<string> log) : IDisposable {
		/// <inheritdoc />
		public void Dispose() {
			log.Add(name);
		}
	}

	/// <summary>
	/// 初めてのインスタンスには null を、2 回目以降は発行済みの ID を返すことを検証する。
	/// </summary>
	[Fact]
	public void Tracker_ReturnsNullFirst_ThenSameId() {
		var tracker = new ReferenceTracker();
		var first = new object();
		var second = new object();

		tracker.GetOrAddId(first).ShouldBeNull();
		tracker.GetOrAddId(second).ShouldBeNull();

		tracker.GetOrAddId(first).ShouldBe("1");
		tracker.GetOrAddId(second).ShouldBe("2");
		tracker.GetId(first).ShouldBe("1");
		tracker.GetId(second).ShouldBe("2");
	}

	/// <summary>
	/// null には ID を発行しないことを検証する。
	/// </summary>
	[Fact]
	public void Tracker_IgnoresNull() {
		var tracker = new ReferenceTracker();
		var model = new object();

		tracker.GetOrAddId(null).ShouldBeNull();
		tracker.GetOrAddId(null).ShouldBeNull();
		tracker.GetOrAddId(model);

		tracker.GetId(model).ShouldBe("1");
	}

	/// <summary>
	/// Equals をオーバーライドした型でも、別のインスタンスは別の ID になることを検証する。
	/// </summary>
	[Fact]
	public void Tracker_DistinguishesByReference_NotByEquality() {
		var tracker = new ReferenceTracker();
		var first = new AlwaysEqual();
		var second = new AlwaysEqual();
		first.ShouldBe(second);

		tracker.GetOrAddId(first).ShouldBeNull();
		tracker.GetOrAddId(second).ShouldBeNull();

		tracker.GetId(first).ShouldNotBe(tracker.GetId(second));
	}

	/// <summary>
	/// 登録していないインスタンスの ID を取得すると例外になることを検証する。
	/// </summary>
	[Fact]
	public void Tracker_GetId_ThrowsForUnknownInstance() {
		Should.Throw<KeyNotFoundException>(() => new ReferenceTracker().GetId(new object()));
	}

	/// <summary>
	/// 登録済みの ID は解決でき、未登録の ID は null になることを検証する。
	/// </summary>
	[Fact]
	public void Resolver_ResolvesRegisteredId_AndReturnsNullForUnknown() {
		var resolver = new ReferenceResolver();
		resolver.Add("1", "value");

		resolver.Resolve<string>("1").ShouldBe("value");
		resolver.Resolve<string>("2").ShouldBeNull();
		resolver.Resolve<string>("2", new EmptyServiceProvider()).ShouldBeNull();
	}

	/// <summary>
	/// 同じ ID を登録し直すと、後の登録が優先されることを検証する。
	/// </summary>
	[Fact]
	public void Resolver_Add_OverwritesSameId() {
		var resolver = new ReferenceResolver();
		resolver.Add("1", "old");
		resolver.Add("1", "new");

		resolver.Resolve<string>("1").ShouldBe("new");
	}

	/// <summary>
	/// 型が合わない参照は、ID と両方の型名を含む例外になることを検証する。
	/// </summary>
	[Fact]
	public void Resolver_ThrowsForTypeMismatch() {
		var resolver = new ReferenceResolver();
		resolver.Add("id-1", "value");

		var ex = Should.Throw<InvalidOperationException>(() => resolver.Resolve<Version>("id-1"));

		ex.Message.ShouldContain("id-1");
		ex.Message.ShouldContain(typeof(string).FullName!);
		ex.Message.ShouldContain(typeof(Version).FullName!);
	}

	/// <summary>
	/// 同じ ID の DTO は、最初に登録したものだけが使われることを検証する。
	/// </summary>
	[Fact]
	public void Resolver_IndexDto_KeepsFirstRegistration() {
		var resolver = new ReferenceResolver();

		resolver.IndexDto("1", new object(), (_, _, _) => "first").ShouldBeTrue();
		resolver.IndexDto("1", new object(), (_, _, _) => "second").ShouldBeFalse();

		resolver.Resolve<string>("1", new EmptyServiceProvider()).ShouldBe("first");
	}

	/// <summary>
	/// 前方参照のための DTO ツリーの走査が、起点の DTO に対して一度だけ行われることを検証する。
	/// </summary>
	[Fact]
	public void Resolver_WalksRootOnlyOnce() {
		var root = new IndexableDto(r => r.IndexDto("2", "dto", (dto, _, _) => dto));
		var other = new IndexableDto(_ => { });
		var sp = new EmptyServiceProvider();
		var resolver = new ReferenceResolver();

		resolver.TryGetCreated<string>(root, null, out _).ShouldBeFalse();
		resolver.TryGetCreated<string>(other, "9", out var created).ShouldBeFalse();
		created.ShouldBeNull();

		resolver.Resolve<string>("2", sp).ShouldBe("dto");
		resolver.Resolve<string>("missing", sp).ShouldBeNull();
		root.CollectCount.ShouldBe(1);
		other.CollectCount.ShouldBe(0);
	}

	/// <summary>
	/// 復元済みの ID なら、そのインスタンスを返すことを検証する。
	/// </summary>
	[Fact]
	public void Resolver_TryGetCreated_ReturnsExistingInstance() {
		var resolver = new ReferenceResolver();
		resolver.Add("1", "existing");

		resolver.TryGetCreated<string>(new object(), "1", out var created).ShouldBeTrue();
		created.ShouldBe("existing");
	}

	/// <summary>
	/// 記録したスコープがすべて一度だけ破棄され、その後の呼び出しでは何も起きないことを検証する。
	/// </summary>
	[Fact]
	public void Resolver_DisposeCreatedScopes_DisposesEachScopeOnce() {
		var log = new List<string>();
		var resolver = new ReferenceResolver();
		var scope = new RecordingScope("a", log);

		resolver.TrackScope(scope).ShouldBeSameAs(scope);
		resolver.TrackScope(new RecordingScope("b", log));
		resolver.CreatedScopes.Count.ShouldBe(2);

		resolver.DisposeCreatedScopes();
		resolver.DisposeCreatedScopes();

		log.ShouldBe(["a", "b"], ignoreOrder: true);
		resolver.CreatedScopes.ShouldBeEmpty();
	}
}